using System.Buffers;
using System.Buffers.Text;
using System.Runtime.CompilerServices;

using Egami.Pixels;
using Egami.Quantization;

namespace Egami.Formats.Extended.Sixel;

/// <summary>
/// Writes Sixel: <c>DCS 0;1;0 q</c> (unset pixels stay transparent), the raster attributes, the color registers and the bands.
/// In each band of six rows every register used there writes one run over the columns it covers. Every frame is a string of
/// its own. Bands are independent, so they are coded in parallel.
/// </summary>
/// <remarks>
/// The colors are chosen from the whole image before the first byte, so a streamed encode gathers its rows first; only the
/// palette indices, a byte a pixel, are kept besides the image.
/// </remarks>
internal sealed class SixelWriter : ExtendedWriter, IIndexedFormatWriter
{
    protected override FormatInfo Format => SixelFormat.Info;

    public override RowEncoder<TPixel> Start<TPixel>(Stream output, EncodeStart<TPixel> start)
    {
        start.ReportLosses("Sixel", SaveKeeps.Alpha | SaveKeeps.Frames);
        return new Encoder<TPixel>(output, start);
    }

    public void WriteIndexed(IndexedImage image, Stream output, WriterOptions options)
    {
        SixelWriterOptions sixel = options as SixelWriterOptions ?? SixelWriterOptions.Default;
        ReadOnlySpan<byte> source = image.Indices;
        byte[] indices = ArrayPool<byte>.Shared.Rent(source.Length);
        try
        {
            source.CopyTo(indices);
            Rgba8[] colors = new Rgba8[image.Palette.Count];
            short[] registers = new short[256];
            Array.Fill(registers, (short)-1);
            bool[] written = new bool[256];
            for (int i = 0; i < colors.Length; i++)
            {
                Rgba8 color = image.Palette.Colors[i];
                if (color.A >= sixel.Palette.AlphaThreshold)
                {
                    colors[i] = SixelColors.Snap(color);
                    registers[i] = (short)i;
                    written[i] = true;
                }
            }

            using OutputBuffer buffer = new(output);
            double? aspect = (image.Metadata.FormatDetails as SixelDetails)?.PixelAspectRatio;
            Plane plane = new(indices, image.Width, image.Height, colors, registers, written);
            foreach (int _ in Write(buffer, plane, aspect, sixel.EightBitControls, image.Context))
            {
            }

            buffer.Flush();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(indices);
        }
    }

    /// <summary>
    /// An image ready to code: its indices, the colors by register, the register each index draws with (-1 for a transparent
    /// index, never drawn) and the registers to define.
    /// </summary>
    private readonly record struct Plane(byte[] Indices, int Width, int Height, Rgba8[] Colors, short[] Registers, bool[] Defined);

    private static IEnumerable<int> Write(
        OutputBuffer output, Plane plane, double? aspect, bool eightBit, EgamiContext context)
    {
        (int pan, int pad) = Aspect(aspect);
        if (eightBit)
        {
            output.WriteByte(0x90);
        }
        else
        {
            output.Write("\u001bP"u8);
        }

        output.Write("0;1;0q\""u8);
        Number(output, pan);
        output.WriteByte((byte)';');
        Number(output, pad);
        output.WriteByte((byte)';');
        Number(output, plane.Width);
        output.WriteByte((byte)';');
        Number(output, plane.Height);
        for (int i = 0; i < plane.Colors.Length; i++)
        {
            if (plane.Defined[i])
            {
                output.WriteByte((byte)'#');
                Number(output, i);
                output.Write(";2;"u8);
                Number(output, SixelColors.ToPercent(plane.Colors[i].R));
                output.WriteByte((byte)';');
                Number(output, SixelColors.ToPercent(plane.Colors[i].G));
                output.WriteByte((byte)';');
                Number(output, SixelColors.ToPercent(plane.Colors[i].B));
            }
        }

        int bands = (int)((plane.Height + 5L) / 6);
        int parallelism = Math.Max(1, context.MaxParallelism);
        int batch = (long)plane.Width * plane.Height < 32 * 1024 ? 1 : Math.Min(parallelism * 4, bands);
        (byte[] Bytes, int Length)[] coded = new (byte[], int)[batch];
        ParallelOptions parallel = new() { MaxDegreeOfParallelism = parallelism };
        for (int first = 0; first < bands; first += batch)
        {
            int count = Math.Min(batch, bands - first);
            if (count == 1 || parallelism == 1)
            {
                for (int i = 0; i < count; i++)
                {
                    coded[i] = Band(plane, first + i, first + i == bands - 1);
                }
            }
            else
            {
                int start = first;
                Parallel.For(0, count, parallel, i => coded[i] = Band(plane, start + i, start + i == bands - 1));
            }

            for (int i = 0; i < count; i++)
            {
                output.Write(coded[i].Bytes.AsSpan(0, coded[i].Length));
                ArrayPool<byte>.Shared.Return(coded[i].Bytes);
            }

            yield return first;
        }

        if (eightBit)
        {
            output.WriteByte(0x9C);
        }
        else
        {
            output.Write("\u001b\\"u8);
        }
    }

    /// <summary>
    /// Codes one band into a rented array: a bit table of registers by columns is built in one pass over the six rows, then each
    /// register's columns are written as runs.
    /// </summary>
    private static (byte[] Bytes, int Length) Band(Plane plane, int band, bool last)
    {
        int width = plane.Width;
        int top = band * 6;
        int rows = Math.Min(6, plane.Height - top);
        int registers = plane.Colors.Length;
        byte[] table = ArrayPool<byte>.Shared.Rent(checked(registers * width));
        Span<int> first = stackalloc int[256];
        Span<int> end = stackalloc int[256];
        first.Fill(int.MaxValue);
        end.Clear();
        table.AsSpan(0, registers * width).Clear();
        for (int row = 0; row < rows; row++)
        {
            ReadOnlySpan<byte> indices = plane.Indices.AsSpan((top + row) * width, width);
            byte bit = (byte)(1 << row);
            for (int x = 0; x < indices.Length; x++)
            {
                int register = plane.Registers[indices[x]];
                if (register >= 0)
                {
                    table[(register * width) + x] |= bit;
                    first[register] = Math.Min(first[register], x);
                    end[register] = Math.Max(end[register], x + 1);
                }
            }
        }

        // A register takes "$#255", a leading run and at most a character a column.
        long room = 1;
        for (int i = 0; i < registers; i++)
        {
            if (end[i] > 0)
            {
                room += 5 + 12 + (end[i] - first[i]);
            }
        }

        byte[] bytes = ArrayPool<byte>.Shared.Rent(checked((int)room));
        int length = 0;
        bool any = false;
        for (int i = 0; i < registers; i++)
        {
            if (end[i] == 0)
            {
                continue;
            }

            if (any)
            {
                bytes[length++] = (byte)'$';
            }

            any = true;
            bytes[length++] = (byte)'#';
            Utf8Formatter.TryFormat(i, bytes.AsSpan(length), out int written);
            length += written;
            length = Run(bytes, length, (byte)'?', first[i]);
            ReadOnlySpan<byte> columns = table.AsSpan((i * width) + first[i], end[i] - first[i]);
            for (int x = 0; x < columns.Length;)
            {
                byte value = columns[x];
                int run = columns[x..].IndexOfAnyExcept(value);
                run = run < 0 ? columns.Length - x : run;
                length = Run(bytes, length, (byte)('?' + value), run);
                x += run;
            }
        }

        if (!last)
        {
            bytes[length++] = (byte)'-';
        }

        ArrayPool<byte>.Shared.Return(table);
        return (bytes, length);
    }

    /// <summary>Writes a sixel <paramref name="count"/> times, as a repeat from four.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Run(byte[] bytes, int length, byte sixel, int count)
    {
        if (count >= 4)
        {
            bytes[length++] = (byte)'!';
            Utf8Formatter.TryFormat(count, bytes.AsSpan(length), out int written);
            length += written;
            bytes[length++] = sixel;
            return length;
        }

        for (int i = 0; i < count; i++)
        {
            bytes[length++] = sixel;
        }

        return length;
    }

    private static void Number(OutputBuffer output, int value)
    {
        Utf8Formatter.TryFormat(value, output.GetSpan(11), out int written);
        output.Advance(written);
    }

    /// <summary>Returns Pan and Pad, a pixel's height and width, for an aspect ratio of width over height.</summary>
    private static (int Pan, int Pad) Aspect(double? ratio)
    {
        if (ratio is not (> 0 and < double.PositiveInfinity and { } value) || value == 1)
        {
            return (1, 1);
        }

        // The closest fraction with a small denominator.
        (int Pan, int Pad) best = (1, 1);
        double error = double.MaxValue;
        for (int pad = 1; pad <= 100 && error > 0; pad++)
        {
            int pan = (int)Math.Clamp(Math.Round(pad / value), 1, 32768);
            double off = Math.Abs(((double)pad / pan) - value);
            if (off < error)
            {
                (best, error) = ((pan, pad), off);
            }
        }

        return best;
    }

    /// <summary>Chooses the registers for a frame and maps its pixels to them.</summary>
    private static Plane Quantize<TPixel>(Frame<TPixel> frame, int width, int height, PaletteOptions options)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        long count = (long)width * height;
        Rgba8[] row = ArrayPool<Rgba8>.Shared.Rent(width);
        byte[] indices = ArrayPool<byte>.Shared.Rent(checked((int)count));
        BuiltPalette? palette = null;
        try
        {
            palette = PaletteBuilder.Build(height, y =>
            {
                PixelConvert.Convert<TPixel, Rgba8>(frame.Row(y), row.AsSpan(0, width));
                return row.AsMemory(0, width);
            }, options, binaryAlpha: true);

            // The registers hold whole percents: round before mapping, so dithering spreads the error that is really made.
            Rgba8[] colors = new Rgba8[palette.Colors.Length];
            for (int i = 0; i < colors.Length; i++)
            {
                colors[i] = i == palette.TransparentIndex ? default : SixelColors.Snap(palette.Colors[i]);
            }

            using PaletteMapper mapper = new(colors, palette.TransparentIndex, withAlpha: false, options.AlphaThreshold);
            FrameMapper.Map(
                width, height, (y, target) => PixelConvert.Convert<TPixel, Rgba8>(frame.Row(y), target), palette with { Colors = colors },
                mapper, options, indices.AsSpan(0, (int)count));

            // Rounding can make two entries one color; they share a register.
            short[] registers = new short[256];
            Array.Fill(registers, (short)-1);
            for (int i = 0; i < colors.Length; i++)
            {
                if (i != palette.TransparentIndex)
                {
                    int same = Array.IndexOf(colors, colors[i]);
                    registers[i] = (short)same;
                }
            }

            bool[] defined = new bool[256];
            Span<bool> present = stackalloc bool[256];
            present.Clear();
            foreach (byte index in indices.AsSpan(0, (int)count))
            {
                present[index] = true;
            }

            for (int i = 0; i < colors.Length; i++)
            {
                if (present[i] && registers[i] >= 0)
                {
                    defined[registers[i]] = true;
                }
            }

            return new Plane(indices, width, height, colors, registers, defined);
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(indices);
            throw;
        }
        finally
        {
            palette?.Release();
            ArrayPool<Rgba8>.Shared.Return(row);
        }
    }

    private sealed class Encoder<TPixel> : RowEncoder<TPixel>
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        private readonly OutputBuffer _output;
        private readonly EncodeStart<TPixel> _start;
        private readonly SixelWriterOptions _options;
        private Raster<TPixel>? _gathered;
        private int _rows;

        public Encoder(Stream output, EncodeStart<TPixel> start)
        {
            _start = start;
            _options = start.Options as SixelWriterOptions ?? SixelWriterOptions.Default;
            _output = new OutputBuffer(output);
        }

        public override bool Animates => true;

        public override void WriteRow(ReadOnlySpan<TPixel> row)
        {
            _gathered ??= Raster.Create<TPixel>(_start.Width, _start.Height, _start.Context);
            row.CopyTo(_gathered.Row(_rows++));
        }

        public override void WriteFrame(Frame<TPixel> frame)
        {
            foreach (int _ in Code(frame))
            {
            }
        }

        public override IEnumerable<int> WriteWhole(Raster<TPixel> raster)
        {
            ArgumentNullException.ThrowIfNull(raster);
            return Frames(raster);
        }

        public override void Complete()
        {
            if (_gathered is not null)
            {
                WriteFrame(_gathered.Frames[0]);
            }

            _output.Flush();
        }

        protected override void Dispose(bool disposing)
        {
            _gathered?.Dispose();
            _output.Dispose();
            base.Dispose(disposing);
        }

        private IEnumerable<int> Frames(Raster<TPixel> raster)
        {
            foreach (Frame<TPixel> frame in raster.Frames)
            {
                foreach (int step in Code(frame))
                {
                    _output.Flush();
                    yield return step;
                }
            }
        }

        private IEnumerable<int> Code(Frame<TPixel> frame)
        {
            Plane plane = Quantize(frame, _start.Width, _start.Height, _options.Palette);
            try
            {
                double? aspect = (_start.Metadata.FormatDetails as SixelDetails)?.PixelAspectRatio;
                foreach (int step in Write(_output, plane, aspect, _options.EightBitControls, _start.Context))
                {
                    yield return step;
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(plane.Indices);
            }
        }
    }
}

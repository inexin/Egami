using System.Buffers.Binary;
using System.Runtime.InteropServices;

using Egami.Metadata;
using Egami.Pixels;
using Egami.Quantization;

namespace Egami.Formats.Extended.Pcx;

/// <summary>
/// Reads PCX, written from ZSoft's "PCX Technical Reference Manual" (revision 5): one-plane images of 1, 2, 4 or 8 bits, 1-bit
/// images of 2 to 4 planes (EGA), and 8-bit images of 3 (RGB) or 4 (RGBA) planes. Rows stream from the input, except for 8-bit
/// indexed images, whose palette follows the pixels: those read the rest of the file first. An 8-bit image of one plane is gray when
/// the header says so and that palette is all gray.
/// </summary>
internal sealed partial class PcxReader : ExtendedReader
{
    internal const int HeaderLength = 128;
    internal const int SignatureLength = 68;

    /// <summary>The marker before the 256-color palette at the end of the file.</summary>
    internal const byte PaletteMarker = 0x0C;

    /// <summary>The bytes of the 256-color palette with its marker.</summary>
    private const int PaletteLength = 769;

    /// <summary>What <c>ProbeAsync</c> shows a reader of a longer stream that cannot seek: its first bytes, as a whole file.</summary>
    private const int FirstProbeRead = 64 * 1024;

    /// <summary>Returns whether the header has the ZSoft byte and a version, encoding and layout the format defines.</summary>
    internal static bool Matches(ReadOnlySpan<byte> header)
    {
        return header.Length >= SignatureLength && header[0] == 0x0A && header[1] is 0 or 2 or 3 or 4 or 5 && header[2] <= 1
            && Supported(header[3], header[65]) && BinaryPrimitives.ReadUInt16LittleEndian(header[8..]) >= BinaryPrimitives.ReadUInt16LittleEndian(header[4..])
            && BinaryPrimitives.ReadUInt16LittleEndian(header[10..]) >= BinaryPrimitives.ReadUInt16LittleEndian(header[6..]);
    }

    private static bool Supported(int bits, int planes)
    {
        return (planes == 1 && bits is 1 or 2 or 4 or 8) || (bits == 1 && planes is 2 or 3 or 4) || (bits == 8 && planes is 3 or 4);
    }

    public override RasterInfo ReadInfo(EgamiInput input, ReaderOptions options)
    {
        Header header = ReadHeader(input);
        if (IsPaletteGrayHint(header) && EndsWithColorPalette(input, header))
        {
            header = header with { Layout = Rgb8.Layout };
        }

        RasterInfo info = Describe(PcxFormat.Info, header.Width, header.Height, header.Layout, RasterAccess.Streamed, header.WorkingBytes);
        return info with { BitsPerIndex = BitsPerIndex(header) };
    }

    public override RowReader Open(EgamiInput input, ReaderOptions options)
    {
        Header header = ReadHeader(input);
        input.CheckFrameSize(header.Width, header.Height);
        ByteFeed feed;
        Rgb8[] palette = header.Palette;
        bool paletteMissing = false;
        if (header.Planes == 1 && header.Bits == 8)
        {
            // The palette is the last 769 bytes: read the rest of the file to reach it. Run-length coding at most doubles the data.
            byte[] data = InputData.ReadToEnd(input, MostAfterHeader(header), out int length);
            if (length >= PaletteLength && data[length - PaletteLength] == PaletteMarker)
            {
                if (IsPaletteGrayHint(header) && IsColorPalette(data.AsSpan(length - PaletteLength, PaletteLength)))
                {
                    header = header with { Layout = Rgb8.Layout };
                }

                palette = new Rgb8[256];
                MemoryMarshal.Cast<byte, Rgb8>(data.AsSpan(length - PaletteLength + 1, PaletteLength - 1)).CopyTo(palette);
                length -= PaletteLength;
            }
            else
            {
                palette = Gray256();
                paletteMissing = true;
            }

            feed = new ByteFeed(data, length, HeaderLength);
        }
        else
        {
            feed = new ByteFeed(input);
        }

        RowReader rows = header.Layout.ChannelOrder switch
        {
            PixelChannelOrder.Gray => new Rows<Gray8, Rgb8>(input, options, header, feed, palette),
            PixelChannelOrder.Rgba => new Rows<Rgba8, Rgba8>(input, options, header, feed, palette),
            _ => new Rows<Rgb8, Rgb8>(input, options, header, feed, palette),
        };
        if (paletteMissing)
        {
            ((IPcxRows)rows).PaletteMissing();
        }

        return rows;
    }

    /// <summary>Returns whether the header calls an image gray whose colors are those of the palette at its end.</summary>
    private static bool IsPaletteGrayHint(Header header) => header.Planes == 1 && header.Bits == 8 && header.Layout.ChannelOrder == PixelChannelOrder.Gray;

    /// <summary>The bytes read after the header of an 8-bit indexed image: run-length coding at most doubles the pixels.</summary>
    private static long MostAfterHeader(Header header) => ((long)header.LineBytes * header.Height * 2) + PaletteLength + 4096;

    private static bool IsColorPalette(ReadOnlySpan<byte> end)
    {
        if (end[0] != PaletteMarker)
        {
            return false;
        }

        foreach (Rgb8 color in MemoryMarshal.Cast<byte, Rgb8>(end[1..]))
        {
            if (color.R != color.G || color.G != color.B)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Looks for a color palette where <see cref="Open"/> would find it, without keeping the file: at its offset when the stream
    /// can seek, else by reading through to the end.
    /// </summary>
    private static bool EndsWithColorPalette(EgamiInput input, Header header)
    {
        long most = MostAfterHeader(header);
        Span<byte> end = stackalloc byte[PaletteLength];
        if (input.Length is long length)
        {
            long at = Math.Min(length, HeaderLength + most) - PaletteLength;
            if (at < HeaderLength || input.ReadAt(at, end) < PaletteLength || !IsColorPalette(end))
            {
                return false;
            }

            // Data of exactly this length may be only the start of a file: then it ends inside the pixels, and these are not a palette.
            return length != FirstProbeRead || HoldsEveryPixel(input, header, at - HeaderLength);
        }

        byte[] window = new byte[4 * PaletteLength];
        int kept = 0;
        for (long total = 0; total < most;)
        {
            input.CancellationToken.ThrowIfCancellationRequested();
            int read = input.Read(window.AsSpan(kept, (int)Math.Min(window.Length - kept, most - total)));
            if (read == 0)
            {
                break;
            }

            total += read;
            int held = kept + read;
            kept = Math.Min(held, PaletteLength);
            window.AsSpan(held - kept, kept).CopyTo(window);
        }

        return kept == PaletteLength && IsColorPalette(window.AsSpan(0, PaletteLength));
    }

    /// <summary>Returns whether the next <paramref name="available"/> bytes hold the pixels of every scanline.</summary>
    private static bool HoldsEveryPixel(EgamiInput input, Header header, long available)
    {
        long pixels = (long)header.LineBytes * header.Height;
        if (!header.Rle)
        {
            return available >= pixels;
        }

        ByteFeed feed = new(input);
        long decoded = 0;
        for (long used = 0; decoded < pixels; used++)
        {
            int b = used < available ? feed.Next() : -1;
            if (b < 0)
            {
                return false;
            }

            if ((b & 0xC0) == 0xC0)
            {
                used++;
                if (feed.Next() < 0)
                {
                    return false;
                }

                decoded += b & 0x3F;
            }
            else
            {
                decoded++;
            }
        }

        return true;
    }

    private static Rgb8[] Gray256()
    {
        Rgb8[] gray = new Rgb8[256];
        for (int i = 0; i < 256; i++)
        {
            gray[i] = new Rgb8((byte)i, (byte)i, (byte)i);
        }

        return gray;
    }

    /// <summary>The 16 standard EGA colors, in index order: black, blue, green, cyan, red, magenta, brown, gray, then bright.</summary>
    private static Rgb8[] DefaultEga()
    {
        Rgb8[] palette = new Rgb8[16];
        for (int i = 0; i < palette.Length; i++)
        {
            int bright = (i & 8) != 0 ? 0x55 : 0;
            palette[i] = new Rgb8(
                (byte)(((i & 4) != 0 ? 0xAA : 0) + bright),
                (byte)(((i & 2) != 0 ? 0xAA : 0) + bright),
                (byte)(((i & 1) != 0 ? 0xAA : 0) + bright));
        }

        // Dark yellow is brown: half green.
        palette[6] = new Rgb8(0xAA, 0x55, 0);
        return palette;
    }

    private static Header ReadHeader(EgamiInput input)
    {
        Span<byte> bytes = stackalloc byte[HeaderLength];
        input.ReadExactly(bytes);
        if (bytes[0] != 0x0A)
        {
            throw input.Corrupt(0, "The PCX signature byte is wrong.");
        }

        int bits = bytes[3];
        int planes = bytes[65];
        if (!Supported(bits, planes))
        {
            throw input.Corrupt(3, $"A PCX image of {planes} planes of {bits} bits is not defined.");
        }

        int xMin = BinaryPrimitives.ReadUInt16LittleEndian(bytes[4..]);
        int yMin = BinaryPrimitives.ReadUInt16LittleEndian(bytes[6..]);
        int xMax = BinaryPrimitives.ReadUInt16LittleEndian(bytes[8..]);
        int yMax = BinaryPrimitives.ReadUInt16LittleEndian(bytes[10..]);
        if (xMax < xMin || yMax < yMin)
        {
            throw input.Corrupt(4, $"The window {xMin},{yMin} to {xMax},{yMax} is empty.");
        }

        int width = xMax - xMin + 1;
        int height = yMax - yMin + 1;
        int lineBytes = BinaryPrimitives.ReadUInt16LittleEndian(bytes[66..]);
        int needed = ((width * bits) + 7) / 8;
        if (lineBytes < needed)
        {
            throw input.Corrupt(66, $"A plane line is {lineBytes} bytes; {width} pixels of {bits} bits need {needed}.");
        }

        Rgb8[] palette;
        if (bits == 1 && planes == 1)
        {
            palette = [new Rgb8(0, 0, 0), new Rgb8(255, 255, 255)];
        }
        else if (bytes[1] is 0 or 3)
        {
            // Versions 0 and 3 store no palette: the standard EGA colors apply.
            palette = DefaultEga();
        }
        else
        {
            palette = new Rgb8[16];
            MemoryMarshal.Cast<byte, Rgb8>(bytes.Slice(16, 48)).CopyTo(palette);
        }

        bool grayHint = BinaryPrimitives.ReadUInt16LittleEndian(bytes[68..]) == 2;
        PixelLayoutInfo layout = planes == 4 && bits == 8 ? Rgba8.Layout
            : (bits == 1 && planes == 1) || (bits == 8 && planes == 1 && grayHint) ? Gray8.Layout
            : Rgb8.Layout;
        int hDpi = BinaryPrimitives.ReadUInt16LittleEndian(bytes[12..]);
        int vDpi = BinaryPrimitives.ReadUInt16LittleEndian(bytes[14..]);
        return new Header(width, height, bytes[1], bytes[2] == 1, bits, planes, lineBytes, palette, layout, hDpi, vDpi);
    }

    /// <summary>What the header says.</summary>
    internal sealed record Header(int Width, int Height, int Version, bool Rle, int Bits, int Planes, int LineBytes, Rgb8[] Palette,
        PixelLayoutInfo Layout, int HorizontalDpi, int VerticalDpi)
    {
        public long WorkingBytes => ((long)Planes * LineBytes) + ((long)Width * Layout.BytesPerPixel);
    }

    private interface IPcxRows
    {
        Header Header { get; }

        Rgb8[] Palette { get; }

        void PaletteMissing();

        /// <summary>Reads the next scanline's indices; returns <see langword="false"/> when the data ended in it, having noted it.</summary>
        bool ReadIndices(int y, Span<byte> indices);
    }

    /// <summary>The scanlines, decoded one at a time; a run may carry on into the next scanline.</summary>
    private sealed class Rows<TNatural, TWork> : ExtendedRows<TNatural, TWork>, IPcxRows
        where TNatural : unmanaged, IPixelType<TNatural>
        where TWork : unmanaged, IPixelType<TWork>
    {
        private readonly Header _header;
        private readonly ByteFeed _feed;
        private readonly Rgb8[] _palette;
        private readonly byte[] _line;
        private int _run;
        private byte _value;

        public Rows(EgamiInput input, ReaderOptions options, Header header, ByteFeed feed, Rgb8[] palette)
            : base(input, options, PcxFormat.Info, "Pcx", header.Width, header.Height)
        {
            _header = header;
            _feed = feed;
            _palette = palette;
            _line = new byte[header.Planes * header.LineBytes];
            Metadata.FormatDetails = new PcxDetails
            {
                Version = header.Version,
                BitsPerPixel = header.Bits,
                Planes = header.Planes,
                Palette = header.Planes * header.Bits <= 8 ? palette : ReadOnlyMemory<Rgb8>.Empty,
            };
            if (header.HorizontalDpi > 0 && header.VerticalDpi > 0)
            {
                Metadata.Resolution = new Resolution(header.HorizontalDpi, header.VerticalDpi, ResolutionUnit.PerInch);
            }
        }

        public Header Header => _header;

        public Rgb8[] Palette => _palette;

        public bool ReadIndices(int y, Span<byte> indices)
        {
            int filled = Fill(_line);
            _line.AsSpan(filled).Clear();
            if (_header.Planes == 1)
            {
                IndexedImage.Unpack(_line, _header.Bits, 0, indices);
            }
            else
            {
                for (int x = 0; x < indices.Length; x++)
                {
                    indices[x] = (byte)PlanarIndex(x);
                }
            }

            if (filled == _line.Length)
            {
                return true;
            }

            Truncated(y);
            return false;
        }

        /// <summary>A pixel's index in an image of several 1-bit planes, plane 0 its lowest bit.</summary>
        private int PlanarIndex(int x)
        {
            int index = 0;
            for (int p = 0; p < _header.Planes; p++)
            {
                index |= ((_line[(p * _header.LineBytes) + (x >> 3)] >> (7 - (x & 7))) & 1) << p;
            }

            return index;
        }

        public void PaletteMissing()
        {
            Damaged("PaletteMissing", "The 256-color palette is missing from the end of the file; the pixels are read as gray levels.");
        }

        protected override bool DecodeRow(int y, Span<TWork> row)
        {
            int filled = Fill(_line);
            _line.AsSpan(filled).Clear();
            Span<byte> pixels = MemoryMarshal.AsBytes(row);
            int stride = pixels.Length / row.Length;
            int width = row.Length;
            int lineBytes = _header.LineBytes;
            if (_header.Planes >= 3 && _header.Bits == 8)
            {
                for (int p = 0; p < _header.Planes; p++)
                {
                    ReadOnlySpan<byte> plane = _line.AsSpan(p * lineBytes, width);
                    for (int x = 0; x < width; x++)
                    {
                        pixels[(x * stride) + p] = plane[x];
                    }
                }
            }
            else
            {
                int bits = _header.Bits;
                int mask = (1 << bits) - 1;
                Rgb8[] palette = _palette;
                for (int x = 0; x < width; x++)
                {
                    int index = 0;
                    if (_header.Planes == 1)
                    {
                        int bit = x * bits;
                        index = (_line[bit >> 3] >> (8 - bits - (bit & 7))) & mask;
                    }
                    else
                    {
                        index = PlanarIndex(x);
                    }

                    Rgb8 color = (uint)index < (uint)palette.Length ? palette[index] : default;
                    int at = x * stride;
                    pixels[at] = color.R;
                    pixels[at + 1] = color.G;
                    pixels[at + 2] = color.B;
                }
            }

            return filled == _line.Length;
        }

        /// <summary>Decodes the next scanline into <paramref name="line"/>; returns how many bytes there were.</summary>
        private int Fill(Span<byte> line)
        {
            if (!_header.Rle)
            {
                return _feed.Read(line);
            }

            int filled = 0;
            while (filled < line.Length)
            {
                if (_run > 0)
                {
                    int n = Math.Min(_run, line.Length - filled);
                    line.Slice(filled, n).Fill(_value);
                    filled += n;
                    _run -= n;
                    continue;
                }

                int b = _feed.Next();
                if (b < 0)
                {
                    break;
                }

                if ((b & 0xC0) == 0xC0)
                {
                    int value = _feed.Next();
                    if (value < 0)
                    {
                        break;
                    }

                    _run = b & 0x3F;
                    _value = (byte)value;
                }
                else
                {
                    line[filled++] = (byte)b;
                }
            }

            return filled;
        }
    }
}

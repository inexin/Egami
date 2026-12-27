using System.Runtime.InteropServices;

using Egami.Formats.Extended.MacGraphics;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Formats.Extended.Pict;

/// <summary>
/// Writes a raster as a PICT version 2 picture: the extended header, the clip, an optional ICC profile comment, and the image as
/// bitmap opcodes (BitsRect or PackBitsRect for indexed formats, DirectBitsRect for direct ones), run-length packed the way
/// QuickDraw's own reader expects. An image wider than one opcode's row limit is split into vertical strips. Rows come from the
/// raster one at a time and nothing but a few row buffers is held, so the memory is the raster's own plus about 100 KB.
/// </summary>
internal static class PictWriter
{
    // Row bytes are 14 bits (the top two are flags): the widest strip one bitmap opcode can hold.
    private const int MaxRowBytes = 0x3FFE;

    private const int IccChunk = 32000;

    public static void Write<TPixel>(Raster<TPixel> raster, Stream output, PictWriterOptions options)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        ArgumentNullException.ThrowIfNull(raster);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(options);
        int width = raster.Width, height = raster.Height;
        if (width > short.MaxValue || height > short.MaxValue)
        {
            throw new NotSupportedException($"PICT holds pictures up to 32,767 pixels on a side; this one is {width}×{height}.");
        }

        RowSource rows = new RowSource<TPixel>(raster, options.FlattenOnto);
        Plan plan = Plan.Choose(rows, width, height, options);
        (double hRes, double vRes) = options.StripMetadata ? (72, 72) : DotsPerInch(raster.Metadata);
        ReadOnlyMemory<byte> icc = options.StripMetadata ? default : options.ProfileToWrite(raster.Metadata);
        new Job(output, rows, width, height, plan, options.FileHeader, hRes, vRes, icc).Run();
    }

    // The raster's resolution in dots per inch, 72 when it has none; a value QuickDraw's 16.16 Fixed cannot hold is brought into range.
    private static (double H, double V) DotsPerInch(RasterMetadata metadata)
    {
        if (metadata.Resolution is not { } resolution)
        {
            return (72, 72);
        }

        Resolution dpi = resolution.ToPerInch();
        return (Dpi(dpi.X), Dpi(dpi.Y));

        static double Dpi(double value) => double.IsFinite(value) && value > 0 ? Math.Clamp(value, 1, 32767) : 72;
    }

    // ---- rows ----

    // The raster's rows as 8-bit RGBA, with transparency composited onto a color when asked.
    private abstract class RowSource
    {
        public abstract ReadOnlySpan<Rgba8> Row(int y);
    }

    private sealed class RowSource<TPixel>(Raster<TPixel> raster, Rgba8? flatten) : RowSource
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        private readonly Rgba8[] buffer = flatten is null && typeof(TPixel) == typeof(Rgba8) ? [] : new Rgba8[raster.Width];

        public override ReadOnlySpan<Rgba8> Row(int y)
        {
            ReadOnlySpan<TPixel> row = raster.Row(y);
            if (flatten is not { } background)
            {
                if (typeof(TPixel) == typeof(Rgba8))
                {
                    return MemoryMarshal.Cast<TPixel, Rgba8>(row);
                }

                PixelConvert.Convert<TPixel, Rgba8>(row, buffer);
                return buffer;
            }

            PixelConvert.Convert<TPixel, Rgba8>(row, buffer);
            for (int x = 0; x < buffer.Length; x++)
            {
                Rgba8 p = buffer[x];
                if (p.A != 255)
                {
                    int a = p.A, inverse = 255 - a;
                    buffer[x] = new Rgba8(
                        (byte)((p.R * a + background.R * inverse + 127) / 255),
                        (byte)((p.G * a + background.G * inverse + 127) / 255),
                        (byte)((p.B * a + background.B * inverse + 127) / 255),
                        255);
                }
            }

            return buffer;
        }
    }

    // ---- what to store ----

    private sealed class Plan
    {
        public PictPixelFormat Format;
        public int Bits;                                 // pixel depth as stored: 1, 2, 4, 8, 16 or 32
        public Rgba8[] Palette = [];
        public bool BitMap;                              // a plain 1-bit BitMap: palette white, black

        public static Plan Choose(RowSource rows, int width, int height, PictWriterOptions options)
        {
            PictPixelFormat format = options.PixelFormat;
            if (!Enum.IsDefined(format))
            {
                throw new ArgumentOutOfRangeException(nameof(options), format, "Not a PICT pixel format.");
            }

            bool indexed = format is >= PictPixelFormat.Indexed1 and <= PictPixelFormat.Indexed8;
            IReadOnlyList<Rgba8>? given = indexed ? options.Palette : null;
            bool scan = format == PictPixelFormat.Auto || (indexed && given is null);
            List<Rgba8> colors = [];
            bool alpha = false;
            if (scan)
            {
                alpha = Scan(rows, width, height, colors, indexed ? 1 << BitsOf(format) : 256, format == PictPixelFormat.Auto && options.FlattenOnto is null, out bool overflow);
                if (indexed && overflow)
                {
                    throw new ArgumentException($"The image has more than {1 << BitsOf(format)} colors; supply a palette or choose another pixel format.", nameof(options));
                }

                if (format == PictPixelFormat.Auto)
                {
                    format = overflow ? (alpha ? PictPixelFormat.Argb8888 : PictPixelFormat.Rgb888)
                        : alpha ? PictPixelFormat.Argb8888
                        : colors.Count <= 2 ? PictPixelFormat.Indexed1
                        : colors.Count <= 4 ? PictPixelFormat.Indexed2
                        : colors.Count <= 16 ? PictPixelFormat.Indexed4
                        : PictPixelFormat.Indexed8;
                    indexed = format is >= PictPixelFormat.Indexed1 and <= PictPixelFormat.Indexed8;
                }
            }

            var plan = new Plan { Format = format };
            plan.Bits = indexed ? BitsOf(format) : format == PictPixelFormat.Rgb555 ? 16 : 32;
            if (!indexed)
            {
                return plan;
            }

            int max = 1 << plan.Bits;
            if (given is not null)
            {
                if (given.Count == 0 || given.Count > max)
                {
                    throw new ArgumentException($"The palette must have 1 to {max} colors for {plan.Bits}-bit pixels; it has {given.Count}.", nameof(options));
                }

                plan.Palette = [.. given];
            }
            else
            {
                plan.Palette = [.. colors];
            }

            if (plan.Bits == 1 && given is null && plan.Palette.All(IsWhiteOrBlack))
            {
                plan.Palette = [new Rgba8(255, 255, 255, 255), new Rgba8(0, 0, 0, 255)];
            }

            plan.BitMap = plan.Bits == 1 && plan.Palette.Length == 2 && Same(plan.Palette[0], new Rgba8(255, 255, 255, 255)) && Same(plan.Palette[1], new Rgba8(0, 0, 0, 255));
            return plan;
        }

        // Collects the distinct colors in order of appearance, up to a limit, and whether any pixel is not opaque. Stops at the
        // first row it needs no more of: with colors overflowed and (when alpha matters) alpha seen.
        private static bool Scan(RowSource rows, int width, int height, List<Rgba8> colors, int limit, bool watchAlpha, out bool overflow)
        {
            var seen = new HashSet<uint>();
            bool alpha = false;
            overflow = false;
            for (int y = 0; y < height; y++)
            {
                ReadOnlySpan<Rgba8> row = rows.Row(y);
                for (int x = 0; x < width; x++)
                {
                    Rgba8 p = row[x];
                    alpha |= watchAlpha && p.A != 255;
                    if (overflow)
                    {
                        continue;
                    }

                    if (seen.Add(Key(p)))
                    {
                        if (colors.Count == limit)
                        {
                            overflow = true;
                            continue;
                        }

                        colors.Add(new Rgba8(p.R, p.G, p.B, 255));
                    }
                }

                if (overflow && (alpha || !watchAlpha))
                {
                    break;
                }
            }

            return alpha;
        }

        private static int BitsOf(PictPixelFormat format) => format switch
        {
            PictPixelFormat.Indexed1 => 1,
            PictPixelFormat.Indexed2 => 2,
            PictPixelFormat.Indexed4 => 4,
            _ => 8,
        };

        private static bool IsWhiteOrBlack(Rgba8 c) => Same(c, new Rgba8(255, 255, 255, 255)) || Same(c, new Rgba8(0, 0, 0, 255));
    }

    private static bool Same(Rgba8 a, Rgba8 b) => a.R == b.R && a.G == b.G && a.B == b.B;

    private static uint Key(Rgba8 p) => ((uint)p.R << 16) | ((uint)p.G << 8) | p.B;

    // Palette index of a color: the entry with its exact RGB, else the nearest by squared distance, remembered in a small cache.
    private sealed class IndexMap
    {
        private readonly Rgba8[] palette;
        private readonly Dictionary<uint, byte> exact = [];
        private readonly uint[] cacheKey = new uint[4096];
        private readonly byte[] cacheValue = new byte[4096];

        public IndexMap(Rgba8[] palette)
        {
            this.palette = palette;
            Array.Fill(cacheKey, uint.MaxValue);
            for (int i = palette.Length - 1; i >= 0; i--)
            {
                exact[Key(palette[i])] = (byte)i;
            }
        }

        public byte Lookup(Rgba8 p)
        {
            uint key = Key(p);
            if (exact.TryGetValue(key, out byte index))
            {
                return index;
            }

            int slot = (int)((key * 2654435761u) >> 20);
            if (cacheKey[slot] == key)
            {
                return cacheValue[slot];
            }

            int best = 0, bestDistance = int.MaxValue;
            for (int k = 0; k < palette.Length; k++)
            {
                int dr = palette[k].R - p.R, dg = palette[k].G - p.G, db = palette[k].B - p.B;
                int d = dr * dr + dg * dg + db * db;
                if (d < bestDistance)
                {
                    best = k;
                    bestDistance = d;
                }
            }

            cacheKey[slot] = key;
            cacheValue[slot] = (byte)best;
            return (byte)best;
        }
    }

    // ---- the picture ----

    private sealed class Job
    {
        private readonly Stream stream;
        private readonly RowSource rows;
        private readonly int width, height;
        private readonly Plan plan;
        private readonly bool fileHeader;
        private readonly double hRes, vRes;
        private readonly ReadOnlyMemory<byte> icc;
        private readonly BigEndianWriter output = new(1 << 16);
        private readonly bool alphaPlane, directRgb;
        private readonly int bits;
        private readonly int stripWidth;
        private readonly IndexMap? map;
        private readonly byte[] indices, line, planes, packed;
        private long flushed;

        public Job(Stream stream, RowSource rows, int width, int height, Plan plan, bool fileHeader, double hRes, double vRes, ReadOnlyMemory<byte> icc)
        {
            this.stream = stream;
            this.rows = rows;
            this.width = width;
            this.height = height;
            this.plan = plan;
            this.fileHeader = fileHeader;
            this.hRes = hRes;
            this.vRes = vRes;
            this.icc = icc;
            bits = plan.Bits;
            alphaPlane = plan.Format == PictPixelFormat.Argb8888;
            directRgb = plan.Format == PictPixelFormat.Rgb888;
            stripWidth = bits <= 8 ? (MaxRowBytes * 8 / bits) & ~15 : MaxRowBytes / (bits / 8);
            int strip = Math.Min(width, stripWidth);
            int rowBytes = RowBytes(strip);
            map = bits <= 8 ? new IndexMap(plan.Palette) : null;
            indices = bits <= 8 ? new byte[strip] : [];
            line = new byte[rowBytes];
            planes = bits == 32 ? new byte[strip * (alphaPlane ? 4 : 3)] : [];
            packed = new byte[MacPackBits.MaxPackedLength(Math.Max(rowBytes, planes.Length), 1)];
        }

        public void Run()
        {
            WriteHeader();
            for (int left = 0; left < width; left += stripWidth)
            {
                int w = Math.Min(stripWidth, width - left);
                bool unpacked = bits == 32 && !StripFitsMacOS9(left, w);
                BitmapHeader(left, w, unpacked);
                for (int y = 0; y < height; y++)
                {
                    WriteStripRow(rows.Row(y), left, w, unpacked);
                    Flush(1 << 15);
                }
            }

            Align();
            output.WriteUInt16(0x00FF);                    // OpEndPic
            Flush(0);
        }

        private long Written => flushed + output.Length;

        private void Flush(int threshold)
        {
            if (output.Length > threshold)
            {
                output.WriteTo(stream);
                flushed += output.Length;
                output.Clear();
            }
        }

        // Every opcode starts on an even offset.
        private void Align()
        {
            if ((Written & 1) == 1)
            {
                output.WriteByte(0);
            }
        }

        // ---- header ----

        private void WriteHeader()
        {
            if (fileHeader)
            {
                output.WriteZeros(PictHeader.FileHeaderSize);
            }

            // The picture's frame is the image at 72 dpi; the source rect below is the image at its own resolution.
            int frameWidth = (int)Math.Clamp(Math.Round(width * 72 / hRes), 1, short.MaxValue);
            int frameHeight = (int)Math.Clamp(Math.Round(height * 72 / vRes), 1, short.MaxValue);
            output.WriteUInt16(0);                         // picSize (unused for version 2)
            output.WriteInt16(0);
            output.WriteInt16(0);
            output.WriteInt16(frameHeight);
            output.WriteInt16(frameWidth);                 // picFrame
            output.WriteUInt16(0x0011);
            output.WriteUInt16(0x02FF);                    // version 2
            output.WriteUInt16(0x0C00);                    // extended version 2 header
            output.WriteUInt16(0xFFFE);
            output.WriteUInt16(0);
            output.WriteUInt32(Fixed(hRes));
            output.WriteUInt32(Fixed(vRes));
            output.WriteInt16(0);
            output.WriteInt16(0);
            output.WriteInt16(height);
            output.WriteInt16(width);                      // source rect
            output.WriteUInt32(0);
            output.WriteUInt16(0x0001);                    // clip region: the whole image
            output.WriteUInt16(10);
            output.WriteInt16(0);
            output.WriteInt16(0);
            output.WriteInt16(height);
            output.WriteInt16(width);
            if (!icc.IsEmpty)
            {
                WriteIccProfile(icc.Span);
            }
        }

        private static uint Fixed(double dpi) => (uint)Math.Round(dpi * 65536);

        // ICC profile comment (kind 224): selector 0 with the first chunk, selector 1 per further chunk, selector 2.
        private void WriteIccProfile(ReadOnlySpan<byte> profile)
        {
            for (int offset = 0; offset < profile.Length; offset += IccChunk)
            {
                Comment(offset == 0 ? 0u : 1u, profile.Slice(offset, Math.Min(IccChunk, profile.Length - offset)));
            }

            Comment(2, []);

            void Comment(uint selector, ReadOnlySpan<byte> data)
            {
                Align();
                output.WriteUInt16(0x00A1);
                output.WriteUInt16(224);
                output.WriteUInt16(4 + data.Length);
                output.WriteUInt32(selector);
                output.WriteBytes(data);
                Flush(1 << 15);
            }
        }

        // The opcode and pixel map fields up to the pixel data, for the strip [left, left + w).
        private void BitmapHeader(int left, int w, bool unpacked)
        {
            Align();
            int rowBytes = RowBytes(w);
            int right = left + w;
            if (bits > 8)
            {
                output.WriteUInt16(0x009A);                // DirectBitsRect
                output.WriteUInt32(0x000000FF);            // baseAddr
                output.WriteUInt16(rowBytes | 0x8000);
                Rect(0, left, height, right);
                PixMapFields(packType: bits == 16 ? 3 : unpacked ? 1 : 4, pixelType: 16, cmpCount: bits == 16 || directRgb ? 3 : 4, cmpSize: bits == 16 ? 5 : 8);
            }
            else
            {
                output.WriteUInt16(rowBytes < 8 ? 0x0090 : 0x0098);   // BitsRect (unpacked) / PackBitsRect
                output.WriteUInt16(plan.BitMap ? rowBytes : rowBytes | 0x8000);
                Rect(0, left, height, right);
                if (!plan.BitMap)
                {
                    PixMapFields(packType: 0, pixelType: 0, cmpCount: 1, cmpSize: bits);
                    output.WriteUInt32(0);                 // ctSeed
                    output.WriteUInt16(0);                 // ctFlags: entries carry their pixel values
                    output.WriteUInt16(plan.Palette.Length - 1);
                    for (int i = 0; i < plan.Palette.Length; i++)
                    {
                        output.WriteUInt16(i);
                        output.WriteUInt16(plan.Palette[i].R * 257);
                        output.WriteUInt16(plan.Palette[i].G * 257);
                        output.WriteUInt16(plan.Palette[i].B * 257);
                    }
                }
            }

            Rect(0, left, height, right);                  // srcRect
            Rect(0, left, height, right);                  // dstRect
            output.WriteUInt16(0);                         // srcCopy
        }

        private void Rect(int top, int left, int bottom, int right)
        {
            output.WriteInt16(top);
            output.WriteInt16(left);
            output.WriteInt16(bottom);
            output.WriteInt16(right);
        }

        private void PixMapFields(int packType, int pixelType, int cmpCount, int cmpSize)
        {
            output.WriteUInt16(0);                         // pmVersion
            output.WriteUInt16(packType);
            output.WriteUInt32(0);                         // packSize
            output.WriteUInt32(Fixed(hRes));
            output.WriteUInt32(Fixed(vRes));
            output.WriteUInt16(pixelType);
            output.WriteUInt16(bits);
            output.WriteUInt16(cmpCount);
            output.WriteUInt16(cmpSize);
            output.WriteUInt32(0);
            output.WriteUInt32(0);
            output.WriteUInt32(0);                         // planeBytes, pmTable, reserved
        }

        // Even row bytes for the strip's pixels.
        private int RowBytes(int w) => bits <= 8 ? (w * bits + 15) / 16 * 2 : w * bits / 8;

        // Mac OS 9 unpacks component-plane rows through a buffer of (n + (n >> 7) + 3) & ~3 bytes for n unpacked bytes, and misreads
        // any row packed into more. Incompressible rows need n + n / 128 + 1, so a strip with such a row is stored unpacked
        // (packType 1) instead.
        private bool StripFitsMacOS9(int left, int w)
        {
            int n = w * (alphaPlane ? 4 : 3);
            int buffer = (n + (n >> 7) + 3) & ~3;
            if (RowBytes(w) < 8)
            {
                return true;
            }

            for (int y = 0; y < height; y++)
            {
                PlaneLine(rows.Row(y), left, w);
                if (MacPackBits.PackTo(planes.AsSpan(0, n), 1, packed) > buffer)
                {
                    return false;
                }
            }

            return true;
        }

        // ---- pixel data ----

        private void WriteStripRow(ReadOnlySpan<Rgba8> row, int left, int w, bool unpacked)
        {
            int rowBytes = RowBytes(w);
            Span<byte> data = line.AsSpan(0, rowBytes);
            bool raw = rowBytes < 8 || unpacked;
            int count;
            if (bits <= 8)
            {
                data.Clear();
                for (int x = 0; x < w; x++)
                {
                    int bit = x * bits;
                    data[bit >> 3] |= (byte)(map!.Lookup(row[left + x]) << (8 - bits - (bit & 7)));
                }
            }
            else if (bits == 16)
            {
                for (int x = 0; x < w; x++)
                {
                    Rgba8 p = row[left + x];
                    int v = ((p.R >> 3) << 10) | ((p.G >> 3) << 5) | (p.B >> 3);
                    data[2 * x] = (byte)(v >> 8);
                    data[2 * x + 1] = (byte)v;
                }
            }
            else if (raw)
            {
                for (int x = 0; x < w; x++)                // unpacked 32-bit: alpha (or pad), R, G, B
                {
                    Rgba8 p = row[left + x];
                    data[4 * x] = alphaPlane ? p.A : (byte)0;
                    data[4 * x + 1] = p.R;
                    data[4 * x + 2] = p.G;
                    data[4 * x + 3] = p.B;
                }
            }
            else
            {
                PlaneLine(row, left, w);
            }

            if (raw)
            {
                output.WriteBytes(data);
                return;
            }

            if (bits == 32)
            {
                count = MacPackBits.PackTo(planes.AsSpan(0, w * (alphaPlane ? 4 : 3)), 1, packed);
            }
            else
            {
                count = MacPackBits.PackTo(data, bits == 16 ? 2 : 1, packed);
            }

            if (rowBytes > 250)
            {
                output.WriteUInt16(count);
            }
            else
            {
                output.WriteByte((byte)count);
            }

            output.WriteBytes(packed.AsSpan(0, count));
        }

        // Component planes, each w bytes: alpha first when stored, then R, G, B.
        private void PlaneLine(ReadOnlySpan<Rgba8> row, int left, int w)
        {
            int first = 0;
            if (alphaPlane)
            {
                for (int x = 0; x < w; x++)
                {
                    planes[x] = row[left + x].A;
                }

                first = w;
            }

            for (int x = 0; x < w; x++)
            {
                Rgba8 p = row[left + x];
                planes[first + x] = p.R;
                planes[first + w + x] = p.G;
                planes[first + 2 * w + x] = p.B;
            }
        }
    }
}

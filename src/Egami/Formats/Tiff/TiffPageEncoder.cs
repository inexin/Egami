using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;

using Egami.Compression;
using Egami.Compression.Lzma;
using Egami.Compression.Zstd;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Formats.Tiff;

/// <summary>
/// Writes one page: rows converted to the stored type as they arrive, gathered into a strip (or a band of tile rows), each strip or
/// tile run through the predictor and the compression and written out, then the page's IFD.
/// </summary>
internal sealed class TiffPageEncoder<TPixel> : RowEncoder<TPixel>, ITiffStoredRows
    where TPixel : unmanaged, IPixelType<TPixel>
{
    private readonly TiffOutput _file;
    private readonly TiffTileStore? _held;
    private readonly bool _ownsFile;
    private bool _disposed;
    private readonly EncodeStart<TPixel> _start;
    private readonly TiffPlan _plan;
    private readonly TiffWriterOptions _options;
    private readonly int _pageIndex;
    private readonly int _pageCount;
    private readonly int _width;
    private readonly int _height;
    private readonly int _rowBytes;
    private readonly int _unitRows;
    private readonly int _across;
    private readonly int _bandRowBytes;
    private readonly byte[] _band;
    private readonly byte[] _unit;
    private readonly byte[] _packed;
    private readonly ulong[] _offsets;
    private readonly ulong[] _counts;
    private readonly MemoryStream? _deflate;
    private readonly TPixel[]? _padded;
    private readonly Rgb8[]? _rgb;
    private readonly Dictionary<int, int>? _lookup;
    private byte[]? _jpegTables;
    private readonly int _batch;
    private readonly List<(byte[] Data, int Length, int RowLength, int Rows, int UnitWidth)> _pending = [];
    private int _y;
    private int _bandStart;
    private int _unitIndex;
    private bool _completed;

    /// <summary>
    /// Starts a page. <paramref name="plan"/> gives the stored samples when the caller writes them itself with
    /// <see cref="WriteStored"/>, as <see cref="TiffImage.WriteBands(Stream, IReadOnlyList{Raster{GrayF32}}, TiffBandType?, TiffWriterOptions?, EgamiContext?)"/>
    /// does; otherwise they follow from the pixel type and the options. With <paramref name="held"/>, compressed units go there
    /// instead of the file and <see cref="Complete"/> writes no IFD: a Cloud Optimized GeoTIFF places them once every level is done.
    /// </summary>
    public TiffPageEncoder(TiffOutput file, EncodeStart<TPixel> start, int pageIndex, int pageCount, bool ownsFile, TiffPlan? plan = null, TiffTileStore? held = null)
    {
        _file = file;
        _held = held;
        _ownsFile = ownsFile;
        _start = start;
        _pageIndex = pageIndex;
        _pageCount = pageCount;
        _width = start.Width;
        _height = start.Height;
        _options = start.Options as TiffWriterOptions ?? TiffWriterOptions.Default;
        if (plan is null && start.Streaming && (_options.Reduce || _options.Compression is TiffCompression.CcittGroup3 or TiffCompression.CcittGroup4))
        {
            start.Refuse("TIFF", _options.Reduce ? "Reduce" : "Checking that every pixel is black or white for CCITT", "Leave Reduce off, or choose another compression.");
        }

        _plan = plan ?? TiffPlan.For(start.Metadata, start.Options, start.Whole);
        if (plan is null)
        {
            SaveKeeps depth = _plan.Compression == TiffCodes.Jpeg && _plan.Lossless ? SaveKeeps.Wide
                : _plan.Compression is TiffCodes.Jpeg or TiffCodes.Webp ? SaveKeeps.None : SaveKeeps.Wide | SaveKeeps.FloatingPoint;
            SaveKeeps pages = pageCount > 1 ? SaveKeeps.Frames : SaveKeeps.None;
            SaveLosses.Report(start, "TIFF", depth | pages | SaveKeeps.Alpha | SaveKeeps.Cmyk | SaveKeeps.Exif | SaveKeeps.Xmp | SaveKeeps.Iptc | SaveKeeps.Icc | SaveKeeps.Resolution | SaveKeeps.GeoReference);
        }

        _plan.CheckTileBuffers(_width);
        _rowBytes = _plan.RowBytes(_width);
        int tile = _plan.TileSize;
        if (tile > 0)
        {
            _unitRows = tile;
            _across = (_width + tile - 1) / tile;
            _bandRowBytes = checked(_across * _plan.RowBytes(tile));
        }
        else
        {
            // About 64 KB of uncompressed rows, or 8 KB for LZW, whose table restarts with each strip and adapts better in short ones
            // (as libtiff's strips are).
            // JPEG XL strips hold about 1 MB: each is a codestream of its own, whose header and learned context model cost more
            // in short ones.
            int rows = (_plan.Compression switch { TiffCodes.Lzw => 8192, TiffCodes.JpegXl => 1 << 20, _ => 65536 }) / Math.Max(1, _rowBytes);
            if (_plan.Compression == TiffCodes.Jpeg && !_plan.Lossless)
            {
                // JPEG strips hold whole MCU rows: 16 for 4:2:0, 8 for gray.
                int mcu = _plan.Photometric == 6 ? 16 : 8;
                rows = Math.Max(mcu, rows / mcu * mcu);
            }

            _unitRows = Math.Clamp(rows, 1, _height);
            _across = 1;
            _bandRowBytes = _rowBytes;
        }

        if (_plan.Store != TiffStore.Bands && (_bandRowBytes > _rowBytes || _plan.Store is TiffStore.Bilevel or TiffStore.Palette))
        {
            _padded = new TPixel[tile > 0 ? _across * tile : _width];
        }

        if (_plan.Store is TiffStore.Bilevel or TiffStore.Palette)
        {
            _rgb = new Rgb8[_padded!.Length];
            _lookup = _plan.Store == TiffStore.Palette && start.Indexed is null ? TiffReduce.Lookup(_plan.Palette) : null;
        }

        int down = (_height + _unitRows - 1) / _unitRows;
        _offsets = new ulong[_across * down];
        _counts = new ulong[_across * down];
        int unitBytes = checked(tile > 0 ? tile * _plan.RowBytes(tile) : _unitRows * _rowBytes);
        _band = ArrayPool<byte>.Shared.Rent(checked(_bandRowBytes * _unitRows));
        _unit = ArrayPool<byte>.Shared.Rent(unitBytes);
        _packed = ArrayPool<byte>.Shared.Rent(ScratchLength(unitBytes, _unitRows));
        _batch = _options.ParallelCompression && _start.Context.MaxParallelism > 1
            && (_plan.Compression is TiffCodes.Lzw or TiffCodes.Deflate or TiffCodes.Zstd or TiffCodes.Lzma or TiffCodes.PackBits or TiffCodes.CcittGroup3
                or TiffCodes.CcittGroup4 or TiffCodes.JpegXl || (_plan.Compression == TiffCodes.Jpeg && _plan.Lossless))
            ? _start.Context.MaxParallelism * 2
            : 1;
        if (_plan.Compression == TiffCodes.Deflate)
        {
            _deflate = new MemoryStream(unitBytes / 2 + 64);
        }
    }

    /// <summary>Gets the choices the page is written with.</summary>
    public TiffPlan Plan => _plan;

    /// <summary>Gets the page's width.</summary>
    public int Width => _width;

    /// <summary>Gets the page's height.</summary>
    public int Height => _height;

    /// <summary>Gets the page's strips or tiles, in order: where each went in the file, or its index in the held store.</summary>
    public ReadOnlySpan<ulong> Units => _offsets;

    /// <summary>Gets each strip's or tile's compressed bytes, in order.</summary>
    public ReadOnlySpan<ulong> UnitBytes => _counts;

    /// <summary>Gets or sets where each row goes too, in the stored form, once stored: the next overview's reducer.</summary>
    public ITiffRowSink? Next { get; set; }

    /// <summary>
    /// Gets or sets whether the parts of edge tiles past the image are zeros, as GDAL's COG driver writes them, rather than the
    /// last pixel and the last row repeated. A Cloud Optimized GeoTIFF's levels set it; plain TIFF pages keep the repeats.
    /// </summary>
    public bool ZeroPadding { get; set; }

    public override void WriteRow(ReadOnlySpan<TPixel> row)
    {
        if (_y >= _height)
        {
            throw new InvalidOperationException("Every row of the page has been written.");
        }

        Span<byte> target = _band.AsSpan((_y - _bandStart) * _bandRowBytes, _bandRowBytes);
        if (_padded is not null && ZeroPadding)
        {
            target.Clear();
            Store(row, target);
        }
        else if (_padded is not null)
        {
            // Tiles past the right edge repeat the last pixel, so they compress well.
            row.CopyTo(_padded);
            _padded.AsSpan(row.Length).Fill(row[^1]);
            Store(_padded, target);
        }
        else
        {
            Store(row, target);
        }

        Next?.Take(target[.._rowBytes]);
        _y++;
        if (_y - _bandStart == _unitRows || _y == _height)
        {
            FlushBand();
        }
    }

    /// <summary>
    /// Writes a row already in the stored form, whole-byte samples in the host's order; tiles past the right edge repeat its last
    /// pixel. Samples of fewer than 8 bits come as the band's whole row, padding included.
    /// </summary>
    public void WriteStored(ReadOnlySpan<byte> row)
    {
        if (_y >= _height)
        {
            throw new InvalidOperationException("Every row of the page has been written.");
        }

        Span<byte> target = _band.AsSpan((_y - _bandStart) * _bandRowBytes, _bandRowBytes);
        row.CopyTo(target);
        int pixel = _plan.PixelBytes;
        if (ZeroPadding)
        {
            target[row.Length..].Clear();
        }
        else
        {
            for (int at = row.Length; pixel > 0 && at + pixel <= target.Length; at += pixel)
            {
                row[^pixel..].CopyTo(target[at..]);
            }
        }

        Next?.Take(target[.._rowBytes]);
        _y++;
        if (_y - _bandStart == _unitRows || _y == _height)
        {
            FlushBand();
        }
    }

    /// <summary>Converts a row to the stored type's bytes, premultiplying when straight alpha is written as associated.</summary>
    private void Store(ReadOnlySpan<TPixel> row, Span<byte> target)
    {
        if (_plan.Store is TiffStore.Bilevel or TiffStore.Palette)
        {
            TiffReduce.Pack(row, target, _plan, _lookup, _rgb, _start.Indexed is not null);
            return;
        }

        if (typeof(TPixel) == typeof(Alpha8))
        {
            // Alpha8 is written as gray: its values as they are, converted where the page stores gray in another form (WebP).
            ReadOnlySpan<Gray8> gray = MemoryMarshal.Cast<TPixel, Gray8>(row);
            if (_plan.Store == TiffStore.Rgb8)
            {
                PixelConvert.Convert(gray, MemoryMarshal.Cast<byte, Rgb8>(target));
            }
            else
            {
                MemoryMarshal.AsBytes(gray).CopyTo(target);
            }

            return;
        }

        switch (_plan.Store)
        {
            case TiffStore.Gray8: PixelConvert.Convert(row, MemoryMarshal.Cast<byte, Gray8>(target)); break;
            case TiffStore.GrayAlpha8: PixelConvert.Convert(row, MemoryMarshal.Cast<byte, GrayAlpha8>(target)); break;
            case TiffStore.Gray16: PixelConvert.Convert(row, MemoryMarshal.Cast<byte, Gray16>(target)); break;
            case TiffStore.GrayAlpha16: PixelConvert.Convert(row, MemoryMarshal.Cast<byte, GrayAlpha16>(target)); break;
            case TiffStore.GrayF32: PixelConvert.Convert(row, MemoryMarshal.Cast<byte, GrayF32>(target)); break;
            case TiffStore.Rgb8: PixelConvert.Convert(row, MemoryMarshal.Cast<byte, Rgb8>(target)); break;
            case TiffStore.Rgba8: PixelConvert.Convert(row, MemoryMarshal.Cast<byte, Rgba8>(target)); break;
            case TiffStore.Rgb16: PixelConvert.Convert(row, MemoryMarshal.Cast<byte, Rgb16>(target)); break;
            case TiffStore.Rgba16: PixelConvert.Convert(row, MemoryMarshal.Cast<byte, Rgba16>(target)); break;
            case TiffStore.RgbF32: PixelConvert.Convert(row, MemoryMarshal.Cast<byte, RgbF32>(target)); break;
            case TiffStore.RgbaF32: PixelConvert.Convert(row, MemoryMarshal.Cast<byte, RgbaF32>(target)); break;
            case TiffStore.RgbaF16: PixelConvert.Convert(row, MemoryMarshal.Cast<byte, RgbaF16>(target)); break;
            case TiffStore.Cmyk8: PixelConvert.Convert(row, MemoryMarshal.Cast<byte, Cmyk8>(target)); break;
            case TiffStore.Cmyk16: PixelConvert.Convert(row, MemoryMarshal.Cast<byte, Cmyk16>(target)); break;
            case TiffStore.PremulRgba8: PixelConvert.Convert(row, MemoryMarshal.Cast<byte, PremulRgba8>(target)); break;
            default: PixelConvert.Convert(row, MemoryMarshal.Cast<byte, PremulRgbaF32>(target)); break;
        }

        if (_plan.AssociatedFromStraight)
        {
            Premultiply(target);
        }

        if (_plan.Format == 2)
        {
            FlipSign(target, _plan.Bits);
        }
    }

    /// <summary>
    /// Turns samples offset so 0 is the middle value back into two's complement, by flipping each one's top bit: the reverse of
    /// what the reader does with signed samples.
    /// </summary>
    internal static void FlipSign(Span<byte> samples, int bits)
    {
        ulong mask = bits == 8 ? 0x8080808080808080UL : 0x8000800080008000UL;
        Span<ulong> words = MemoryMarshal.Cast<byte, ulong>(samples);
        for (int i = 0; i < words.Length; i++)
        {
            words[i] ^= mask;
        }

        // The tail; 16-bit samples are in the host's (little-endian) order here.
        for (int i = words.Length * 8; i < samples.Length; i++)
        {
            if (bits == 8 || (i & 1) == 1)
            {
                samples[i] ^= 0x80;
            }
        }
    }

    private void Premultiply(Span<byte> target)
    {
        switch (_plan.Store)
        {
            case TiffStore.GrayAlpha8:
                for (int i = 0; i + 1 < target.Length; i += 2)
                {
                    target[i] = Pixels.Premultiply.Times(target[i], target[i + 1]);
                }

                break;
            case TiffStore.GrayAlpha16:
                Span<ushort> ga = MemoryMarshal.Cast<byte, ushort>(target);
                for (int i = 0; i + 1 < ga.Length; i += 2)
                {
                    ga[i] = (ushort)(((ga[i] * (uint)ga[i + 1]) + 32767) / 65535);
                }

                break;
            case TiffStore.Rgba16:
                Span<ushort> rgba = MemoryMarshal.Cast<byte, ushort>(target);
                for (int i = 0; i + 3 < rgba.Length; i += 4)
                {
                    uint a = rgba[i + 3];
                    rgba[i] = (ushort)(((rgba[i] * a) + 32767) / 65535);
                    rgba[i + 1] = (ushort)(((rgba[i + 1] * a) + 32767) / 65535);
                    rgba[i + 2] = (ushort)(((rgba[i + 2] * a) + 32767) / 65535);
                }

                break;
            case TiffStore.RgbaF16:
                Span<Half> half = MemoryMarshal.Cast<byte, Half>(target);
                for (int i = 0; i + 3 < half.Length; i += 4)
                {
                    float a = (float)half[i + 3];
                    half[i] = (Half)((float)half[i] * a);
                    half[i + 1] = (Half)((float)half[i + 1] * a);
                    half[i + 2] = (Half)((float)half[i + 2] * a);
                }

                break;
        }
    }

    /// <summary>Writes the strip, or the band's tiles, gathered so far.</summary>
    private void FlushBand()
    {
        int rows = _y - _bandStart;
        if (_plan.TileSize == 0)
        {
            Span<byte> strip = _unit.AsSpan(0, rows * _rowBytes);
            _band.AsSpan(0, strip.Length).CopyTo(strip);
            EncodeUnit(strip, _rowBytes, rows, _width);
        }
        else
        {
            int tile = _plan.TileSize;
            int tileRow = _plan.RowBytes(tile);
            for (int col = 0; col < _across; col++)
            {
                Span<byte> unit = _unit.AsSpan(0, tile * tileRow);
                for (int r = 0; r < tile; r++)
                {
                    if (r >= rows && ZeroPadding)
                    {
                        unit.Slice(r * tileRow, tileRow).Clear();
                        continue;
                    }

                    // Rows past the bottom edge repeat the last row.
                    int from = Math.Min(r, rows - 1);
                    _band.AsSpan((from * _bandRowBytes) + (col * tileRow), tileRow).CopyTo(unit[(r * tileRow)..]);
                }

                EncodeUnit(unit, tileRow, tile, tile);
            }
        }

        _bandStart = _y;
    }

    /// <summary>Runs a strip or tile through the predictor, the byte order and the compression, and writes it.</summary>
    private void EncodeUnit(Span<byte> unit, int rowLength, int rows, int unitWidth)
    {
        TiffPlan plan = _plan;
        int sampleBytes = plan.Bits / 8;
        if (plan.Predictor == 3)
        {
            for (int r = 0; r < rows; r++)
            {
                ApplyFloatPredictor(unit.Slice(r * rowLength, rowLength), plan.Samples, sampleBytes);
            }
        }
        else
        {
            if (plan.Predictor == 2)
            {
                for (int r = 0; r < rows; r++)
                {
                    ApplyHorizontal(unit.Slice(r * rowLength, rowLength), plan.Samples, plan.Bits);
                }
            }

            if (_file.BigEndian && sampleBytes > 1 && plan.Compression is not (TiffCodes.Jpeg or TiffCodes.JpegXl))
            {
                // Lossless JPEG and JPEG XL code the samples' values, so they stay in the host's order for them.
                TiffFile.Swap(unit, sampleBytes);
            }
        }

        if (_batch > 1)
        {
            // Compressed later, several units at once on several threads, then written in order.
            byte[] copy = ArrayPool<byte>.Shared.Rent(unit.Length);
            unit.CopyTo(copy);
            _pending.Add((copy, unit.Length, rowLength, rows, unitWidth));
            if (_pending.Count == _batch)
            {
                FlushPending();
            }

            return;
        }

        Write(Compress(unit, rowLength, rows, unitWidth, _packed, _deflate, sideBySide: false));
    }

    /// <summary>Compresses the units held for parallel compression, each on its own thread, and writes them in order.</summary>
    private void FlushPending()
    {
        if (_pending.Count == 0)
        {
            return;
        }

        byte[][] results = new byte[_pending.Count][];
        try
        {
            Parallel.For(0, _pending.Count, new ParallelOptions { MaxDegreeOfParallelism = _start.Context.MaxParallelism }, i =>
            {
                (byte[] data, int length, int rowLength, int rows, int unitWidth) = _pending[i];
                byte[] scratch = ArrayPool<byte>.Shared.Rent(ScratchLength(length, rows));
                using MemoryStream? deflate = _plan.Compression == TiffCodes.Deflate ? new MemoryStream((length / 2) + 64) : null;
                try
                {
                    results[i] = Compress(data.AsSpan(0, length), rowLength, rows, unitWidth, scratch, deflate, sideBySide: true).ToArray();
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(scratch);
                }
            });
        }
        finally
        {
            ReturnPending();
        }

        foreach (byte[] result in results)
        {
            Write(result);
        }
    }

    private void ReturnPending()
    {
        foreach ((byte[] data, _, _, _, _) in _pending)
        {
            ArrayPool<byte>.Shared.Return(data);
        }

        _pending.Clear();
    }

    private void Write(ReadOnlySpan<byte> packed)
    {
        if (_held is not null)
        {
            _offsets[_unitIndex] = (ulong)_held.Add(packed);
            _counts[_unitIndex] = (ulong)packed.Length;
            _unitIndex++;
            return;
        }

        _offsets[_unitIndex] = (ulong)_file.Position;
        _counts[_unitIndex] = (ulong)packed.Length;
        _unitIndex++;
        _file.Write(packed);
    }

    /// <summary>The scratch a unit of <paramref name="length"/> bytes needs for any of the codecs that write into it.</summary>
    private static int ScratchLength(int length, int rows) =>
        Math.Max(Math.Max(Math.Max(PackBits.MaxEncodedLength(length) + rows, TiffLzwEncoder.MaxEncodedLength(length)), ZstdEncoder.MaxEncodedLength(length)),
            XzEncoder.MaxEncodedLength(length));

    /// <summary>
    /// Compresses one unit, into <paramref name="scratch"/> or <paramref name="deflate"/>; returns the compressed bytes.
    /// <paramref name="sideBySide"/> says it runs beside other units, on a thread of its own.
    /// </summary>
    private ReadOnlySpan<byte> Compress(Span<byte> unit, int rowLength, int rows, int unitWidth, byte[] scratch, MemoryStream? deflate, bool sideBySide)
    {
        TiffPlan plan = _plan;
        ReadOnlySpan<byte> packed;
        switch (plan.Compression)
        {
            case TiffCodes.Lzw:
                packed = scratch.AsSpan(0, TiffLzwEncoder.Encode(unit, scratch));
                break;
            case TiffCodes.Zstd:
                packed = scratch.AsSpan(0, ZstdEncoder.Encode(unit, scratch, _options.ZstdLevel));
                break;
            case TiffCodes.Lzma:
                // As libtiff: the delta filter over whole samples (1 byte apart for depths that are not whole bytes), then LZMA2.
                packed = scratch.AsSpan(0, XzEncoder.Encode(unit, scratch, _options.LzmaPreset, plan.Bits % 8 != 0 ? 1 : plan.Bits / 8));
                break;
            case TiffCodes.PackBits:
                int n = 0;
                for (int r = 0; r < rows; r++)
                {
                    n += PackBits.Encode(unit.Slice(r * rowLength, rowLength), scratch.AsSpan(n));
                }

                packed = scratch.AsSpan(0, n);
                break;
            case TiffCodes.CcittGroup3 or TiffCodes.CcittGroup4:
                packed = CcittEncoder.Encode(unit, unitWidth, rows, plan.Compression == TiffCodes.CcittGroup4);
                break;
            case TiffCodes.Jpeg when plan.Lossless:
                packed = TiffUnitWriter.LosslessJpeg(unit, unitWidth, rows, plan.Samples, plan.Bits);
                break;
            case TiffCodes.Jpeg:
                packed = TiffUnitWriter.Jpeg(unit, unitWidth, rows, plan.Photometric, plan.Quality, _start.Context, ref _jpegTables);
                break;
            case TiffCodes.Webp:
                packed = TiffUnitWriter.Webp(unit, unitWidth, rows, plan.Samples == 4, plan.Lossless, plan.Quality, _start.Context);
                break;
            case TiffCodes.JpegXl:
                // Units compressed side by side take one thread each for their encode.
                EgamiContext context = sideBySide ? _start.Context with { MaxParallelism = 1 } : _start.Context;
                packed = TiffUnitWriter.JpegXl(unit, unitWidth, rows, plan.Store, plan.Lossless, _options.JxlDistance ?? 1f, _options.JxlEffort, context);
                break;
            case TiffCodes.Deflate:
                deflate!.SetLength(DeflateCompressor.GetMaxCompressedLength(unit.Length));
                byte[] room = deflate.GetBuffer();
                packed = room.AsSpan(0, DeflateEncoder.Compress(unit, room, _options.DeflateLevelFor(plan.Bits)));
                break;
            default:
                packed = unit;
                break;
        }

        return packed;
    }

    /// <summary>The horizontal predictor's encoding: each sample but a row's first becomes the difference from the one a pixel before.</summary>
    private static void ApplyHorizontal(Span<byte> row, int samples, int bits)
    {
        switch (bits)
        {
            case 8:
                for (int i = row.Length - 1; i >= samples; i--)
                {
                    row[i] -= row[i - samples];
                }

                break;
            case 16:
                Span<ushort> shorts = MemoryMarshal.Cast<byte, ushort>(row);
                for (int i = shorts.Length - 1; i >= samples; i--)
                {
                    shorts[i] -= shorts[i - samples];
                }

                break;
            default:
                Span<uint> words = MemoryMarshal.Cast<byte, uint>(row);
                for (int i = words.Length - 1; i >= samples; i--)
                {
                    words[i] -= words[i - samples];
                }

                break;
        }
    }

    /// <summary>
    /// The floating-point predictor's encoding (Adobe Photoshop TIFF Technical Note 3): the row's samples split into byte planes,
    /// most significant first, then each byte the difference from the one a pixel (a sample count) before it.
    /// </summary>
    private static void ApplyFloatPredictor(Span<byte> row, int samples, int size)
    {
        int count = row.Length / size;
        byte[] rented = ArrayPool<byte>.Shared.Rent(row.Length);
        try
        {
            Span<byte> copy = rented.AsSpan(0, row.Length);
            row.CopyTo(copy);
            for (int c = 0; c < count; c++)
            {
                for (int k = 0; k < size; k++)
                {
                    row[((size - 1 - k) * count) + c] = copy[(c * size) + k];
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }

        for (int i = row.Length - 1; i >= samples; i--)
        {
            row[i] -= row[i - samples];
        }
    }

    public override void Complete()
    {
        if (_completed)
        {
            return;
        }

        if (_y < _height)
        {
            throw new InvalidOperationException($"The page has {_height} rows; {_y} were written.");
        }

        _completed = true;
        FlushPending();
        if (_held is not null)
        {
            return;
        }

        WriteIfd();
        if (_ownsFile)
        {
            _file.Finish();
        }
    }

    private void WriteIfd()
    {
        TiffIfdWriter ifd = new(_file);
        AddTags(ifd, reduced: false);
        int offsetType = _file.Big ? 16 : 4;
        if (_plan.TileSize == 0)
        {
            ifd.Add(TiffTags.StripOffsets, offsetType, _offsets);
            ifd.Add(TiffTags.StripByteCounts, offsetType, _counts);
        }
        else
        {
            ifd.Add(TiffTags.TileOffsets, offsetType, _offsets);
            ifd.Add(TiffTags.TileByteCounts, offsetType, _counts);
        }

        ifd.Write();
    }

    /// <summary>
    /// Adds the page's tags to <paramref name="ifd"/>, all but the offsets and byte counts of its strips or tiles. A
    /// <paramref name="reduced"/> page, a Cloud Optimized GeoTIFF's overview, says so in NewSubfileType and carries only the
    /// tags that describe its pixels: no resolution, metadata or geo tags.
    /// </summary>
    public void AddTags(TiffIfdWriter ifd, bool reduced)
    {
        TiffPlan plan = _plan;
        if (reduced)
        {
            ifd.Add(TiffTags.NewSubfileType, 4, 1);
        }
        else if (_pageCount > 1)
        {
            ifd.Add(TiffTags.NewSubfileType, 4, 2);
        }

        ifd.Add(TiffTags.ImageWidth, 4, (ulong)_width);
        ifd.Add(TiffTags.ImageLength, 4, (ulong)_height);
        ifd.Add(TiffTags.BitsPerSample, 3, [.. Enumerable.Repeat((ulong)plan.Bits, plan.Samples)]);
        ifd.Add(TiffTags.Compression, 3, (ulong)plan.Compression);
        ifd.Add(TiffTags.Photometric, 3, (ulong)plan.Photometric);
        ifd.Add(TiffTags.SamplesPerPixel, 3, (ulong)plan.Samples);
        if (plan.TileSize == 0)
        {
            ifd.Add(TiffTags.RowsPerStrip, 4, (ulong)_unitRows);
        }

        if (!reduced)
        {
            (ulong xn, ulong xd, ulong yn, ulong yd, int unit) = Resolution(_start.Metadata.Resolution);
            ifd.AddRational(TiffTags.XResolution, xn, xd);
            ifd.AddRational(TiffTags.YResolution, yn, yd);
            ifd.Add(TiffTags.ResolutionUnit, 3, (ulong)unit);
        }

        ifd.Add(TiffTags.PlanarConfiguration, 3, 1);
        if (_pageCount > 1 && !reduced)
        {
            ifd.Add(TiffTags.PageNumber, 3, [(ulong)_pageIndex, (ulong)_pageCount]);
        }

        if (plan.Predictor != 1)
        {
            ifd.Add(TiffTags.Predictor, 3, (ulong)plan.Predictor);
        }

        if (plan.TileSize > 0)
        {
            ifd.Add(TiffTags.TileWidth, 4, (ulong)plan.TileSize);
            ifd.Add(TiffTags.TileLength, 4, (ulong)plan.TileSize);
        }

        if (plan.Photometric == 5)
        {
            ifd.Add(TiffTags.InkSet, 3, 1);
        }

        if (plan.Store == TiffStore.Palette)
        {
            ifd.Add(TiffTags.ColorMap, 3, TiffReduce.ColorMap(plan.Palette, plan.Bits));
        }

        if (plan.Compression == TiffCodes.CcittGroup3)
        {
            ifd.Add(TiffTags.T4Options, 4, 0);
        }

        if (plan.Photometric == 6)
        {
            ifd.Add(TiffTags.YCbCrSubSampling, 3, [2, 2]);
            byte[] reference = new byte[48];
            ulong[] values = [0, 1, 255, 1, 128, 1, 255, 1, 128, 1, 255, 1];
            for (int i = 0; i < values.Length; i++)
            {
                _file.Put32(reference.AsSpan(i * 4), (uint)values[i]);
            }

            ifd.AddRaw(TiffTags.ReferenceBlackWhite, 5, 6, reference);
        }

        if (_jpegTables is not null)
        {
            ifd.AddRaw(TiffTags.JpegTables, 7, _jpegTables.Length, _jpegTables);
        }

        if (plan.Store == TiffStore.Bands && plan.Samples > 1)
        {
            // Every band past the first is an extra sample of unspecified meaning, as GDAL writes them.
            ifd.Add(TiffTags.ExtraSamples, 3, new ulong[plan.Samples - 1]);
        }
        else if (plan.Extra >= 0)
        {
            ifd.Add(TiffTags.ExtraSamples, 3, (ulong)plan.Extra);
        }

        if (plan.Format != 1)
        {
            ifd.Add(TiffTags.SampleFormat, 3, [.. Enumerable.Repeat((ulong)plan.Format, plan.Samples)]);
        }

        if (!reduced)
        {
            TiffMetadataWriter.Add(ifd, _start.Metadata, _start.Options,
                TPixel.Layout.ChannelOrder is PixelChannelOrder.Gray or PixelChannelOrder.GrayAlpha or PixelChannelOrder.Cmyk);
        }
        else if (!_options.StripMetadata && _start.Metadata.GeoReference is Metadata.GeoReference geo)
        {
            // An overview carries GDAL's no-data tag, as GDAL's COG driver writes it, and none of the other metadata.
            TiffGeo.WriteNoData(ifd, geo);
        }
    }

    /// <summary>Returns the resolution as rationals and a ResolutionUnit: 72 per inch when the raster has none.</summary>
    private static (ulong Xn, ulong Xd, ulong Yn, ulong Yd, int Unit) Resolution(Resolution? resolution)
    {
        Resolution r = resolution ?? new Resolution(72, 72, ResolutionUnit.PerInch);
        if (r.Unit == ResolutionUnit.PerMeter)
        {
            r = new Resolution(r.X / 100, r.Y / 100, ResolutionUnit.PerCentimeter);
        }

        int unit = r.Unit switch
        {
            ResolutionUnit.None => 1,
            ResolutionUnit.PerCentimeter => 3,
            _ => 2,
        };
        (ulong xn, ulong xd) = Rational(r.X);
        (ulong yn, ulong yd) = Rational(r.Y);
        return (xn, xd, yn, yd, unit);
    }

    /// <summary>Returns a positive number as a fraction with a denominator up to 10,000, reduced.</summary>
    internal static (ulong Numerator, ulong Denominator) Rational(double value)
    {
        if (!double.IsFinite(value) || value <= 0)
        {
            return (72, 1);
        }

        ulong denominator = 10000;
        ulong numerator = (ulong)Math.Round(Math.Min(value, uint.MaxValue / 10000.0) * denominator);
        ulong gcd = Gcd(numerator, denominator);
        return gcd == 0 ? (72, 1) : (numerator / gcd, denominator / gcd);

        static ulong Gcd(ulong a, ulong b)
        {
            while (b != 0)
            {
                (a, b) = (b, a % b);
            }

            return a;
        }
    }

    protected override void Dispose(bool disposing)
    {
        // Dispose may be called again: the pooled arrays go back only once.
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ReturnPending();
        ArrayPool<byte>.Shared.Return(_band);
        ArrayPool<byte>.Shared.Return(_unit);
        ArrayPool<byte>.Shared.Return(_packed);
        _deflate?.Dispose();
        if (_ownsFile)
        {
            _file.Dispose();
        }

        base.Dispose(disposing);
    }
}

/// <summary>Takes a page's rows in the stored form as they are stored, as an overview's reducer does.</summary>
internal interface ITiffRowSink
{
    /// <summary>Takes the next row: its pixels in the stored form, whole-byte samples in the host's order.</summary>
    void Take(ReadOnlySpan<byte> row);
}

/// <summary>A page that takes rows already in the stored form.</summary>
internal interface ITiffStoredRows
{
    /// <summary>Writes the next row, already in the stored form.</summary>
    void WriteStored(ReadOnlySpan<byte> row);
}

/// <summary>
/// Collects a page's entries and writes its IFD: entries in ascending tag order, long values after it, aligned. Sub-IFDs go to
/// <paramref name="subs"/> when given, a part written elsewhere in the file, else straight to <paramref name="file"/>.
/// </summary>
internal sealed class TiffIfdWriter(TiffOutput file, TiffOutput? subs = null)
{
    private readonly SortedDictionary<int, (int Type, long Count, byte[] Value)> _entries = [];
    private Dictionary<int, long>? _external;

    /// <summary>Adds integer values of a type (SHORT 3, LONG 4, LONG8 16).</summary>
    public void Add(int tag, int type, params ulong[] values)
    {
        int size = TiffEntry.Size(type);
        byte[] bytes = new byte[values.Length * size];
        for (int i = 0; i < values.Length; i++)
        {
            Span<byte> at = bytes.AsSpan(i * size, size);
            switch (size)
            {
                case 1: at[0] = (byte)values[i]; break;
                case 2: file.Put16(at, checked((ushort)values[i])); break;
                case 4: file.Put32(at, checked((uint)values[i])); break;
                default: file.Put64(at, values[i]); break;
            }
        }

        _entries[tag] = (type, values.Length, bytes);
    }

    public void AddRational(int tag, ulong numerator, ulong denominator)
    {
        byte[] bytes = new byte[8];
        file.Put32(bytes, checked((uint)numerator));
        file.Put32(bytes.AsSpan(4), checked((uint)denominator));
        _entries[tag] = (5, 1, bytes);
    }

    /// <summary>Adds values already in the file's byte order.</summary>
    public void AddRaw(int tag, int type, long count, byte[] value)
    {
        _entries[tag] = (type, count, value);
    }

    /// <summary>
    /// Adds an entry whose values lie elsewhere, written by the caller at <paramref name="at"/>, as a Cloud Optimized GeoTIFF keeps
    /// its tile offsets and byte counts after every IFD.
    /// </summary>
    public void AddExternal(int tag, int type, long count, long at)
    {
        _entries[tag] = (type, count, []);
        (_external ??= [])[tag] = at;
    }

    /// <summary>Returns the bytes <see cref="Write"/> writes from the IFD's (aligned) offset: its entries and the values after them.</summary>
    public long Size()
    {
        bool big = file.Big;
        int inline = big ? 8 : 4;
        int unit = big ? 8 : 2;
        long size = (big ? 8 : 2) + ((long)_entries.Count * (big ? 20 : 12)) + (big ? 8 : 4);
        foreach ((int tag, (_, _, byte[] value)) in _entries)
        {
            if (value.Length > inline && _external?.ContainsKey(tag) != true)
            {
                size += (value.Length + unit - 1) / unit * unit;
            }
        }

        return size;
    }

    public bool Has(int tag) => _entries.ContainsKey(tag);

    /// <summary>Gets whether the file is big-endian.</summary>
    public bool BigEndian => file.BigEndian;

    /// <summary>Starts a sub-IFD in the same file.</summary>
    public TiffIfdWriter Sub() => new(subs ?? file);

    /// <summary>Gets whether the file is BigTIFF.</summary>
    public bool Big => file.Big;

    /// <summary>
    /// Writes the IFD at the next aligned offset, its long values after it, and links it into the chain unless it is a sub-IFD.
    /// <paramref name="next"/> is the next IFD's offset, for a file whose IFDs are placed before they are written.
    /// </summary>
    public long Write(bool link = true, long next = 0)
    {
        bool big = file.Big;
        int entrySize = big ? 20 : 12;
        int inline = big ? 8 : 4;
        file.Align();
        long ifd = file.Position;
        long headBytes = (big ? 8 : 2) + ((long)_entries.Count * entrySize) + (big ? 8 : 4);
        long values = ifd + headBytes;
        using MemoryStream head = new((int)headBytes);
        using MemoryStream tail = new();
        Span<byte> buffer = stackalloc byte[20];
        if (big)
        {
            file.Put64(buffer, (ulong)_entries.Count);
            head.Write(buffer[..8]);
        }
        else
        {
            file.Put16(buffer, (ushort)_entries.Count);
            head.Write(buffer[..2]);
        }

        foreach ((int tag, (int type, long count, byte[] value)) in _entries)
        {
            buffer.Clear();
            file.Put16(buffer, (ushort)tag);
            file.Put16(buffer[2..], (ushort)type);
            if (big)
            {
                file.Put64(buffer[4..], (ulong)count);
            }
            else
            {
                file.Put32(buffer[4..], checked((uint)count));
            }

            Span<byte> field = buffer.Slice(big ? 12 : 8, inline);
            if (_external is not null && _external.TryGetValue(tag, out long external))
            {
                if (big)
                {
                    file.Put64(field, (ulong)external);
                }
                else
                {
                    file.Put32(field, checked((uint)external));
                }
            }
            else if (value.Length <= inline)
            {
                value.CopyTo(field);
            }
            else
            {
                long at = values + tail.Length;
                if (big)
                {
                    file.Put64(field, (ulong)at);
                }
                else
                {
                    file.Put32(field, checked((uint)at));
                }

                tail.Write(value);
                if (tail.Length % (big ? 8 : 2) != 0)
                {
                    tail.Write(new byte[(big ? 8 : 2) - (tail.Length % (big ? 8 : 2))]);
                }
            }

            head.Write(buffer[..entrySize]);
        }

        long nextField = ifd + headBytes - (big ? 8 : 4);
        Span<byte> nextValue = buffer[..(big ? 8 : 4)];
        if (big)
        {
            file.Put64(nextValue, (ulong)next);
        }
        else
        {
            file.Put32(nextValue, checked((uint)next));
        }

        head.Write(nextValue);
        file.Write(head.GetBuffer().AsSpan(0, (int)head.Length));
        file.Write(tail.GetBuffer().AsSpan(0, (int)tail.Length));
        if (link)
        {
            file.Link(ifd, nextField);
        }

        return ifd;
    }
}

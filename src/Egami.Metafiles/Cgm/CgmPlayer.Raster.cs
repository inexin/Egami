using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;

using Egami.Drawing;
using Egami.Formats;
using Egami.Formats.Ccitt;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Metafiles.Cgm;

/// <summary>
/// Cell arrays, tiles and tile arrays (ISO/IEC 8632-1 6.6.5). The cells a picture may hold, all together, are bounded by the
/// context's <see cref="SafetyLimits.MaxPixels"/>.
/// </summary>
internal sealed partial class CgmPlayer
{
    private const int MaximumTiles = 1 << 16;

    private const int NullBackground = 0;
    private const int NullForeground = 1;
    private const int GroupFour = 2;
    private const int GroupThreeFlat = 3;
    private const int GroupThreeMixed = 4;
    private const int Bitmap = 5;
    private const int RunLength = 6;
    private const int Jpeg = 7;
    private const int Png = 9;

    private TileArray? _tiles;
    private long _cells;
    private int _textColourBits = 8;
    private int _textIndexBits = 8;

    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private EgamiContext Context => _context ?? EgamiContext.Default;

    /// <summary>
    /// CELL ARRAY: a parallelogram with corner P, the opposite corner Q and the third corner R, cut into nx columns from P to R
    /// and ny rows from R to Q.
    /// </summary>
    private void CellArray()
    {
        CgmPoint p = _reader.ReadPoint(), q = _reader.ReadPoint(), r = _reader.ReadPoint();
        int columns = _reader.ReadInt(), rows = _reader.ReadInt();
        int largest = _reader.ReadLocalPrecision();
        bool runs = _reader.ReadRunLengthMode();
        if (_canvas is null || columns <= 0 || rows <= 0)
        {
            return;
        }

        Charge((long)columns * rows);
        Raster<Rgba8> image = Raster.Create<Rgba8>(columns, rows, Context);
        CellColours colours = new(this);
        for (int y = 0; y < rows; y++)
        {
            Span<Rgba8> row = image.Row(y);
            _reader.AlignRow();
            for (int x = 0; x < columns;)
            {
                if (runs)
                {
                    int count = _reader.ReadRunCount();
                    if (count <= 0)
                    {
                        throw new CorruptDataException("CGM", _reader.Offset, "A run of cells has no length.");
                    }

                    count = Math.Min(count, columns - x);
                    row.Slice(x, count).Fill(ReadCell(largest, colours));
                    x += count;
                }
                else
                {
                    row[x] = x > 0 && _reader.RowClosed() ? row[x - 1] : ReadCell(largest, colours);
                    x++;
                }
            }
        }

        EnsureClip();
        Vector2 corner = Map(p), side = Map(r) - corner, down = Map(q) - Map(r);
        if (Math.Abs((side.X * down.Y) - (side.Y * down.X)) > 1e-4f)
        {
            DrawCells(image, corner, side / columns, down / rows);
        }
        else
        {
            // No area: a line in the first cell's colour.
            CgmPath line = _lines.Reset();
            line.MoveTo(corner);
            line.LineTo(Map(q));
            _canvas.StrokePath(line.ToPath(), new Stroke(Nominal), new SolidPaint(image.Row(0)[0]));
        }
    }

    private Rgba8 ReadCell(int largest, CellColours colours)
    {
        if (!_directColour)
        {
            return colours.Indexed(_reader.ReadCellValue(largest, index: true));
        }

        Span<uint> components = stackalloc uint[4];
        for (int i = 0; i < _space.Components; i++)
        {
            components[i] = _reader.ReadCellValue(largest, index: false);
        }

        return colours.Direct(components, largest);
    }

    /// <summary>Counts cells against the context's pixel limit before anything is allocated for them.</summary>
    private void Charge(long cells)
    {
        long limit = Context.Limits.MaxPixels;
        if (cells > limit - _cells)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxPixels), limit, cells > long.MaxValue - _cells ? long.MaxValue : _cells + cells);
        }

        _cells += cells;
    }

    /// <summary>Draws cells as rectangles of one size, the first at <paramref name="origin"/>; shrunk cells are averaged.</summary>
    private void DrawCells(Raster<Rgba8> image, Vector2 origin, Vector2 across, Vector2 down)
    {
        Matrix3x2 local = new(across.X, across.Y, down.X, down.Y, origin.X, origin.Y);
        float size = Math.Min(
            Vector2.TransformNormal(across, _canvas!.Matrix).Length(), Vector2.TransformNormal(down, _canvas.Matrix).Length());
        if (!float.IsFinite(local.GetDeterminant()) || !(Math.Abs(local.GetDeterminant()) > 0))
        {
            return;
        }

        SamplingOptions sampling = new() { Filter = size < 0.99f ? ResampleFilter.Box : ResampleFilter.Nearest };

        // Not disposed: a recording canvas may keep the paint that reads it. Aliased, so that tiles meet without a seam.
        ImagePaint paint = new(image, TileMode.Clamp, TileMode.Clamp, sampling) { LocalMatrix = local, Antialias = false };
        _canvas.FillPath(Quad(origin, across * image.Width, down * image.Height), paint);
    }

    private Drawing.Path Quad(Vector2 origin, Vector2 across, Vector2 down)
    {
        CgmPath path = _lines.Reset();
        path.MoveTo(origin);
        path.LineTo(origin + across);
        path.LineTo(origin + across + down);
        path.LineTo(origin + down);
        path.Close();
        return path.ToPath();
    }

    // ---- Tile arrays ----

    private void BeginTileArray()
    {
        CgmPoint position = _reader.ReadPoint();

        // Binary numbers the directions; clear text writes them in degrees.
        bool binary = _reader is CgmBinaryReader;
        int path = binary ? _reader.ReadEnum([]) : _reader.ReadInt() / 90;
        int line = binary ? _reader.ReadEnum([]) : _reader.ReadInt() == 90 ? 0 : 1;
        int tilesAcross = _reader.ReadInt(), tilesDown = _reader.ReadInt();
        int cellsAcross = _reader.ReadInt(), cellsDown = _reader.ReadInt();
        double perUnitAcross = _reader.ReadReal(), perUnitDown = _reader.ReadReal();
        int skipAcross = _reader.ReadInt(), skipDown = _reader.ReadInt();
        int imageAcross = _reader.ReadInt(), imageDown = _reader.ReadInt();
        EndGroups();
        if (path is < 0 or > 3 || line is < 0 or > 1 || tilesAcross < 1 || tilesDown < 1 || cellsAcross < 1 || cellsDown < 1
            || (long)tilesAcross * tilesDown > MaximumTiles || !(perUnitAcross > 0) || !(perUnitDown > 0))
        {
            NotApplied(string.Create(CultureInfo.InvariantCulture, $"a tile array needs 1 to {MaximumTiles} tiles of at least one cell, and cell sizes above zero"));
            SkipTo(20);
            return;
        }

        CgmPoint along = path switch { 0 => new(1, 0), 1 => new(0, 1), 2 => new(-1, 0), _ => new(0, -1) };
        CgmPoint next = line == 0 ? new(-along.Y, along.X) : new(along.Y, -along.X);
        (skipAcross, skipDown) = (Math.Max(skipAcross, 0), Math.Max(skipDown, 0));
        _tiles = new TileArray(
            position, along * (1 / perUnitAcross), next * (1 / perUnitDown), tilesAcross, tilesDown, cellsAcross, cellsDown,
            skipAcross, skipDown,
            imageAcross > 0 ? skipAcross + (long)imageAcross : (long)tilesAcross * cellsAcross,
            imageDown > 0 ? skipDown + (long)imageDown : (long)tilesDown * cellsDown);
    }

    /// <summary>END TILE ARRAY; the tiles the file does not give are background.</summary>
    private void EndTileArray()
    {
        if (_tiles is not TileArray tiles)
        {
            return;
        }

        int all = tiles.Columns * tiles.Rows;
        if (tiles.Next < all)
        {
            NotApplied("a tile array has fewer tiles than it says; the rest are background");
            if (_canvas is not null)
            {
                EnsureClip();
                SolidPaint paint = new(Resolve(CgmColour.Background)) { Antialias = false };
                // The tiles not given are the rest of the row begun and the whole rows after it: two areas at most.
                int column = tiles.Next % tiles.Columns, row = tiles.Next / tiles.Columns;
                if (column > 0)
                {
                    FillTiles(tiles, column, row, tiles.Columns, row + 1, paint);
                    row++;
                }

                FillTiles(tiles, 0, row, tiles.Columns, tiles.Rows, paint);
            }
        }

        _tiles = null;
    }

    /// <summary>Fills the image's cells in a block of tiles.</summary>
    private void FillTiles(TileArray tiles, int column, int row, int endColumn, int endRow, SolidPaint paint)
    {
        if (tiles.Block(column, row, endColumn, endRow, out long x, out long y, out long width, out long height))
        {
            CgmPoint corner = tiles.Position + (tiles.Across * (x - tiles.SkipAcross)) + (tiles.Down * (y - tiles.SkipDown));
            Vector2 origin = Map(corner);
            _canvas!.FillPath(Quad(origin, Map(corner + (tiles.Across * width)) - origin, Map(corner + (tiles.Down * height)) - origin), paint);
        }
    }

    /// <summary>Where the cell (x, y) of the tiling space stands, and the steps to the next cell and the next line.</summary>
    private (Vector2 Origin, Vector2 Across, Vector2 Down) Place(TileArray tiles, long x, long y)
    {
        CgmPoint corner = tiles.Position + (tiles.Across * (x - tiles.SkipAcross)) + (tiles.Down * (y - tiles.SkipDown));
        Vector2 origin = Map(corner);
        Vector2 across = Map(corner + (tiles.Across * tiles.CellsAcross)) - origin, down = Map(corner + (tiles.Down * tiles.CellsDown)) - origin;
        return (origin, across / tiles.CellsAcross, down / tiles.CellsDown);
    }

    // ---- Tiles ----

    /// <summary>BITONAL TILE and TILE: the next tile of the open tile array.</summary>
    private void Tile(bool bitonal)
    {
        int method = _reader.ReadIndex(), padding = _reader.ReadInt();
        CgmColour background = default, foreground = default;
        int largest = 0;
        if (bitonal)
        {
            background = ReadColour();
            foreground = ReadColour();
        }
        else
        {
            largest = _reader.ReadLocalPrecision();
        }

        ReadOnlySpan<byte> parameters = _reader.ReadString();
        ReadOnlyMemory<byte> cells = _reader.HasMore ? _reader.ReadBitstream() : default;
        if (_tiles is not TileArray tiles)
        {
            NotApplied("a tile outside a tile array is left out");
            return;
        }

        int index = tiles.Next;
        if (index >= tiles.Columns * tiles.Rows)
        {
            NotApplied("a tile array has more tiles than it says");
            return;
        }

        tiles.Next++;
        if (method is < NullBackground or > Png or 8)
        {
            NotApplied(string.Create(CultureInfo.InvariantCulture, $"tile compression {method} is not decoded"));
            return;
        }

        if (_canvas is null || !tiles.Window(index, out long x, out long y, out int width, out int height))
        {
            return;
        }

        if (!bitonal && method is NullBackground or NullForeground)
        {
            (background, foreground) = _directColour
                ? (new CgmColour(-1, Lookup(CgmColour.Background)), new CgmColour(-1, new RgbaF32(0, 0, 0, 1)))
                : (CgmColour.Background, CgmColour.Foreground);
        }

        CellColours colours = new(this);
        (Vector2 origin, Vector2 across, Vector2 down) = Place(tiles, x, y);
        if (method is NullBackground or NullForeground)
        {
            Rgba8 colour = colours.Of(method == NullBackground ? background : foreground);
            EnsureClip();
            if (colour.A > 0)
            {
                _canvas.FillPath(Quad(origin, across * width, down * height), new SolidPaint(colour) { Antialias = false });
            }

            return;
        }

        // The window's place within the tile.
        int left = (int)(x - ((long)(index % tiles.Columns) * tiles.CellsAcross));
        int top = (int)(y - ((long)(index / tiles.Columns) * tiles.CellsDown));
        Rect window = new(left, top, width, height);
        Raster<Rgba8>? image = method is Jpeg or Png
            ? DecodeEmbedded(method, parameters, cells, tiles, window)
            : DecodeCells(method, parameters, cells.Span, tiles, window, Math.Max(padding, 0), bitonal ? (background, foreground) : null, largest, colours);
        if (image is not null)
        {
            EnsureClip();
            DrawCells(image, origin, across, down);
        }
    }

    /// <summary>The cells of a bitmap, run length or CCITT coded tile that fall in <paramref name="window"/>.</summary>
    private Raster<Rgba8>? DecodeCells(
        int method, ReadOnlySpan<byte> parameters, ReadOnlySpan<byte> data, TileArray tiles, Rect window, int padding,
        (CgmColour Background, CgmColour Foreground)? bitonal, int largest, CellColours colours)
    {
        bool direct = bitonal is null && _directColour;
        int bits = bitonal is not null ? 1
            : largest == 0 ? CellBits(index: !direct)
            : largest == int.MaxValue ? 32 : 32 - BitOperations.LeadingZeroCount((uint)largest);
        bits = Math.Clamp(bits, 1, 32);
        int components = direct ? _space.Components : 1;
        long padded = padding > 0 ? (tiles.CellsAcross + (long)padding - 1) / padding * padding : tiles.CellsAcross;
        if (padded > int.MaxValue / 128)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxPixels), Context.Limits.MaxPixels, padded);
        }

        Charge(padded * tiles.CellsDown);
        int runBits = 0;
        if (method == RunLength)
        {
            CgmReader record = _reader.OpenRecord(parameters);
            record.ReadIndex();
            record.ReadInt();
            runBits = record.ReadInt();
            if (runBits is < 1 or > 32)
            {
                NotApplied("a run-length tile needs a run count precision of 1 to 32 bits");
                return null;
            }
        }

        long stride = padded * bits * components;
        if (stride > int.MaxValue)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxPixels), Context.Limits.MaxPixels, padded);
        }

        ReadOnlySpan<byte> packed = data;
        if (method is GroupFour or GroupThreeFlat or GroupThreeMixed)
        {
            CcittFaxParameters fax = new()
            {
                K = method == GroupFour ? -1 : method == GroupThreeFlat ? 0 : 1,
                Columns = (int)stride,
                Rows = tiles.CellsDown,
                BlackIs1 = true,
            };
            packed = CcittFax.Decode(data, fax, out _, Context);
            stride = (stride + 7) / 8 * 8;
        }

        Raster<Rgba8> image = Raster.Create<Rgba8>(window.Width, window.Height, Context);
        Span<uint> values = stackalloc uint[4];
        bool whole = true;
        if (method == RunLength)
        {
            // Runs go on from one row to the next.
            long at = 0, end = padded * tiles.CellsDown, place = 0;
            while (at < end && place + runBits + ((long)bits * components) <= packed.Length * 8L)
            {
                long run = Bits(packed, ref place, runBits);
                ReadValues(packed, ref place, values[..components], bits);
                Rgba8 colour = Colour(values, direct);
                for (long stop = Math.Min(end, at + run); at < stop; at++)
                {
                    int x = (int)(at % padded) - window.X, y = (int)(at / padded) - window.Y;
                    if ((uint)x < (uint)window.Width && (uint)y < (uint)window.Height)
                    {
                        image.Row(y)[x] = colour;
                    }
                }
            }

            whole = at >= end;
        }
        else
        {
            for (int y = 0; y < window.Height; y++)
            {
                Span<Rgba8> row = image.Row(y);
                long place = ((window.Y + y) * stride) + ((long)window.X * bits * components);
                for (int x = 0; x < window.Width; x++)
                {
                    if (place + ((long)bits * components) > packed.Length * 8L)
                    {
                        whole = false;
                        break;
                    }

                    ReadValues(packed, ref place, values[..components], bits);
                    row[x] = Colour(values, direct);
                }
            }
        }

        if (!whole)
        {
            NotApplied("a tile's cells end early; the rest are left clear");
        }

        return image;

        Rgba8 Colour(ReadOnlySpan<uint> value, bool directly) =>
            bitonal is (CgmColour background, CgmColour foreground) ? colours.Of(value[0] == 0 ? background : foreground)
            : directly ? colours.Direct(value, largest) : colours.Indexed(value[0]);
    }

    /// <summary>The bits a metafile-precision cell takes.</summary>
    private int CellBits(bool index) => _reader is CgmBinaryReader binary
        ? index ? binary.Precisions.ColourIndex : binary.Precisions.Colour
        : index ? _textIndexBits : _textColourBits;

    private static void ReadValues(ReadOnlySpan<byte> data, ref long place, Span<uint> values, int bits)
    {
        foreach (ref uint value in values)
        {
            value = Bits(data, ref place, bits);
        }
    }

    /// <summary>Up to 32 bits from the bit position <paramref name="place"/>, the most significant first.</summary>
    private static uint Bits(ReadOnlySpan<byte> data, ref long place, int count)
    {
        uint value = 0;
        while (count > 0)
        {
            int free = 8 - (int)(place & 7), take = Math.Min(free, count);
            value = (value << take) | (((uint)data[(int)(place >> 3)] >> (free - take)) & ((1u << take) - 1));
            place += take;
            count -= take;
        }

        return value;
    }

    /// <summary>
    /// A JPEG or PNG tile, the registered compression types WebCGM allows. A PNG tile's bit stream holds the chunks that follow
    /// those in its parameter record, without the signature.
    /// </summary>
    private Raster<Rgba8>? DecodeEmbedded(int method, ReadOnlySpan<byte> parameters, ReadOnlyMemory<byte> data, TileArray tiles, Rect window)
    {
        byte[]? built = method == Png ? BuildPng(parameters, data.Span) : BuildJpeg(parameters, data.Span);
        if (built is null)
        {
            return null;
        }

        try
        {
            RasterInfo info = Raster.Probe(built, Context);
            Charge((long)info.Width * info.Height);
            using Raster<Rgba8> whole = Raster.Load<Rgba8>(built, Context);
            if (whole.Width < tiles.CellsAcross || whole.Height < tiles.CellsDown)
            {
                NotApplied("a tile's image is smaller than the tile; the rest is left clear");
            }

            // Only as far as the decoded image goes, whatever size the tile array claims.
            int width = Math.Min(window.Width, whole.Width - window.X), height = Math.Min(window.Height, whole.Height - window.Y);
            if (width <= 0 || height <= 0)
            {
                return null;
            }

            Raster<Rgba8> image = Raster.Create<Rgba8>(width, height, Context);
            for (int y = 0; y < height; y++)
            {
                Span<Rgba8> row = image.Row(y);
                whole.Row(window.Y + y).Slice(window.X, width).CopyTo(row);
                if (_a.Alpha < 1)
                {
                    foreach (ref Rgba8 pixel in row)
                    {
                        pixel = pixel with { A = (byte)MathF.Round(pixel.A * _a.Alpha) };
                    }
                }
            }

            return image;
        }
        catch (Exception e) when (e is EgamiException and not LimitExceededException)
        {
            Warn("Metafile.CgmCorruptElement", _reader.Element, "image", $"A tile's image cannot be read and is left out: {e.Message}");
            return null;
        }
    }

    private byte[]? BuildPng(ReadOnlySpan<byte> parameters, ReadOnlySpan<byte> data)
    {
        if (data.StartsWith(PngSignature))
        {
            return data.ToArray();
        }

        // The record's one member: a bit stream (type, count, then the chunks).
        CgmReader record = _reader.OpenRecord(parameters);
        record.ReadIndex();
        record.ReadInt();
        ReadOnlySpan<byte> header = record.ReadBitstream().Span;
        int length = 0;
        while (length + 12 <= header.Length)
        {
            uint chunk = BinaryPrimitives.ReadUInt32BigEndian(header[length..]);
            if (chunk > header.Length - length - 12 || header.Slice(length + 4, 4).IndexOfAnyInRange((byte)0, (byte)'@') >= 0)
            {
                break;
            }

            length += 12 + (int)chunk;
        }

        return length == 0 ? null : [.. PngSignature, .. header[..length], .. data];
    }

    private byte[]? BuildJpeg(ReadOnlySpan<byte> parameters, ReadOnlySpan<byte> data)
    {
        if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8)
        {
            NotApplied("a JPEG tile without a JPEG image is left out");
            return null;
        }

        CgmReader record = _reader.OpenRecord(parameters);
        int model = 0;
        if (record.HasMore)
        {
            record.ReadIndex();
            record.ReadInt();
            model = record.ReadIndex();
        }

        model = model == 0 ? _space.Model : model;
        if (model is CgmColourSpace.CieLab or CgmColourSpace.CieLuv)
        {
            NotApplied("a JPEG tile in CIELAB or CIELUV is drawn as YCbCr");
        }

        // Three components that are RGB as they stand are marked so with an Adobe segment (transform 0). A JFIF header says
        // YCbCr, whatever the record says.
        bool jfif = data.Length > 10 && data[3] == 0xE0 && data[6..].StartsWith("JFIF"u8);
        return model == CgmColourSpace.Rgb && !jfif
            ? [0xFF, 0xD8, 0xFF, 0xEE, 0, 14, .. "Adobe"u8, 0, 100, 0, 0, 0, 0, 0, .. data[2..]]
            : data.ToArray();
    }

    /// <summary>Cell colours as pixels, the transparent one clear; the last index looked up is kept, runs being long.</summary>
    private sealed class CellColours(CgmPlayer player)
    {
        private long _index = -1;
        private Rgba8 _colour;

        public Rgba8 Indexed(uint value)
        {
            if (value != _index)
            {
                (_index, _colour) = (value, Of(new CgmColour((int)Math.Min(value, int.MaxValue), null)));
            }

            return _colour;
        }

        public Rgba8 Direct(ReadOnlySpan<uint> components, int largest) =>
            Of(new CgmColour(-1, player._space.Convert(components, largest)));

        public Rgba8 Of(CgmColour colour)
        {
            if (player._a.TransparentCell is CgmColour clear
                && (clear.Direct is null
                    ? colour.Direct is null && colour.Index == clear.Index
                    : colour.Direct is not null && player.Lookup(colour).ToRgba8() == player.Lookup(clear).ToRgba8()))
            {
                return default;
            }

            return player.Resolve(colour).ToRgba8();
        }
    }

    private sealed class TileArray(
        CgmPoint position, CgmPoint across, CgmPoint down, int columns, int rows, int cellsAcross, int cellsDown,
        int skipAcross, int skipDown, long endAcross, long endDown)
    {
        public CgmPoint Position { get; } = position;

        /// <summary>The step from one cell to the next along a line, in VDC.</summary>
        public CgmPoint Across { get; } = across;

        public CgmPoint Down { get; } = down;

        public int Columns { get; } = columns;

        public int Rows { get; } = rows;

        public int CellsAcross { get; } = cellsAcross;

        public int CellsDown { get; } = cellsDown;

        /// <summary>The cells before the image in the tiling space, which are not drawn.</summary>
        public int SkipAcross { get; } = skipAcross;

        public int SkipDown { get; } = skipDown;

        /// <summary>The number of the tile the next TILE element gives.</summary>
        public int Next { get; set; }

        /// <summary>The part of a tile that holds the image, from the tiling space's corner; false when none of it does.</summary>
        public bool Window(int tile, out long x, out long y, out int width, out int height)
        {
            int column = tile % Columns, row = tile / Columns;
            bool any = Block(column, row, column + 1, row + 1, out x, out y, out long across, out long down);
            (width, height) = ((int)across, (int)down);
            return any;
        }

        /// <summary>The part of a block of tiles that holds the image; false when none of it does.</summary>
        public bool Block(int column, int row, int endColumn, int endRow, out long x, out long y, out long width, out long height)
        {
            x = Math.Max((long)column * CellsAcross, SkipAcross);
            y = Math.Max((long)row * CellsDown, SkipDown);
            width = Math.Max(Math.Min((long)endColumn * CellsAcross, endAcross) - x, 0);
            height = Math.Max(Math.Min((long)endRow * CellsDown, endDown) - y, 0);
            return width > 0 && height > 0;
        }
    }
}

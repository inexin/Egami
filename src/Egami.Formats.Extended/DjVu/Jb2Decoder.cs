namespace Egami.Formats.Extended.DjVu;

/// <summary>A JB2 shape: a bilevel bitmap, 1 for black, with a margin of white around it so templates need no bounds checks.</summary>
internal sealed class Jb2Shape
{
    /// <summary>White columns left and right of the shape, and white rows above it.</summary>
    public const int Margin = 2;

    public Jb2Shape(int width, int height)
    {
        Width = width;
        Height = height;
        Stride = width + (2 * Margin);
        long length = Length(width, height);
        Pixels = length > Array.MaxLength ? throw new InvalidDataException("A JB2 shape is too large.") : length == 0 ? [] : new byte[length];
    }

    /// <summary>Returns the bytes a shape's pixels and margin take: none for a shape with no pixels.</summary>
    public static long Length(int width, int height) => width == 0 || height == 0 ? 0 : (long)(width + (2 * Margin)) * (height + Margin + 1);

    public int Width { get; }

    public int Height { get; }

    public int Stride { get; }

    /// <summary>Gets the pixels with their margin: (x, y) is at <see cref="Index"/>; one white row below the last.</summary>
    public byte[] Pixels { get; }

    public int Index(int x, int y) => ((y + Margin) * Stride) + x + Margin;

    public byte At(int x, int y) => (uint)x < (uint)Width && (uint)y < (uint)Height ? Pixels[Index(x, y)] : (byte)0;

    /// <summary>Returns the shape without its white edge rows and columns, as the library keeps it (appendix 2, 11.5.10).</summary>
    public Jb2Shape Cropped() => Cropped(out _, out _);

    /// <summary>Returns the shape without its white edges, and where the cropped shape's top left lies in this one.</summary>
    public Jb2Shape Cropped(out int cropLeft, out int cropTop)
    {
        cropLeft = 0;
        cropTop = 0;
        if (Width == 0 || Height == 0)
        {
            return new Jb2Shape(0, 0);
        }

        int top = 0, bottom = Height - 1, left = Width, right = -1;
        while (top <= bottom && RowEmpty(top))
        {
            top++;
        }

        while (bottom >= top && RowEmpty(bottom))
        {
            bottom--;
        }

        if (top > bottom)
        {
            return new Jb2Shape(0, 0);
        }

        for (int y = top; y <= bottom; y++)
        {
            int row = Index(0, y);
            for (int x = 0; x < Width; x++)
            {
                if (Pixels[row + x] != 0)
                {
                    left = Math.Min(left, x);
                    right = Math.Max(right, x);
                }
            }
        }

        cropLeft = left;
        cropTop = top;
        if (left == 0 && right == Width - 1 && top == 0 && bottom == Height - 1)
        {
            return this;
        }

        Jb2Shape cropped = new(right - left + 1, bottom - top + 1);
        for (int y = top; y <= bottom; y++)
        {
            Array.Copy(Pixels, Index(left, y), cropped.Pixels, cropped.Index(0, y - top), cropped.Width);
        }

        return cropped;
    }

    private bool RowEmpty(int y) => Pixels.AsSpan(Index(0, y), Width).IndexOfAnyExcept((byte)0) < 0;
}

/// <summary>
/// Decodes JB2, DjVu's bilevel coding (DjVu v3 specification, appendix 2): records of shapes coded directly or by refinement of
/// a library shape, placed on the page relative to the text line, all in one ZP-coded stream. A page (Sjbz) draws into a
/// bitmap; a dictionary (Djbz) only fills the library that pages share.
/// </summary>
internal class Jb2Decoder
{
    private const int MaxValue = 262142;
    private const int MinValue = -262143;

    /// <summary>Bytes of padding past the end of the data that a stream may use before it counts as cut short.</summary>
    private const int MaxOverrun = 32;

    // The work a stream may ask for, in pixels coded and drawn: at least this, or 16 times the page's pixels, and more for
    // each byte of its data.
    private const long MinWork = 1L << 28;
    private const long WorkPerPagePixel = 16;
    private const long WorkPerByte = 4096;

    /// <summary>The work counted for each record and each shape drawn, beside their pixels.</summary>
    private const long WorkPerRecord = 64;

    private readonly ZpDecoder _zp;
    private readonly DjVuBudget _budget;
    private readonly byte[] _direct = new byte[1024];
    private readonly byte[] _refine = new byte[2048];
    private readonly Jb2Number _numbers;
    private byte _eventualRefinement;
    private byte _offsetType;

    // The text line (appendix 2, 11.5.8), in the specification's coordinates: columns from 1 at the left, rows from 1 at the bottom.
    private int _firstLeft;
    private int _firstBottom;
    private int _previousRight;
    private readonly int[] _bottoms = new int[3];
    private int _lineCount;
    private ushort[]? _blitColors;
    private int _blits;
    private long _work;

    private protected Jb2Decoder(byte[] data, int offset, int length, DjVuBudget budget)
    {
        _zp = new ZpDecoder(data, offset, length);
        _budget = budget;
        _work = MinWork + (length * WorkPerByte);
        _numbers = new Jb2Number(budget);
    }

    /// <summary>Gets the shapes in the library, in order: the shared dictionary's first, then this stream's.</summary>
    public List<Jb2Shape> Library { get; } = [];

    /// <summary>Gets the page, 1 for black, row by row from the top; null for a dictionary.</summary>
    public byte[]? Page { get; private set; }

    public int Width { get; private set; }

    public int Height { get; private set; }

    /// <summary>Gets the number of library shapes the stream asked of a shared dictionary (record 9 before the start).</summary>
    public int Required { get; private set; }

    /// <summary>
    /// Gets each page pixel's colour, when the decode was given the blits' colours: the colour of the last blit that drew it
    /// black, plus 1, row by row from the top; null otherwise.
    /// </summary>
    public ushort[]? Ink { get; private set; }

    /// <summary>Gets what was wrong when the stream did not decode to its end, or null.</summary>
    public string? Problem { get; private set; }


    /// <summary>
    /// Decodes a JB2 stream. <paramref name="dictionary"/> resolves a shared dictionary of the size the stream asks for (null
    /// when there is none). A damaged stream keeps what decoded: <see cref="Problem"/> says what went wrong.
    /// </summary>
    public static Jb2Decoder Decode(byte[] data, int offset, int length, bool isDictionary, Func<int, IReadOnlyList<Jb2Shape>?> dictionary, EgamiInput input)
        => Decode(data, offset, length, isDictionary, dictionary, new DjVuBudget(input));

    /// <summary>
    /// Decodes a JB2 stream, counting its page, shapes and contexts in <paramref name="budget"/> with whatever else the page's
    /// decode holds (a shared dictionary's shapes are counted when that dictionary decodes into the same budget). With
    /// <c>blitColors</c>, an FGbz chunk's colour of each blit plus 1 in the order the stream draws shapes (8.3.10),
    /// <see cref="Ink"/> is filled too.
    /// </summary>
    public static Jb2Decoder Decode(byte[] data, int offset, int length, bool isDictionary, Func<int, IReadOnlyList<Jb2Shape>?> dictionary, DjVuBudget budget, ushort[]? blitColors = null, bool record = false)
    {
        // Only a structure read records the blits: a load's decoder has no field for them, so it allocates no more.
        Jb2Decoder decoder = record ? new Jb2Recorder(data, offset, length, budget) : new Jb2Decoder(data, offset, length, budget);
        decoder._blitColors = blitColors;

        try
        {
            decoder.Run(isDictionary, dictionary);
        }
        catch (InvalidDataException e)
        {
            decoder.Problem = e.Message;
        }

        return decoder;
    }

    private void Run(bool isDictionary, Func<int, IReadOnlyList<Jb2Shape>?> dictionary)
    {
        int type = Number(Jb2Context.RecordType, 0, 11);
        if (type == 9)
        {
            Required = Number(Jb2Context.DictionarySize, 0, MaxValue);
            IReadOnlyList<Jb2Shape> shared = dictionary(Required) ?? throw new InvalidDataException($"The JB2 data needs a shared dictionary of {Required} shapes, and none was found.");
            if (shared.Count < Required)
            {
                throw new InvalidDataException($"The JB2 data needs {Required} shapes of its shared dictionary, which has {shared.Count}.");
            }

            for (int i = 0; i < Required; i++)
            {
                Library.Add(shared[i]);
            }

            type = Number(Jb2Context.RecordType, 0, 11);
        }

        if (type != 0)
        {
            throw new InvalidDataException($"The JB2 data starts with record type {type}, not the start of image.");
        }

        Width = Number(Jb2Context.ImageSize, 0, MaxValue);
        Height = Number(Jb2Context.ImageSize, 0, MaxValue);
        _zp.Decode(ref _eventualRefinement);
        if (!isDictionary)
        {
            _budget.Input.CheckFrameSize(Math.Max(Width, 1), Math.Max(Height, 1));
            _budget.Take((long)Width * Height);
            Page = new byte[(long)Width * Height];
            if (_blitColors is not null)
            {
                _budget.Take((long)Width * Height * sizeof(ushort));
                Ink = new ushort[(long)Width * Height];
            }
        }

        _work += Math.Max(0, ((long)Width * Height * WorkPerPagePixel) - MinWork);

        // The first shape is placed as if after a shape whose bottom left is the page's top left corner (11.5.8). Encoders take
        // that corner's column as 0, not 1: the first shape's column offset is its column.
        _firstLeft = 0;
        _firstBottom = Height;
        _previousRight = 0;
        NewLine(Height);
        while (true)
        {
            if (_zp.Overrun > MaxOverrun)
            {
                throw new InvalidDataException("The JB2 data ends before its end-of-data record.");
            }

            Spend(WorkPerRecord);
            type = Number(Jb2Context.RecordType, 0, 11);
            switch (type)
            {
                case 1:
                    {
                        Jb2Shape shape = Direct();
                        Record(shape);
                        Place(shape);
                        AddToLibrary(shape);
                        break;
                    }

                case 2:
                    AddToLibrary(Direct());
                    break;
                case 3:
                    Placed(Direct());
                    break;
                case 4:
                    {
                        Jb2Shape shape = Refined();
                        Record(shape);
                        Place(shape);
                        AddToLibrary(shape);
                        break;
                    }

                case 5:
                    AddToLibrary(Refined());
                    break;
                case 6:
                    Placed(Refined());
                    break;
                case 7:
                    Place(Library[Match()]);
                    break;
                case 8:
                    {
                        Jb2Shape shape = Direct();
                        Record(shape);
                        int left = Number(Jb2Context.ColumnNumber, 1, Math.Max(Width, 1));
                        int top = Number(Jb2Context.RowNumber, 1, Math.Max(Height, 1));
                        Blit(shape, left, top - shape.Height + 1);
                        Forget();
                        _budget.Release(shape.Pixels.Length);
                        break;
                    }

                case 9:
                    _numbers.Reset();
                    break;
                case 10:
                    {
                        int count = Number(Jb2Context.CommentLength, 0, MaxValue);
                        Spend(count);
                        for (int i = 0; i < count; i++)
                        {
                            Number(Jb2Context.CommentOctet, 0, 255);
                        }

                        break;
                    }

                case 11:
                    return;
                default:
                    throw new InvalidDataException($"JB2 record type {type} cannot follow the start of image.");
            }
        }
    }

    private int Number(Jb2Context context, int low, int high) => _numbers.Decode(_zp, context, low, high);

    /// <summary>Counts work about to be done, and stops a cancelled decode and a stream that asks for more than any page needs.</summary>
    private void Spend(long work)
    {
        _budget.CancellationToken.ThrowIfCancellationRequested();
        _work -= work;
        if (_work < 0)
        {
            throw new InvalidDataException("The JB2 data codes and draws far more than any page needs.");
        }
    }

    private void AddToLibrary(Jb2Shape shape)
    {
        if (Library.Count >= 1 << 24)
        {
            throw new InvalidDataException("The JB2 library holds more shapes than any page can use.");
        }

        // The library keeps the cropped copy, which counts until the page is done; the decoded shape is dropped. The copy is
        // checked at the shape's own size before it is made, then counted at its own. A recording decode has made the copy of
        // a shape it drew, and counted it.
        Jb2Shape cropped;
        if (this is Jb2Recorder recorder && recorder.Source == shape)
        {
            cropped = recorder.Kept.Cropped;
        }
        else
        {
            _budget.Take(shape.Pixels.Length);
            cropped = shape.Cropped();
            _budget.Release(shape.Pixels.Length - cropped.Pixels.Length);
        }

        Forget();
        _budget.Release(shape.Pixels.Length);
        // A kept shape's objects and its places in the library's lists, whatever its pixels.
        _budget.Take(96);
        Library.Add(cropped);
    }

    /// <summary>Places a shape the library does not keep, and stops counting it.</summary>
    private void Placed(Jb2Shape shape)
    {
        Record(shape);
        Place(shape);
        Forget();
        _budget.Release(shape.Pixels.Length);
    }

    /// <summary>
    /// For a recording decode, before a newly decoded shape is drawn: makes the cropped copy it records, and counts it. The
    /// shape itself is never recorded, so what the decode stops counting it no longer holds.
    /// </summary>
    private void Record(Jb2Shape shape)
    {
        if (this is not Jb2Recorder recorder)
        {
            return;
        }

        // Checked at the shape's own size before the copy is made, then counted at its own.
        _budget.Take(shape.Pixels.Length);
        Jb2Shape cropped = shape.Cropped(out int left, out int top);
        _budget.Release(shape.Pixels.Length - cropped.Pixels.Length);

        // The copy's objects, whatever its pixels.
        _budget.Take(cropped.Width > 0 ? 96 : 0);
        (recorder.Source, recorder.Kept) = (shape, (cropped, left, top));
    }

    /// <summary>Lets go of the shape <see cref="Record"/> was given.</summary>
    private void Forget()
    {
        if (this is Jb2Recorder recorder)
        {
            (recorder.Source, recorder.Kept) = (null, default);
        }
    }

    private int Match()
    {
        if (Library.Count == 0)
        {
            throw new InvalidDataException("A JB2 record refers to the library, which is empty.");
        }

        return Number(Jb2Context.MatchIndex, 0, Library.Count - 1);
    }

    private Jb2Shape NewShape(int width, int height)
    {
        long pixels = Jb2Shape.Length(width, height);
        if (width > 0 && height > 0)
        {
            _budget.Input.CheckFrameSize(width, height);
            Spend((long)width * height);
        }

        // Counted while held: AddToLibrary swaps it for its cropped copy, Placed lets it go.
        _budget.Take(pixels);
        return new Jb2Shape(width, height);
    }

    /// <summary>Decodes a shape's size and its pixels by direct coding (11.5.5 and 11.5.9).</summary>
    private Jb2Shape Direct()
    {
        int width = Number(Jb2Context.SymbolWidth, 0, MaxValue);
        int height = Number(Jb2Context.SymbolHeight, 0, MaxValue);
        Jb2Shape shape = NewShape(width, height);
        byte[] p = shape.Pixels;
        int stride = shape.Stride;

        // A shape with no pixels codes none, whatever its other side says.
        for (int y = 0; y < (width == 0 ? 0 : height); y++)
        {
            int at = shape.Index(0, y);
            int up2 = at - (2 * stride);
            int up1 = at - stride;

            // The template of figure 2: three pixels two rows up, five one row up, two to the left; pixel 1 is the high bit.
            int row2 = (p[up2 - 1] << 2) | (p[up2] << 1) | p[up2 + 1];
            int row1 = (p[up1 - 2] << 4) | (p[up1 - 1] << 3) | (p[up1] << 2) | (p[up1 + 1] << 1) | p[up1 + 2];
            int row0 = (p[at - 2] << 1) | p[at - 1];
            for (int x = 0; x < width; x++)
            {
                int bit = _zp.Decode(ref _direct[(row2 << 7) | (row1 << 2) | row0]);
                p[at + x] = (byte)bit;
                row2 = ((row2 << 1) & 7) | p[up2 + x + 2];
                row1 = ((row1 << 1) & 31) | p[up1 + x + 3];
                row0 = ((row0 << 1) & 3) | bit;
            }

            if (_zp.Overrun > MaxOverrun)
            {
                throw new InvalidDataException("The JB2 data ends inside a shape.");
            }
        }

        return shape;
    }

    /// <summary>Decodes a matched shape: its library index, its size relative to it and its pixels by refinement (11.5.10).</summary>
    private Jb2Shape Refined()
    {
        Jb2Shape match = Library[Match()];
        int width = match.Width + Number(Jb2Context.WidthDifference, MinValue, MaxValue);
        int height = match.Height + Number(Jb2Context.HeightDifference, MinValue, MaxValue);
        if (width < 0 || height < 0 || width > MaxValue || height > MaxValue)
        {
            throw new InvalidDataException($"A refined JB2 shape would be {width} by {height} pixels.");
        }

        Jb2Shape shape = NewShape(width, height);
        byte[] p = shape.Pixels;
        int stride = shape.Stride;

        // The shapes are aligned on their centres: the left of two middle columns, the lower of two middle rows.
        int dx = ((match.Width - 1) >> 1) - ((width - 1) >> 1);
        int dy = (match.Height >> 1) - (height >> 1);
        for (int y = 0; y < (width == 0 ? 0 : height); y++)
        {
            int at = shape.Index(0, y);
            int up1 = at - stride;
            int ry = y + dy;
            int cur = (p[up1 - 1] << 2) | (p[up1] << 1) | p[up1 + 1];
            int left = p[at - 1];
            int rx = dx - 1;
            int r0 = match.At(rx + 1, ry - 1);
            int r1 = (match.At(rx - 1 + 1, ry) << 2) | (match.At(rx + 1, ry) << 1) | match.At(rx + 2, ry);
            int r2 = (match.At(rx - 1 + 1, ry + 1) << 2) | (match.At(rx + 1, ry + 1) << 1) | match.At(rx + 2, ry + 1);
            for (int x = 0; x < width; x++)
            {
                // Figure 3: three pixels above and one to the left in this shape, then the match's pixel above, its row and the row below.
                int context = (cur << 8) | (left << 7) | (r0 << 6) | (r1 << 3) | r2;
                int bit = _zp.Decode(ref _refine[context]);
                p[at + x] = (byte)bit;
                cur = ((cur << 1) & 7) | p[up1 + x + 2];
                left = bit;
                rx = x + dx + 1;
                r0 = match.At(rx, ry - 1);
                r1 = ((r1 << 1) & 7) | match.At(rx + 1, ry);
                r2 = ((r2 << 1) & 7) | match.At(rx + 1, ry + 1);
            }

            if (_zp.Overrun > MaxOverrun)
            {
                throw new InvalidDataException("The JB2 data ends inside a shape.");
            }
        }

        return shape;
    }

    /// <summary>Decodes a shape's place relative to the text line (11.5.8) and draws it.</summary>
    private void Place(Jb2Shape shape)
    {
        int left, bottom;
        if (_zp.Decode(ref _offsetType) != 0)
        {
            // A new line: relative to the first shape of the line before.
            left = _firstLeft + Number(Jb2Context.NewLineColumn, MinValue, MaxValue);
            int top = _firstBottom + Number(Jb2Context.NewLineRow, MinValue, MaxValue);
            bottom = top - shape.Height + 1;
            _firstLeft = left;
            _firstBottom = bottom;
            NewLine(bottom);
        }
        else
        {
            left = _previousRight + Number(Jb2Context.SameLineColumn, MinValue, MaxValue);
            bottom = Baseline() + Number(Jb2Context.SameLineRow, MinValue, MaxValue);
            _bottoms[_lineCount % 3] = bottom;
            _lineCount++;
        }

        _previousRight = left + shape.Width - 1;
        Blit(shape, left, bottom);
    }

    private void NewLine(int bottom)
    {
        _bottoms[0] = bottom;
        _lineCount = 1;
    }

    /// <summary>The line's baseline: the median bottom of its last three shapes, or its first shape's bottom before there are three.</summary>
    private int Baseline()
    {
        if (_lineCount < 3)
        {
            return _firstBottom;
        }

        int a = _bottoms[0], b = _bottoms[1], c = _bottoms[2];
        return Math.Max(Math.Min(a, b), Math.Min(Math.Max(a, b), c));
    }

    /// <summary>Draws a shape's black pixels with its left column at <paramref name="left"/> and bottom row at <paramref name="bottom"/>.</summary>
    private void Blit(Jb2Shape shape, int left, int bottom)
    {
        // Every blit counts towards the FGbz chunk's colours, drawn or not; a blit past the colours' end has none.
        int blit = _blits++;
        if (Page is not byte[] page || shape.Width == 0 || shape.Height == 0)
        {
            return;
        }

        ushort ink = _blitColors is ushort[] colors && blit < colors.Length ? colors[blit] : (ushort)0;

        int x0 = left - 1;
        int top = bottom + shape.Height - 1;
        if (this is Jb2Recorder recorder)
        {
            // A shape just decoded is recorded as its cropped copy; any other is the library's, cropped already.
            (Jb2Shape kept, int cropLeft, int cropTop) = recorder.Source == shape ? recorder.Kept : (shape, 0, 0);
            if (kept.Width > 0)
            {
                // Each place in the list, which doubles as it grows.
                _budget.Take(64);
                recorder.Blits.Add((kept, x0 + cropLeft, Height - top + cropTop, ink - 1));
            }
        }

        int sx0 = Math.Max(0, -x0);
        int sx1 = Math.Min(shape.Width, Width - x0);
        if (sx0 >= sx1)
        {
            return;
        }

        // The shape's rows that fall on the page.
        int sy0 = Math.Max(0, top - Height);
        int sy1 = (int)Math.Min(shape.Height, (long)top);
        if (sy0 >= sy1)
        {
            return;
        }

        Spend((long)(sx1 - sx0) * (sy1 - sy0));
        for (int sy = sy0; sy < sy1; sy++)
        {
            int pageRow = Height - (top - sy);
            ReadOnlySpan<byte> source = shape.Pixels.AsSpan(shape.Index(sx0, sy), sx1 - sx0);
            Span<byte> target = page.AsSpan((pageRow * Width) + x0 + sx0, sx1 - sx0);
            for (int i = 0; i < source.Length; i++)
            {
                target[i] |= source[i];
            }

            if (Ink is ushort[] inks && ink != 0)
            {
                Span<ushort> colored = inks.AsSpan((pageRow * Width) + x0 + sx0, sx1 - sx0);
                for (int i = 0; i < source.Length; i++)
                {
                    if (source[i] != 0)
                    {
                        colored[i] = ink;
                    }
                }
            }
        }
    }
}

/// <summary>The integer contexts of table 7, each a tree of its own.</summary>
internal enum Jb2Context
{
    RecordType,
    ImageSize,
    MatchIndex,
    SymbolWidth,
    SymbolHeight,
    WidthDifference,
    HeightDifference,
    ColumnNumber,
    RowNumber,
    SameLineColumn,
    SameLineRow,
    NewLineColumn,
    NewLineRow,
    CommentLength,
    CommentOctet,
    DictionarySize,
}

/// <summary>
/// JB2's multivalue extension of the ZP-coder (appendix 2, 11.2.5): an integer in a known range coded as a walk down a binary
/// tree, its sign, then the range of ever doubling width it falls in, then its bits. Every node has a context of its own, made
/// when the walk first reaches it; decisions the range already settles are not coded.
/// </summary>
internal sealed class Jb2Number
{
    private const int MaxNodes = 1 << 22;
    private readonly DjVuBudget _budget;
    private readonly int[] _roots = new int[16];
    private byte[] _states = new byte[1024];
    private int[] _children = new int[2048];
    private int _count;

    public Jb2Number(DjVuBudget budget)
    {
        _budget = budget;
        Reset();
    }

    /// <summary>Forgets every tree, as the reset record asks.</summary>
    public void Reset()
    {
        // Only the nodes made since the last reset were written, so only they are cleared, whatever the arrays have grown to.
        Array.Clear(_states, 0, _count);
        Array.Clear(_children, 0, _count * 2);
        _count = 0;
        for (int i = 0; i < _roots.Length; i++)
        {
            _roots[i] = NewNode();
        }
    }

    public int Decode(ZpDecoder zp, Jb2Context context, int low, int high)
    {
        if (high < low)
        {
            throw new InvalidDataException("A JB2 number has no possible value.");
        }

        int node = _roots[(int)context];

        // Phase 1: the sign; 1 means not negative.
        bool negative;
        if (low >= 0)
        {
            negative = false;
        }
        else if (high < 0)
        {
            negative = true;
        }
        else
        {
            negative = zp.Decode(ref _states[node]) == 0;
        }

        node = Child(node, negative ? 0 : 1);

        // v is n for n >= 0 and -n - 1 below.
        int vLow = negative ? -Math.Min(high, -1) - 1 : Math.Max(low, 0);
        int vHigh = negative ? -low - 1 : high;

        // Phase 2: the range [2^k - 1, 2^(k+1) - 2] that holds v. The specification says 1 means this one; encoders code 0 for it.
        int start = 0;
        int bits = 0;
        while (true)
        {
            int end = (2 << bits) - 2;
            bool inside;
            if (vLow > end)
            {
                inside = false;
            }
            else if (vHigh <= end)
            {
                inside = true;
            }
            else
            {
                inside = zp.Decode(ref _states[node]) == 0;
            }

            node = Child(node, inside ? 1 : 0);
            if (inside)
            {
                break;
            }

            start = end + 1;
            bits++;
            if (bits > 30)
            {
                throw new InvalidDataException("A JB2 number is out of range.");
            }
        }

        // Phase 3: v's place in the range, most significant bit first.
        int v = start;
        for (int bit = bits - 1; bit >= 0; bit--)
        {
            int middle = v + (1 << bit);
            int decision;
            if (vLow >= middle)
            {
                decision = 1;
            }
            else if (vHigh < middle)
            {
                decision = 0;
            }
            else
            {
                decision = zp.Decode(ref _states[node]);
            }

            node = Child(node, decision);
            if (decision != 0)
            {
                v = middle;
            }
        }

        return negative ? -v - 1 : v;
    }

    private int Child(int node, int side)
    {
        int slot = (node * 2) + side;
        int child = _children[slot];
        if (child == 0)
        {
            child = NewNode();
            _children[slot] = child;
        }

        return child;
    }

    private int NewNode()
    {
        if (_count == _states.Length)
        {
            if (_count >= MaxNodes)
            {
                throw new InvalidDataException("The JB2 data uses more number contexts than any page needs.");
            }

            // The arrays double: the new half, 9 bytes a node, joins what the page holds.
            _budget.Take((long)_count * 9);
            Array.Resize(ref _states, _count * 2);
            Array.Resize(ref _children, _count * 4);
        }

        return _count++;
    }
}

/// <summary>A JB2 decode that records where each shape is drawn, for <see cref="DjVuBook"/>.</summary>
internal sealed class Jb2Recorder(byte[] data, int offset, int length, DjVuBudget budget) : Jb2Decoder(data, offset, length, budget)
{
    /// <summary>
    /// Gets every shape drawn in the order drawn: the shape cropped to its black pixels, its top left corner on the page (column
    /// and row from the top left) and its FGbz colour, or -1 for none. A shape with no black pixel is not listed.
    /// </summary>
    public List<(Jb2Shape Shape, int X, int Y, int Color)> Blits { get; } = [];

    /// <summary>Gets or sets the newly decoded shape being drawn or added to the library, or null.</summary>
    public Jb2Shape? Source { get; set; }

    /// <summary>Gets or sets <see cref="Source"/>'s cropped copy and where its top left lies in the shape as decoded.</summary>
    public (Jb2Shape Cropped, int Left, int Top) Kept { get; set; }
}

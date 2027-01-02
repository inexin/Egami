using System.Buffers.Binary;

namespace Egami.Formats.Jbig2;

/// <summary>
/// A symbol for <see cref="Jbig2Encoder"/>: a small bi-level bitmap a page draws one or more times, as a glyph of scanned text
/// is. Its rows are packed, most significant bit first, 1 for black, each padded to whole bytes; padding bits are ignored.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Jbig2.cs" region="jbig2-symbols"/>
/// </example>
public sealed class Jbig2Symbol
{
    /// <summary>Creates a symbol from packed rows.</summary>
    /// <param name="width">The width in pixels, at least 1.</param>
    /// <param name="height">The height in pixels, at least 1.</param>
    /// <param name="rows">The rows, <c>(width + 7) / 8</c> bytes each, 1 bits black.</param>
    /// <exception cref="ArgumentOutOfRangeException">A size is below 1 or too large, or <paramref name="rows"/> is shorter than the size needs.</exception>
    public Jbig2Symbol(int width, int height, ReadOnlyMemory<byte> rows)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(width, Jbig2Encoder.MaxSize);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(height, Jbig2Encoder.MaxSize);
        long needed = (long)((width + 7) / 8) * height;
        if (rows.Length < needed)
        {
            throw new ArgumentOutOfRangeException(nameof(rows), $"A {width} by {height} symbol needs {needed} bytes of rows.");
        }

        Width = width;
        Height = height;
        Rows = rows;
    }

    /// <summary>Gets the width in pixels.</summary>
    public int Width { get; }

    /// <summary>Gets the height in pixels.</summary>
    public int Height { get; }

    /// <summary>Gets the packed rows, <c>(Width + 7) / 8</c> bytes each, 1 bits black.</summary>
    public ReadOnlyMemory<byte> Rows { get; }
}

/// <summary>Where a page draws a symbol: the symbol's index and the page pixel its top left corner lands on.</summary>
/// <param name="Symbol">
/// The symbol's index: below the count of the shared symbols an index into them, otherwise into the page's own
/// <see cref="Jbig2Page.Symbols"/> after them.
/// </param>
/// <param name="X">The column of the symbol's left edge; it may lie off the page, which clips it.</param>
/// <param name="Y">The row of the symbol's top edge; it may lie off the page, which clips it.</param>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Jbig2.cs" region="jbig2-symbols"/>
/// </example>
public readonly record struct Jbig2Placement(int Symbol, int X, int Y);

/// <summary>
/// A page for <see cref="Jbig2Encoder"/>: a bitmap coded pixel by pixel (a generic region), symbols drawn at their places (a
/// symbol dictionary and a text region), or both, the symbols drawn over the bitmap. Black wins where they meet.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Jbig2.cs" region="jbig2-symbols"/>
/// </example>
public sealed class Jbig2Page
{
    /// <summary>Creates an empty, white page.</summary>
    /// <param name="width">The width in pixels, at least 1.</param>
    /// <param name="height">The height in pixels, at least 1.</param>
    /// <exception cref="ArgumentOutOfRangeException">A size is below 1 or above 2³¹ − 1 pixels.</exception>
    public Jbig2Page(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        Width = width;
        Height = height;
    }

    /// <summary>Gets the width in pixels.</summary>
    public int Width { get; }

    /// <summary>Gets the height in pixels.</summary>
    public int Height { get; }

    /// <summary>Gets or sets the resolution the page information records, in pixels per inch, or 0 (the default) for unknown.</summary>
    public double Resolution { get; set; }

    /// <summary>
    /// Gets or sets the bitmap coded pixel by pixel, as packed rows (<c>(Width + 7) / 8</c> bytes each, 1 bits black), or empty
    /// (the default) for none. Symbols are drawn over it.
    /// </summary>
    public ReadOnlyMemory<byte> Bitmap { get; set; }

    /// <summary>Gets the page's own symbols, which its placements index after the shared ones.</summary>
    public IList<Jbig2Symbol> Symbols { get; } = [];

    /// <summary>Gets the symbols the page draws, in any order.</summary>
    public IList<Jbig2Placement> Placements { get; } = [];
}

/// <summary>
/// Writes JBIG2 (ITU-T T.88): lossless bi-level pages, coded pixel by pixel (a generic region: template 0 with typical
/// prediction, arithmetic coded) or as symbols the caller has already grouped (a symbol dictionary and a text region). Pages
/// come out in the embedded form a PDF's JBIG2Decode stream holds, with an optional globals stream for symbols several pages
/// share, or as a standalone .jb2 file. Everything written decodes with <see cref="Jbig2Format"/> to the pixels given.
/// </summary>
/// <remarks>
/// The encoder does not find symbols: it codes the ones it is given, each exactly, with no refinement. A caller that has the
/// shapes of a page (a DjVu page's JB2 shapes, a renderer's glyphs) gets the most from it; a scanned page alone is best coded as
/// a bitmap.
/// </remarks>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Jbig2.cs" region="jbig2-write"/>
/// </example>
public static class Jbig2Encoder
{
    /// <summary>The largest symbol side the encoder takes.</summary>
    internal const int MaxSize = 1 << 24;

    private const int SymbolDictionary = 0;
    private const int ImmediateTextRegion = 6;
    private const int ImmediateGenericRegion = 38;
    private const int PageInformation = 48;
    private const int EndOfPage = 49;
    private const int EndOfFile = 51;

    /// <summary>
    /// Codes a bi-level image as one embedded JBIG2 page, a generic region, as a PDF's JBIG2Decode stream holds it without
    /// globals.
    /// </summary>
    /// <param name="rows">The packed rows, <c>(width + 7) / 8</c> bytes each, 1 bits black; padding bits are ignored.</param>
    /// <param name="width">The width in pixels, at least 1.</param>
    /// <param name="height">The height in pixels, at least 1.</param>
    /// <returns>The segments of the page, without a file header.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A size is below 1, or <paramref name="rows"/> is shorter than the size needs.</exception>
    /// <example>
    /// <code language="csharp" source="../../../../tests/Egami.DocSamples/Jbig2.cs" region="jbig2-write"/>
    /// </example>
    public static byte[] Encode(ReadOnlySpan<byte> rows, int width, int height)
    {
        Jbig2Page page = new(width, height);
        long needed = (((long)width + 7) / 8) * height;
        if (rows.Length < needed)
        {
            throw new ArgumentOutOfRangeException(nameof(rows), $"A {width} by {height} image needs {needed} bytes of rows.");
        }

        page.Bitmap = rows.ToArray();
        return Encode(page);
    }

    /// <summary>
    /// Codes a page as embedded JBIG2 segments, as a PDF's JBIG2Decode stream holds them: its bitmap as a generic region and its
    /// symbols as a dictionary of their own and a text region that draws them. Placements below the count of
    /// <paramref name="shared"/> draw shared symbols, which the PDF's JBIG2Globals stream, written by
    /// <see cref="EncodeGlobals"/> from the same list, holds.
    /// </summary>
    /// <param name="page">The page.</param>
    /// <param name="shared">The symbols the globals stream holds, or <see langword="null"/> (the default) for none.</param>
    /// <returns>The segments of the page, without a file header.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="page"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The bitmap is shorter than the page, or a placement names no symbol.</exception>
    /// <example>
    /// <code language="csharp" source="../../../../tests/Egami.DocSamples/Jbig2.cs" region="jbig2-symbols"/>
    /// </example>
    public static byte[] Encode(Jbig2Page page, IReadOnlyList<Jbig2Symbol>? shared = null)
    {
        ArgumentNullException.ThrowIfNull(page);
        using MemoryStream output = new();
        int number = 1;
        WritePage(output, page, shared ?? [], pageNumber: 1, ref number, endOfPage: false);
        return output.ToArray();
    }

    /// <summary>
    /// Codes symbols several pages share as a JBIG2 globals stream, a PDF's JBIG2Globals: one symbol dictionary, which
    /// <see cref="Encode(Jbig2Page, IReadOnlyList{Jbig2Symbol}?)"/> refers to when given the same list.
    /// </summary>
    /// <param name="shared">The shared symbols.</param>
    /// <returns>The globals stream.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="shared"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="shared"/> is empty.</exception>
    /// <example>
    /// <code language="csharp" source="../../../../tests/Egami.DocSamples/Jbig2.cs" region="jbig2-symbols"/>
    /// </example>
    public static byte[] EncodeGlobals(IReadOnlyList<Jbig2Symbol> shared)
    {
        ArgumentNullException.ThrowIfNull(shared);
        if (shared.Count == 0)
        {
            throw new ArgumentException("A globals stream needs at least one symbol.", nameof(shared));
        }

        using MemoryStream output = new();
        WriteSegment(output, 0, SymbolDictionary, [], page: 0, SymbolDictionaryData(shared), retained: true);
        return output.ToArray();
    }

    /// <summary>
    /// The order a dictionary codes symbols in, as indices into <paramref name="symbols"/>: by height, then width, then index. A
    /// symbol's ID is its place in this order, so the same list always gives the same IDs.
    /// </summary>
    private static int[] CodingOrder(IReadOnlyList<Jbig2Symbol> symbols)
    {
        int[] order = new int[symbols.Count];
        for (int i = 0; i < order.Length; i++)
        {
            ArgumentNullException.ThrowIfNull(symbols[i], nameof(symbols));
            order[i] = i;
        }

        Array.Sort(order, (a, b) =>
        {
            int c = symbols[a].Height.CompareTo(symbols[b].Height);
            c = c != 0 ? c : symbols[a].Width.CompareTo(symbols[b].Width);
            return c != 0 ? c : a.CompareTo(b);
        });
        return order;
    }

    /// <summary>Returns each symbol's ID in a dictionary of <paramref name="symbols"/>, by the symbol's index, plus <paramref name="first"/>.</summary>
    private static int[] Ids(IReadOnlyList<Jbig2Symbol> symbols, int first)
    {
        int[] order = CodingOrder(symbols);
        int[] ids = new int[order.Length];
        for (int k = 0; k < order.Length; k++)
        {
            ids[order[k]] = first + k;
        }

        return ids;
    }

    /// <summary>
    /// Writes pages as a standalone JBIG2 file (.jb2), sequential, with the file header, each page ended and the shared symbols
    /// in a dictionary of the file's own, which any page's placements may draw.
    /// </summary>
    /// <param name="pages">The pages, at least one.</param>
    /// <param name="shared">The symbols every page may draw, or <see langword="null"/> (the default) for none.</param>
    /// <returns>The file.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="pages"/> is or holds <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="pages"/> is empty, a bitmap is shorter than its page, or a placement names no symbol.</exception>
    /// <example>
    /// <code language="csharp" source="../../../../tests/Egami.DocSamples/Jbig2.cs" region="jbig2-write"/>
    /// </example>
    public static byte[] EncodeFile(IReadOnlyList<Jbig2Page> pages, IReadOnlyList<Jbig2Symbol>? shared = null)
    {
        ArgumentNullException.ThrowIfNull(pages);
        if (pages.Count == 0)
        {
            throw new ArgumentException("A JBIG2 file needs at least one page.", nameof(pages));
        }

        shared ??= [];
        using MemoryStream output = new();
        output.Write(Jbig2Stream.Id);

        // Sequential organization with the page count known (T.88 D.4.2).
        output.WriteByte(0x01);
        Span<byte> count = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(count, pages.Count);
        output.Write(count);
        int number = 0;
        if (shared.Count > 0)
        {
            WriteSegment(output, number++, SymbolDictionary, [], page: 0, SymbolDictionaryData(shared), retained: true);
        }
        else
        {
            number = 1;
        }

        for (int i = 0; i < pages.Count; i++)
        {
            ArgumentNullException.ThrowIfNull(pages[i], nameof(pages));
            WritePage(output, pages[i], shared, i + 1, ref number, endOfPage: true);
        }

        WriteSegment(output, number, EndOfFile, [], page: 0, []);
        return output.ToArray();
    }

    /// <summary>Writes a page's segments: its information, its bitmap, its own symbols and the text region drawing them.</summary>
    private static void WritePage(MemoryStream output, Jbig2Page page, IReadOnlyList<Jbig2Symbol> shared, int pageNumber, ref int number, bool endOfPage)
    {
        long rowBytes = ((long)page.Width + 7) / 8;
        if (!page.Bitmap.IsEmpty && page.Bitmap.Length < rowBytes * page.Height)
        {
            throw new ArgumentException($"A {page.Width} by {page.Height} page's bitmap needs {rowBytes * page.Height} bytes.", nameof(page));
        }

        // A bitmap that holds its rows fits an int; without one the stride is not used.
        int stride = (int)rowBytes;

        List<Jbig2Symbol> local = [.. page.Symbols];
        int total = shared.Count + local.Count;
        foreach (Jbig2Placement placement in page.Placements)
        {
            if ((uint)placement.Symbol >= (uint)total)
            {
                throw new ArgumentException($"A placement names symbol {placement.Symbol}, but there are {total}.", nameof(page));
            }
        }

        if (page.Placements.Count > 0)
        {
            foreach (Jbig2Symbol symbol in shared)
            {
                ArgumentNullException.ThrowIfNull(symbol, nameof(shared));
            }

            foreach (Jbig2Symbol symbol in local)
            {
                ArgumentNullException.ThrowIfNull(symbol, nameof(page));
            }
        }

        // Only placements that touch the page are written: one far off it would take coordinates past what a decoder reads.
        Jbig2Placement[] placements = [.. page.Placements.Where(p => Touches(page, p, p.Symbol < shared.Count ? shared[p.Symbol] : local[p.Symbol - shared.Count]))];

        // T.88 allows a one-symbol text region IDs of no bits, which some decoders mishandle: a spare symbol makes them one bit.
        if (total == 1 && placements.Length > 0)
        {
            local.Add(new Jbig2Symbol(1, 1, new byte[1]));
            total++;
        }

        WriteSegment(output, number++, PageInformation, [], pageNumber, PageInformationData(page));
        if (!page.Bitmap.IsEmpty)
        {
            WriteSegment(output, number++, ImmediateGenericRegion, [], pageNumber, GenericRegionData(page.Bitmap.Span, stride, page.Width, page.Height));
        }

        if (placements.Length > 0)
        {
            List<int> referred = [];
            if (shared.Count > 0)
            {
                // The globals' dictionary is segment 0, in a globals stream and in a file alike.
                referred.Add(0);
            }

            if (local.Count > 0)
            {
                referred.Add(number);
                WriteSegment(output, number++, SymbolDictionary, [], pageNumber, SymbolDictionaryData(local), retained: true);
            }

            // IDs run through the dictionaries in the order the region refers to them, each in its coding order.
            int[] ids = [.. Ids(shared, 0), .. Ids(local, shared.Count)];
            Jbig2Symbol[] bySymbol = [.. shared, .. local];
            // The shared dictionary stays retained for the pages after this one; the page's own is needed by nothing else.
            WriteSegment(output, number++, ImmediateTextRegion, [.. referred], pageNumber, TextRegionData(page, placements, bySymbol, ids), retainedReferences: shared.Count > 0 ? 1 : 0);
        }

        if (endOfPage)
        {
            WriteSegment(output, number++, EndOfPage, [], pageNumber, []);
        }
    }

    private static bool Touches(Jbig2Page page, Jbig2Placement placement, Jbig2Symbol symbol) =>
        placement.X < page.Width && placement.Y < page.Height && (long)placement.X + symbol.Width > 0 && (long)placement.Y + symbol.Height > 0;

    /// <summary>
    /// Writes a segment: its header (T.88 7.2) and its data. <paramref name="retained"/> says that a later segment refers to this
    /// one; <paramref name="retainedReferences"/> how many of the first segments referred to a later one refers to again.
    /// </summary>
    private static void WriteSegment(MemoryStream output, int number, int type, int[] referred, int page, ReadOnlySpan<byte> data,
        bool retained = false, int retainedReferences = 0)
    {
        Span<byte> four = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(four, number);
        output.Write(four);
        bool longPage = page > 255;
        output.WriteByte((byte)(type | (longPage ? 0x40 : 0)));

        // At most four referred segments fit the short form, with bit 0 the segment's own retain bit and bit k that of the k-th
        // referred segment (7.2.4).
        output.WriteByte((byte)((referred.Length << 5) | (retained ? 1 : 0) | (((1 << retainedReferences) - 1) << 1)));
        foreach (int segment in referred)
        {
            if (number <= 256)
            {
                output.WriteByte((byte)segment);
            }
            else if (number <= 65536)
            {
                output.WriteByte((byte)(segment >> 8));
                output.WriteByte((byte)segment);
            }
            else
            {
                BinaryPrimitives.WriteInt32BigEndian(four, segment);
                output.Write(four);
            }
        }

        if (longPage)
        {
            BinaryPrimitives.WriteInt32BigEndian(four, page);
            output.Write(four);
        }
        else
        {
            output.WriteByte((byte)page);
        }

        BinaryPrimitives.WriteInt32BigEndian(four, data.Length);
        output.Write(four);
        output.Write(data);
    }

    /// <summary>The page information segment's data (T.88 7.4.8): size, resolution, a white lossless page combined by OR.</summary>
    private static byte[] PageInformationData(Jbig2Page page)
    {
        byte[] data = new byte[19];
        BinaryPrimitives.WriteInt32BigEndian(data, page.Width);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(4), page.Height);
        uint perMetre = page.Resolution > 0 && double.IsFinite(page.Resolution) ? (uint)Math.Min(Math.Round(page.Resolution / 0.0254), uint.MaxValue) : 0;
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8), perMetre);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(12), perMetre);

        // Eventually lossless; default pixel white; default combination operator OR; not striped.
        data[16] = 0x01;
        return data;
    }

    /// <summary>A region segment information field (T.88 7.4.1) for a region over the whole page, combined by OR.</summary>
    private static void RegionInformation(MemoryStream data, int width, int height)
    {
        Span<byte> info = stackalloc byte[17];
        info.Clear();
        BinaryPrimitives.WriteInt32BigEndian(info, width);
        BinaryPrimitives.WriteInt32BigEndian(info[4..], height);
        data.Write(info);
    }

    /// <summary>An immediate generic region (T.88 7.4.6): template 0 with its nominal adaptive pixels and typical prediction.</summary>
    private static byte[] GenericRegionData(ReadOnlySpan<byte> rows, int stride, int width, int height)
    {
        using MemoryStream data = new();
        RegionInformation(data, width, height);

        // Not MMR, template 0, TPGDON, not the extended template.
        data.WriteByte(0x08);
        foreach (sbyte at in Jbig2GenericEncoder.NominalAt)
        {
            data.WriteByte((byte)at);
        }

        MqEncoder mq = new(data);
        Jbig2GenericEncoder.Encode(mq, new byte[Jbig2GenericEncoder.ContextCount], rows, stride, width, height, typicalPrediction: true);
        mq.Flush();
        return data.ToArray();
    }

    /// <summary>
    /// A symbol dictionary (T.88 7.4.2, decoded by 6.5): arithmetic coded, no refinement or aggregation, every symbol new and
    /// exported. Symbols are grouped by height into height classes and sorted by width within each, so the height and width
    /// deltas are small; each bitmap is a generic region of template 0 without typical prediction, all sharing one set of contexts.
    /// </summary>
    private static byte[] SymbolDictionaryData(IReadOnlyList<Jbig2Symbol> given)
    {
        Jbig2Symbol[] symbols = [.. CodingOrder(given).Select(i => given[i])];
        using MemoryStream data = new();

        // SDHUFF 0, SDREFAGG 0, SDTEMPLATE 0, context neither used nor retained.
        data.WriteByte(0);
        data.WriteByte(0);
        foreach (sbyte at in Jbig2GenericEncoder.NominalAt)
        {
            data.WriteByte((byte)at);
        }

        Span<byte> four = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(four, symbols.Length);
        data.Write(four);
        data.Write(four);

        MqEncoder mq = new(data);
        Jbig2IntegerEncoder iadh = new();
        Jbig2IntegerEncoder iadw = new();
        Jbig2IntegerEncoder iaex = new();
        byte[] contexts = new byte[Jbig2GenericEncoder.ContextCount];
        int height = 0;
        int i = 0;
        while (i < symbols.Length)
        {
            Jbig2Symbol first = symbols[i];
            iadh.Encode(mq, first.Height - height);
            height = first.Height;
            int width = 0;
            while (i < symbols.Length && symbols[i].Height == height)
            {
                Jbig2Symbol symbol = symbols[i];
                iadw.Encode(mq, symbol.Width - width);
                width = symbol.Width;
                Jbig2GenericEncoder.Encode(mq, contexts, symbol.Rows.Span, (symbol.Width + 7) / 8, symbol.Width, symbol.Height, typicalPrediction: false);
                i++;
            }

            iadw.EncodeOob(mq);
        }

        // Export flags as runs (6.5.10): none not exported, then every symbol exported.
        iaex.Encode(mq, 0);
        iaex.Encode(mq, symbols.Length);
        mq.Flush();
        return data.ToArray();
    }

    /// <summary>
    /// An immediate text region (T.88 7.4.3, decoded by 6.4): arithmetic coded, no refinement, symbols placed by their bottom
    /// left corners in strips four rows tall, each strip's instances from left to right, combined by OR.
    /// </summary>
    private static byte[] TextRegionData(Jbig2Page page, Jbig2Placement[] placements, Jbig2Symbol[] symbols, int[] ids)
    {
        const int LogStrips = 2;
        const int Strips = 1 << LogStrips;
        using MemoryStream data = new();
        RegionInformation(data, page.Width, page.Height);

        // SBHUFF 0, SBREFINE 0, LOGSBSTRIPS 2, REFCORNER BOTTOMLEFT (0), not transposed, SBCOMBOP OR, SBDEFPIXEL 0, SBDSOFFSET 0.
        data.WriteByte(0);
        data.WriteByte(LogStrips << 2);
        Span<byte> four = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(four, placements.Length);
        data.Write(four);

        // Each instance by its strip (bottom row over four, rounded down) and then its left edge.
        (long Strip, long Bottom, long Left, int Symbol)[] instances = new (long, long, long, int)[placements.Length];
        for (int k = 0; k < instances.Length; k++)
        {
            Jbig2Placement p = placements[k];
            long bottom = (long)p.Y + symbols[p.Symbol].Height - 1;
            instances[k] = ((bottom - (bottom < 0 ? Strips - 1 : 0)) / Strips, bottom, p.X, p.Symbol);
        }

        Array.Sort(instances, static (a, b) => a.Strip != b.Strip ? a.Strip.CompareTo(b.Strip) : a.Left != b.Left ? a.Left.CompareTo(b.Left) : a.Bottom.CompareTo(b.Bottom));
        MqEncoder mq = new(data);
        Jbig2IntegerEncoder iadt = new();
        Jbig2IntegerEncoder iafs = new();
        Jbig2IntegerEncoder iads = new();
        Jbig2IntegerEncoder iait = new();
        Jbig2SymbolIdEncoder iaid = new(Jbig2Dictionaries.CeilLog2(symbols.Length));

        // STRIPT starts at 0; each strip then moves it by whole strips, and FIRSTS carries from strip to strip.
        iadt.Encode(mq, 0);
        long stripT = 0;
        long firstS = 0;
        int i = 0;
        while (i < instances.Length)
        {
            long strip = instances[i].Strip;
            iadt.Encode(mq, strip - stripT);
            stripT = strip;
            long curS = 0;
            bool first = true;
            for (; i < instances.Length && instances[i].Strip == strip; i++)
            {
                (_, long bottom, long left, int symbol) = instances[i];
                if (first)
                {
                    iafs.Encode(mq, left - firstS);
                    firstS = left;
                    first = false;
                }
                else
                {
                    iads.Encode(mq, left - curS);
                }

                iait.Encode(mq, bottom - (strip * Strips));
                iaid.Encode(mq, ids[symbol]);
                curS = left + symbols[symbol].Width - 1;
            }

            iads.EncodeOob(mq);
        }

        mq.Flush();
        return data.ToArray();
    }
}

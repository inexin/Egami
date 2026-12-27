using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

using Egami.Formats.Ccitt;
using Egami.Formats.Jpeg;
using Egami.Formats.Jpeg2000;
using Egami.Metadata;
using Egami.Ocr;
using Egami.Pixels;
using Egami.Streaming;

namespace Egami.Formats.Extended.DjVu;

/// <summary>
/// Reads DjVu pages, written from the DjVu v3 specification (LizardTech, 2005): the IFF structure, INFO, the DIRM directory
/// with its BZZ-coded file list, INCL'd shared files, JB2 masks with shared dictionaries, MMR masks through Egami's own Group 4
/// decoder, IW44 colour layers, FGbz palettes, JPEG and JPEG 2000 layers through Egami's own decoders, and the composite of
/// them all. A page's layers decode whole and the page is painted a row at a time from them.
/// </summary>
internal sealed partial class DjVuReader : ExtendedReader, IMultiImageReader, IRowSourceReader, INativeScaling
{
    /// <summary>The deepest chain of INCL chunks followed: a shared file may include another.</summary>
    private const int MaxIncludeDepth = 8;

    /// <summary>Gets the largest reduction a page is painted at: IW44 layers rebuild that many lifting steps short.</summary>
    public int MaxNativeScale => 16;

    public override RasterInfo ReadInfo(EgamiInput input, ReaderOptions options)
    {
        DjVuDocument document = Open(input);
        (DjVuComponent component, int index) = Page(document, options);
        PageInfo info = ReadPageInfo(component, document);
        bool color = IsColor(input, component, info, LayerOf(options));
        PixelLayoutInfo layout = color ? Rgb8.Layout : Gray8.Layout;
        return Describe(DjVuFormat.Info, info.Width, info.Height, layout, RasterAccess.Buffered, (long)info.Width * info.Height * (color ? 4 : 2)) with
        {
            ImageCount = document.Pages.Count,
            Orientation = info.Orientation,
            HasMetadata = info.Orientation != ImageOrientation.Normal || HasAnnotations(document, component, info.Chunks, 0),
        };
    }

    public override RowReader Open(EgamiInput input, ReaderOptions options)
    {
        DjVuDocument document = Open(input);
        (DjVuComponent component, int index) = Page(document, options);
        PageInfo info = ReadPageInfo(component, document);
        int scale = options.NativeScale is Func<int, int, int> native ? native(info.Width, info.Height) : 1;
        return OpenPage(input, options, document, component, index, info, scale);
    }

    /// <summary>
    /// Opens a page for the streaming path: with <see cref="ReaderOptions.MinimumSize"/> the page is painted at the largest
    /// power-of-two reduction that keeps it, or a thumbnail the document holds is read instead when it is at least that size.
    /// </summary>
    RowSource IRowSourceReader.Open(EgamiInput input, ReaderOptions options)
    {
        DjVuDocument document = Open(input);
        (DjVuComponent component, int index) = Page(document, options);
        if (options.MinimumSize is Size minimum && options.Region is null && LayerOf(options) == DjVuLayer.Page
            && Thumbnail(input, options, document, index, minimum) is Raster thumbnail)
        {
            return BufferedRowSource.From(thumbnail);
        }

        PageInfo info = ReadPageInfo(component, document);
        int scale = ReadPlan.Create(info.Width, info.Height, options.Region, options.MinimumSize, MaxNativeScale).NativeScale;
        RowReader rows = OpenPage(input, options, document, component, index, info, scale);
        return new ScaledSource(rows, input, info.Width, info.Height, scale, MaxNativeScale);
    }

    public IReadOnlyList<ReaderOptions> Images(EgamiInput input, ReaderOptions options)
    {
        DjVuDocument document = Open(input);
        DjVuReaderOptions djvu = options as DjVuReaderOptions ?? new DjVuReaderOptions
        {
            Recovery = options.Recovery,
            ReadMetadata = options.ReadMetadata,
            ConvertColorTo = options.ConvertColorTo,
            Frames = options.Frames,
            MinimumSize = options.MinimumSize,
            Region = options.Region,
            NativeScale = options.NativeScale,
        };
        return [.. Enumerable.Range(0, document.Pages.Count).Select(i => djvu with { Page = i })];
    }

    private static RowReader OpenPage(EgamiInput input, ReaderOptions options, DjVuDocument document, DjVuComponent component, int index, PageInfo info, int scale)
    {
        bool strict = options.Recovery == RecoveryMode.Strict;
        if (strict && document.Problems.Count > 0)
        {
            throw input.Corrupt(0, document.Problems[0]);
        }

        input.CheckFrameSize(info.Width, info.Height);
        scale = Math.Clamp(scale, 1, 16);
        List<(string Id, string Message)> warnings = [.. document.Problems.Select(p => ("Directory", p))];
        DjVuLayer layer = LayerOf(options);
        bool color = IsColor(input, component, info, layer);
        int channels = color ? 3 : 1;
        DjVuBudget budget = new(input);
        DjVuDetails details = new()
        {
            Page = index,
            PageId = component.Id,
            Version = info.Version,
            Gamma = info.Gamma,
        };

        LayerImage? background = null;
        LayerImage? foreground = null;
        byte[]? mask = null;
        ushort[]? ink = null;
        byte[]? palette = null;
        if (info.Photo)
        {
            background = layer is DjVuLayer.Page or DjVuLayer.Background ? Iw44Layer(component, info, info.Form, scale, true, strict, warnings, budget) : null;
            details.Background = "IW44";
        }
        else
        {
            // The palette first: the mask's blits take its colours as they are drawn. The mask alone needs neither the palette
            // nor the layers, and the background alone no mask.
            ushort[]? blitColors = null;
            int at = info.Chunks.FindIndex(c => c.Id == "FGbz");
            if (at >= 0 && layer is DjVuLayer.Page or DjVuLayer.Foreground && info.Chunks.Exists(c => c.Id is "Sjbz" or "Smmr"))
            {
                palette = Palette(input, component, info.Chunks[at], channels, strict, warnings, budget, out blitColors);
            }

            if (layer != DjVuLayer.Background)
            {
                mask = DecodeMask(input, document, component, info, strict, warnings, blitColors, out string? coding, out ink, budget);
                details.Mask = coding;
            }

            if (layer is DjVuLayer.Page or DjVuLayer.Background)
            {
                (background, details.Background) = Layer(input, options, component, info, "BG", scale, strict, warnings, budget);
            }

            if (layer is DjVuLayer.Page or DjVuLayer.Foreground && mask is not null && palette is null)
            {
                (foreground, details.Foreground) = Layer(input, options, component, info, "FG", scale, strict, warnings, budget);
            }
            else if (palette is not null && mask is not null)
            {
                details.Foreground = "Palette";
            }
        }

        if (color)
        {
            background = background?.ToRgb(budget);
            foreground = foreground?.ToRgb(budget);
        }

        details.Layer = layer;
        DjVuPairs? metadata = null;
        string? xmp = null;
        if (options.ReadMetadata && HasAnnotations(document, component, info.Chunks, 0))
        {
            metadata = new();
            Annotations(document, component, info.Chunks, budget, strict, warnings, metadata, ref xmp, 0, []);
        }

        DjVuCompositor compositor = new(info.Width, info.Height, scale, channels, background, foreground, mask, ink, palette, Gamma(info.Gamma));
        return color
            ? new Rows<Rgb8>(input, options, info, compositor, details, warnings, metadata?.ToList(), xmp)
            : new Rows<Gray8>(input, options, info, compositor, details, warnings, metadata?.ToList(), xmp);
    }

    /// <summary>Gets the layer the options ask for: the page unless DjVu options name another.</summary>
    private static DjVuLayer LayerOf(ReaderOptions options) => (options as DjVuReaderOptions)?.Layer ?? DjVuLayer.Page;

    /// <summary>Reads every page's hidden text, for <see cref="DjVuFormat.ReadText(Stream, EgamiContext?, ReaderOptions?)"/>.</summary>
    internal static IReadOnlyList<OcrResult> ReadText(EgamiInput input, ReaderOptions options)
    {
        DjVuDocument document = Open(input);
        bool strict = options.Recovery == RecoveryMode.Strict;
        if (strict && document.Problems.Count > 0)
        {
            throw input.Corrupt(0, document.Problems[0]);
        }

        // One budget for every page's text, all of it kept; directory entries that lie at the same place share one result.
        DjVuBudget budget = new(input);
        Dictionary<DjVuListing, OcrResult> read = [];
        List<OcrResult> pages = [];
        foreach (DjVuComponent component in document.Pages)
        {
            budget.CancellationToken.ThrowIfCancellationRequested();
            if (!read.TryGetValue(component.Listing, out OcrResult? page))
            {
                PageInfo info = ReadPageInfo(component, document);
                page = PageText(component, info, strict, budget);
                read.Add(component.Listing, page);
            }

            pages.Add(page);
        }

        return pages;
    }

    /// <summary>Reads a page's TXTa or TXTz chunk: the first one; an empty result of the page's size when it has none.</summary>
    private static OcrResult PageText(DjVuComponent component, PageInfo info, bool strict, DjVuBudget budget, ImageOrientation? orientation = null)
    {
        EgamiInput input = budget.Input;
        int at = info.Chunks.FindIndex(c => c.Id is "TXTa" or "TXTz");
        if (at < 0)
        {
            return DjVuText.Parse([], info.Width, info.Height, orientation ?? info.Orientation, out _);
        }

        DjVuChunk chunk = info.Chunks[at];
        byte[] data = Read(component, chunk, budget);
        byte[]? text = data;
        string? problem = null;
        if (chunk.Id == "TXTz")
        {
            // Text past the memory limit fails Bzz's memory check and the budget, not as damage.
            text = Bzz.Decode(data, 0, data.Length, Array.MaxLength, input, out byte[] partial, out problem) ?? partial;
        }

        // Each zone record of 17 bytes becomes a zone and perhaps a word: counted at 8 bytes a byte of text and zones.
        budget.Take(text.Length * 8L);
        OcrResult result = DjVuText.Parse(text, info.Width, info.Height, orientation ?? info.Orientation, out string? zones);

        // What the result keeps: its lines, words and strings. The chunk and the decoded text are done with.
        long kept = 0;
        foreach (OcrLine line in result.Lines)
        {
            foreach (OcrWord word in line.Words)
            {
                kept += 160 + (word.Text.Length * 2L);
            }
        }

        budget.Release((text.Length * 8L) + data.Length);
        budget.Take(kept);
        problem ??= zones;
        if (problem is not null && strict)
        {
            throw input.Corrupt(chunk.Offset, problem);
        }

        return result;
    }

    /// <summary>
    /// Reads the metadata of a page's annotations (ANTa and ANTz chunks, 8.3.4) and of the shared files it includes, the
    /// shared ones first so that the page's own values win.
    /// </summary>
    private static void Annotations(DjVuDocument document, DjVuComponent owner, List<DjVuChunk> chunks, DjVuBudget budget, bool strict, List<(string Id, string Message)> warnings, DjVuPairs metadata, ref string? xmp, int depth, HashSet<string> seen, List<DjVuLink>? links = null, int pageHeight = 0)
    {
        foreach (DjVuChunk chunk in chunks)
        {
            if (chunk.Id != "INCL" || chunk.Length > 4096 || depth >= MaxIncludeDepth)
            {
                continue;
            }

            string id = Encoding.UTF8.GetString(owner.Read(chunk, budget.Input)).TrimEnd('\0', '\n', '\r', ' ');
            if (!seen.Add(id) || document.Find(id) is not DjVuComponent shared)
            {
                continue;
            }

            try
            {
                List<DjVuChunk> sharedChunks = shared.Chunks(out string form);
                if (form == "DJVI")
                {
                    Annotations(document, shared, sharedChunks, budget, strict, warnings, metadata, ref xmp, depth + 1, seen, links, pageHeight);
                }
            }
            catch (InvalidDataException)
            {
                // A damaged shared file's annotations are left out; the mask's dictionary lookup reports it.
            }
        }

        foreach (DjVuChunk chunk in chunks)
        {
            if (chunk.Id is not ("ANTa" or "ANTz"))
            {
                continue;
            }

            budget.CancellationToken.ThrowIfCancellationRequested();
            byte[] data = Read(owner, chunk, budget);
            byte[]? text = data;
            string? problem = null;
            if (chunk.Id == "ANTz")
            {
                // Annotation text is metadata: all of a page's together stays within the metadata limit, as it unpacks too.
                long room = Math.Max(0, budget.Input.Limits.MaxMetadataBytes - budget.AnnotationText);
                text = Bzz.Decode(data, 0, data.Length, Math.Min(room, Array.MaxLength), budget.Input, out byte[] partial, out problem, out long past) ?? partial;
                if (past > 0)
                {
                    budget.Input.CheckMetadataBytes(budget.AnnotationText + past);
                }
            }

            budget.AnnotationText += text.Length;
            budget.Input.CheckMetadataBytes(budget.AnnotationText);

            // The parse holds up to 24 bytes a byte of text; the pairs and links it keeps, up to 8.
            budget.Take(text.Length * 24L);
            if (!DjVuAnnotations.Read(text, metadata, ref xmp, links, pageHeight))
            {
                problem ??= $"The {chunk.Id} annotations are not well formed; what read before the fault is kept.";
            }

            budget.Release(text.Length * 16L);
            budget.Release(data.Length);
            if (problem is not null)
            {
                if (strict)
                {
                    throw budget.Input.Corrupt(chunk.Offset, problem);
                }

                warnings.Add(("AnnotationsDamaged", problem));
            }
        }
    }

    /// <summary>
    /// Returns whether a page, or a shared file it includes, has annotations. The answer is kept on the component, so the pages
    /// of a document that share one file look into it once, and nothing is allocated for a page without annotations.
    /// </summary>
    private static bool HasAnnotations(DjVuDocument document, DjVuComponent owner, List<DjVuChunk> chunks, int depth)
    {
        if (owner.Annotated != 0)
        {
            return owner.Annotated == 2;
        }

        bool found = chunks.Exists(static c => c.Id is "ANTa" or "ANTz");
        for (int i = 0; !found && i < chunks.Count; i++)
        {
            if (chunks[i].Id != "INCL" || depth >= MaxIncludeDepth)
            {
                continue;
            }

            try
            {
                if (Included(document, owner, chunks[i]) is DjVuComponent shared && shared != owner)
                {
                    List<DjVuChunk> sharedChunks = shared.Chunks(out string form);
                    found = form == "DJVI" && HasAnnotations(document, shared, sharedChunks, depth + 1);
                }
            }
            catch (InvalidDataException)
            {
            }
        }

        owner.Annotated = found ? 2 : 1;
        return found;
    }

    /// <summary>Returns the component an INCL chunk names, or null; reads the name on the stack.</summary>
    private static DjVuComponent? Included(DjVuDocument document, DjVuComponent owner, DjVuChunk chunk)
    {
        if (chunk.Length > 4096)
        {
            return null;
        }

        Span<byte> bytes = stackalloc byte[chunk.Length];
        if (!owner.Bytes.TryRead(chunk.Offset, bytes))
        {
            return null;
        }

        Span<char> chars = stackalloc char[chunk.Length];
        int count = Encoding.UTF8.GetChars(bytes, chars);
        return document.Find(chars[..count].TrimEnd("\0\n\r "));
    }

    private static DjVuDocument Open(EgamiInput input, bool book = false)
    {
        try
        {
            return DjVuDocument.Open(input, book);
        }
        catch (InvalidDataException e)
        {
            throw input.Corrupt(0, e.Message);
        }
    }

    private static (DjVuComponent Page, int Index) Page(DjVuDocument document, ReaderOptions options)
    {
        int index = (options as DjVuReaderOptions)?.Page ?? 0;
        if (document.Pages.Count == 0)
        {
            throw new UnsupportedFormatException("The DjVu document has no page.");
        }

        return index < document.Pages.Count ? (document.Pages[index], index)
            : throw new ArgumentOutOfRangeException(nameof(options), $"Page {index} was asked for; the DjVu document has {document.Pages.Count}.");
    }

    /// <summary>Reads a page's INFO chunk (8.3.11), which must come first; a PM44 or BM44 photo takes its size from its first IW44 chunk.</summary>
    private static PageInfo ReadPageInfo(DjVuComponent page, DjVuDocument document)
    {
        if (page.Bytes.Length == 0)
        {
            string missing = string.Join(", ", document.Missing);
            if (!document.FromFile)
            {
                throw new UnsupportedFormatException($"The DjVu document is indirect: its pages are files beside it ({missing}), which a stream cannot reach. Load the document from its path, with the files in the same folder.");
            }

            throw new FileNotFoundException($"The indirect DjVu document's pages are files beside it, and these could not be read: {missing}.", page.Id);
        }

        List<DjVuChunk> chunks;
        string form;
        try
        {
            chunks = page.Chunks(out form);
        }
        catch (InvalidDataException e)
        {
            throw new CorruptDataException(DjVuFormat.Info.Name, page.Offset, e.Message);
        }

        if (form is "PM44" or "BM44")
        {
            DjVuChunk? first = chunks.Count > 0 && chunks[0].Id == form ? chunks[0] : null;
            Span<byte> header = stackalloc byte[9];
            if (first is not DjVuChunk iw44 || iw44.Length < 9 || !page.Bytes.TryRead(iw44.Offset, header)
                || !Iw44Image.TryReadHeader(header, out _, out int photoWidth, out int photoHeight))
            {
                throw new CorruptDataException(DjVuFormat.Info.Name, page.Offset, $"The FORM:{form} photo does not start with an IW44 chunk.");
            }

            return new PageInfo { Width = photoWidth, Height = photoHeight, Dpi = 300, Gamma = 2.2, Orientation = ImageOrientation.Normal, Form = form, Photo = true, Chunks = chunks };
        }

        if (form != "DJVU")
        {
            throw new CorruptDataException(DjVuFormat.Info.Name, page.Offset, $"Page {page.Id} is a FORM:{form}, not a FORM:DJVU.");
        }

        DjVuChunk? info = chunks.Count > 0 && chunks[0].Id == "INFO" ? chunks[0] : null;
        if (info is not DjVuChunk chunk || chunk.Length < 4)
        {
            throw new CorruptDataException(DjVuFormat.Info.Name, page.Offset, "The DjVu page has no INFO chunk first.");
        }

        Span<byte> data = stackalloc byte[10];
        data.Clear();
        if (!page.Bytes.TryRead(chunk.Offset, data[..Math.Min(10, chunk.Length)]))
        {
            throw new CorruptDataException(DjVuFormat.Info.Name, chunk.Offset, "The INFO chunk is cut short.");
        }

        int width = BinaryPrimitives.ReadUInt16BigEndian(data);
        int height = BinaryPrimitives.ReadUInt16BigEndian(data[2..]);
        if (width == 0 || height == 0)
        {
            throw new CorruptDataException(DjVuFormat.Info.Name, chunk.Offset, $"The DjVu page is {width} by {height} pixels.");
        }

        int length = chunk.Length;
        int version = length > 4 ? data[4] : 0;
        int dpi = length > 7 ? BinaryPrimitives.ReadUInt16LittleEndian(data[6..]) : 0;
        int gamma = length > 8 ? data[8] : 22;
        int flags = length > 9 ? data[9] : 1;
        return new PageInfo
        {
            Width = width,
            Height = height,
            Version = version,
            Dpi = dpi is >= 25 and <= 6000 ? dpi : 300,
            Gamma = gamma is >= 3 and <= 50 ? gamma / 10.0 : 2.2,

            // The INFO flags' rotation (8.3.11): 6 is a quarter turn anticlockwise, 2 a half turn, 5 a quarter turn clockwise.
            Orientation = (flags & 7) switch
            {
                6 => ImageOrientation.Rotate270,
                2 => ImageOrientation.Rotate180,
                5 => ImageOrientation.Rotate90,
                _ => ImageOrientation.Normal,
            },
            Form = form,
            Chunks = chunks,
        };
    }

    /// <summary>
    /// Returns whether the page paints in colour: its background, or (where it has a mask) its foreground or palette, has more
    /// than one channel. Otherwise every layer is gray or bilevel and the page loads as gray.
    /// </summary>
    private static bool IsColor(EgamiInput input, DjVuComponent page, PageInfo info, DjVuLayer layer)
    {
        if (layer == DjVuLayer.Mask)
        {
            return false;
        }

        if (info.Photo)
        {
            return layer != DjVuLayer.Foreground && LayerColor(input, page, info.Chunks[0]) == true;
        }

        bool masked = info.Chunks.Exists(c => c.Id is "Sjbz" or "Smmr");
        bool palette = info.Chunks.Exists(c => c.Id == "FGbz");
        foreach (DjVuChunk chunk in info.Chunks)
        {
            bool background = layer != DjVuLayer.Foreground && chunk.Id is "BG44" or "BGjp" or "BG2k";
            bool foreground = layer != DjVuLayer.Background && masked && (palette ? chunk.Id == "FGbz" : chunk.Id is "FG44" or "FGjp" or "FG2k");
            if ((background || foreground) && LayerColor(input, page, chunk) == true)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Returns whether a layer chunk is in colour, from its header alone; null when it cannot say.</summary>
    private static bool? LayerColor(EgamiInput input, DjVuComponent page, DjVuChunk chunk)
    {
        if (chunk.Id is "BG44" or "FG44" or "PM44" or "BM44")
        {
            Span<byte> header = stackalloc byte[9];
            if (chunk.Length < 9 || !page.Bytes.TryRead(chunk.Offset, header))
            {
                return null;
            }

            // Only the first chunk of a layer has a header.
            return header[0] == 0 ? (header[2] & 0x80) == 0 : null;
        }

        if (chunk.Id == "FGbz")
        {
            if (chunk.Length < 3 || chunk.Length > 3 + (3 * 65535) + 3 + (1 << 26))
            {
                return null;
            }

            byte[] data = page.Read(chunk, input);
            int count = Math.Min(BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(1)), (data.Length - 3) / 3);
            for (int i = 0; i < count; i++)
            {
                int at = 3 + (3 * i);
                if (data[at] != data[at + 1] || data[at] != data[at + 2])
                {
                    return true;
                }
            }

            return false;
        }

        FormatInfo format = chunk.Id.EndsWith("jp", StringComparison.Ordinal) ? JpegFormat.Info : Jpeg2000Format.Info;
        try
        {
            return Raster.Probe(page.Read(chunk, input), format, input.Context).Layout.ChannelCount > 2;
        }
        catch (Exception e) when (e is CorruptDataException or UnsupportedFormatException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>Returns the page's gamma correction (ddjvu's, found as a black box): v' = 255 (v / 255)^(gamma / 2.2); none at 2.2.</summary>
    internal static byte[]? Gamma(double gamma)
    {
        if (Math.Abs(gamma - 2.2) < 1e-9)
        {
            return null;
        }

        byte[] table = new byte[256];
        for (int v = 0; v < 256; v++)
        {
            table[v] = (byte)Math.Round(255 * Math.Pow(v / 255.0, gamma / 2.2), MidpointRounding.AwayFromZero);
        }

        return table;
    }

    /// <summary>
    /// Decodes the page's background or foreground layer (<paramref name="prefix"/> "BG" or "FG"): IW44 chunks, a JPEG or a
    /// JPEG 2000 codestream. Returns null, with how it was coded, for a page without one.
    /// </summary>
    private static (LayerImage? Layer, string? Coding) Layer(EgamiInput input, ReaderOptions options, DjVuComponent page, PageInfo info, string prefix, int scale, bool strict, List<(string Id, string Message)> warnings, DjVuBudget budget)
    {
        foreach (DjVuChunk chunk in info.Chunks)
        {
            if (!chunk.Id.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            switch (chunk.Id[2..])
            {
                case "44":
                    return (Iw44Layer(page, info, chunk.Id, scale, false, strict, warnings, budget), "IW44");
                case "jp":
                    return (CodestreamLayer(input, options, page, info, chunk, JpegFormat.Info, strict, warnings, budget), "JPEG");
                case "2k":
                    return (CodestreamLayer(input, options, page, info, chunk, Jpeg2000Format.Info, strict, warnings, budget), "JPEG 2000");
            }
        }

        return (null, null);
    }

    /// <summary>Decodes a layer's IW44 chunks, in order, and rebuilds it at the coarsest scale the page's reduction allows.</summary>
    private static LayerImage? Iw44Layer(DjVuComponent page, PageInfo info, string id, int scale, bool photo, bool strict, List<(string Id, string Message)> warnings, DjVuBudget budget)
    {
        Iw44Image image = new(budget);
        foreach (DjVuChunk chunk in info.Chunks)
        {
            if (chunk.Id != id)
            {
                continue;
            }

            byte[] data = Read(page, chunk, budget);
            bool more = image.Add(data, 0, data.Length);
            budget.Release(data.Length);
            if (!more)
            {
                break;
            }
        }

        if (image.Problem is string problem)
        {
            if (strict)
            {
                throw budget.Input.Corrupt(page.Offset, problem);
            }

            warnings.Add(("LayerDamaged", problem + (image.Started ? " The layer keeps what decoded." : " The layer is left out.")));
        }

        if (!image.Started)
        {
            return null;
        }

        int unit = photo ? 1 : Subsampling(info, image.Width, image.Height, id, strict, warnings, budget.Input);
        int rebuild = 1;
        while (rebuild < 32 && unit * rebuild * 2 <= scale)
        {
            rebuild *= 2;
        }

        byte[] pixels = image.Render(rebuild, out int width, out int height);
        image.Release();
        return new LayerImage(pixels, width, height, image.Color ? 3 : 1, unit * rebuild);
    }

    /// <summary>Decodes a BGjp, FGjp, BG2k or FG2k chunk with Egami's own JPEG or JPEG 2000 decoder.</summary>
    private static LayerImage? CodestreamLayer(EgamiInput input, ReaderOptions options, DjVuComponent page, PageInfo info, DjVuChunk chunk, FormatInfo format, bool strict, List<(string Id, string Message)> warnings, DjVuBudget budget)
    {
        byte[] data = Read(page, chunk, budget);
        ReaderOptions read = new() { Recovery = options.Recovery, ReadMetadata = false };
        try
        {
            RasterInfo probe = Raster.Probe(data, format, input.Context, read);
            bool gray = probe.Layout.ChannelCount <= 2;
            int channels = gray ? 1 : 3;
            long bytes = (long)probe.Width * probe.Height * channels;
            budget.Take(bytes * 2);
            byte[] pixels = new byte[bytes];
            if (gray)
            {
                using Raster<Gray8> raster = Raster.Load<Gray8>(new MemoryStream(data, false), format, input.Context, read);
                Flip(raster, pixels, channels);
            }
            else
            {
                using Raster<Rgb8> raster = Raster.Load<Rgb8>(new MemoryStream(data, false), format, input.Context, read);
                Flip(raster, pixels, channels);
            }

            budget.Release(bytes + data.Length);
            int unit = Subsampling(info, probe.Width, probe.Height, chunk.Id, strict, warnings, input);
            return new LayerImage(pixels, probe.Width, probe.Height, channels, unit);
        }
        catch (Exception e) when (!strict && e is CorruptDataException or UnsupportedFormatException or InvalidDataException)
        {
            warnings.Add(("LayerDamaged", $"The {chunk.Id} layer does not decode ({e.Message}). The layer is left out."));
            return null;
        }
    }

    /// <summary>Copies a decoded layer's rows into bytes, bottom row first.</summary>
    private static void Flip<TPixel>(Raster<TPixel> raster, byte[] pixels, int channels)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        int length = raster.Width * channels;
        for (int y = 0; y < raster.Height; y++)
        {
            MemoryMarshal.AsBytes(raster.Row(y)).CopyTo(pixels.AsSpan((raster.Height - 1 - y) * length, length));
        }
    }

    /// <summary>
    /// Returns a layer's subsampling: the factor from 1 to 12 whose quotient of the page's size, rounded up, is the layer's
    /// size (7.1.3). A layer of another size is stretched over the page by the nearest factor.
    /// </summary>
    private static int Subsampling(PageInfo info, int width, int height, string id, bool strict, List<(string Id, string Message)> warnings, EgamiInput input)
    {
        for (int k = 1; k <= 12; k++)
        {
            if ((info.Width + k - 1) / k == width && (info.Height + k - 1) / k == height)
            {
                return k;
            }
        }

        string problem = $"The {id} layer is {width} by {height} pixels, which no subsampling of the {info.Width} by {info.Height} page gives.";
        if (strict)
        {
            throw input.Corrupt(0, problem);
        }

        int factor = Math.Clamp((int)Math.Round((double)info.Width / width), 1, 12);
        warnings.Add(("LayerSize", problem + $" It is drawn as if subsampled by {factor}."));
        return factor;
    }

    /// <summary>
    /// Reads an FGbz chunk (8.3.10): a version byte (high bit: blit colours follow), a palette of BGR entries, then the number
    /// of blits and each one's entry, BZZ-coded. Returns the palette in the page's channels, and each blit's entry plus 1.
    /// </summary>
    private static byte[]? Palette(EgamiInput input, DjVuComponent page, DjVuChunk chunk, int channels, bool strict, List<(string Id, string Message)> warnings, DjVuBudget budget, out ushort[]? blitColors)
    {
        blitColors = null;
        byte[] data = Read(page, chunk, budget);
        int count = data.Length >= 3 ? BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(1)) : 0;
        if (count == 0 || data.Length < 3 + (3 * count))
        {
            string problem = "The FGbz palette is empty or cut short.";
            if (strict)
            {
                throw input.Corrupt(chunk.Offset, problem);
            }

            warnings.Add(("LayerDamaged", problem + " The foreground is drawn black."));
            return null;
        }

        byte[] palette = new byte[count * channels];
        for (int i = 0; i < count; i++)
        {
            int at = 3 + (3 * i);
            if (channels == 1)
            {
                palette[i] = data[at];
            }
            else
            {
                palette[3 * i] = data[at + 2];
                palette[(3 * i) + 1] = data[at + 1];
                palette[(3 * i) + 2] = data[at];
            }
        }

        int end = 3 + (3 * count);
        if ((data[0] & 0x80) == 0 || data.Length < end + 3)
        {
            // Without blit colours every shape takes the first entry.
            budget.Release(data.Length);
            return palette;
        }

        int blits = (data[end] << 16) | (data[end + 1] << 8) | data[end + 2];
        budget.Take(blits * 4L);
        byte[]? indices = Bzz.Decode(data, end + 3, data.Length - end - 3, blits * 2L, input, out byte[] partial, out string? damage);
        indices ??= partial;
        if (damage is not null || indices.Length < blits * 2)
        {
            string problem = $"The FGbz blit colours are damaged: {damage ?? "they end early"}.";
            if (strict)
            {
                throw input.Corrupt(chunk.Offset, problem);
            }

            warnings.Add(("LayerDamaged", problem + " Shapes without one take the palette's first colour."));
        }

        blitColors = new ushort[blits];
        for (int i = 0; i < blits; i++)
        {
            int entry = (2 * i) + 1 < indices.Length ? BinaryPrimitives.ReadUInt16BigEndian(indices.AsSpan(2 * i)) : 0;
            blitColors[i] = (ushort)((entry < count ? entry : 0) + 1);
        }

        budget.Release((blits * 2L) + data.Length);
        return palette;
    }

    /// <summary>
    /// Reads the thumbnail of a page from the document's FORM:THUM files, when one is there and at least
    /// <paramref name="minimum"/>; otherwise null.
    /// </summary>
    private static Raster? Thumbnail(EgamiInput input, ReaderOptions options, DjVuDocument document, int index, Size minimum)
    {
        foreach ((DjVuComponent file, int firstPage) in document.Thumbnails)
        {
            if (index < firstPage)
            {
                continue;
            }

            List<DjVuChunk> thumbnails;
            try
            {
                thumbnails = file.Chunks(out string form).FindAll(c => c.Id == "TH44");
                if (form != "THUM")
                {
                    continue;
                }
            }
            catch (InvalidDataException)
            {
                continue;
            }

            if (index - firstPage >= thumbnails.Count)
            {
                continue;
            }

            DjVuChunk chunk = thumbnails[index - firstPage];
            Span<byte> header = stackalloc byte[9];
            if (chunk.Length < 9 || !file.Bytes.TryRead(chunk.Offset, header) || !Iw44Image.TryReadHeader(header, out bool color, out int width, out int height)
                || width < minimum.Width || height < minimum.Height)
            {
                return null;
            }

            DjVuBudget budget = new(input);
            Iw44Image image = new(budget);
            byte[] data = Read(file, chunk, budget);
            if (!image.Add(data, 0, data.Length) && (!image.Started || options.Recovery == RecoveryMode.Strict))
            {
                return null;
            }

            byte[] pixels = image.Render(1, out width, out height);
            Raster raster = color ? Fill<Rgb8>(input, pixels, width, height, 3) : Fill<Gray8>(input, pixels, width, height, 1);
            raster.Metadata.FormatDetails = new DjVuDetails { Page = index, PageId = document.Pages[index].Id, Thumbnail = true, Background = "IW44" };
            return raster;
        }

        return null;
    }

    private static Raster<TPixel> Fill<TPixel>(EgamiInput input, byte[] pixels, int width, int height, int channels)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        Raster<TPixel> raster = input.CreateRaster<TPixel>(width, height);
        int length = width * channels;
        for (int y = 0; y < height; y++)
        {
            pixels.AsSpan((height - 1 - y) * length, length).CopyTo(MemoryMarshal.AsBytes(raster.Row(y)));
        }

        return raster;
    }

    /// <summary>
    /// Decodes the page's mask (1 for black) from Sjbz or Smmr; null for a page without one. With an FGbz palette's blit colours,
    /// <paramref name="ink"/> gets each black pixel's colour.
    /// </summary>
    private static byte[]? DecodeMask(EgamiInput input, DjVuDocument document, DjVuComponent page, PageInfo info, bool strict, List<(string Id, string Message)> warnings, ushort[]? blitColors, out string? coding, out ushort[]? ink, DjVuBudget budget)
    {
        coding = null;
        ink = null;
        List<DjVuChunk> chunks = info.Chunks;
        DjVuChunk? jb2 = null, mmr = null;
        foreach (DjVuChunk chunk in chunks)
        {
            if (chunk.Id == "Sjbz")
            {
                jb2 ??= chunk;
            }
            else if (chunk.Id == "Smmr")
            {
                mmr ??= chunk;
            }
        }

        if (jb2 is DjVuChunk sjbz)
        {
            coding = "JB2";
            byte[] data = Read(page, sjbz, budget);
            Jb2Decoder decoder = Jb2Decoder.Decode(data, 0, data.Length, false, required => Dictionary(budget, document, page, chunks, required, strict, warnings), budget, blitColors);
            Damage(input, strict, warnings, decoder.Problem, sjbz.Offset);
            if (decoder.Width == info.Width && decoder.Height == info.Height)
            {
                ink = decoder.Ink;
            }

            return Fit(decoder.Page, decoder.Width, decoder.Height, info, strict, warnings, budget);
        }

        if (mmr is DjVuChunk smmr)
        {
            coding = "MMR";
            byte[] data = Read(page, smmr, budget);
            return Mmr(data, info, strict, warnings, budget, smmr.Offset);
        }

        return null;
    }

    /// <summary>Reads a chunk's bytes, counted in the page's budget.</summary>
    private static byte[] Read(DjVuComponent component, DjVuChunk chunk, DjVuBudget budget)
    {
        budget.Take(chunk.Length);
        return component.Read(chunk, budget.Input);
    }

    /// <summary>Notes a damaged stream: throws when strict, otherwise warns.</summary>
    private static void Damage(EgamiInput input, bool strict, List<(string Id, string Message)> warnings, string? problem, long offset)
    {
        if (problem is null)
        {
            return;
        }

        if (strict)
        {
            throw input.Corrupt(offset, problem);
        }

        warnings.Add(("MaskDamaged", problem + " The page keeps what decoded."));
    }

    /// <summary>Returns the mask at the INFO chunk's size: JB2 says its own size, which should match.</summary>
    private static byte[] Fit(byte[]? mask, int width, int height, PageInfo info, bool strict, List<(string Id, string Message)> warnings, DjVuBudget budget)
    {
        EgamiInput input = budget.Input;
        if (mask is not null && width == info.Width && height == info.Height)
        {
            return mask;
        }

        string problem = $"The mask is {width} by {height} pixels and the page {info.Width} by {info.Height}.";
        if (strict)
        {
            throw input.Corrupt(0, problem);
        }

        warnings.Add(("MaskSize", problem + " The mask is drawn at the page's top left."));
        budget.Take((long)info.Width * info.Height);
        byte[] page = new byte[(long)info.Width * info.Height];
        if (mask is not null)
        {
            int columns = Math.Min(width, info.Width);
            for (int y = 0; y < Math.Min(height, info.Height); y++)
            {
                Array.Copy(mask, (long)y * width, page, (long)y * info.Width, columns);
            }
        }

        return page;
    }

    /// <summary>
    /// Decodes an Smmr chunk (8.3.15): "MMR", a flags byte (bit 0 reverse video, bit 1 striped), width and height, then Group 4
    /// data, whole or in stripes of a row count each with its byte count.
    /// </summary>
    private static byte[] Mmr(byte[] data, PageInfo info, bool strict, List<(string Id, string Message)> warnings, DjVuBudget budget, long offset)
    {
        EgamiInput input = budget.Input;
        if (data.Length < 8 || !data.AsSpan(0, 3).SequenceEqual("MMR"u8))
        {
            throw input.Corrupt(offset, "The Smmr chunk does not start with MMR.");
        }

        bool inverted = (data[3] & 1) != 0;
        bool striped = (data[3] & 2) != 0;
        int width = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(4));
        int height = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(6));
        if (width == 0 || height == 0)
        {
            throw input.Corrupt(offset, $"The MMR mask is {width} by {height} pixels.");
        }

        input.CheckFrameSize(width, height);
        budget.Take((long)width * height);
        byte[] mask = new byte[(long)width * height];
        int rowBytes = (width + 7) / 8;
        int at = 8;
        int rows = height;
        int stripeRows = height;
        if (striped)
        {
            if (data.Length < 10)
            {
                throw input.Corrupt(offset, "The striped MMR mask has no stripe height.");
            }

            stripeRows = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(8));
            at = 10;
            if (stripeRows == 0)
            {
                throw input.Corrupt(offset, "The striped MMR mask has stripes of 0 rows.");
            }
        }

        for (int y = 0; y < rows; y += stripeRows)
        {
            int count = Math.Min(stripeRows, rows - y);
            ReadOnlySpan<byte> stripe;
            if (striped)
            {
                if (at + 4 > data.Length)
                {
                    Damage(input, strict, warnings, $"The MMR mask ends after {y} of {rows} rows.", offset);
                    break;
                }

                uint length = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at));
                at += 4;
                int take = (int)Math.Min(length, (uint)(data.Length - at));
                stripe = data.AsSpan(at, take);
                at += take;
            }
            else
            {
                stripe = data.AsSpan(at);
            }

            // The stripe's packed rows are held while they are spread into the mask.
            byte[] packed;
            budget.Take((long)count * rowBytes);
            try
            {
                packed = CcittFax.DecodeRows(stripe, new CcittFaxParameters { K = -1, Columns = width, Rows = count, EndOfBlock = true }, input.Limits, out _, out List<(string Id, string Message)> notes);
                foreach ((string id, string message) in notes)
                {
                    if (strict)
                    {
                        throw input.Corrupt(offset, message);
                    }

                    warnings.Add(("MaskDamaged", message));
                }
            }
            catch (InvalidDataException e)
            {
                Damage(input, strict, warnings, e.Message, offset);
                break;
            }

            for (int r = 0; r < count; r++)
            {
                ReadOnlySpan<byte> source = packed.AsSpan(r * rowBytes, rowBytes);
                Span<byte> target = mask.AsSpan((int)((long)(y + r) * width), width);
                for (int x = 0; x < width; x++)
                {
                    target[x] = (byte)(((source[x >> 3] >> (7 - (x & 7))) & 1) ^ (inverted ? 1 : 0));
                }
            }

            budget.Release((long)count * rowBytes);
        }

        return Fit(mask, width, height, info, strict, warnings, budget);
    }

    /// <summary>
    /// Finds the shared dictionary a page's JB2 data asks for: a Djbz chunk in the page itself, or in a FORM:DJVI it includes
    /// (followed through INCL chunks up to <see cref="MaxIncludeDepth"/> deep).
    /// </summary>
    private static IReadOnlyList<Jb2Shape>? Dictionary(DjVuBudget budget, DjVuDocument document, DjVuComponent owner, List<DjVuChunk> chunks, int required, bool strict, List<(string Id, string Message)> warnings)
    {
        return FindDictionary(budget, document, owner, chunks, strict, warnings, 0, []);
    }

    private static IReadOnlyList<Jb2Shape>? FindDictionary(DjVuBudget budget, DjVuDocument document, DjVuComponent owner, List<DjVuChunk> chunks, bool strict, List<(string Id, string Message)> warnings, int depth, HashSet<string> seen, DictionaryCache? cache = null)
    {
        foreach (DjVuChunk chunk in chunks)
        {
            if (chunk.Id == "Djbz")
            {
                if (cache is not null && ReferenceEquals(cache.Owner, owner) && cache.Offset == chunk.Offset)
                {
                    return cache.Shapes;
                }

                byte[] data = Read(owner, chunk, budget);

                // A dictionary may itself ask for one: the next found through this file's own includes. Its shapes count in
                // the page's budget, as the page's library holds them.
                Jb2Decoder decoder = Jb2Decoder.Decode(data, 0, data.Length, true, _ => FindIncluded(budget, document, owner, chunks, strict, warnings, depth, seen), budget);
                Damage(budget.Input, strict, warnings, decoder.Problem, chunk.Offset);
                if (cache is not null)
                {
                    (cache.Owner, cache.Offset, cache.Shapes, cache.Public) = (owner, chunk.Offset, decoder.Library, null);
                }

                return decoder.Library;
            }
        }

        return FindIncluded(budget, document, owner, chunks, strict, warnings, depth, seen, cache);
    }

    private static IReadOnlyList<Jb2Shape>? FindIncluded(DjVuBudget budget, DjVuDocument document, DjVuComponent owner, List<DjVuChunk> chunks, bool strict, List<(string Id, string Message)> warnings, int depth, HashSet<string> seen, DictionaryCache? cache = null)
    {
        foreach (DjVuChunk chunk in chunks)
        {
            if (chunk.Id != "INCL" || chunk.Length > 4096)
            {
                continue;
            }

            string id = Encoding.UTF8.GetString(owner.Read(chunk, budget.Input)).TrimEnd('\0', '\n', '\r', ' ');
            if (depth >= MaxIncludeDepth)
            {
                throw new InvalidDataException($"The INCL chunks nest more than {MaxIncludeDepth} deep.");
            }

            // A file looked at already had no dictionary, or is still being looked through: two files may include one shared
            // file, and files that include each other end here too.
            if (!seen.Add(id))
            {
                continue;
            }

            DjVuComponent? shared = document.Find(id);
            if (shared is null)
            {
                warnings.Add(("IncludeMissing", $"The shared file {id} the page includes is not in the document."));
                continue;
            }

            List<DjVuChunk> sharedChunks = shared.Chunks(out string form);
            if (form != "DJVI")
            {
                continue;
            }

            IReadOnlyList<Jb2Shape>? found = FindDictionary(budget, document, shared, sharedChunks, strict, warnings, depth + 1, seen, cache);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private sealed class PageInfo
    {
        public int Width { get; init; }

        public int Height { get; init; }

        public int Version { get; init; }

        public int Dpi { get; init; }

        public double Gamma { get; init; }

        public ImageOrientation Orientation { get; init; }

        /// <summary>Gets the page's FORM: DJVU, or PM44 or BM44 for a photo.</summary>
        public string Form { get; init; } = "DJVU";

        /// <summary>Gets whether the page is a FORM:PM44 or FORM:BM44 photo, an IW44 image on its own.</summary>
        public bool Photo { get; init; }

        public List<DjVuChunk> Chunks { get; init; } = [];
    }

    /// <summary>Serves a page's rows as the compositor paints them.</summary>
    private sealed class Rows<TPixel> : ExtendedRows<TPixel, TPixel>
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        private readonly DjVuCompositor _compositor;

        public Rows(EgamiInput input, ReaderOptions options, PageInfo info, DjVuCompositor compositor, DjVuDetails details, List<(string Id, string Message)> warnings, List<KeyValuePair<string, string>>? metadata, string? xmp)
            : base(input, options, DjVuFormat.Info, "DjVu", compositor.Width, compositor.Height)
        {
            _compositor = compositor;
            Metadata.FormatDetails = details;
            if (metadata is not null)
            {
                foreach ((string key, string value) in metadata)
                {
                    Metadata.Text.Add(new TextEntry(key, value));
                }
            }

            if (xmp is not null)
            {
                Metadata.Xmp = Encoding.UTF8.GetBytes(xmp);
            }

            Metadata.Resolution = new Resolution(info.Dpi, info.Dpi, ResolutionUnit.PerInch);
            if (info.Orientation != ImageOrientation.Normal)
            {
                Metadata.Exif = new ExifData { Orientation = info.Orientation };
            }

            foreach ((string id, string message) in warnings)
            {
                Warn(id, message);
            }
        }

        protected override bool DecodeRow(int y, Span<TPixel> row)
        {
            _compositor.Row(y, MemoryMarshal.AsBytes(row));
            return true;
        }
    }

    /// <summary>A page's rows for the streaming path, painted at a reduction it reports as its native scale.</summary>
    private sealed class ScaledSource(RowReader reader, EgamiInput input, int storedWidth, int storedHeight, int scale, int maxScale) : RowSource
    {
        public override int StoredWidth => storedWidth;

        public override int StoredHeight => storedHeight;

        public override int NativeScale => scale;

        public override int MaxNativeScale => maxScale;

        public override PixelLayoutInfo Layout => reader.Layout;

        public override RasterMetadata Metadata => reader.Metadata;

        public override int? FrameCount => reader.FrameCount;

        public override RasterAccess Access => reader.Access;

        public override long WorkingBytes => reader.WorkingBytes;

        public override TResult WithNaturalType<TResult>(INaturalTypeVisitor<TResult> visitor) => reader.WithNaturalType(visitor);

        public override FrameMetadata? NextFrame() => reader.NextFrame();

        public override void EndFrame() => reader.EndFrame();

        public override void ReadRow<TPixel>(int y, int x, Span<TPixel> destination) => reader.ReadRow(y, x, destination);

        protected override void Dispose(bool disposing)
        {
            reader.Dispose();
            input.Dispose();
        }
    }
}

using System.Buffers.Binary;
using System.Text;

using Egami.Formats.Ccitt;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Formats.Extended.DjVu;

/// <summary>
/// Reads DjVu pages, written from the DjVu v3 specification (LizardTech, 2005): the IFF structure, INFO, the DIRM directory
/// with its BZZ-coded file list, INCL'd shared files, JB2 masks with shared dictionaries, and MMR masks through Egami's own
/// Group 4 decoder. A page decodes whole, so the image is buffered.
/// </summary>
internal sealed class DjVuReader : ExtendedReader, IMultiImageReader
{
    /// <summary>The deepest chain of INCL chunks followed: a shared file may include another.</summary>
    private const int MaxIncludeDepth = 8;

    public override RasterInfo ReadInfo(EgamiInput input, ReaderOptions options)
    {
        DjVuDocument document = Open(input);
        (DjVuComponent component, int index) = Page(document, options);
        PageInfo info = ReadPageInfo(component, document);
        return Describe(DjVuFormat.Info, info.Width, info.Height, Gray8.Layout, RasterAccess.Buffered, (long)info.Width * info.Height * 2) with
        {
            ImageCount = document.Pages.Count,
            Orientation = info.Orientation,
            HasMetadata = info.Orientation != ImageOrientation.Normal,
        };
    }

    public override RowReader Open(EgamiInput input, ReaderOptions options)
    {
        DjVuDocument document = Open(input);
        (DjVuComponent component, int index) = Page(document, options);
        bool strict = options.Recovery == RecoveryMode.Strict;
        if (strict && document.Problems.Count > 0)
        {
            throw input.Corrupt(0, document.Problems[0]);
        }

        PageInfo info = ReadPageInfo(component, document);
        input.CheckFrameSize(info.Width, info.Height);
        List<(string Id, string Message)> warnings = [.. document.Problems.Select(p => ("Directory", p))];
        byte[] mask = DecodeMask(input, document, component, info, strict, warnings, out string? coding);
        DjVuDetails details = new()
        {
            Page = index,
            PageId = component.Id,
            Version = info.Version,
            Gamma = info.Gamma,
            Mask = coding,
        };
        return new Rows(input, options, info, mask, details, warnings);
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
        };
        return [.. Enumerable.Range(0, document.Pages.Count).Select(i => djvu with { Page = i })];
    }

    private static DjVuDocument Open(EgamiInput input)
    {
        try
        {
            return DjVuDocument.Open(input);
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

    /// <summary>Reads a page's INFO chunk (8.3.11), which must come first.</summary>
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
            Chunks = chunks,
        };
    }

    /// <summary>Decodes the page's mask (1 for black) from Sjbz or Smmr; a page without one is white.</summary>
    private static byte[] DecodeMask(EgamiInput input, DjVuDocument document, DjVuComponent page, PageInfo info, bool strict, List<(string Id, string Message)> warnings, out string? coding)
    {
        coding = null;
        List<DjVuChunk> chunks = info.Chunks;
        bool color = chunks.Exists(c => c.Id is "BG44" or "FG44" or "BGjp" or "FGjp" or "BG2k" or "FG2k" or "FGbz");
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

        if (color && (strict || (jb2 is null && mmr is null)))
        {
            throw new UnsupportedFormatException("The DjVu page has colour layers (IW44 or JPEG), which Egami does not read yet; only bilevel pages load."
                + (jb2 is null && mmr is null ? "" : " A lenient read loads the page's mask alone."));
        }

        if (color)
        {
            warnings.Add(("ColorLayersSkipped", "The page's colour layers (IW44 or JPEG) are not read yet; its mask alone is loaded, black on white."));
        }

        // Everything the decode holds is counted together: first the raster the mask becomes (Rows fills it while the mask is
        // still held), then the chunks, shapes, contexts and the mask itself as they are made.
        long pixels = (long)info.Width * info.Height;
        DjVuBudget budget = new(input);
        budget.Take(pixels);
        if (jb2 is DjVuChunk sjbz)
        {
            coding = "JB2";
            byte[] data = Read(page, sjbz, budget);
            Jb2Decoder decoder = Jb2Decoder.Decode(data, 0, data.Length, false, required => Dictionary(budget, document, page, chunks, required, strict, warnings), budget);
            Damage(input, strict, warnings, decoder.Problem, sjbz.Offset);
            return Fit(decoder.Page, decoder.Width, decoder.Height, info, strict, warnings, budget);
        }

        if (mmr is DjVuChunk smmr)
        {
            coding = "MMR";
            byte[] data = Read(page, smmr, budget);
            return Mmr(data, info, strict, warnings, budget, smmr.Offset);
        }

        budget.Take(pixels);
        return new byte[pixels];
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

    private static IReadOnlyList<Jb2Shape>? FindDictionary(DjVuBudget budget, DjVuDocument document, DjVuComponent owner, List<DjVuChunk> chunks, bool strict, List<(string Id, string Message)> warnings, int depth, HashSet<string> seen)
    {
        foreach (DjVuChunk chunk in chunks)
        {
            if (chunk.Id == "Djbz")
            {
                byte[] data = Read(owner, chunk, budget);

                // A dictionary may itself ask for one: the next found through this file's own includes. Its shapes count in
                // the page's budget, as the page's library holds them.
                Jb2Decoder decoder = Jb2Decoder.Decode(data, 0, data.Length, true, _ => FindIncluded(budget, document, owner, chunks, strict, warnings, depth, seen), budget);
                Damage(budget.Input, strict, warnings, decoder.Problem, chunk.Offset);
                return decoder.Library;
            }
        }

        return FindIncluded(budget, document, owner, chunks, strict, warnings, depth, seen);
    }

    private static IReadOnlyList<Jb2Shape>? FindIncluded(DjVuBudget budget, DjVuDocument document, DjVuComponent owner, List<DjVuChunk> chunks, bool strict, List<(string Id, string Message)> warnings, int depth, HashSet<string> seen)
    {
        foreach (DjVuChunk chunk in chunks)
        {
            if (chunk.Id != "INCL" || chunk.Length > 4096)
            {
                continue;
            }

            string id = Encoding.UTF8.GetString(owner.Read(chunk, budget.Input)).TrimEnd('\0', '\n', '\r', ' ');
            if (depth >= MaxIncludeDepth || !seen.Add(id))
            {
                throw new InvalidDataException(depth >= MaxIncludeDepth ? $"The INCL chunks nest more than {MaxIncludeDepth} deep." : $"Shared file {id} includes itself.");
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

            IReadOnlyList<Jb2Shape>? found = FindDictionary(budget, document, shared, sharedChunks, strict, warnings, depth + 1, seen);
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

        public List<DjVuChunk> Chunks { get; init; } = [];
    }

    /// <summary>Serves a decoded mask's rows as gray: black 0 and white 255.</summary>
    private sealed class Rows : ExtendedRows<Gray8, Gray8>
    {
        private readonly byte[] _mask;

        public Rows(EgamiInput input, ReaderOptions options, PageInfo info, byte[] mask, DjVuDetails details, List<(string Id, string Message)> warnings)
            : base(input, options, DjVuFormat.Info, "DjVu", info.Width, info.Height)
        {
            _mask = mask;
            Metadata.FormatDetails = details;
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

        protected override bool DecodeRow(int y, Span<Gray8> row)
        {
            ReadOnlySpan<byte> source = _mask.AsSpan(y * Width, Width);
            Span<byte> target = System.Runtime.InteropServices.MemoryMarshal.AsBytes(row);
            for (int x = 0; x < source.Length; x++)
            {
                target[x] = (byte)(source[x] - 1);
            }

            return true;
        }
    }
}

using System.Buffers.Binary;
using System.Globalization;
using System.Text;

using Egami.Metadata;
using Egami.Ocr;
using Egami.Pixels;

namespace Egami.Formats.Extended.DjVu;

/// <summary>Reads a DjVu document as its parts, for <see cref="DjVuBook"/>.</summary>
internal sealed partial class DjVuReader
{
    /// <summary>The most bookmarks read from a NAVM chunk.</summary>
    private const int MaxBookmarks = 65535;

    /// <summary>Opens a document's directory, as a load does.</summary>
    internal static DjVuBookDocument OpenDocument(EgamiInput input) => (DjVuBookDocument)Open(input, book: true);

    /// <summary>
    /// Reads the document's NAVM chunk (8.3.3): BZZ-coded, the number of bookmarks in all (two bytes), then each bookmark before
    /// its children: its number of children (one byte), its title and its URL (each a three-byte length and UTF-8 bytes).
    /// </summary>
    internal static IReadOnlyList<DjVuBookmark> ReadBookmarks(EgamiInput input, DjVuBookDocument document, bool strict, out string? problem)
    {
        problem = null;
        if (document.Navigation is not (DjVuComponent owner, DjVuChunk chunk))
        {
            return [];
        }

        byte[] data = owner.Read(chunk, input);
        byte[]? plain = Bzz.Decode(data, 0, data.Length, Math.Min(Array.MaxLength, 64L << 20), input, out byte[] partial, out string? damage);
        plain ??= partial;
        int at = 2;
        int total = plain.Length >= 2 ? BinaryPrimitives.ReadUInt16BigEndian(plain) : 0;
        int read = 0;
        List<DjVuBookmark> bookmarks = [];
        string? cut = plain.Length < 2 ? "The NAVM bookmarks are empty." : null;
        while (cut is null && read < total)
        {
            if (Bookmark(document, plain, ref at, ref read, total, 0, out string? stop) is DjVuBookmark bookmark)
            {
                bookmarks.Add(bookmark);
            }

            cut = stop;
        }

        problem = damage is not null ? $"The NAVM bookmarks are damaged: {damage}" : cut;
        if (problem is not null && strict)
        {
            throw input.Corrupt(chunk.Offset, problem);
        }

        return bookmarks;
    }

    private static DjVuBookmark? Bookmark(DjVuDocument document, byte[] data, ref int at, ref int read, int total, int depth, out string? problem)
    {
        problem = null;
        if (read >= Math.Min(total, MaxBookmarks) || depth > 256)
        {
            problem = "The NAVM bookmarks nest deeper or count more than they say.";
            return null;
        }

        if (at >= data.Length)
        {
            problem = "The NAVM bookmarks end early.";
            return null;
        }

        int count = data[at++];
        if (NavText(data, ref at) is not string title || NavText(data, ref at) is not string url)
        {
            problem = "The NAVM bookmarks end early.";
            return null;
        }

        read++;
        List<DjVuBookmark> children = [];
        for (int i = 0; i < count && problem is null; i++)
        {
            if (Bookmark(document, data, ref at, ref read, total, depth + 1, out problem) is DjVuBookmark child)
            {
                children.Add(child);
            }
        }

        return new DjVuBookmark(title, url, Target(document, url, -1), children);
    }

    /// <summary>Reads a three-byte length and that many UTF-8 bytes, or returns null when the data ends first.</summary>
    private static string? NavText(byte[] data, ref int at)
    {
        if (at + 3 > data.Length)
        {
            return null;
        }

        int length = (data[at] << 16) | (data[at + 1] << 8) | data[at + 2];
        if (length > data.Length - at - 3)
        {
            return null;
        }

        string text = Encoding.UTF8.GetString(data, at + 3, length);
        at += 3 + length;
        return text;
    }

    /// <summary>
    /// Returns the page a link or bookmark URL goes to, or null: <c>#</c> and a page's id, its number from 1, its title, or
    /// (from page <paramref name="from"/>) <c>+n</c> or <c>-n</c> pages on.
    /// </summary>
    internal static int? Target(DjVuDocument document, string url, int from)
    {
        if (url.Length < 2 || url[0] != '#')
        {
            return null;
        }

        string name = url[1..];
        List<DjVuComponent> pages = document.Pages;
        if (from >= 0 && name[0] is '+' or '-' && int.TryParse(name.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int step))
        {
            int page = from + (name[0] == '+' ? step : -step);
            return (uint)page < (uint)pages.Count ? page : null;
        }

        int byId = pages.FindIndex(p => p.Id == name);
        if (byId >= 0)
        {
            return byId;
        }

        if (int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out int number))
        {
            return number >= 1 && number <= pages.Count ? number - 1 : null;
        }

        int byTitle = document is DjVuBookDocument titled ? pages.FindIndex(p => titled.Title(p) == name) : -1;
        return byTitle >= 0 ? byTitle : null;
    }

    /// <summary>Decodes page <paramref name="index"/> into its parts.</summary>
    internal static DjVuPage ReadStructure(EgamiInput input, DjVuDocument document, int index, ReaderOptions options, DictionaryCache cache, CancellationToken cancellationToken)
    {
        bool strict = options.Recovery == RecoveryMode.Strict;
        DjVuComponent component = document.Pages[index];
        PageInfo info = ReadPageInfo(component, document);
        input.CheckFrameSize(info.Width, info.Height);
        List<(string Id, string Message)> warnings = [];
        DjVuBudget budget = new(input);
        DjVuLayerImage? background = null;
        DjVuLayerImage? foreground = null;
        Rgb8[]? palette = null;
        string? maskCoding = null;
        DjVuSharedShapes? shared = null;
        List<DjVuShape> shapes = [];
        List<DjVuBlit> blits = [];
        try
        {
            if (info.Photo)
            {
                background = Wrap(input, Iw44Layer(component, info, info.Form, 1, true, strict, warnings, budget), "IW44", default);
            }
            else
            {
                ushort[]? blitColors = null;
                int at = info.Chunks.FindIndex(c => c.Id == "FGbz");
                if (at >= 0 && info.Chunks.Exists(c => c.Id is "Sjbz" or "Smmr"))
                {
                    byte[]? colours = Palette(input, component, info.Chunks[at], 3, strict, warnings, budget, out blitColors);
                    if (colours is not null)
                    {
                        palette = new Rgb8[colours.Length / 3];
                        for (int i = 0; i < palette.Length; i++)
                        {
                            palette[i] = new Rgb8(colours[3 * i], colours[(3 * i) + 1], colours[(3 * i) + 2]);
                        }
                    }
                }

                cancellationToken.ThrowIfCancellationRequested();
                maskCoding = Mask(input, document, component, info, strict, warnings, blitColors, budget, cache, shapes, blits, out shared);
                cancellationToken.ThrowIfCancellationRequested();
                background = StoredLayer(input, options, component, info, "BG", strict, warnings, budget);
                cancellationToken.ThrowIfCancellationRequested();
                foreground = StoredLayer(input, options, component, info, "FG", strict, warnings, budget);
            }

            cancellationToken.ThrowIfCancellationRequested();
            OcrResult text = PageText(input, component, info, strict, ImageOrientation.Normal);
            List<KeyValuePair<string, string>> metadata = [];
            List<DjVuLink> links = [];
            string? xmp = null;
            if (HasAnnotations(document, component, info.Chunks, 0))
            {
                Annotations(document, component, info.Chunks, budget, strict, warnings, metadata, ref xmp, 0, [], links, info.Height);
            }

            return new DjVuPage
            {
                Index = index,
                Id = component.Id,
                Title = (document as DjVuBookDocument)?.Title(component),
                Width = info.Width,
                Height = info.Height,
                Resolution = info.Dpi,
                Gamma = info.Gamma,
                Version = info.Version,
                Orientation = info.Orientation,
                MaskCoding = maskCoding,
                SharedShapes = shared,
                Shapes = shapes,
                Blits = blits,
                Palette = palette,
                Background = background,
                Foreground = foreground,
                Text = text,
                Links = [.. links.Select(l => l.Url.StartsWith('#') ? WithPage(l, Target(document, l.Url, index)) : l)],
                Metadata = metadata,
                Xmp = xmp,
                Warnings = [.. warnings.Select(w => w.Message)],
            };
        }
        catch
        {
            background?.Image.Dispose();
            foreground?.Image.Dispose();
            throw;
        }
    }

    private static DjVuLink WithPage(DjVuLink link, int? page)
    {
        return new DjVuLink { Url = link.Url, Target = link.Target, Comment = link.Comment, Shape = link.Shape, Bounds = link.Bounds, Points = link.Points, Page = page };
    }

    /// <summary>
    /// Decodes the page's mask into shapes and blits: JB2's, each shape cropped to its black pixels, the library's shapes kept
    /// once; or an MMR mask as one shape. Returns how the mask was coded, or null for a page without one.
    /// </summary>
    private static string? Mask(EgamiInput input, DjVuDocument document, DjVuComponent page, PageInfo info, bool strict, List<(string Id, string Message)> warnings, ushort[]? blitColors, DjVuBudget budget, DictionaryCache cache, List<DjVuShape> shapes, List<DjVuBlit> blits, out DjVuSharedShapes? shared)
    {
        shared = null;
        int jb2 = info.Chunks.FindIndex(c => c.Id == "Sjbz");
        int mmr = info.Chunks.FindIndex(c => c.Id == "Smmr");
        if (jb2 >= 0)
        {
            DjVuChunk sjbz = info.Chunks[jb2];
            byte[] data = Read(page, sjbz, budget);
            List<DjVuChunk> chunks = info.Chunks;
            Jb2Recorder decoder = (Jb2Recorder)Jb2Decoder.Decode(data, 0, data.Length, false, _ => FindDictionary(budget, document, page, chunks, strict, warnings, 0, [], cache), budget, blitColors, record: true);
            Damage(input, strict, warnings, decoder.Problem, sjbz.Offset);
            if (decoder.Width != info.Width || decoder.Height != info.Height)
            {
                Fit(null, decoder.Width, decoder.Height, info, strict, warnings, budget);
            }

            // The library: the shared dictionary's shapes first (as the page's library holds them), then the page's own.
            Dictionary<Jb2Shape, int> numbers = new(ReferenceEqualityComparer.Instance);
            int required = decoder.Required;
            if (required > 0 && cache.Shapes is IReadOnlyList<Jb2Shape> dictionary)
            {
                cache.Public ??= new DjVuSharedShapes(cache.Owner!.Id, [.. dictionary.Select(Pack)]);
                shared = cache.Public;
                for (int i = 0; i < dictionary.Count; i++)
                {
                    numbers.TryAdd(dictionary[i], i);
                }
            }

            int sharedCount = shared?.Shapes.Count ?? 0;
            for (int i = required; i < decoder.Library.Count; i++)
            {
                Jb2Shape own = decoder.Library[i];
                if (numbers.TryAdd(own, sharedCount + shapes.Count))
                {
                    shapes.Add(Pack(own));
                }
            }

            foreach ((Jb2Shape drawn, int x, int y, int color) in decoder.Blits)
            {
                Jb2Shape shape = drawn;
                int left = x, top = y;
                if (decoder.Crops.TryGetValue(drawn, out (Jb2Shape Cropped, int Left, int Top) crop))
                {
                    (shape, left, top) = (crop.Cropped, x + crop.Left, y + crop.Top);
                }

                if (!numbers.TryGetValue(shape, out int number))
                {
                    // A shape drawn without going into the library: cropped too, and kept once.
                    Jb2Shape cropped = shape.Cropped(out int cropLeft, out int cropTop);
                    if (cropped.Width == 0)
                    {
                        continue;
                    }

                    number = sharedCount + shapes.Count;
                    numbers.Add(shape, number);
                    shapes.Add(Pack(cropped));
                    (left, top) = (left + cropLeft, top + cropTop);
                    numbers.TryAdd(cropped, number);
                }

                if (ShapeAt(shared, shapes, number, sharedCount).Width > 0)
                {
                    blits.Add(new DjVuBlit(number, left, top, color));
                }
            }

            return "JB2";
        }

        if (mmr >= 0)
        {
            DjVuChunk smmr = info.Chunks[mmr];
            byte[] data = Read(page, smmr, budget);
            byte[] mask = Mmr(data, info, strict, warnings, budget, smmr.Offset);
            int stride = (info.Width + 7) / 8;
            budget.Take((long)stride * info.Height);
            byte[] rows = new byte[stride * info.Height];
            for (int y = 0; y < info.Height; y++)
            {
                ReadOnlySpan<byte> source = mask.AsSpan(y * info.Width, info.Width);
                Span<byte> target = rows.AsSpan(y * stride, stride);
                for (int x = 0; x < source.Length; x++)
                {
                    if (source[x] != 0)
                    {
                        target[x >> 3] |= (byte)(0x80 >> (x & 7));
                    }
                }
            }

            shapes.Add(new DjVuShape(info.Width, info.Height, rows));
            blits.Add(new DjVuBlit(0, 0, 0, -1));
            return "MMR";
        }

        return null;
    }

    private static DjVuShape ShapeAt(DjVuSharedShapes? shared, List<DjVuShape> shapes, int number, int sharedCount)
    {
        return number < sharedCount ? shared!.Shapes[number] : shapes[number - sharedCount];
    }

    /// <summary>Packs a JB2 shape's pixels into rows of bits, most significant first.</summary>
    private static DjVuShape Pack(Jb2Shape shape)
    {
        int stride = (shape.Width + 7) / 8;
        byte[] rows = new byte[stride * shape.Height];
        for (int y = 0; y < shape.Height; y++)
        {
            ReadOnlySpan<byte> source = shape.Pixels.AsSpan(shape.Index(0, y), shape.Width);
            Span<byte> target = rows.AsSpan(y * stride, stride);
            for (int x = 0; x < source.Length; x++)
            {
                if (source[x] != 0)
                {
                    target[x >> 3] |= (byte)(0x80 >> (x & 7));
                }
            }
        }

        return new DjVuShape(shape.Width, shape.Height, rows);
    }

    /// <summary>Decodes the page's background or foreground at its stored size, with a JPEG or JPEG 2000 layer's own bytes.</summary>
    private static DjVuLayerImage? StoredLayer(EgamiInput input, ReaderOptions options, DjVuComponent page, PageInfo info, string prefix, bool strict, List<(string Id, string Message)> warnings, DjVuBudget budget)
    {
        DjVuChunk? first = null;
        foreach (DjVuChunk chunk in info.Chunks)
        {
            if (chunk.Id.StartsWith(prefix, StringComparison.Ordinal) && chunk.Id[2..] is "44" or "jp" or "2k")
            {
                first = chunk;
                break;
            }
        }

        if (first is not DjVuChunk found)
        {
            return null;
        }

        (LayerImage? layer, string? coding) = Layer(input, options, page, info, prefix, 1, strict, warnings, budget);
        ReadOnlyMemory<byte> encoded = coding is "JPEG" or "JPEG 2000" ? page.Read(found, input) : default;
        return Wrap(input, layer, coding ?? "IW44", encoded);
    }

    private static DjVuLayerImage? Wrap(EgamiInput input, LayerImage? layer, string coding, ReadOnlyMemory<byte> encoded)
    {
        if (layer is null)
        {
            return null;
        }

        Raster image = layer.Channels == 3
            ? Fill<Rgb8>(input, layer.Pixels, layer.Width, layer.Height, 3)
            : Fill<Gray8>(input, layer.Pixels, layer.Width, layer.Height, 1);
        return new DjVuLayerImage(image, layer.Unit, coding, encoded);
    }

    /// <summary>Keeps the shared shape dictionary last read, so the pages that share it share one copy.</summary>
    internal sealed class DictionaryCache
    {
        /// <summary>Gets or sets the file holding the dictionary.</summary>
        public DjVuComponent? Owner { get; set; }

        /// <summary>Gets or sets where the dictionary's Djbz chunk lies.</summary>
        public long Offset { get; set; } = -1;

        /// <summary>Gets or sets the dictionary's shapes as decoded.</summary>
        public IReadOnlyList<Jb2Shape>? Shapes { get; set; }

        /// <summary>Gets or sets the dictionary as the book gives it, made on first use.</summary>
        public DjVuSharedShapes? Public { get; set; }
    }
}

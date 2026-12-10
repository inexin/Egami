using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

using Egami.Formats.Extended.DjVu;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.DjVu;

/// <summary>
/// <see cref="DjVuBook"/>: every page of every corpus file, painted again from its parts (shapes, blits, palette and layers at
/// their stored size) by the page compositor, is the page a load gives, bit for bit; and the links, outline and page titles
/// djvused set on links.djvu read back as djvused prints them.
/// </summary>
public sealed class DjVuBookTests
{
    private static readonly string Images = Path.Combine(AppContext.BaseDirectory, "images", "djvu");

    public static TheoryData<string> Files =>
    [
        .. Directory.EnumerateFiles(Images, "*.djvu", SearchOption.AllDirectories)
            .Where(p => !p.Contains("many-names", StringComparison.Ordinal) && (Path.GetFileName(p) == "index.djvu" || !Path.GetDirectoryName(p)!.Contains("indirect", StringComparison.Ordinal)))
            .Select(p => Path.GetRelativePath(Images, p).Replace('\\', '/'))
            .Order(StringComparer.Ordinal),
    ];

    [Theory]
    [MemberData(nameof(Files))]
    public void PartsPaintThePage(string file)
    {
        string path = Path.Combine(Images, file);
        ReaderOptions strict = new() { Recovery = RecoveryMode.Strict };
        using DjVuBook book = DjVuBook.Open(path, TestImages.Context, strict);
        Assert.Empty(book.Warnings);
        for (int i = 0; i < book.PageCount; i++)
        {
            using DjVuPage page = book.ReadPage(i, TestContext.Current.CancellationToken);
            Assert.Empty(page.Warnings);
            using Raster<Rgb8> expected = Raster.Load<Rgb8>(path, TestImages.Context, new DjVuReaderOptions { Page = i, Recovery = RecoveryMode.Strict });
            Assert.Equal((expected.Width, expected.Height), (page.Width, page.Height));
            using Raster<Rgb8> painted = Paint(page);
            for (int y = 0; y < page.Height; y++)
            {
                Assert.True(expected.Row(y).SequenceEqual(painted.Row(y)), $"{file} page {i + 1} row {y} differs.");
            }
        }
    }

    [Fact]
    public void AllReadsGiveTheSamePage()
    {
        string path = Path.Combine(Images, "compound.djvu");
        byte[] data = File.ReadAllBytes(path);
        using DjVuBook fromPath = DjVuBook.Open(path, TestImages.Context);
        using MemoryStream stream = new(data);
        using DjVuBook fromStream = DjVuBook.Open(stream, TestImages.Context);
        using DjVuBook fromMemory = DjVuBook.Open(data, TestImages.Context);
        using DjVuPage a = fromPath.ReadPage(0, TestContext.Current.CancellationToken);
        using DjVuPage b = fromStream.ReadPage(0, TestContext.Current.CancellationToken);
        using DjVuPage c = fromMemory.ReadPage(0, TestContext.Current.CancellationToken);
        Assert.Equal(a.Blits, b.Blits);
        Assert.Equal(a.Blits, c.Blits);
        Assert.Equal(a.Palette, c.Palette);
        Assert.True(stream.CanRead);
    }

    /// <summary>The shared dictionary of a minidjvu document is one object for the pages that share it.</summary>
    [Fact]
    public void PagesShareTheirDictionary()
    {
        using DjVuBook book = DjVuBook.Open(Path.Combine(Images, "shared.djvu"), TestImages.Context);
        using DjVuPage first = book.ReadPage(0, TestContext.Current.CancellationToken);
        using DjVuPage second = book.ReadPage(1, TestContext.Current.CancellationToken);
        Assert.NotNull(first.SharedShapes);
        Assert.Same(first.SharedShapes, second.SharedShapes);
        Assert.Contains(first.Blits, b => b.Shape < first.SharedShapes.Shapes.Count);
        Assert.All(first.SharedShapes.Shapes, s => Assert.True(s.Width > 0 && s.Height > 0));
    }

    [Fact]
    public void LayersKeepTheirStoredSizeAndBytes()
    {
        using DjVuBook book = DjVuBook.Open(Path.Combine(Images, "compound-jpeg.djvu"), TestImages.Context);
        using DjVuPage page = book.ReadPage(0, TestContext.Current.CancellationToken);
        DjVuLayerImage layer = Assert.IsType<DjVuLayerImage>(page.Foreground ?? page.Background);
        Assert.Equal("JPEG", layer.Coding);
        Assert.Equal(0xFF, layer.Encoded.Span[0]);
        Assert.Equal(0xD8, layer.Encoded.Span[1]);
        Assert.Equal((page.Width + layer.Subsampling - 1) / layer.Subsampling, layer.Image.Width);

        using DjVuBook iw44 = DjVuBook.Open(Path.Combine(Images, "compound.djvu"), TestImages.Context);
        using DjVuPage compound = iw44.ReadPage(0, TestContext.Current.CancellationToken);
        Assert.Equal("IW44", compound.Background!.Coding);
        Assert.True(compound.Background.Encoded.IsEmpty);
        Assert.True(compound.Background.Subsampling > 1);
    }

    [Fact]
    public void TitlesAndOutlineMatchDjvused()
    {
        JsonElement entry = Manifest().GetProperty("links");
        using DjVuBook book = DjVuBook.Open(Path.Combine(Images, "links.djvu"), TestImages.Context, new ReaderOptions { Recovery = RecoveryMode.Strict });
        Assert.Equal(3, book.PageCount);

        // ls: "   2 P      214  noise.djvu T=Second page".
        foreach (string line in entry.GetProperty("ls").GetString()!.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] fields = line.Split(' ', 5, StringSplitOptions.RemoveEmptyEntries);
            int index = int.Parse(fields[0], CultureInfo.InvariantCulture) - 1;
            int title = line.IndexOf(" T=", StringComparison.Ordinal);
            using DjVuPage page = book.ReadPage(index, TestContext.Current.CancellationToken);
            Assert.Equal(title < 0 ? null : line[(title + 3)..], page.Title);
            Assert.Equal(fields[3], page.Id);
        }

        // print-outline: (bookmarks ("title" "url" children...) ...).
        List<object> outline = Expression.Parse(entry.GetProperty("outline").GetString()!).Single();
        Assert.Equal("bookmarks", outline[0]);
        AssertBookmarks(outline.Skip(1).Cast<List<object>>().ToList(), book.Bookmarks);
        Assert.Equal(0, book.Bookmarks[0].Page);
        Assert.Equal(1, book.Bookmarks[0].Children[1].Page);
        Assert.Null(book.Bookmarks[2].Page);
    }

    [Fact]
    public void LinksMatchDjvused()
    {
        JsonElement entry = Manifest().GetProperty("links");
        using DjVuBook book = DjVuBook.Open(Path.Combine(Images, "links.djvu"), TestImages.Context, new ReaderOptions { Recovery = RecoveryMode.Strict });
        string[] printed = [.. entry.GetProperty("ant").EnumerateArray().Select(a => a.GetString()!)];
        int links = 0;
        for (int i = 0; i < book.PageCount; i++)
        {
            using DjVuPage page = book.ReadPage(i, TestContext.Current.CancellationToken);
            List<List<object>> areas = [.. Expression.Parse(printed[i]).Where(e => e[0] is "maparea")];
            Assert.Equal(areas.Count, page.Links.Count);
            for (int a = 0; a < areas.Count; a++)
            {
                AssertLink(areas[a], page.Links[a], page.Height);
                links++;
            }
        }

        Assert.Equal(8, links);
        using DjVuPage first = book.ReadPage(0, TestContext.Current.CancellationToken);
        using DjVuPage third = book.ReadPage(2, TestContext.Current.CancellationToken);
        Assert.Equal([1, null, 2, null, 2, null], first.Links.Select(l => l.Page));
        Assert.Equal("_blank", first.Links[1].Target);
        Assert.Equal([0, 1], third.Links.Select(l => l.Page));
    }

    private static void AssertBookmarks(List<List<object>> expected, IReadOnlyList<DjVuBookmark> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        for (int i = 0; i < expected.Count; i++)
        {
            Assert.Equal(((Expression.Text)expected[i][0]).Value, actual[i].Title);
            Assert.Equal(((Expression.Text)expected[i][1]).Value, actual[i].Url);
            AssertBookmarks(expected[i].Skip(2).Cast<List<object>>().ToList(), actual[i].Children);
        }
    }

    /// <summary>Checks a link against (maparea url comment (shape numbers...) options...), coordinates from the page's bottom left.</summary>
    private static void AssertLink(List<object> area, DjVuLink link, int pageHeight)
    {
        if (area[1] is List<object> url)
        {
            Assert.Equal(((Expression.Text)url[1]).Value, link.Url);
            Assert.Equal(((Expression.Text)url[2]).Value, link.Target);
        }
        else
        {
            Assert.Equal(((Expression.Text)area[1]).Value, link.Url);
            Assert.Null(link.Target);
        }

        Assert.Equal(((Expression.Text)area[2]).Value, link.Comment);
        List<object> shape = (List<object>)area[3];
        int[] n = [.. shape.Skip(1).Select(v => int.Parse((string)v, CultureInfo.InvariantCulture))];
        switch ((string)shape[0])
        {
            case "rect" or "oval" or "text":
                Assert.Equal((string)shape[0] switch { "rect" => DjVuLinkShape.Rectangle, "oval" => DjVuLinkShape.Oval, _ => DjVuLinkShape.Text }, link.Shape);
                Assert.Equal(new Rect(n[0], pageHeight - n[1] - n[3], n[2], n[3]), link.Bounds);
                Assert.Empty(link.Points);
                break;
            case "poly" or "line":
                Assert.Equal((string)shape[0] == "poly" ? DjVuLinkShape.Polygon : DjVuLinkShape.Line, link.Shape);
                Assert.Equal(Enumerable.Range(0, n.Length / 2).Select(k => new Point(n[2 * k], pageHeight - n[(2 * k) + 1])), link.Points);
                break;
            default:
                Assert.Fail($"Unexpected shape {shape[0]}.");
                break;
        }
    }

    private static JsonElement Manifest() => JsonDocument.Parse(File.ReadAllText(Path.Combine(Images, "manifest.json"))).RootElement.GetProperty("links");

    /// <summary>Paints a page from its parts with the page compositor, as a load does at full size, in RGB.</summary>
    private static Raster<Rgb8> Paint(DjVuPage page)
    {
        int width = page.Width, height = page.Height;
        byte[]? mask = null;
        ushort[]? ink = null;
        if (page.MaskCoding is not null)
        {
            mask = new byte[width * height];
            ink = page.Palette is null ? null : new ushort[width * height];
            foreach (DjVuBlit blit in page.Blits)
            {
                DjVuShape shape = page.ShapeOf(blit);
                int stride = (shape.Width + 7) / 8;
                ReadOnlySpan<byte> rows = shape.Rows.Span;
                for (int sy = 0; sy < shape.Height; sy++)
                {
                    int y = blit.Y + sy;
                    if ((uint)y >= (uint)height)
                    {
                        continue;
                    }

                    for (int sx = 0; sx < shape.Width; sx++)
                    {
                        int x = blit.X + sx;
                        if ((uint)x < (uint)width && ((rows[(sy * stride) + (sx >> 3)] >> (7 - (sx & 7))) & 1) != 0)
                        {
                            mask[(y * width) + x] = 1;
                            if (ink is not null && blit.Color >= 0)
                            {
                                ink[(y * width) + x] = (ushort)(blit.Color + 1);
                            }
                        }
                    }
                }
            }
        }

        byte[]? palette = page.Palette is null ? null : MemoryMarshal.AsBytes(page.Palette.ToArray().AsSpan()).ToArray();
        LayerImage? background = Layer(page.Background);
        LayerImage? foreground = page.Palette is null && mask is not null ? Layer(page.Foreground) : null;
        DjVuCompositor compositor = new(width, height, 1, 3, background, foreground, mask, ink, palette, DjVuReader.Gamma(page.Gamma));
        Raster<Rgb8> result = Raster.Create<Rgb8>(width, height);
        for (int y = 0; y < height; y++)
        {
            compositor.Row(y, MemoryMarshal.AsBytes(result.Row(y)));
        }

        return result;
    }

    /// <summary>Turns a stored layer back into the compositor's bottom-up RGB samples.</summary>
    private static LayerImage? Layer(DjVuLayerImage? layer)
    {
        if (layer is null)
        {
            return null;
        }

        using Raster<Rgb8> rgb = layer.Image.As<Rgb8>();
        int length = rgb.Width * 3;
        byte[] pixels = new byte[length * rgb.Height];
        for (int y = 0; y < rgb.Height; y++)
        {
            MemoryMarshal.AsBytes(rgb.Row(y)).CopyTo(pixels.AsSpan((rgb.Height - 1 - y) * length, length));
        }

        return new LayerImage(pixels, rgb.Width, rgb.Height, 3, layer.Subsampling);
    }

    /// <summary>A small reader of djvused's S-expressions: lists, bare symbols as strings, quoted strings as <see cref="Text"/>.</summary>
    private static class Expression
    {
        public static List<List<object>> Parse(string text)
        {
            int at = 0;
            List<List<object>> lists = [];
            while (Skip(text, ref at))
            {
                lists.Add(List(text, ref at));
            }

            return lists;
        }

        private static bool Skip(string text, ref int at)
        {
            while (at < text.Length && char.IsWhiteSpace(text[at]))
            {
                at++;
            }

            return at < text.Length;
        }

        private static List<object> List(string text, ref int at)
        {
            Assert.Equal('(', text[at++]);
            List<object> items = [];
            while (Skip(text, ref at) && text[at] != ')')
            {
                if (text[at] == '(')
                {
                    items.Add(List(text, ref at));
                }
                else if (text[at] == '"')
                {
                    items.Add(Quoted(text, ref at));
                }
                else
                {
                    int start = at;
                    while (at < text.Length && !char.IsWhiteSpace(text[at]) && text[at] is not ('(' or ')'))
                    {
                        at++;
                    }

                    items.Add(text[start..at]);
                }
            }

            at++;
            return items;
        }

        /// <summary>Reads a quoted string; djvused writes non-ASCII as octal escapes of UTF-8 bytes.</summary>
        private static Text Quoted(string text, ref int at)
        {
            at++;
            List<byte> bytes = [];
            while (text[at] != '"')
            {
                char c = text[at++];
                if (c != '\\')
                {
                    bytes.AddRange(Encoding.UTF8.GetBytes(c.ToString()));
                    continue;
                }

                char e = text[at++];
                if (e is >= '0' and <= '7')
                {
                    int code = e - '0';
                    for (int i = 0; i < 2 && text[at] is >= '0' and <= '7'; i++)
                    {
                        code = (code * 8) + (text[at++] - '0');
                    }

                    bytes.Add((byte)code);
                }
                else
                {
                    bytes.Add((byte)(e switch { 'n' => '\n', 't' => '\t', _ => e }));
                }
            }

            at++;
            return new Text(Encoding.UTF8.GetString([.. bytes]));
        }

        public sealed record Text(string Value);
    }
}

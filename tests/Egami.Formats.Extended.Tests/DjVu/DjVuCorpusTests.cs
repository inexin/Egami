using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

using Egami.Formats.Extended.DjVu;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.DjVu;

/// <summary>
/// Every page of the corpus tools/make-djvu-references.py makes with DjVuLibre's encoders and minidjvu, against ddjvu's
/// rendering of the same page (PBM for bilevel pages, PNG for colour and gray ones): bit for bit. Compound pages' backgrounds
/// are checked on their own against ddjvu's -mode=background, and thumbnails against ddjvu's rendering of each TH44 chunk.
/// </summary>
public sealed class DjVuCorpusTests
{
    private static readonly string Images = Path.Combine(AppContext.BaseDirectory, "images", "djvu");
    private static readonly string References = Path.Combine(AppContext.BaseDirectory, "reference", "djvu");
    private static readonly Lazy<JsonElement> s_manifest = new(() => JsonDocument.Parse(File.ReadAllText(Path.Combine(Images, "manifest.json"))).RootElement.GetProperty("files"));

    public static TheoryData<string> Files => [.. s_manifest.Value.EnumerateObject().Select(p => p.Name)];

    public static TheoryData<string> Compound => [.. s_manifest.Value.EnumerateObject().Where(p => p.Value.TryGetProperty("backgrounds", out _)).Select(p => p.Name)];

    [Theory]
    [MemberData(nameof(Files))]
    public void EveryPageMatchesDdjvu(string name)
    {
        JsonElement entry = s_manifest.Value.GetProperty(name);
        string[] references = [.. entry.GetProperty("references").EnumerateArray().Select(r => r.GetString()!)];
        using RasterList pages = Raster.LoadAll(PathOf(name), TestImages.Context, new ReaderOptions { Recovery = RecoveryMode.Strict });
        Assert.Equal(references.Length, pages.Count);
        for (int i = 0; i < pages.Count; i++)
        {
            Raster page = pages[i];
            Assert.Equal("DjVu", page.Metadata.FormatName);
            Assert.Equal(i, Assert.IsType<DjVuDetails>(page.Metadata.FormatDetails).Page);
            Assert.Empty(page.Metadata.Warnings);
            AssertSame(page, references[i], $"{name} page {i + 1}", orient: true);
        }
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void ProbeGivesSizeLayoutAndPageCount(string name)
    {
        JsonElement entry = s_manifest.Value.GetProperty(name);
        RasterInfo info = Raster.Probe(PathOf(name), TestImages.Context);
        Assert.Equal("DjVu", info.Format.Name);
        Assert.Equal(entry.GetProperty("pages").GetInt32(), info.ImageCount);
        string first = entry.GetProperty("references").EnumerateArray().First().GetString()!;
        bool color = first.EndsWith(".png", StringComparison.Ordinal) && Raster.Probe(Path.Combine(References, first)).Layout.ChannelCount > 1;
        Assert.Equal(color ? PixelChannelOrder.Rgb : PixelChannelOrder.Gray, info.Layout.ChannelOrder);
        ImageOrientation expected = name switch
        {
            "noise-rotate90ccw" => ImageOrientation.Rotate270,
            "noise-rotate90cw" => ImageOrientation.Rotate90,
            "noise-rotate180" => ImageOrientation.Rotate180,
            _ => ImageOrientation.Normal,
        };
        Assert.Equal(expected, info.Orientation);
    }

    /// <summary>The background layer alone (the page with its INFO and background chunks only) matches ddjvu's -mode=background.</summary>
    [Theory]
    [MemberData(nameof(Compound))]
    public void EveryBackgroundMatchesDdjvu(string name)
    {
        JsonElement entry = s_manifest.Value.GetProperty(name);
        string reference = entry.GetProperty("backgrounds")[0].GetString()!;
        byte[] background = Keep(File.ReadAllBytes(PathOf(name)), id => id is "INFO" || id.StartsWith("BG", StringComparison.Ordinal));
        using Raster page = Raster.Load(new MemoryStream(background), TestImages.Context, new ReaderOptions { Recovery = RecoveryMode.Strict });
        AssertSame(page, reference, $"{name} background", orient: false);
    }

    /// <summary>With a minimum size a thumbnail meets, the page's thumbnail is read instead: ddjvu's rendering of its TH44 chunk.</summary>
    [Fact]
    public void ThumbnailsMatchDdjvu()
    {
        JsonElement entry = s_manifest.Value.GetProperty("colour-bundled");
        string[] thumbnails = [.. entry.GetProperty("thumbnails").EnumerateArray().Select(r => r.GetString()!)];
        Assert.Equal(3, thumbnails.Length);
        for (int i = 0; i < thumbnails.Length; i++)
        {
            RasterInfo size = Raster.Probe(Path.Combine(References, thumbnails[i]));
            using Raster page = Raster.Load(PathOf("colour-bundled"), TestImages.Context, new DjVuReaderOptions { Page = i, MinimumSize = new Size(size.Width, size.Height) });
            Assert.True(Assert.IsType<DjVuDetails>(page.Metadata.FormatDetails).Thumbnail);
            AssertSame(page, thumbnails[i], $"thumbnail {i + 1}", orient: false);

            // One pixel more than the thumbnail has, and the page itself is read, reduced.
            using Raster larger = Raster.Load(PathOf("colour-bundled"), TestImages.Context, new DjVuReaderOptions { Page = i, MinimumSize = new Size(size.Width + 1, size.Height) });
            Assert.False(Assert.IsType<DjVuDetails>(larger.Metadata.FormatDetails).Thumbnail);
            Assert.True(larger.Width > size.Width);
        }
    }

    internal static Raster<Gray8> Pbm(string path)
    {
        using GZipStream unzip = new(File.OpenRead(path), CompressionMode.Decompress);
        using MemoryStream pbm = new();
        unzip.CopyTo(pbm);
        pbm.Position = 0;
        return Raster.Load<Gray8>(pbm);
    }

    /// <summary>Returns a single-page file with only the chunks <paramref name="keep"/> chooses.</summary>
    internal static byte[] Keep(byte[] file, Func<string, bool> keep)
    {
        using MemoryStream body = new();
        body.Write("DJVU"u8);
        int at = 16;
        while (at + 8 <= file.Length)
        {
            string id = Encoding.ASCII.GetString(file, at, 4);
            int length = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(at + 4));
            int padded = Math.Min(8 + length + (length & 1), file.Length - at);
            if (keep(id))
            {
                body.Write(file, at, padded);
            }

            at += padded;
        }

        byte[] result = new byte[12 + body.Length];
        "AT&TFORM"u8.CopyTo(result);
        BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(8), (int)body.Length);
        body.ToArray().CopyTo(result, 12);
        return result;
    }

    internal static string PathOf(string name)
    {
        return Path.Combine(Images, name.Contains("indirect", StringComparison.Ordinal) ? Path.Combine(name, "index.djvu") : name + ".djvu");
    }

    /// <summary>Checks a decoded page against a reference, every channel of every pixel, and its pixel type.</summary>
    internal static void AssertSame(Raster page, string reference, string what, bool orient)
    {
        string path = Path.Combine(References, reference);
        bool gray = reference.EndsWith(".pbm.gz", StringComparison.Ordinal) || Raster.Probe(path).Layout.ChannelCount == 1;
        if (gray)
        {
            Assert.IsType<Raster<Gray8>>(page);
            using Raster<Gray8> expected = reference.EndsWith(".gz", StringComparison.Ordinal) ? Pbm(path) : Raster.Load<Gray8>(path);
            Compare(page, expected, what, orient);
        }
        else
        {
            Assert.IsType<Raster<Rgb8>>(page);
            using Raster<Rgb8> expected = Raster.Load<Rgb8>(path);
            Compare(page, expected, what, orient);
        }
    }

    private static void Compare<TPixel>(Raster page, Raster<TPixel> expected, string what, bool orient)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        using Raster<TPixel> actual = page.As<TPixel>();
        if (orient)
        {
            actual.Apply(ops => ops.AutoOrient(), TestContext.Current.CancellationToken);
        }

        Assert.Equal((expected.Width, expected.Height), (actual.Width, actual.Height));
        int differences = 0;
        for (int y = 0; y < expected.Height; y++)
        {
            ReadOnlySpan<byte> a = MemoryMarshal.AsBytes(expected.Row(y));
            ReadOnlySpan<byte> b = MemoryMarshal.AsBytes(actual.Row(y));
            for (int x = 0; x < a.Length; x++)
            {
                differences += a[x] != b[x] ? 1 : 0;
            }
        }

        Assert.True(differences == 0, $"{what}: {differences} samples differ from ddjvu's.");
    }
}

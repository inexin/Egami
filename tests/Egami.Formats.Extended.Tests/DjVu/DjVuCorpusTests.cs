using System.IO.Compression;
using System.Text.Json;

using Egami.Formats.Extended.DjVu;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.DjVu;

/// <summary>
/// Every page of the corpus tools/make-djvu-references.py makes with DjVuLibre's encoders and minidjvu, against ddjvu's PBM of
/// the same page: bit for bit.
/// </summary>
public sealed class DjVuCorpusTests
{
    private static readonly string Images = Path.Combine(AppContext.BaseDirectory, "images", "djvu");
    private static readonly string References = Path.Combine(AppContext.BaseDirectory, "reference", "djvu");
    private static readonly Lazy<JsonElement> s_manifest = new(() => JsonDocument.Parse(File.ReadAllText(Path.Combine(Images, "manifest.json"))).RootElement.GetProperty("files"));

    public static TheoryData<string> Files => [.. s_manifest.Value.EnumerateObject().Select(p => p.Name)];

    [Theory]
    [MemberData(nameof(Files))]
    public void EveryPageMatchesDdjvu(string name)
    {
        JsonElement entry = s_manifest.Value.GetProperty(name);
        string path = Path.Combine(Images, name.Contains("indirect", StringComparison.Ordinal) ? Path.Combine(name, "index.djvu") : name + ".djvu");
        string[] references = [.. entry.GetProperty("references").EnumerateArray().Select(r => r.GetString()!)];
        using RasterList pages = Raster.LoadAll(path, TestImages.Context, new ReaderOptions { Recovery = RecoveryMode.Strict });
        Assert.Equal(references.Length, pages.Count);
        for (int i = 0; i < pages.Count; i++)
        {
            Raster page = pages[i];
            Assert.Equal("DjVu", page.Metadata.FormatName);
            Assert.Equal(i, Assert.IsType<DjVuDetails>(page.Metadata.FormatDetails).Page);
            using Raster<Gray8> gray = page.As<Gray8>();
            gray.Apply(ops => ops.AutoOrient(), TestContext.Current.CancellationToken);
            using Raster<Gray8> expected = Pbm(Path.Combine(References, references[i]));
            Assert.Equal((expected.Width, expected.Height), (gray.Width, gray.Height));
            int differences = 0;
            for (int y = 0; y < expected.Height; y++)
            {
                ReadOnlySpan<Gray8> a = expected.Row(y), b = gray.Row(y);
                for (int x = 0; x < a.Length; x++)
                {
                    differences += a[x].L != b[x].L ? 1 : 0;
                }
            }

            Assert.True(differences == 0, $"{name} page {i + 1}: {differences} pixels differ from ddjvu's.");
        }
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void ProbeGivesSizeAndPageCount(string name)
    {
        JsonElement entry = s_manifest.Value.GetProperty(name);
        string path = Path.Combine(Images, name.Contains("indirect", StringComparison.Ordinal) ? Path.Combine(name, "index.djvu") : name + ".djvu");
        RasterInfo info = Raster.Probe(path, TestImages.Context);
        Assert.Equal("DjVu", info.Format.Name);
        Assert.Equal(entry.GetProperty("pages").GetInt32(), info.ImageCount);
        Assert.Equal(PixelChannelOrder.Gray, info.Layout.ChannelOrder);
        ImageOrientation expected = name switch
        {
            "noise-rotate90ccw" => ImageOrientation.Rotate270,
            "noise-rotate90cw" => ImageOrientation.Rotate90,
            "noise-rotate180" => ImageOrientation.Rotate180,
            _ => ImageOrientation.Normal,
        };
        Assert.Equal(expected, info.Orientation);
    }

    internal static Raster<Gray8> Pbm(string path)
    {
        using GZipStream unzip = new(File.OpenRead(path), CompressionMode.Decompress);
        using MemoryStream pbm = new();
        unzip.CopyTo(pbm);
        pbm.Position = 0;
        return Raster.Load<Gray8>(pbm);
    }
}

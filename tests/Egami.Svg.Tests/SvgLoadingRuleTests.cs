using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

using Egami.ContentCredentials;
using Egami.Drawing;
using Egami.Fonts;
using Egami.Pixels;
using Egami.Svg.Rendering;

namespace Egami.Svg.Tests;

/// <summary>Reading, styling and saving rules.</summary>
public class SvgLoadingRuleTests
{
    private const string Ns = "xmlns=\"http://www.w3.org/2000/svg\"";

    private static string Svg(string body, int width = 200, int height = 200) => $"<svg {Ns} width=\"{width}\" height=\"{height}\">{body}</svg>";

    private static T First<T>(SvgNode node)
        where T : SvgNode => Find<T>(node) ?? throw new InvalidOperationException("No such node.");

    private static T? Find<T>(SvgNode node)
        where T : SvgNode
    {
        if (node is T found)
        {
            return found;
        }

        if (node is SvgGroup group)
        {
            foreach (SvgNode child in group.Children)
            {
                if (Find<T>(child) is T inner)
                {
                    return inner;
                }
            }
        }

        return null;
    }

    // The transform of the first drawn shape, groups included.
    private static Matrix3x2 Placed(string body)
    {
        SvgNode node = SvgDocument.Parse(Svg(body)).RenderTree;
        Matrix3x2 transform = Matrix3x2.Identity;
        while (node is SvgGroup group)
        {
            transform = group.Transform * transform;
            node = group.Children[0];
        }

        return node.Transform * transform;
    }

    private static float StrokeWidth(string body) => First<SvgPath>(SvgDocument.Parse(Svg(body, 1000)).RenderTree).Stroke!.Width;

    [Theory]
    [InlineData("<?a?>")]
    [InlineData("<!--a-->")]
    public void ItemsThatAreNotElementsAreLimitedToo(string item)
    {
        SvgLoadOptions options = new() { Context = new EgamiContext { Limits = SafetyLimits.Default with { MaxTotalBytes = 1 << 20 } } };
        string svg = $"<svg {Ns} width=\"1\" height=\"1\">{string.Concat(Enumerable.Repeat(item, 50_000))}</svg>";

        Assert.Throws<SvgException>(() => SvgDocument.Parse(svg, options));
    }

    [Fact]
    public void ElementsWithoutAPrefixAreSavedWithoutOne()
    {
        SvgDocument document = SvgDocument.Parse($"<svg {Ns} xmlns:svg=\"http://www.w3.org/2000/svg\"><g><path d=\"M0 0h1\"/></g></svg>");
        using MemoryStream stream = new();
        document.Save(stream);
        string saved = Encoding.UTF8.GetString(stream.ToArray());

        Assert.Contains("<g>", saved, StringComparison.Ordinal);
        Assert.DoesNotContain("<svg:", saved, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<rect width=\"10\" height=\"10\" style=\"transform-origin:1in 0;transform:scale(2)\"/>", -96f)]
    [InlineData("<rect width=\"10\" height=\"10\" style=\"font-size:16px;transform-origin:2em 0;transform:scale(2)\"/>", -32f)]
    [InlineData("<rect x=\"100\" y=\"100\" width=\"50\" height=\"50\" style=\"transform-box:fill-box;transform-origin:10px 10px;transform:scale(2)\"/>", -110f)]
    [InlineData("<rect width=\"20\" height=\"20\" style=\"transform:translate(calc(50% - 10px), 0)\"/>", 90f)]
    public void CssTransformsResolveTheirLengths(string body, float x) => Assert.Equal(x, Placed(body).M31, 0.001f);

    [Theory]
    [InlineData("rect{font-size:30px}rect{font-size:bogus}")]
    [InlineData("rect{font-size:30px;font-size:-1px}")]
    public void AnInvalidDeclarationDoesNotWin(string css) =>
        Assert.Equal(30, StrokeWidth($"<style>{css}</style><rect width=\"1\" height=\"1\" style=\"stroke:red;stroke-width:1em\"/>"), 0.001f);

    [Theory]
    [InlineData("display:none;display:12")]
    [InlineData("display:none;display:\"x\"")]
    public void AnInvalidDisplayDoesNotShow(string style) =>
        Assert.Null(Find<SvgPath>(SvgDocument.Parse(Svg($"<rect width=\"1\" height=\"1\" style='{style}'/>")).RenderTree));

    [Fact]
    public void AUnitlessFontSizeStillCounts() =>
        Assert.Equal(40, StrokeWidth("<g font-size=\"40\"><rect width=\"1\" height=\"1\" style=\"stroke:red;stroke-width:1em\"/></g>"), 0.001f);

    [Fact]
    public void AFontFaceInALayerIsLoaded()
    {
        string font = Convert.ToBase64String(File.ReadAllBytes(SvgCanvasTests.FontPath("NotoSans-Regular.ttf")));
        string svg = Svg($"<style>@layer base {{ @font-face {{ font-family: Foo; src: url(data:font/ttf;base64,{font}) }} }} text {{ font-family: Foo }}</style><text y=\"20\">A</text>");

        SvgDocument.Parse(svg, new SvgLoadOptions { Strict = true, Fonts = new SvgFontOptions { UseSystemFonts = false } });
    }

    [Theory]
    [InlineData("min(50%, 100px)")]
    [InlineData("max(50%, 100px)")]
    [InlineData("clamp(10px, 50%, 100px)")]
    public void APercentageInMinMaxOrClampIsNotTakenAsLinear(string width) =>
        Assert.Equal(7, StrokeWidth($"<style>rect{{stroke:red;stroke-width:7px}}rect{{stroke-width:{width}}}</style><rect width=\"1\" height=\"1\"/>"), 0.001f);

    [Theory]
    [InlineData("xmlns:cp=\"http://c2pa.org/manifest\"", "<metadata><cp:manifest>{0}</cp:manifest></metadata>")]
    [InlineData("", "<metadata xmlns:c2pa=\"http://c2pa.org/manifest\"><c2pa:manifest>{0}</c2pa:manifest></metadata>")]
    [InlineData("", "<metadata xmlns:m='http://c2pa.org/manifest'><m:manifest>{0}</m:manifest></metadata>")]
    [InlineData("", "<metadata><manifest xmlns='http://c2pa.org/manifest'>{0}</manifest></metadata>")]
    public void AManifestIsFoundUnderWhateverNameBindsItsNamespace(string declaration, string body)
    {
        using ECDsa rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        CertificateRequest rootRequest = new("CN=Test root", rootKey, HashAlgorithmName.SHA256);
        rootRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        rootRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        rootRequest.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(rootRequest.PublicKey, false));
        using X509Certificate2 root = rootRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddYears(1));
        CertificateRequest request = new("CN=Test signer", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.36")], false));
        request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(root, true, false));
        using X509Certificate2 certificate = request.Create(root, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(300), [1, 2, 3, 4]);
        C2paSigner signer = C2paSigner.Create(key, [certificate.RawData, root.RawData]);

        string signed = Sign($"<svg {Ns} width=\"1\" height=\"1\"/>", signer);
        int from = signed.IndexOf('>', signed.IndexOf("<c2pa:manifest", StringComparison.Ordinal)) + 1;
        string store = signed[from..signed.IndexOf("</c2pa:manifest>", StringComparison.Ordinal)];
        string moved = $"<svg {Ns} {declaration} width=\"1\" height=\"1\">{string.Format(System.Globalization.CultureInfo.InvariantCulture, body, store)}</svg>";

        // The store is found where it is (its hash no longer matches), and signing again replaces it.
        Assert.NotNull(Verify(moved));
        C2paVerification? verification = Verify(Sign(moved, signer));

        Assert.NotNull(verification);
        Assert.Contains(verification.Status, s => s.Code == "assertion.dataHash.match");
    }

    private static string Sign(string svg, C2paSigner signer)
    {
        using MemoryStream output = new();
        SvgDocument.SignContentCredentials(new MemoryStream(Encoding.UTF8.GetBytes(svg), false), output, signer);
        return Encoding.UTF8.GetString(output.ToArray());
    }

    private static C2paVerification? Verify(string svg) =>
        SvgDocument.VerifyContentCredentials(new MemoryStream(Encoding.UTF8.GetBytes(svg), false));

    [Fact]
    public void FreezingAMixedPercentageAndLengthKeepsThePlace()
    {
        SvgDocument document = SvgDocument.Parse(Svg("<style>@keyframes m { from { x: 10% } to { x: 60px } } rect { animation: m 2s linear }</style><rect width=\"10\" height=\"10\"/>", 100, 100));
        SvgDocument frozen = document.Freeze(TimeSpan.FromSeconds(1));
        using MemoryStream stream = new();
        frozen.Save(stream);
        stream.Position = 0;

        SvgDocument read = SvgDocument.Load(stream, new SvgLoadOptions { Strict = true });

        Assert.Equal(35, First<SvgPath>(read.RenderTree).Path.Bounds.Left, 0.001f);
    }

    [Fact]
    public void ALinkedFolderDoesNotLeadOutOfTheResolversFolder()
    {
        string root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "egami-" + Guid.NewGuid().ToString("N"));
        string inside = System.IO.Path.Combine(root, "in"), outside = System.IO.Path.Combine(root, "out");
        Directory.CreateDirectory(inside);
        Directory.CreateDirectory(outside);
        try
        {
            File.WriteAllText(System.IO.Path.Combine(outside, "other.txt"), "other");
            File.WriteAllText(System.IO.Path.Combine(inside, "own.txt"), "own");
            Link(System.IO.Path.Combine(inside, "link"), outside);

            Func<Uri, Stream?> resolve = SvgResolvers.SameDirectory(inside);
            using Stream? own = resolve(new Uri(System.IO.Path.Combine(inside, "own.txt")));
            using Stream? other = resolve(new Uri(System.IO.Path.Combine(inside, "link", "other.txt")));

            Assert.NotNull(own);
            Assert.Null(other);
        }
        finally
        {
            string link = System.IO.Path.Combine(inside, "link");
            if (Directory.Exists(link))
            {
                Directory.Delete(link);
            }

            Directory.Delete(root, recursive: true);
        }
    }

    // A symbolic link, or on Windows a junction, which needs no privilege.
    private static void Link(string path, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(path, target);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (OperatingSystem.IsWindows())
            {
                System.Diagnostics.ProcessStartInfo start = new("cmd", ["/c", "mklink", "/J", path, target]) { RedirectStandardOutput = true, CreateNoWindow = true };
                using System.Diagnostics.Process process = System.Diagnostics.Process.Start(start)!;
                process.StandardOutput.ReadToEnd();
                process.WaitForExit();
            }

            if (!Directory.Exists(path))
            {
                Assert.Skip("This machine does not allow links.");
            }
        }
    }

    [Theory]
    [InlineData("<rect id=\"glyph5\" x=\"0\" y=\"-1000\" width=\"1000\" height=\"1000\" fill=\"currentColor\"/>", "viewBox=\"0 0 1000 1000\"", 1f)]
    [InlineData("<rect id=\"glyph5\" x=\"0\" y=\"-2048\" width=\"2048\" height=\"2048\" fill=\"context-fill\"/>", "", 1f)]
    [InlineData("<rect id=\"glyph5\" x=\"0\" y=\"-2048\" width=\"2048\" height=\"2048\" fill=\"context-fill\"/>", "", 0f)]
    public void AGlyphDocumentFillsTheEmWithTheTextsColor(string body, string viewBox, float red)
    {
        Typeface face = Typeface.FromMemory(WithSvgTable(File.ReadAllBytes(SvgCanvasTests.FontPath("NotoSans-Regular.ttf")), 5, $"<svg {Ns} {viewBox}>{body}</svg>"));
        float em = face.UnitsPerEm;
        using Raster<Rgba8> raster = Raster.Create(20, 20, new Rgba8(255, 255, 255, 255));
        using (RasterCanvas<Rgba8> canvas = raster.CreateCanvas())
        {
            Assert.True(SvgGlyphRenderer.Instance.TryDraw(canvas, new Font(face, 20), 5, Matrix3x2.CreateTranslation(0, 20), new SolidPaint(new RgbaF32(red, 0, 0, 0.5f))));
        }

        Assert.Equal(em, face.UnitsPerEm);
        foreach ((int x, int y) in new[] { (1, 1), (18, 18) })
        {
            Rgba8 pixel = raster.Row(y)[x];
            Assert.InRange(pixel.R, red == 1 ? 255 : 126, red == 1 ? 255 : 129);
            Assert.InRange(pixel.G, 126, 129);
        }
    }

    // A TrueType font with an SVG table holding one document for one glyph.
    private static byte[] WithSvgTable(byte[] font, ushort glyph, string document)
    {
        byte[] data = Encoding.UTF8.GetBytes(document);
        byte[] table = new byte[24 + data.Length];
        BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(2), 10);
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(10), 1);
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(12), glyph);
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(14), glyph);
        BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(16), 14);
        BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(20), (uint)data.Length);
        data.CopyTo(table.AsSpan(24));

        int count = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
        List<(uint Tag, byte[] Data)> tables = [(0x53564720, table)];
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> record = font.AsSpan(12 + (16 * i), 16);
            int offset = (int)BinaryPrimitives.ReadUInt32BigEndian(record[8..]);
            int length = (int)BinaryPrimitives.ReadUInt32BigEndian(record[12..]);
            tables.Add((BinaryPrimitives.ReadUInt32BigEndian(record), font.AsSpan(offset, length).ToArray()));
        }

        tables.Sort((a, b) => a.Tag.CompareTo(b.Tag));
        using MemoryStream output = new();
        byte[] header = new byte[12 + (16 * tables.Count)];
        font.AsSpan(0, 4).CopyTo(header);
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(4), (ushort)tables.Count);
        int at = header.Length;
        for (int i = 0; i < tables.Count; i++)
        {
            Span<byte> record = header.AsSpan(12 + (16 * i), 16);
            BinaryPrimitives.WriteUInt32BigEndian(record, tables[i].Tag);
            BinaryPrimitives.WriteUInt32BigEndian(record[8..], (uint)at);
            BinaryPrimitives.WriteUInt32BigEndian(record[12..], (uint)tables[i].Data.Length);
            at += (tables[i].Data.Length + 3) & ~3;
        }

        output.Write(header);
        foreach ((_, byte[] bytes) in tables)
        {
            output.Write(bytes);
            output.Write(new byte[(-bytes.Length) & 3]);
        }

        return output.ToArray();
    }
}

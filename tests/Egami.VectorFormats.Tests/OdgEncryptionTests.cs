using Egami.Pixels;

namespace Egami.VectorFormats.Tests;

/// <summary>Encrypted drawings: AES-CBC with PBKDF2, Blowfish CFB, and LibreOffice's AES-GCM with Argon2id.</summary>
public class OdgEncryptionTests
{
    private const string Page =
        "<draw:page draw:master-page-name=\"Default\"><draw:rect draw:style-name=\"gr1\" svg:width=\"100mm\" svg:height=\"50mm\"/></draw:page>";

    private const string Automatic =
        "<style:style style:name=\"gr1\" style:family=\"graphic\"><style:graphic-properties draw:fill=\"solid\" draw:fill-color=\"#ff0000\" draw:stroke=\"none\"/></style:style>";

    [Theory]
    [InlineData(OdgCipher.AesCbc)]
    [InlineData(OdgCipher.Blowfish)]
    [InlineData(OdgCipher.AesGcmArgon2id)]
    public void AnEncryptedDrawingReadsWithItsPassword(OdgCipher cipher)
    {
        byte[] data = OdgFiles.Encrypt(OdgFiles.Unzip(OdgFiles.Package(Page, automatic: Automatic)), "secret", cipher);
        VectorDrawing drawing = VectorDrawing.Load(data, new VectorLoadOptions { Password = "secret" });

        using Raster<Rgba8> raster = drawing.Pages[0].Rasterize<Rgba8>(new VectorRenderOptions { Dpi = 25.4f });
        Assert.Equal(new Rgba8(255, 0, 0, 255), raster.GetPixel(50, 25));
        Assert.Null(drawing.Thumbnail);
    }

    [Theory]
    [InlineData(OdgCipher.AesCbc)]
    [InlineData(OdgCipher.Blowfish)]
    [InlineData(OdgCipher.AesGcmArgon2id)]
    public void AMissingOrWrongPasswordThrows(OdgCipher cipher)
    {
        byte[] data = OdgFiles.Encrypt(OdgFiles.Unzip(OdgFiles.Package(Page, automatic: Automatic)), "secret", cipher);

        VectorPasswordException missing = Assert.Throws<VectorPasswordException>(() => VectorDrawing.Load(data));
        Assert.False(missing.WrongPassword);
        VectorPasswordException wrong = Assert.Throws<VectorPasswordException>(() => VectorDrawing.Load(data, new VectorLoadOptions { Password = "guess" }));
        Assert.True(wrong.WrongPassword);
    }

    [Fact]
    public void TheFormatTakesThePasswordFromTheDecodeOptions()
    {
        byte[] data = OdgFiles.Encrypt(OdgFiles.Unzip(OdgFiles.Package(Page, automatic: Automatic)), "secret", OdgCipher.AesCbc);
        EgamiContext context = EgamiContext.Default.WithFormat(VectorFormat.Odg);

        using Raster<Rgba8> raster = Raster.Load<Rgba8>(data, context, new VectorDecodeOptions { Password = "secret", Dpi = 25.4f });
        Assert.Equal(new Rgba8(255, 0, 0, 255), raster.GetPixel(50, 25));
        Assert.Throws<VectorPasswordException>(() => Raster.Load<Rgba8>(data, context));
    }
}

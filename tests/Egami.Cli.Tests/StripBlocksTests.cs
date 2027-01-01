using Egami.Formats;
using Egami.Formats.Ani;
using Egami.Formats.Extended;
using Egami.Formats.Extended.Dpx;
using Egami.Formats.Extended.Fits;
using Egami.Formats.Extended.Raw;
using Egami.Formats.Extended.Sgi;
using Egami.Formats.Gif;
using Egami.Formats.Jpeg;
using Egami.Formats.Png;
using Egami.Formats.Tga;
using Egami.Formats.Webp;
using Egami.Pixels;

namespace Egami.Cli.Tests;

/// <summary><c>--strip</c> leaves out the blocks a format's details keep, as the writers' own StripMetadata does.</summary>
public sealed class StripBlocksTests : IDisposable
{
    private readonly Tool _tool = new();

    public void Dispose() => _tool.Dispose();

    [Theory]
    [InlineData("png", false)]
    [InlineData("png", true)]
    [InlineData("webp", false)]
    [InlineData("gif", false)]
    [InlineData("tga", false)]
    [InlineData("jpg", false)]
    [InlineData("ani", false)]
    public void StripLeavesOutKeptBlocks(string extension, bool indexed)
    {
        string name = "in." + extension;
        Make(_tool.PathOf(name), indexed);
        Assert.True(Holds(_tool.PathOf(name)));

        ToolRun run = _tool.Run("convert", name, "-o", "out." + extension, "--strip");
        Assert.Equal(0, run.Code);
        Assert.False(Holds(_tool.PathOf("out." + extension)));
    }

    [Theory]
    [InlineData("png")]
    [InlineData("jpg")]
    [InlineData("ani")]
    public void ASaveAfterAStrippingSaveGetsTheBlocksBack(string extension)
    {
        string name = "in." + extension;
        Make(_tool.PathOf(name), indexed: false);
        ToolRun run = _tool.Run("run", name, "save", "bare." + extension, "--strip", "+", "save", "kept." + extension);
        Assert.Equal(0, run.Code);
        Assert.False(Holds(_tool.PathOf("bare." + extension)));
        Assert.True(Holds(_tool.PathOf("kept." + extension)));
    }

    [Fact]
    public void StripToDngLeavesOutTheCamera()
    {
        using (Raster<Gray16> mosaic = Raster.Create(64, 48, new Gray16(4000)))
        {
            mosaic.Metadata.FormatDetails = new RawDetails
            {
                Output = RawOutput.Mosaic,
                CfaPattern = "RGGB",
                CfaWidth = 2,
                CfaHeight = 2,
                BlackLevels = [512],
                WhiteLevels = [16383],
                AsShotNeutral = [0.5, 1, 0.6],
                Make = "Marked Maker",
                Model = "Camera",
            };
            using FileStream file = File.Create(_tool.PathOf("source.dng"));
            mosaic.Save(file, RawFormat.Info);
        }

        Assert.True(Names(_tool.PathOf("source.dng")));
        ToolRun run = _tool.Run("convert", "source.dng", "-o", "out.dng", "--strip");
        Assert.True(run.Code == 0, run.Error);
        Assert.False(Names(_tool.PathOf("out.dng")));

        // The maker on its own: the unique camera model, which a DNG must have, holds it with the model.
        static bool Names(string path) => File.ReadAllBytes(path).AsSpan().IndexOf("Marked Maker\0"u8) >= 0;
    }

    [Theory]
    [InlineData("dpx")]
    [InlineData("cin")]
    [InlineData("fits")]
    [InlineData("sgi")]
    public void StripLeavesOutTheNamesInAHeader(string extension)
    {
        EgamiContext context = new EgamiContext().WithExtendedFormats();
        string name = "in." + extension;
        using (Raster<Rgb8> image = Raster.Create(4, 4, new Rgb8(200, 10, 10)))
        {
            image.Metadata.FormatDetails = extension switch
            {
                "dpx" => new DpxDetails { Creator = "Marked Maker" },
                "cin" => new CineonDetails { Label = "Marked Maker" },
                "fits" => new FitsDetails { Header = new FitsHeader([new FitsCard("OBSERVER", "Marked Maker")]) },
                _ => new SgiDetails { Name = "Marked Maker" },
            };
            using FileStream file = File.Create(_tool.PathOf(name));
            image.Save(file, context.Formats.Single(f => f.Extensions.Contains(extension)));
        }

        Assert.True(Names(_tool.PathOf(name)));
        ToolRun run = _tool.Run("run", name, "save", "bare." + extension, "--strip", "+", "save", "kept." + extension);
        Assert.True(run.Code == 0, run.Error);
        Assert.False(Names(_tool.PathOf("bare." + extension)));
        Assert.True(Names(_tool.PathOf("kept." + extension)));

        static bool Names(string path) => File.ReadAllBytes(path).AsSpan().IndexOf("Marked Maker"u8) >= 0;
    }

    // A file with one block of the kind its format keeps in its details.
    private static void Make(string path, bool indexed)
    {
        using Raster<Rgb8> image = Raster.Create(4, 4, new Rgb8(200, 10, 10));
        switch (Path.GetExtension(path))
        {
            case ".png":
                PngDetails png = new() { ColorType = indexed ? PngColorType.Palette : PngColorType.Rgb, BitDepth = 8, Palette = indexed ? new[] { new Rgba8(200, 10, 10, 255) } : default };
                png.OtherChunks.Add(new PngChunk("prVt", new byte[] { 1, 2, 3 }, PngChunkPosition.BeforeImageData));
                image.Metadata.FormatDetails = png;
                break;
            case ".webp":
                WebpDetails webp = new() { Lossless = true };
                webp.OtherChunks.Add(new WebpChunk("PRVT", new byte[] { 1, 2, 3, 4 }, WebpChunkPosition.AfterImageData));
                image.Metadata.FormatDetails = webp;
                break;
            case ".gif":
                GifDetails gif = new();
                gif.OtherExtensions.Add(new GifApplicationExtension("PRIVATE1.00", new byte[] { 1, 2, 3 }));
                image.Metadata.FormatDetails = gif;
                break;
            case ".jpg":
                // One Photoshop image resource, a URL (0x040B), which is not the IPTC one.
                byte[] resource = [.. "8BIM"u8, 4, 11, 0, 0, 0, 0, 0, 4, .. "here"u8];
                image.Metadata.FormatDetails = new JpegDetails { PhotoshopResources = resource };
                break;
            case ".ani":
                image.Metadata.FormatDetails = new AniDetails { Title = "A title", Artist = "An artist" };
                break;
            default:
                image.Metadata.FormatDetails = new TgaDetails { ImageId = new byte[] { 1, 2, 3 } };
                break;
        }

        image.Save(path);
    }

    private static bool Holds(string path)
    {
        using Raster image = Raster.Load(path);
        return image.Metadata.FormatDetails switch
        {
            PngDetails png => png.OtherChunks.Any(c => c.Type == "prVt"),
            WebpDetails webp => webp.OtherChunks.Count > 0,
            GifDetails gif => gif.OtherExtensions.Count > 0,
            TgaDetails tga => tga.ImageId.Length > 0,
            JpegDetails jpeg => jpeg.PhotoshopResources.Length > 0,
            AniDetails ani => ani.Title is not null || ani.Artist is not null,
            _ => false,
        };
    }
}

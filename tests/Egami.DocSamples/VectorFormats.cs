using System.IO.Compression;

using Egami.Drawing;
using Egami.Formats;
using Egami.Pixels;
using Egami.Svg;
using Egami.VectorFormats;

namespace Egami.DocSamples;

[Collection("Samples")]
public class VectorFormats
{
    private static string Sample => System.IO.Path.Combine(AppContext.BaseDirectory, "images", "drawing.fodg");

    private static string Corel => System.IO.Path.Combine(AppContext.BaseDirectory, "images", "drawing.cdr");

    private static string Locked => System.IO.Path.Combine(AppContext.BaseDirectory, "images", "locked.odg");

    private static string Bounce => System.IO.Path.Combine(AppContext.BaseDirectory, "images", "bounce.json");

    [Fact]
    public void LoadALottieAnimation()
    {
        string path = Bounce;
        #region lottie
        LottieAnimation animation = LottieAnimation.Load(path);
        Console.WriteLine($"{animation.Name}: {animation.Size.X} by {animation.Size.Y}, {animation.Duration.TotalSeconds} s at {animation.FrameRate} frames a second");
        foreach (LottieMarker marker in animation.Markers)
        {
            Console.WriteLine($"{marker.Name} at {marker.Time}");
        }

        // What the load left out, such as an expression or an effect.
        foreach (EgamiDiagnostic warning in animation.Warnings)
        {
            Console.WriteLine($"{warning.Id}: {warning.Message}");
        }

        // One moment, at twice the animation's size over white.
        using Raster<Rgba8> still = animation.Rasterize<Rgba8>(
            TimeSpan.FromSeconds(0.5), new LottieRenderOptions { Width = 400, Background = new RgbaF32(1, 1, 1, 1) });
        #endregion
        Assert.Equal((400, 400), (still.Width, still.Height));
        Assert.Equal("down", Assert.Single(animation.Markers).Name);
        Assert.Empty(animation.Warnings);
    }

    [Fact]
    public void SaveALottieAnimationAsAGif()
    {
        string path = Bounce;
        string output = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"egami-doc-{Guid.NewGuid():N}.gif");
        try
        {
            #region lottie-animation
            // Every frame at the file's rate, 30 a second at most, looping; transparent where nothing is drawn.
            using Raster<Rgba8> frames = LottieAnimation.Load(path).RasterizeAnimation<Rgba8>(
                new LottieAnimationOptions { Render = new LottieRenderOptions { Width = 100 } });
            frames.Save(output);
            #endregion
            Assert.True(frames.FrameCount > 30);
            Assert.Equal(0, frames.Metadata.LoopCount);
        }
        finally
        {
            File.Delete(output);
        }
    }

    [Fact]
    public void RenderLottieFramesOneAtATime()
    {
        ReadOnlyMemory<byte> data = File.ReadAllBytes(Bounce);
        int count = 0;
        #region lottie-frames
        // One frame at a time, so a long animation never holds them all; each raster is yours to dispose.
        LottieAnimation animation = LottieAnimation.Load(data);
        foreach (LottieFrame<Rgba8> frame in animation.RenderFrames<Rgba8>(new LottieAnimationOptions { FrameRate = 10 }))
        {
            using (frame.Raster)
            {
                Console.WriteLine($"{frame.Time}: shown for {frame.Duration}");
                count++;
            }
        }
        #endregion
        Assert.Equal(20, count);
    }

    [Fact]
    public void DrawALottieFrameOnACanvas()
    {
        LottieAnimation animation = LottieAnimation.Load(Bounce);
        #region lottie-draw
        // Stretched to the box. The same call draws on a PDF page, where shapes stay vector.
        using Raster<Rgba8> sheet = Raster.Create<Rgba8>(600, 400);
        using RasterCanvas<Rgba8> canvas = sheet.CreateCanvas();
        animation.Draw(canvas, new RectF(20, 20, 200, 200), TimeSpan.FromSeconds(1));
        #endregion
        Assert.Equal(0, sheet.GetPixel(400, 300).A);
        Assert.NotEqual(0, sheet.GetPixel(120, 210).A);
    }

    [Fact]
    public void LoadALottieAnimationWithItsPictures()
    {
        string path = Bounce;
        #region lottie-resolver
        // Nothing outside the file is opened unless a resolver allows it; this one allows the files of one folder.
        string folder = System.IO.Path.GetDirectoryName(path)!;
        using FileStream stream = File.OpenRead(path);
        LottieAnimation animation = LottieAnimation.Load(stream, new LottieLoadOptions
        {
            Resolver = SvgResolvers.SameDirectory(folder),
            BaseUri = new Uri(System.IO.Path.GetFullPath(path)),
        });

        // Or as an image format, so Raster.Load reads .json animations.
        EgamiContext context = EgamiContext.Default.WithFormat(VectorFormat.Lottie);
        using Raster loaded = Raster.Load(path, context);
        #endregion
        Assert.Equal(200, (int)animation.Size.X);
        Assert.True(loaded.FrameCount > 30);
    }

    // A .lottie package of one square whose colour is the slot "brand", with a theme that makes it blue.
    private static void WritePackage(string path)
    {
        const string Animation = """{"v":"5.7.0","w":100,"h":100,"fr":10,"ip":0,"op":10,"slots":{"brand":{"p":{"a":0,"k":[1,0,0]}}},"layers":[{"ty":4,"ip":0,"op":10,"ks":{},"shapes":[{"ty":"rc","p":{"a":0,"k":[50,50]},"s":{"a":0,"k":[60,60]}},{"ty":"fl","c":{"a":0,"k":[1,0,0],"sid":"brand"},"o":{"a":0,"k":100}}]}]}""";
        using ZipArchive zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach ((string name, string content) in new[]
        {
            ("manifest.json", """{"version":"2","animations":[{"id":"square"}],"themes":[{"id":"night"}]}"""),
            ("a/square.json", Animation),
            ("t/night.json", """{"rules":[{"id":"brand","type":"Color","value":[0,0,1]}]}"""),
        })
        {
            using StreamWriter writer = new(zip.CreateEntry(name).Open());
            writer.Write(content);
        }
    }

    [Fact]
    public void ThemeAndFillALottiePackage()
    {
        string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"egami-doc-{Guid.NewGuid():N}.lottie");
        WritePackage(path);
        try
        {
            #region lottie-slots
            // What a .lottie package holds, and one of its themes applied.
            LottieAnimation night = LottieAnimation.Load(path, new LottieLoadOptions { ThemeId = "night" });
            Console.WriteLine($"{night.AnimationId} of {string.Join(", ", night.AnimationIds)}; themes: {string.Join(", ", night.ThemeIds)}");

            // A value of your own for a slot, which comes before the theme's.
            LottieAnimation green = LottieAnimation.Load(path, new LottieLoadOptions
            {
                Slots = new Dictionary<string, LottieSlotValue> { ["brand"] = LottieSlotValue.FromColor(new RgbaF32(0, 0.5f, 0, 1)) },
            });
            #endregion
            using Raster<Rgba8> blue = night.Rasterize<Rgba8>(), own = green.Rasterize<Rgba8>();
            Assert.Equal(new Rgba8(0, 0, 255, 255), blue.GetPixel(50, 50));
            Assert.Equal(128, own.GetPixel(50, 50).G);

            #region lottie-format
            // Raster.Load reads .json, .lottie and .tgs once the format is registered; the options choose what to load.
            EgamiContext context = EgamiContext.Default.WithFormat(VectorFormat.Lottie);
            using Raster moment = Raster.Load(path, context, new LottieDecodeOptions { ThemeId = "night", Time = TimeSpan.FromSeconds(0.5), Scale = 2 });
            #endregion
            Assert.Equal((200, 1), (moment.Width, moment.FrameCount));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void LoadADrawing()
    {
        string path = Sample;
        #region load
        // .odg and .otg packages and flat .fodg files alike; the format is found from the bytes.
        VectorDrawing drawing = VectorDrawing.Load(path);
        Console.WriteLine($"{drawing.Kind}, {drawing.Pages.Count} pages");
        foreach (VectorPage page in drawing.Pages)
        {
            // Sizes are in points, 72 to the inch.
            Console.WriteLine($"{page.Name}: {page.Size.X} by {page.Size.Y} points");
        }

        // Anything the reader skipped or drew differently, such as a linked picture or a 3D scene.
        foreach (EgamiDiagnostic warning in drawing.Warnings)
        {
            Console.WriteLine($"{warning.Id}: {warning.Message}");
        }
        #endregion
        Assert.Equal(2, drawing.Pages.Count);
    }

    [Fact]
    public void RasterizeAPage()
    {
        string output = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"egami-doc-{Guid.NewGuid():N}.png");
        string path = Sample;
        try
        {
            #region rasterize
            VectorDrawing drawing = VectorDrawing.Load(path);

            // At 150 DPI over white (the default background); text uses the installed fonts.
            using Raster<Rgba8> image = drawing.Pages[0].Rasterize<Rgba8>(new VectorRenderOptions { Dpi = 150 });
            image.Save(output);
            #endregion
            Assert.Equal(874, image.Width);
        }
        finally
        {
            File.Delete(output);
        }
    }

    [Fact]
    public void DrawOntoACanvas()
    {
        string path = Sample;
        #region draw
        VectorPage page = VectorDrawing.Load(path).Pages[1];

        // The page is stretched to the box. The same call draws on a PDF page, where it stays vector.
        using Raster<Rgba8> sheet = Raster.Create<Rgba8>(600, 400);
        using RasterCanvas<Rgba8> canvas = sheet.CreateCanvas();
        canvas.Clear(new RgbaF32(1, 1, 1, 1));
        page.Draw(canvas, new RectF(20, 20, 280, 200));
        #endregion
        Assert.Equal(new Rgba8(255, 255, 255, 255), sheet.GetPixel(400, 300));
    }

    [Fact]
    public void LoadACorelDrawDrawing()
    {
        string path = Corel;
        #region cdr
        // CorelDRAW 3 to 2024 drawings load the same way: RIFF files and the ZIP files of X4 and later.
        VectorDrawing drawing = VectorDrawing.Load(path);
        Console.WriteLine($"{drawing.Kind}: {drawing.Pages.Count} page, {drawing.Pages[0].Size.X / 72} by {drawing.Pages[0].Size.Y / 72} inches");
        using Raster<Rgba8> raster = drawing.Pages[0].Rasterize<Rgba8>(new VectorRenderOptions { Dpi = 150 });

        // Registered in a context, they load like any image, as OpenDocument drawings do.
        EgamiContext context = EgamiContext.Default.WithFormat(VectorFormat.Odg).WithFormat(VectorFormat.Cdr).WithFormat(VectorFormat.Cmx);
        using Raster image = Raster.Load(path, context, new VectorDecodeOptions { Dpi = 72 });
        #endregion
        Assert.Equal(VectorDrawingKind.Cdr, drawing.Kind);
        Assert.Equal((1500, 750), (raster.Width, raster.Height));
        Assert.Equal(720, image.Width);
    }

    [Fact]
    public void ReadThroughTheFormat()
    {
        string path = Sample;
        #region format
        // Registered in a context, drawings load like any image: page 2 at 200 DPI here.
        EgamiContext context = EgamiContext.Default.WithFormat(VectorFormat.Odg);
        RasterInfo info = Raster.Probe(path, context);
        Console.WriteLine($"{info.Format.Name}: {info.FrameCount} pages");

        using Raster image = Raster.Load(path, context, new VectorDecodeOptions { Dpi = 200, Frames = 1..2 });
        #endregion
        Assert.Equal(2, info.FrameCount);
        Assert.Equal(1165, image.Width);
    }

    [Fact]
    public void OpenAnEncryptedDrawing()
    {
        string path = Locked;
        #region password
        VectorDrawing drawing;
        try
        {
            drawing = VectorDrawing.Load(path);
        }
        catch (VectorPasswordException error) when (!error.WrongPassword)
        {
            // Encrypted with a password (AES or the older Blowfish): ask for it and load again.
            drawing = VectorDrawing.Load(path, new VectorLoadOptions { Password = "fuzz" });
        }
        #endregion
        Assert.NotEmpty(drawing.Pages);
    }

    [Fact]
    public void ShowAndHideLayers()
    {
        string path = Sample;
        #region layers
        VectorDrawing drawing = VectorDrawing.Load(path);
        foreach (VectorLayer layer in drawing.Layers)
        {
            Console.WriteLine($"{layer.Name}: {(layer.Visible ? "shown" : "hidden")}{(layer.Printable ? "" : ", not printed")}");
        }

        // Layers draw as the file says unless named here: show the hidden notes, hide the background.
        using Raster<Rgba8> image = drawing.Pages[0].Rasterize<Rgba8>(new VectorRenderOptions
        {
            LayerVisibility = new Dictionary<string, bool> { ["Notes"] = true, ["background"] = false },
        });
        #endregion
        Assert.Contains(drawing.Layers, l => l is { Name: "Notes", Visible: false });
    }
}

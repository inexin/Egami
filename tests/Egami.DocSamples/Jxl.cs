using Egami.Formats;
using Egami.Formats.Jxl;
using Egami.Pixels;
using Egami.Streaming;

namespace Egami.DocSamples;

[Collection("Samples")]
public class Jxl
{
    [Fact]
    public void Probe()
    {
        using SampleFiles files = new();

        #region probe
        // The headers alone: size, natural pixel type, orientation and frame count, without decoding any pixels.
        RasterInfo info = Raster.Probe("duck.jxl");
        bool isJxl = info.Format == JxlFormat.Info;
        long bytes = info.EstimatedBytes;                       // what a full load would allocate
        #endregion

        Assert.True(isJxl);
        Assert.Equal((640, 480, 1), (info.Width, info.Height, info.FrameCount));
        Assert.Equal(640L * 480 * 3, bytes);
    }

    [Fact]
    public void Layers()
    {
        using SampleFiles files = new();

        #region layers
        // An animation loads as its frames, blended onto the canvas, each with its delay.
        using Raster animation = Raster.Load("sprite.jxl");
        int frames = animation.FrameCount;

        // The layers before blending, for an editor: each at its own size and place.
        IReadOnlyList<JxlLayer> layers = JxlImage.ReadLayers("sprite.jxl");
        foreach (JxlLayer layer in layers)
        {
            Console.WriteLine($"{layer.Raster.Width}x{layer.Raster.Height} at {layer.X},{layer.Y}: {layer.Blend}, {layer.Duration.TotalMilliseconds} ms");
            layer.Dispose();
        }

        // The preview some files carry for quick display, or null.
        using Raster? preview = JxlImage.ReadPreview("duck.jxl");

        // A lossy still at an eighth of its size, from its LF image alone.
        using Raster thumbnail = Raster.Load("duck.jxl", options: new JxlReaderOptions { MaxDownscale = 8 });
        #endregion

        Assert.Equal(6, frames);
        Assert.Equal(6, layers.Count);
        Assert.Null(preview);
        Assert.Equal((80, 60), (thumbnail.Width, thumbnail.Height));
    }

    [Fact]
    public void ExtraChannels()
    {
        using SampleFiles files = new();

        #region extra-channels
        // Alpha joins the pixels (straight, even when the file premultiplies); other extra channels are listed in the details.
        using Raster image = Raster.Load("sprite.jxl");
        JxlDetails details = (JxlDetails)image.Metadata.FormatDetails!;
        foreach (JxlExtraChannel channel in details.ExtraChannels)
        {
            Console.WriteLine($"{channel.Kind} '{channel.Name}', {channel.BitsPerSample} bits");
        }

        // Any one of them alone, such as depth or a selection mask, as gray floats.
        using Raster<GrayF32> alpha = JxlImage.ReadExtraChannel("sprite.jxl", 0);

        // Spot colors are mixed into the color as djxl does, unless turned off.
        using Raster plain = Raster.Load("sprite.jxl", options: new JxlReaderOptions { RenderSpotColors = false });
        #endregion

        Assert.Equal(JxlExtraChannelKind.Alpha, details.ExtraChannels[0].Kind);
        Assert.Equal((image.Width, image.Height), (alpha.Width, alpha.Height));
    }

    [Fact]
    public void Recompress()
    {
        using SampleFiles files = new();

        #region recompress
        // A JPEG becomes a JPEG XL file about a fifth smaller with the same pixels, and comes back byte for byte.
        JxlImage.RecompressJpeg("duck.jpg", "duck.jxl");
        JxlImage.ReconstructJpeg("duck.jxl", "duck-again.jpg");
        #endregion

        Assert.Equal(File.ReadAllBytes("duck.jpg"), File.ReadAllBytes("duck-again.jpg"));
        Assert.True(new FileInfo("duck.jxl").Length < new FileInfo("duck.jpg").Length);
    }

    [Fact]
    public void Reconstruct()
    {
        using SampleFiles files = new();

        #region reconstruct
        // A JPEG recompressed into JPEG XL loads as pixels like any other file, and gives its JPEG back byte for byte.
        using Raster image = Raster.Load("recompressed.jxl");
        if (((JxlDetails)image.Metadata.FormatDetails!).HasJpegReconstruction)
        {
            JxlImage.ReconstructJpeg("recompressed.jxl", "original.jpg");
        }
        #endregion

        Assert.True(File.Exists("original.jpg"));
        using Raster jpeg = Raster.Load("original.jpg");
        Assert.Equal((image.Width, image.Height), (jpeg.Width, jpeg.Height));
    }

    [Fact]
    public void Cookbook()
    {
        using SampleFiles files = new();

        #region cookbook-load
        // JPEG XL loads like any format: lossless, lossy, animated or recompressed from a JPEG, in its natural pixel type.
        using Raster duck = Raster.Load("duck.jxl");
        duck.Save("duck.png");
        #endregion

        #region cookbook-sdr
        // An HDR (PQ or HLG) file, tone mapped into sRGB as it loads; the peak comes from the file's intensity_target.
        using Raster<Rgb8> sdr = Raster.Load<Rgb8>("hdr.jxl", options: new ReaderOptions { ConvertColorTo = Egami.Colors.ColorProfile.Srgb });
        sdr.Save("hdr-as-sdr.jpg");
        #endregion

        #region save
        // Lossless JPEG XL, about the size cjxl -d 0 makes at the same effort (1 fastest to 7 smallest, 5 by default).
        using Raster photo = Raster.Load("duck.png");
        photo.Save("duck-lossless.jxl", new JxlWriterOptions { Lossless = true, Effort = 7 });
        #endregion

        Assert.True(File.Exists("duck.png"));
        Assert.True(File.Exists("hdr-as-sdr.jpg"));
        Assert.True(File.Exists("duck-lossless.jxl"));
    }

    [Fact]
    public void PartialDisplay()
    {
        using SampleFiles files = new();
        using (Raster duck = Raster.Load("duck.png"))
        {
            duck.Save("duck-download.jxl", new JxlWriterOptions { Lossless = false, Progressive = true });
        }

        byte[] file = File.ReadAllBytes("duck-download.jxl");
        int previews = 0;

        #region partial-display
        // A JPEG XL file shown while it downloads: each preview is what djxl's progressive flush shows of the bytes so far
        // (the LF image upsampled, then each pass and group as it arrives); the rows come once the last byte has.
        using RasterDecoder decoder = RasterDecoder.OpenIncremental();
        Raster<Rgba8>? view = null;
        foreach (byte[] chunk in file.Chunk(16384))
        {
            decoder.Append(chunk);
            if (decoder.HeaderRead)
            {
                view ??= Raster.Create<Rgba8>(decoder.Info.Width, decoder.Info.Height);
                if (decoder.RenderPreview(view))
                {
                    previews++; // show view
                }
            }
        }

        decoder.EndOfInput();
        decoder.ReadRows(view!); // the finished image
        #endregion

        view?.Dispose();
        Assert.True(previews > 0);
    }

    [Fact]
    public void SaveLossy()
    {
        using SampleFiles files = new();

        #region save-lossy
        // Lossy JPEG XL at cjxl's default: quality 90, which is distance 1.0 (visually lossless).
        using Raster photo = Raster.Load("duck.png");
        photo.Save("duck-lossy.jxl", new JxlWriterOptions { Lossless = false });

        // A distance as cjxl -d takes it instead of a quality, and more effort for a smaller file.
        photo.Save("duck-small.jxl", new JxlWriterOptions { Lossless = false, Distance = 2.5f, Effort = 7 });
        #endregion

        #region save-lossy-alpha
        // Alpha stays exact in lossy files by default, and fully transparent pixels keep their color.
        using Raster<Rgba8> logo = Raster.Load<Rgba8>("duck.png");
        logo.Save("logo.jxl", new JxlWriterOptions { Lossless = false, Quality = 85 });

        // Smaller: alpha coded lossy too, and the color under transparent pixels left to the encoder (as cjxl does).
        logo.Save("logo-small.jxl", new JxlWriterOptions { Lossless = false, AlphaDistance = 1, KeepTransparentColors = false });
        #endregion

        long png = new FileInfo("duck.png").Length;
        Assert.True(new FileInfo("duck-lossy.jxl").Length < png);
        Assert.True(new FileInfo("duck-small.jxl").Length < new FileInfo("duck-lossy.jxl").Length);
        using Raster back = Raster.Load("logo.jxl");
        Assert.Equal((photo.Width, photo.Height), (back.Width, back.Height));
        Assert.True(File.Exists("logo-small.jxl"));
    }

    [Fact]
    public void SaveLossyWithoutXyb()
    {
        using SampleFiles files = new();

        #region save-lossy-rgb
        // Lossy, but in the image's own colors rather than XYB: errors measured as plain sample differences (PSNR), for
        // scientific, medical or print data. Gray stays gray and CMYK keeps its inks and ICC profile.
        using Raster scan = Raster.Load("duck.png");
        scan.Save("scan-rgb.jxl", new JxlWriterOptions { Lossless = false, LossyMode = JxlLossyMode.Rgb, Distance = 0.5f });

        // Lossy Modular: the same colors coded with the squeeze transform, the format's own lossy Modular path.
        scan.Save("scan-modular.jxl", new JxlWriterOptions { Lossless = false, LossyMode = JxlLossyMode.Modular, Distance = 1 });
        #endregion

        using Raster rgb = Raster.Load("scan-rgb.jxl");
        Assert.False(((JxlDetails)rgb.Metadata.FormatDetails!).IsXybEncoded);
        Assert.True(new FileInfo("scan-modular.jxl").Length < new FileInfo("duck.png").Length);
    }

    [Fact]
    public void WriteAnimation()
    {
        using SampleFiles files = new();

        #region write-animation
        // A raster with several frames is saved as an animation: each frame cut to what changed, with its delay and the loop count.
        using Raster animation = Raster.Load("loop.gif");
        animation.Save("loop.jxl", new JxlWriterOptions { Lossless = true });

        // Or only the first frame, as a still.
        animation.Save("first.jxl", new JxlWriterOptions { Lossless = true, FirstFrameOnly = true });
        #endregion

        using Raster back = Raster.Load("loop.jxl");
        Assert.Equal(animation.FrameCount, back.FrameCount);
        Assert.Equal(1, Raster.Probe("first.jxl").FrameCount);
    }

    [Fact]
    public void WriteLayers()
    {
        using SampleFiles files = new();

        #region write-layers
        // Layers for an editor: each at its own place, blended onto the ones below, and named. ReadLayers gives them back.
        using Raster<Rgba8> photo = Raster.Load<Rgba8>("duck.png");
        Raster<Rgba8> badge = Raster.Create<Rgba8>(120, 60, new Rgba8(255, 200, 0, 160));
        List<JxlLayer> layers =
        [
            new(photo.As<Rgba8>(), name: "photo"),
            new(badge, x: -20, y: 30, blend: JxlLayerBlend.Blend, name: "badge"),
        ];
        JxlImage.WriteLayers("layered.jxl", photo.Width, photo.Height, layers);
        foreach (JxlLayer layer in layers)
        {
            layer.Dispose();
        }

        // Load gives them blended; ReadLayers as they were written.
        using Raster flat = Raster.Load("layered.jxl");
        IReadOnlyList<JxlLayer> read = JxlImage.ReadLayers("layered.jxl");
        #endregion

        Assert.Equal((photo.Width, photo.Height), (flat.Width, flat.Height));
        Assert.Equal(("badge", -20, 30, JxlLayerBlend.Blend), (read[1].Name, read[1].X, read[1].Y, read[1].Blend));
        foreach (JxlLayer layer in read)
        {
            layer.Dispose();
        }
    }

    [Fact]
    public void WriteExtraChannels()
    {
        using SampleFiles files = new();

        #region write-extra-channels
        // A depth map written beside the color, 16 bits, at half the size each way.
        using Raster photo = Raster.Load("duck.png");
        using Raster<GrayF32> depth = Raster.Create<GrayF32>((photo.Width + 1) / 2, (photo.Height + 1) / 2);
        for (int y = 0; y < depth.Height; y++)
        {
            for (int x = 0; x < depth.Width; x++)
            {
                depth.Row(y)[x] = new GrayF32((float)y / depth.Height);
            }
        }

        JxlExtraChannel description = new() { Kind = JxlExtraChannelKind.Depth, Name = "depth", BitsPerSample = 16, Subsampling = 1 };
        photo.Save("with-depth.jxl", new JxlWriterOptions { Lossless = true, ExtraChannels = [new JxlExtraChannelImage(description, depth)] });

        // The channels of a loaded file are not on its raster: read them, and pass them on to keep them.
        using Raster loaded = Raster.Load("with-depth.jxl");
        JxlDetails details = (JxlDetails)loaded.Metadata.FormatDetails!;
        using Raster<GrayF32> again = JxlImage.ReadExtraChannel("with-depth.jxl", 0);
        #endregion

        Assert.Equal(JxlExtraChannelKind.Depth, details.ExtraChannels[0].Kind);
        Assert.Equal((photo.Width, photo.Height), (again.Width, again.Height));
    }
}

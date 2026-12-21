using System.IO.Compression;
using System.Text;

using Egami.Formats;
using Egami.Formats.Extended;
using Egami.Formats.Extended.Dds;
using Egami.Formats.Extended.DjVu;
using Egami.Formats.Extended.Dpx;
using Egami.Formats.Extended.Fits;
using Egami.Formats.Extended.JpegLs;
using Egami.Formats.Extended.Ktx;
using Egami.Formats.Extended.Layers;
using Egami.Formats.Extended.Pcx;
using Egami.Formats.Extended.Pict;
using Egami.Formats.Extended.QuickDraw;
using Egami.Formats.Extended.Raw;
using Egami.Formats.Extended.Sgi;
using Egami.Formats.Extended.Sixel;
using Egami.Formats.Extended.SunRaster;
using Egami.Formats.Extended.Textures;
using Egami.Formats.Extended.Xbm;
using Egami.Metadata;
using Egami.Ocr;
using Egami.Operations;
using Egami.Pixels;
using Egami.Quantization;

namespace Egami.DocSamples;

[Collection("Samples")]
public class FormatsExtended
{
    [Fact]
    public void Register()
    {
        using SampleFiles files = new();

        #region register
        // Every stable format of Egami.Formats.Extended, once at startup before any other Egami call:
        // EgamiContext.SetDefault(new EgamiContext().WithExtendedFormats());

        // ...or in a context of its own.
        EgamiContext context = EgamiContext.Default.WithExtendedFormats();
        using Raster image = Raster.Load("duck.png", context);

        // A raster saves to a path through the context it was loaded with, so the extension picks PCX.
        image.Save("duck.pcx");
        using Raster back = Raster.Load("duck.pcx", context);
        string format = back.Metadata.FormatName!;               // "PCX"
        #endregion

        Assert.Equal("PCX", format);
        Assert.Equal((image.Width, image.Height), (back.Width, back.Height));
    }

    [Fact]
    public void OpenRaster()
    {
        using SampleFiles files = new();
        WriteOpenRaster("drawing.ora");

        #region openraster-load
        // An OpenRaster file loads as the picture its app stored, else as its flattened layers.
        EgamiContext context = EgamiContext.Default.WithOpenRaster();
        using Raster image = Raster.Load("drawing.ora", context);
        image.Save("drawing.png");
        #endregion

        #region layered-read
        // The layers of an OpenRaster, XCF, PSD or PSB file, bottom to top.
        using LayeredDocument document = LayeredImage.ReadLayers("drawing.ora");
        foreach (LayeredLayer layer in document.Layers)
        {
            Console.WriteLine($"{layer.Info.Name}: {layer.Info.BlendModeName}, opacity {layer.Info.Opacity}, at {layer.X}, {layer.Y}");
        }

        // Hide the top layer and flatten the rest.
        LayeredLayer top = document.Layers[^1];
        top.Info = top.Info with { IsVisible = false };
        using Raster flat = document.Flatten();
        flat.Save("without-top.png");
        #endregion

        Assert.Equal((image.Width, image.Height), (flat.Width, flat.Height));
        Assert.Equal(2, document.Layers.Count);
    }

    [Fact]
    public void LayeredRecipes()
    {
        using SampleFiles files = new();
        WriteOpenRaster("drawing.ora");
        EgamiContext context = EgamiContext.Default.WithExtendedFormats();

        #region layers-count
        // The number of layers and groups, from the headers: no pixel is decoded.
        RasterInfo info = Raster.Probe("drawing.ora", context);
        Console.WriteLine($"{info.Format.Name}: {info.LayerCount} layers");
        #endregion

        #region layers-hide
        using (LayeredDocument document = LayeredImage.ReadLayers("drawing.ora"))
        {
            foreach (LayeredLayer layer in document.Layers.Where(l => l.Info.Name == "corner"))
            {
                layer.Info = layer.Info with { IsVisible = false };
            }

            using Raster flat = document.Flatten();
            flat.Save("hidden.png");
        }
        #endregion

        #region layers-opacity
        using (LayeredDocument document = LayeredImage.ReadLayers("drawing.ora"))
        {
            LayeredLayer top = document.Layers[^1];
            top.Info = top.Info with { Opacity = 0.25f, BlendMode = BlendMode.Screen };
            using Raster flat = document.Flatten();
            flat.Save("screened.png");
        }
        #endregion

        #region layers-each
        using (LayeredDocument document = LayeredImage.ReadLayers("drawing.ora"))
        {
            // Each layer at its own size, and the picture the app stored, when the file has one.
            foreach (LayeredLayer layer in document.Layers)
            {
                layer.Pixels?.Save($"layer-{layer.Index}.png");
            }

            document.Merged?.Save("as-saved.png");
        }
        #endregion

        #region layers-filters
        // GIMP 3 keeps filters on layers: the GEGL operation and its settings, in the order GIMP applies them.
        using (LayeredDocument document = LayeredImage.ReadLayers("drawing.xcf"))
        {
            foreach (LayeredLayer layer in document.Layers)
            {
                foreach (LayeredFilter filter in layer.Filters)
                {
                    string settings = string.Join(", ", filter.Settings.Select(s => $"{s.Key}={s.Value}"));
                    Console.WriteLine($"{layer.Info.Name}: {filter.Operation} ({settings})");
                }
            }
        }
        #endregion

        Assert.Equal(2, info.LayerCount);
        Assert.True(File.Exists("screened.png"));
    }

    [Fact]
    public void Xcf()
    {
        using SampleFiles files = new();

        #region xcf
        // A GIMP file loads as its flattened layers; the warnings say what was not drawn.
        EgamiContext context = EgamiContext.Default.WithXcf();
        using Raster image = Raster.Load("drawing.xcf", context);
        foreach (EgamiDiagnostic warning in image.Metadata.Warnings)
        {
            Console.WriteLine(warning.Message);
        }

        // Its layers, with the filters GIMP 3 keeps on them.
        using LayeredDocument document = LayeredImage.ReadLayers("drawing.xcf");
        foreach (LayeredLayer layer in document.Layers)
        {
            foreach (LayeredFilter filter in layer.Filters)
            {
                Console.WriteLine($"{layer.Info.Name}: {filter.Operation}");
            }
        }
        #endregion

        Assert.Equal((8, 8), (image.Width, image.Height));
        Assert.Contains(document.Layers, l => l.Filters.Count > 0);
    }

    [Fact]
    public void Krita()
    {
        using SampleFiles files = new();
        WriteKrita("drawing.kra");

        #region krita
        // A Krita file loads as the picture Krita stored, else as its flattened layers.
        EgamiContext context = EgamiContext.Default.WithKrita();
        using Raster image = Raster.Load("drawing.kra", context);
        image.Save("drawing.png");

        // Its layers, with the filters Krita keeps on them.
        using LayeredDocument document = LayeredImage.ReadLayers("drawing.kra");
        foreach (LayeredLayer layer in document.Layers)
        {
            Console.WriteLine($"{layer.Info.Name}: {layer.Info.BlendModeName}, {layer.Filters.Count} filters");
        }
        #endregion

        Assert.Single(document.Layers);
    }

    /// <summary>Writes a small Krita file with one layer and no stored picture: a red 64×64 tile.</summary>
    private static void WriteKrita(string path)
    {
        using ZipArchive zip = ZipFile.Open(path, ZipArchiveMode.Create);
        void Add(string name, byte[] data, CompressionLevel level = CompressionLevel.Fastest)
        {
            using Stream entry = zip.CreateEntry(name, level).Open();
            entry.Write(data);
        }

        Add("mimetype", "application/x-krita"u8.ToArray(), CompressionLevel.NoCompression);
        Add("maindoc.xml", """
            <DOC><IMAGE name="drawing" width="64" height="64" colorspacename="RGBA"><layers>
              <layer name="paint" nodetype="paintlayer" filename="layer2" compositeop="normal" opacity="255"/>
            </layers></IMAGE></DOC>
            """u8.ToArray());

        // One uncompressed tile of blue, green, red and alpha bytes, after its 0 flag.
        byte[] tile = [.. "VERSION 2\nTILEWIDTH 64\nTILEHEIGHT 64\nPIXELSIZE 4\nDATA 1\n0,0,LZF,16385\n"u8, 0, .. Enumerable.Range(0, 4096).SelectMany(_ => new byte[] { 0, 0, 255, 255 })];
        Add("drawing/layers/layer2", tile);
    }

    [Fact]
    public void PaintNet()
    {
        using SampleFiles files = new();

        #region pdn
        // A Paint.NET file loads as its flattened layers.
        EgamiContext context = EgamiContext.Default.WithPaintNet();
        using Raster image = Raster.Load("drawing.pdn", context);

        using LayeredDocument document = LayeredImage.ReadLayers("drawing.pdn");
        foreach (LayeredLayer layer in document.Layers)
        {
            Console.WriteLine($"{layer.Info.Name}: {layer.Info.BlendModeName}, {layer.Info.Opacity:P0}");
        }
        #endregion

        Assert.Equal((8, 8), (image.Width, image.Height));
        Assert.Equal(["Normal", "Multiply"], document.Layers.Select(l => l.Info.BlendModeName));
    }

    /// <summary>Writes a two-layer OpenRaster file: duck.png with itself over its corner in multiply.</summary>
    private static void WriteOpenRaster(string path)
    {
        using Raster duck = Raster.Load("duck.png");
        using ZipArchive zip = ZipFile.Open(path, ZipArchiveMode.Create);
        void Add(string name, byte[] data, CompressionLevel level = CompressionLevel.Fastest)
        {
            using Stream entry = zip.CreateEntry(name, level).Open();
            entry.Write(data);
        }

        Add("mimetype", "image/openraster"u8.ToArray(), CompressionLevel.NoCompression);
        Add("stack.xml", Encoding.UTF8.GetBytes($"""
            <image version="0.0.6" w="{duck.Width}" h="{duck.Height}"><stack>
              <layer name="corner" src="duck.png" x="{duck.Width / 2}" y="{duck.Height / 2}" opacity="0.5" composite-op="svg:multiply"/>
              <layer name="duck" src="duck.png"/>
            </stack></image>
            """));
        Add("duck.png", File.ReadAllBytes("duck.png"));
    }

    [Fact]
    public void RegisterOne()
    {
        using SampleFiles files = new();
        using Raster image = Raster.Load("duck.png");

        #region register-one
        // One format at a time: each has its own method and its own FormatInfo.
        EgamiContext context = EgamiContext.Default.WithSgi().WithSunRaster();
        using (FileStream output = File.Create("duck.sgi"))
        {
            image.Save(output, SgiFormat.Info);
        }

        RasterInfo info = Raster.Probe("duck.sgi", context);
        Console.WriteLine($"{info.Format.Name} {info.Width}×{info.Height} {info.Layout.ChannelOrder}");
        #endregion

        Assert.Equal("SGI", info.Format.Name);
        Assert.Equal(SunRasterFormat.Info, context.Formats[^1]);
    }

    [Fact]
    public void Details()
    {
        using SampleFiles files = new();
        EgamiContext context = EgamiContext.Default.WithExtendedFormats();
        using (Raster<Gray8> cursor = Raster.Create<Gray8>(16, 16, context))
        {
            cursor.Metadata.FormatDetails = new XbmDetails { Name = "arrow", Hotspot = new Point(1, 1) };
            cursor.Save("arrow.xbm");
        }

        #region details
        // What the header said that the pixels do not: PcxDetails, SgiDetails, SunRasterDetails, XbmDetails and XpmDetails.
        using Raster image = Raster.Load("arrow.xbm", context);
        if (image.Metadata.FormatDetails is XbmDetails xbm)
        {
            Console.WriteLine($"{xbm.Name}, hotspot {xbm.Hotspot}");
        }

        // Writers take the name and hotspot back from the details.
        image.Metadata.FormatDetails = new XbmDetails { Name = "pointer", Hotspot = new Point(0, 0) };
        image.Save("pointer.xbm");
        #endregion

        Assert.StartsWith("#define pointer_width 16", File.ReadAllText("pointer.xbm"), StringComparison.Ordinal);
        Assert.IsType<PcxDetails>(Raster.Load(SavePcx(image), context).Metadata.FormatDetails);
    }

    [Fact]
    public void Options()
    {
        using SampleFiles files = new();
        using Raster image = Raster.Load("duck.png");

        #region options
        // SGI codes its rows by default; Sun raster writes them plain unless asked.
        using (FileStream sgi = File.Create("duck.rgb"))
        {
            image.Save(sgi, SgiFormat.Info, new SgiWriterOptions { Rle = false });
        }

        using (FileStream sun = File.Create("duck.ras"))
        {
            image.Save(sun, SunRasterFormat.Info, new SunRasterWriterOptions { Rle = true });
        }
        #endregion

        EgamiContext context = EgamiContext.Default.WithExtendedFormats();
        Assert.False(((SgiDetails)Raster.Load("duck.rgb", context).Metadata.FormatDetails!).Rle);
        Assert.True(((SunRasterDetails)Raster.Load("duck.ras", context).Metadata.FormatDetails!).Rle);
    }

    [Fact]
    public void DdsLoad()
    {
        using SampleFiles files = new();
        WriteTexture("rock.dds", faces: 1, size: 64);

        #region dds-load
        // Load gives mip 0 of the first surface, in the format's natural pixel type (Rgba8 for BC1 to BC3, BC7 and RGBA8).
        EgamiContext context = EgamiContext.Default.WithDds();
        using Raster texture = Raster.Load("rock.dds", context);
        texture.Save("rock.png");

        // Probe reads the header alone: the surfaces at mip 0 are its images.
        RasterInfo info = Raster.Probe("rock.dds", context);
        Console.WriteLine($"{info.Width}×{info.Height}, {info.ImageCount} surface(s)");
        #endregion

        Assert.Equal((64, 1), (texture.Width, info.ImageCount));
    }

    [Fact]
    public void DdsDetailsSample()
    {
        using SampleFiles files = new();
        WriteTexture("rock.dds", faces: 1, size: 64);
        EgamiContext context = EgamiContext.Default.WithDds();

        #region dds-details
        // What the header says: the DXGI format, the mip count, the dimension, cube and array layout and the alpha mode.
        using Raster texture = Raster.Load("rock.dds", context);
        if (texture.Metadata.FormatDetails is DdsDetails dds)
        {
            Console.WriteLine($"{dds.FormatName} (DXGI {dds.DxgiFormat}), {dds.MipLevels} mips, {dds.Dimension}, cube: {dds.IsCube}");
            Console.WriteLine($"alpha {dds.AlphaMode}, sRGB {dds.IsSrgb}, DX10 header {dds.Dx10Header}");
        }

        // An _SRGB format is tagged sRGB; any other loads its values as stored.
        bool srgb = texture.Metadata.ColorSpace == ColorSpaceHint.Srgb;
        #endregion

        DdsDetails details = Assert.IsType<DdsDetails>(texture.Metadata.FormatDetails);
        Assert.Equal((7, DdsDimension.Texture2D, DdsAlphaMode.Unknown), (details.MipLevels, details.Dimension, details.AlphaMode));
        Assert.False(srgb);
    }

    [Fact]
    public void DdsSurfaces()
    {
        using SampleFiles files = new();
        WriteTexture("sky.dds", faces: 6, size: 32);
        EgamiContext context = EgamiContext.Default.WithDds();

        #region dds-surfaces
        // One surface and mip: cube face -Y (faces go +X, -X, +Y, -Y, +Z, -Z), third mip.
        using Raster face = Raster.Load("sky.dds", context, new DdsReaderOptions { Surface = 3, MipLevel = 2 });

        // Every face at mip 0, or with every mip after its face.
        using RasterList faces = Raster.LoadAll("sky.dds", context);
        using RasterList all = Raster.LoadAll("sky.dds", context, new DdsReaderOptions { IncludeMipLevels = true });

        // A thumbnail reads the smallest mip that still covers the size, a fraction of the file.
        using Raster thumbnail = Raster.Load("sky.dds", context, new ReaderOptions { MinimumSize = new Size(8, 8) });

        // Two-channel normal maps (BC5, R8G8) load with blue 0, or with Z rebuilt.
        using Raster normals = Raster.Load("sky.dds", context, new DdsReaderOptions { ReconstructNormalZ = true });
        #endregion

        Assert.Equal((8, 6, 36, 8), (face.Width, faces.Count, all.Count, thumbnail.Width));
        Assert.Equal(3, ((DdsDetails)face.Metadata.FormatDetails!).Surface);
        Assert.Equal(32, normals.Width);
    }

    [Fact]
    public void DdsSave()
    {
        using SampleFiles files = new();
        WriteTexture("sky.dds", faces: 6, size: 32);
        EgamiContext context = EgamiContext.Default.WithDds();
        using Raster image = Raster.Load("duck.png");

        #region dds-save
        // A BC3 texture with its full mip chain: the format, mip count, effort (0 to 6) and header are options.
        using (FileStream output = File.Create("duck.dds"))
        {
            image.Save(output, DdsFormat.Info, new DdsWriterOptions { Format = DdsTextureFormat.Bc3, Effort = 5 });
        }

        // An sRGB colour texture without mips, in the DX10 header.
        using (FileStream output = File.Create("duck-srgb.dds"))
        {
            image.Save(output, DdsFormat.Info, new DdsWriterOptions { Format = DdsTextureFormat.Bc1, Srgb = true, MipLevels = 1 });
        }

        // Six faces back into a cube map; SaveAll without Cube writes a texture array.
        using RasterList faces = Raster.LoadAll("sky.dds", context);
        using (FileStream output = File.Create("sky-bc1.dds"))
        {
            Raster.SaveAll(faces, output, DdsFormat.Info, new DdsWriterOptions { Cube = true, Format = DdsTextureFormat.Bc1 });
        }
        #endregion

        Assert.True(((DdsDetails)Raster.Load("sky-bc1.dds", context).Metadata.FormatDetails!).IsCube);
        Assert.True(((DdsDetails)Raster.Load("duck.dds", context).Metadata.FormatDetails!).MipLevels > 1);
        Assert.True(((DdsDetails)Raster.Load("duck-srgb.dds", context).Metadata.FormatDetails!).IsSrgb);
    }

    [Fact]
    public void DdsNormalMap()
    {
        using SampleFiles files = new();
        using Raster<Rgb8> normals = Raster.Create<Rgb8>(64, 64, new Rgb8(128, 128, 255));

        #region dds-normal-map
        // BC5 keeps red and green; blue (the normal's Z) is rebuilt by the shader, or on load.
        using (FileStream output = File.Create("normals.dds"))
        {
            normals.Save(output, DdsFormat.Info, new DdsWriterOptions { Format = DdsTextureFormat.Bc5 });
        }

        EgamiContext context = EgamiContext.Default.WithDds();
        using Raster<Rgb8> back = Raster.Load<Rgb8>("normals.dds", context, new DdsReaderOptions { ReconstructNormalZ = true });
        #endregion

        Assert.Equal(new Rgb8(128, 128, 255), back.Row(10)[10]);
    }

    [Fact]
    public void DdsHdr()
    {
        using SampleFiles files = new();
        using Raster<RgbaF16> sky = Raster.Create<RgbaF16>(64, 32, new RgbaF16((Half)4.5f, (Half)3f, (Half)1.25f, Half.One));

        #region dds-hdr
        // BC6H keeps half-float colour at 8 bits a pixel; light values above 1 survive.
        using (FileStream output = File.Create("sky-hdr.dds"))
        {
            sky.Save(output, DdsFormat.Info, new DdsWriterOptions { Format = DdsTextureFormat.Bc6h });
        }

        using Raster<RgbaF16> back = Raster.Load<RgbaF16>("sky-hdr.dds", EgamiContext.Default.WithDds());
        #endregion

        Assert.InRange((float)back.Row(5)[5].R, 4.4f, 4.6f);
    }

    [Fact]
    public void KtxLoad()
    {
        using SampleFiles files = new();

        #region ktx-load
        // KTX 1.1 (.ktx) and KTX 2.0 (.ktx2) are two formats; WithExtendedFormats() registers both.
        EgamiContext context = EgamiContext.Default.WithKtx().WithKtx2();

        // Load gives mip 0 of the first surface, upright, in the format's natural pixel type (Rgba8 for RGBA8 and BC7).
        using Raster texture = Raster.Load("texture.ktx2", context);
        texture.Save("texture.png");

        // Probe reads the headers alone: the surfaces at mip 0 are its images.
        RasterInfo info = Raster.Probe("sky.ktx2", context);
        Console.WriteLine($"{info.Width}×{info.Height}, {info.ImageCount} surface(s)");
        #endregion

        Assert.Equal(6, info.ImageCount);
        Assert.True(texture.Width > 1);
    }

    [Fact]
    public void KtxDetailsSample()
    {
        using SampleFiles files = new();
        EgamiContext context = EgamiContext.Default.WithKtx2();

        #region ktx-details
        // What the file says: the Vulkan format, supercompression, layout, mips, colour, orientation and key/value data.
        using Raster texture = Raster.Load("texture.ktx2", context);
        if (texture.Metadata.FormatDetails is KtxDetails ktx)
        {
            Console.WriteLine($"{ktx.FormatName} (VkFormat {ktx.VkFormat}), {ktx.Supercompression}, {ktx.MipLevels} mips");
            Console.WriteLine($"{ktx.Dimension}, cube: {ktx.IsCube}, sRGB {ktx.IsSrgb}, alpha {ktx.AlphaMode}, orientation {ktx.Orientation}");
            foreach ((string key, string value) in ktx.KeyValues)
            {
                Console.WriteLine($"{key} = {value}");
            }
        }
        #endregion

        KtxDetails details = Assert.IsType<KtxDetails>(texture.Metadata.FormatDetails);
        Assert.Equal((KtxSupercompression.Zstandard, KtxDimension.Texture2D, KtxAlphaMode.Straight), (details.Supercompression, details.Dimension, details.AlphaMode));
        Assert.True(details.IsSrgb);
        Assert.True(details.MipLevels > 1);
    }

    [Fact]
    public void KtxSurfaces()
    {
        using SampleFiles files = new();
        EgamiContext context = EgamiContext.Default.WithKtx2();

        #region ktx-surfaces
        // One surface and mip: cube face -Y (faces go +X, -X, +Y, -Y, +Z, -Z), second mip if it has one.
        using Raster face = Raster.Load("sky.ktx2", context, new KtxReaderOptions { Surface = 3 });

        // Every face at mip 0, or with every mip after its face.
        using RasterList faces = Raster.LoadAll("sky.ktx2", context);
        using RasterList all = Raster.LoadAll("texture.ktx2", context, new KtxReaderOptions { IncludeMipLevels = true });

        // The pixels as the file stores them: no KTXorientation flip and no KTXswizzle.
        using Raster stored = Raster.Load("texture.ktx2", context, new KtxReaderOptions { KeepStoredLayout = true });
        #endregion

        Assert.Equal(3, ((KtxDetails)face.Metadata.FormatDetails!).Surface);
        Assert.Equal(6, faces.Count);
        Assert.True(all.Count > 1);
        Assert.Equal(face.Width, faces[0].Width);
        Assert.Equal(stored.Width, all[0].Width);
    }

    [Fact]
    public void KtxSave()
    {
        using SampleFiles files = new();
        EgamiContext context = EgamiContext.Default.WithKtx2();
        using Raster image = Raster.Load("duck.png");

        #region ktx-save
        // With no options: the nearest uncompressed format (R8G8B8A8_SRGB for 8-bit colour) and the full mip chain.
        using (FileStream output = File.Create("duck.ktx2"))
        {
            image.Save(output, Ktx2Format.Info);
        }

        // A GPU block format: BC7 for desktop, ASTC or ETC2 for mobile; effort runs 0 (fastest) to 6 (best).
        using (FileStream output = File.Create("duck-astc.ktx2"))
        {
            image.Save(output, Ktx2Format.Info, new Ktx2WriterOptions { Format = KtxTextureFormat.Astc6x6, Effort = 3 });
        }

        // Basis Universal, which a viewer transcodes to whatever its GPU reads: UASTC with RDO and Zstandard (glTF's usual
        // pick), or ETC1S for the smallest files.
        using (FileStream output = File.Create("duck-uastc.ktx2"))
        {
            image.Save(output, Ktx2Format.Info, new Ktx2WriterOptions
            {
                Format = KtxTextureFormat.Uastc,
                UastcRdo = 2,
                Supercompression = KtxSupercompression.Zstandard,
            });
        }

        using (FileStream output = File.Create("duck-etc1s.ktx2"))
        {
            image.Save(output, Ktx2Format.Info, new Ktx2WriterOptions { Format = KtxTextureFormat.Etc1s, BasisQuality = 128 });
        }

        // Six faces into a cube map; SaveAll without Cube writes a texture array.
        using RasterList faces = Raster.LoadAll("sky.ktx2", context);
        using (FileStream output = File.Create("sky-bc1.ktx2"))
        {
            Raster.SaveAll(faces, output, Ktx2Format.Info, new Ktx2WriterOptions { Cube = true, Format = KtxTextureFormat.Bc1 });
        }
        #endregion

        Assert.Equal("R8G8B8A8_SRGB", ((KtxDetails)Raster.Load("duck.ktx2", context).Metadata.FormatDetails!).FormatName);
        Assert.Equal("ASTC_6x6_SRGB_BLOCK", ((KtxDetails)Raster.Load("duck-astc.ktx2", context).Metadata.FormatDetails!).FormatName);
        Assert.Equal(KtxSupercompression.Zstandard, ((KtxDetails)Raster.Load("duck-uastc.ktx2", context).Metadata.FormatDetails!).Supercompression);
        Assert.Equal(KtxSupercompression.BasisLZ, ((KtxDetails)Raster.Load("duck-etc1s.ktx2", context).Metadata.FormatDetails!).Supercompression);
        Assert.True(((KtxDetails)Raster.Load("sky-bc1.ktx2", context).Metadata.FormatDetails!).IsCube);
    }

    [Fact]
    public void TextureSample()
    {
        using SampleFiles files = new();

        #region texture
        // Every layer, face, depth slice and mip of a DDS, KTX or KTX 2 file.
        using Texture sky = Texture.Load("sky.ktx2");
        Console.WriteLine($"{sky.Width}×{sky.Height}, {sky.Layers} layer(s) of {sky.Faces} face(s), {sky.MipLevels} mips");

        // Edit one face, make the mips again from mip 0, and save to DDS or KTX 2 with exactly those mips.
        Raster top = sky.GetImage(mip: 0, face: 2);
        sky.SetImage(top.Derive(x => x.Grayscale(), CancellationToken.None), mip: 0, face: 2);
        sky.GenerateMips(colorSpace: ColorSpace.Linear);
        sky.Save("sky-edited.dds", new DdsWriterOptions { Format = DdsTextureFormat.Bc7 });
        sky.Save("sky-edited.ktx2", new Ktx2WriterOptions { Format = KtxTextureFormat.Bc7 });

        // Or build one from images: here a texture array of two layers with its mip chain.
        using Texture array = Texture.FromSurfaces([Raster.Load("duck.png"), Raster.Load("duck.png")]);
        array.GenerateMips();
        array.Save("ducks.ktx2");
        #endregion

        using Texture back = Texture.Load("sky-edited.dds");
        Assert.Equal((true, sky.MipLevels), (back.IsCube, back.MipLevels));
        using Texture ducks = Texture.Load("ducks.ktx2");
        Assert.Equal(2, ducks.Layers);
    }

    /// <summary>Writes an R8G8B8A8 DDS of <paramref name="faces"/> faces (6 makes a cube map) with a full mip chain.</summary>
    [Fact]
    public void RawLoad()
    {
        using SampleFiles files = new();
        WriteDng("photo.dng");

        #region raw-load
        // RAW goes ahead of TIFF, since a DNG is a TIFF file; WithExtendedFormats() registers it too.
        EgamiContext context = EgamiContext.Default.WithRaw();

        // Load develops the sensor data: the camera's white balance and colour, AHD demosaicing, sRGB in Rgb16.
        using Raster photo = Raster.Load("photo.dng", context);
        photo.Save("photo.png");

        // Probe reads the structure alone: the developed size, the camera and the embedded previews.
        RasterInfo info = Raster.Probe("photo.dng", context);
        Console.WriteLine($"{info.Width}×{info.Height}, {info.ImageCount} image(s)");
        #endregion

        Assert.Equal((photo.Width, photo.Height), (info.Width, info.Height));
        Assert.Equal(Rgb16.Layout, photo.Layout);
    }

    [Fact]
    public void RawDng()
    {
        using SampleFiles files = new();
        WriteDng("photo.dng");
        EgamiContext context = EgamiContext.Default.WithRaw();

        #region raw-dng
        // Any RAW file Egami reads becomes a DNG with its sensor data unchanged: levels, crop, colour data and EXIF come along.
        RawFormat.ConvertToDng("photo.dng", "copy.dng", new DngWriterOptions { Preview = DngPreview.Thumbnail }, context);

        // A transcode with no operations takes the same route; with operations, the develop is saved as a linear DNG.
        Raster.Transcode("photo.dng", "same.dng", context: context);
        Raster.Transcode("photo.dng", "small.dng", ops => ops.Fit(800, 800), context: context);
        #endregion

        using Raster original = Raster.Load("photo.dng", context, new RawReaderOptions { Output = RawOutput.Mosaic });
        using Raster copy = Raster.Load("copy.dng", context, new RawReaderOptions { Output = RawOutput.Mosaic });
        using Raster same = Raster.Load("same.dng", context, new RawReaderOptions { Output = RawOutput.Mosaic });
        Assert.True(double.IsPositiveInfinity(Raster.Compare(original, copy).Overall.Psnr));
        Assert.True(double.IsPositiveInfinity(Raster.Compare(original, same).Overall.Psnr));
        Assert.Null(((RawDetails)Raster.Load("small.dng", context, new RawReaderOptions { Output = RawOutput.Mosaic }).Metadata.FormatDetails!).CfaPattern);
    }

    [Fact]
    public void RawDngJxl()
    {
        using SampleFiles files = new();
        WriteDng("photo.dng");
        EgamiContext context = EgamiContext.Default.WithRaw();

        #region raw-dng-jxl
        // JPEG XL (DNG 1.7.1): lossless by default, about a fifth smaller than lossless JPEG; readers older than DNG 1.7.1 cannot open it.
        RawFormat.ConvertToDng("photo.dng", "small.dng", new DngWriterOptions { Compression = DngCompression.JpegXl }, context);

        // Lossy at the distance Adobe DNG Converter uses for a mosaic: about half the size again, still a raw file to develop.
        RawFormat.ConvertToDng("photo.dng", "smaller.dng", new DngWriterOptions { Compression = DngCompression.JpegXl, JxlDistance = 0.2f }, context);
        #endregion

        using Raster original = Raster.Load("photo.dng", context, new RawReaderOptions { Output = RawOutput.Mosaic });
        using Raster small = Raster.Load("small.dng", context, new RawReaderOptions { Output = RawOutput.Mosaic });
        Assert.True(double.IsPositiveInfinity(Raster.Compare(original, small).Overall.Psnr));
        using Raster<Rgb16> developed = Raster.Load<Rgb16>("photo.dng", context);
        using Raster<Rgb16> lossy = Raster.Load<Rgb16>("smaller.dng", context);
        Assert.True(Raster.Compare(developed, lossy).Overall.Psnr > 40);
    }

    [Fact]
    public void RawDngRasters()
    {
        using SampleFiles files = new();
        WriteDng("photo.dng");
        EgamiContext context = EgamiContext.Default.WithRaw();

        #region raw-dng-rasters
        // A mosaic keeps its RawDetails, so it saves as a colour filter array DNG again, after work of your own on the photosites.
        using Raster<Gray16> mosaic = Raster.Load<Gray16>("photo.dng", context, new RawReaderOptions { Output = RawOutput.Mosaic });
        using (FileStream file = File.Create("mosaic.dng"))
        {
            mosaic.Save(file, RawFormat.Info, new DngWriterOptions { Compression = DngCompression.Deflate });
        }

        // Any other raster saves as a linear DNG, which raw converters open as a finished photo they can still white-balance.
        using Raster<Rgb16> developed = Raster.Load<Rgb16>("photo.dng", context);
        using (FileStream file = File.Create("linear.dng"))
        {
            developed.Save(file, RawFormat.Info, new DngWriterOptions { Preview = DngPreview.Thumbnail });
        }
        #endregion

        using Raster again = Raster.Load("mosaic.dng", context, new RawReaderOptions { Output = RawOutput.Mosaic });
        Assert.True(double.IsPositiveInfinity(Raster.Compare(mosaic, again).Overall.Psnr));
        Assert.Null(((RawDetails)Raster.Load("linear.dng", context, new RawReaderOptions { Output = RawOutput.Mosaic }).Metadata.FormatDetails!).CfaPattern);
    }

    [Fact]
    public void RawOutputs()
    {
        using SampleFiles files = new();
        WriteDng("photo.dng");
        EgamiContext context = EgamiContext.Default.WithRaw();

        #region raw-outputs
        // The untouched sensor data for a pipeline of your own: Gray16, one value per photosite.
        using Raster mosaic = Raster.Load("photo.dng", context, new RawReaderOptions { Output = RawOutput.Mosaic });
        RawDetails raw = (RawDetails)mosaic.Metadata.FormatDetails!;
        Console.WriteLine($"{raw.CfaPattern}, black {raw.BlackLevels[0]}, white {raw.WhiteLevels[0]}");

        // Half the size and about four times faster: each 2 × 2 block of photosites is one pixel.
        using Raster<Rgba8> half = Raster.Load<Rgba8>("photo.dng", context, new RawReaderOptions { Output = RawOutput.HalfSize });

        // A thumbnail: MinimumSize takes the smallest embedded preview or half-size develop that covers it.
        using Raster thumb = Raster.Load("photo.dng", context, new ReaderOptions { MinimumSize = new Size(32, 32) });
        #endregion

        Assert.Equal("RGGB", raw.CfaPattern);
        Assert.Equal(Gray16.Layout, mosaic.Layout);
        Assert.True(half.Width * 2 <= mosaic.Width);
        Assert.True(thumb.Width >= 32);
    }

    [Fact]
    public void RawDevelop()
    {
        using SampleFiles files = new();
        WriteDng("photo.dng");
        EgamiContext context = EgamiContext.Default.WithRaw();

        #region raw-develop
        RawReaderOptions develop = new()
        {
            WhiteBalance = RawWhiteBalance.Custom,
            Temperature = 4800,                    // kelvin
            Tint = 5,                              // toward magenta
            Exposure = -0.5,                       // stops
            Highlights = RawHighlightMode.Rebuild, // recover clipped colour from what was not clipped
            Demosaic = RawDemosaicMethod.Malvar,   // faster than the default AHD
            LuminanceNoiseReduction = 20,          // 0 to 100; off by default
            ColorNoiseReduction = 40,              // 0 to 100; 25 by default
            AutoChromaticAberration = true,        // fix colour fringes when no lens profile covers the file
            DefaultToneCurve = true,               // a contrast curve like Adobe Camera Raw's default; off by default
            ConvertColorTo = Colors.ColorProfile.DisplayP3, // rendered straight into P3, the profile attached
        };
        using Raster photo = Raster.Load("photo.dng", context, develop);
        photo.Save("photo-p3.png");
        #endregion

        Assert.True(photo.Metadata.GetColorProfile().IsEquivalentTo(Colors.ColorProfile.DisplayP3));
    }

    [Fact]
    public void RawDetailsSample()
    {
        using SampleFiles files = new();
        WriteDng("photo.dng");
        EgamiContext context = EgamiContext.Default.WithRaw();

        #region raw-details
        using Raster photo = Raster.Load("photo.dng", context);
        RawDetails details = (RawDetails)photo.Metadata.FormatDetails!;
        Console.WriteLine($"{details.Make} {details.Model}, DNG {details.DngVersion}");
        Console.WriteLine($"Sensor {details.SensorWidth}×{details.SensorHeight}, crop {details.CropArea}");
        Console.WriteLine($"White balance {details.Temperature:F0} K, tint {details.Tint:F0}, multipliers {string.Join(", ", details.WhiteBalance)}");
        foreach (RawPreview preview in details.Previews)
        {
            Console.WriteLine($"Preview {preview.Width}×{preview.Height} {preview.Kind}");
        }
        #endregion

        Assert.Equal("Egami", details.Make);
        Assert.Single(details.Previews);
    }

    [Fact]
    public void RawThumbnails()
    {
        using SampleFiles files = new();
        Directory.CreateDirectory("shoot");
        WriteDng("shoot/a.dng");
        WriteDng("shoot/b.dng");
        Directory.CreateDirectory("thumbs");
        EgamiContext context = EgamiContext.Default.WithExtendedFormats();

        #region raw-thumbnails
        // Contact sheets and galleries: take each file's embedded preview, or a half-size develop, whichever first covers 256 px.
        foreach (string path in Directory.EnumerateFiles("shoot"))
        {
            ReaderOptions small = new() { MinimumSize = new Size(256, 256) };
            using Raster image = Raster.Load(path, context, small);
            image.Apply(ops => ops.AutoOrient().Fit(256, 256));
            image.Save(Path.Combine("thumbs", Path.GetFileNameWithoutExtension(path) + ".jpg"));
        }
        #endregion

        Assert.Equal(2, Directory.GetFiles("thumbs").Length);
    }

    [Fact]
    public void RawLensAndLook()
    {
        using SampleFiles files = new();
        WriteDng("photo.dng");
        Directory.CreateDirectory("lens-profiles");
        EgamiContext context = EgamiContext.Default.WithExtendedFormats();

        #region raw-lens
        RawReaderOptions finished = new()
        {
            LensProfiles = ["lens-profiles"],      // your Lensfun .xml and Adobe .lcp files; Adobe's own folders are searched too
            DefaultToneCurve = true,               // contrast like a camera's own JPEG, for files whose profile has no curve
            Exposure = 0.3,
        };
        using Raster photo = Raster.Load("photo.dng", context, finished);
        RawDetails details = (RawDetails)photo.Metadata.FormatDetails!;
        Console.WriteLine(details.LensProfile ?? "no lens profile applied");
        #endregion

        Assert.Null(details.LensProfile);
    }

    [Fact]
    public void DpxLoad()
    {
        using SampleFiles files = new();
        using (Raster duck = Raster.Load("duck.png", EgamiContext.Default.WithDpx()))
        {
            duck.Save("duck.dpx");
        }

        #region dpx-load
        // DPX (.dpx) and Cineon (.cin) are two formats; WithExtendedFormats() registers both.
        EgamiContext context = EgamiContext.Default.WithDpx().WithCineon();

        // Load gives the stored code values, unchanged: a 10-bit file loads as Rgb16 or Rgba16, code 1023 at 65535.
        using Raster frame = Raster.Load("duck.dpx", context);
        frame.Save("frame.png");

        // Probe reads the header alone: one image per image element Egami reads.
        RasterInfo info = Raster.Probe("duck.dpx", context);
        Console.WriteLine($"{info.Width}×{info.Height} {info.Layout.ChannelOrder}, {info.ImageCount} element(s)");
        #endregion

        Assert.Equal(PixelChannelOrder.Rgba, info.Layout.ChannelOrder);
        Assert.Equal(16, info.Layout.BitsPerChannel);
    }

    [Fact]
    public void DpxDetailsSample()
    {
        using SampleFiles files = new();
        EgamiContext context = EgamiContext.Default.WithDpx();
        using (Raster duck = Raster.Load("duck.png", context))
        {
            duck.Save("duck.dpx");
        }

        #region dpx-details
        // What the header says: the element's descriptor, depth, packing and transfer, and the file, film and TV fields.
        using Raster frame = Raster.Load("duck.dpx", context);
        if (frame.Metadata.FormatDetails is DpxDetails dpx)
        {
            Console.WriteLine($"{dpx.BitsPerSample}-bit, packing {dpx.Packing}, transfer {dpx.Transfer}, {(dpx.BigEndian ? "big" : "little")} endian");
            Console.WriteLine($"timecode {dpx.Timecode ?? "none"}, {dpx.FrameRate} fps, frame {dpx.FramePosition}");

            // The writer takes the fields back: change one and save.
            dpx.Timecode = "01:00:00:00";
            dpx.FrameRate = 24;
            frame.Save("tagged.dpx");
        }
        #endregion

        DpxDetails back = Assert.IsType<DpxDetails>(Raster.Load("tagged.dpx", context).Metadata.FormatDetails);
        Assert.Equal(("01:00:00:00", 24f), (back.Timecode, back.FrameRate));
    }

    [Fact]
    public void DpxLinearize()
    {
        using SampleFiles files = new();
        EgamiContext context = EgamiContext.Default.WithDpx().WithCineon();
        using (Raster duck = Raster.Load("duck.png", context))
        {
            duck.Save("scan.cin");
        }

        #region dpx-linearize
        // A printing-density (log) scan, converted to scene-linear light with Kodak's conversion:
        // code 685 is 1.0 (white) and code 95 is 0.0 (black). Linear and video DPX files load unchanged.
        using Raster<RgbF32> linear = Raster.Load<RgbF32>("scan.cin", context, new DpxReaderOptions { Linearize = true });
        #endregion

        Assert.True(linear.Row(0)[0].R > 0);
    }

    [Fact]
    public void DpxSave()
    {
        using SampleFiles files = new();
        using Raster image = Raster.Load("duck.png", EgamiContext.Default.WithDpx());

        #region dpx-save
        // 10-bit, big-endian, filled three samples to a 32-bit word: what most tools read. Options pick the depth,
        // byte order and transfer characteristic.
        image.Save("duck.dpx");
        image.Save("duck-16.dpx", new DpxWriterOptions { BitsPerSample = 16, BigEndian = false, Transfer = DpxTransfer.Linear });
        #endregion

        DpxDetails details = Assert.IsType<DpxDetails>(Raster.Load("duck-16.dpx", EgamiContext.Default.WithDpx()).Metadata.FormatDetails);
        Assert.Equal((16, false, DpxTransfer.Linear), (details.BitsPerSample, details.BigEndian, details.Transfer));
    }

    [Fact]
    public void Cineon()
    {
        using SampleFiles files = new();
        EgamiContext context = EgamiContext.Default.WithCineon();
        using Raster image = Raster.Load("duck.png", context);

        #region cineon
        // Cineon is written as the classic file: 10-bit printing-density RGB, three samples to a big-endian 32-bit word.
        image.Save("duck.cin");
        using Raster scan = Raster.Load("duck.cin", context);
        if (scan.Metadata.FormatDetails is CineonDetails cineon)
        {
            Console.WriteLine($"{cineon.Channels} channels of {cineon.BitsPerSample} bits, film format {cineon.FilmFormat}");
        }
        #endregion

        Assert.Equal("Cineon", scan.Metadata.FormatName);
    }

    /// <summary>
    /// Writes a small DNG made from duck.png, from the DNG specification: the duck's pixels sampled through an RGGB colour filter
    /// as 14-bit values, a camera whose RGB is linear sRGB (D65), and a JPEG preview.
    /// </summary>
    private static void WriteDng(string path)
    {
        using Raster<RgbF32> duck = Raster.Load<RgbF32>("duck.png");
        int w = duck.Width & ~1, h = duck.Height & ~1;
        byte[] data = new byte[w * h * 2];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                RgbF32 p = duck.Row(y)[x];
                float encoded = (((y & 1) << 1) | (x & 1)) switch { 0 => p.R, 3 => p.B, _ => p.G };
                double linear = encoded <= 0.04045 ? encoded / 12.92 : Math.Pow((encoded + 0.055) / 1.055, 2.4);
                BitConverter.TryWriteBytes(data.AsSpan(((y * w) + x) * 2), (ushort)(512 + (linear * 15000)));
            }
        }

        using MemoryStream preview = new();
        using (Raster<Rgb8> small = Raster.Load<Rgb8>("duck.png").Derive(r => r.Resize(w / 4, h / 4)))
        {
            small.Save(preview, Egami.Formats.Jpeg.JpegFormat.Info);
        }

        List<(int Tag, int Type, byte[] Value)> ifd0 =
        [
            (254, 4, U32(1)), (256, 4, U32((uint)(w / 4))), (257, 4, U32((uint)(h / 4))), (258, 3, [8, 0, 8, 0, 8, 0]), (259, 3, U16(7)),
            (262, 3, U16(6)), (271, 2, [.. "Egami"u8, 0]), (272, 2, [.. "Sample"u8, 0]), (273, 4, U32(0)), (277, 3, U16(3)),
            (279, 4, U32((uint)preview.Length)), (330, 4, U32(0)), (50706, 1, [1, 4, 0, 0]),
            (50721, 10, SRationals(3.2404542, -1.5371385, -0.4985314, -0.9692660, 1.8760108, 0.0415560, 0.0556434, -0.2040259, 1.0572252)),
            (50728, 5, Rationals(1, 1, 1)), (50778, 3, U16(21)),
        ];
        List<(int Tag, int Type, byte[] Value)> raw =
        [
            (254, 4, U32(0)), (256, 4, U32((uint)w)), (257, 4, U32((uint)h)), (258, 3, U16(16)), (259, 3, U16(1)), (262, 3, U16(32803)),
            (273, 4, U32(0)), (277, 3, U16(1)), (278, 4, U32((uint)h)), (279, 4, U32((uint)data.Length)), (33421, 3, [2, 0, 2, 0]),
            (33422, 1, [0, 1, 1, 2]), (50714, 3, U16(512)), (50717, 3, U16(15512)),
        ];

        // Header, IFD0, the raw IFD, the preview, then the sensor data; the offsets are known once the sizes are.
        int ifd0At = 8, rawAt = ifd0At + IfdSize(ifd0), previewAt = rawAt + IfdSize(raw), dataAt = previewAt + (int)preview.Length;
        Patch(ifd0, 273, U32((uint)previewAt));
        Patch(ifd0, 330, U32((uint)rawAt));
        Patch(raw, 273, U32((uint)dataAt));
        using FileStream file = File.Create(path);
        file.Write([(byte)'I', (byte)'I', 42, 0]);
        file.Write(U32((uint)ifd0At));
        WriteIfd(file, ifd0, ifd0At);
        WriteIfd(file, raw, rawAt);
        file.Write(preview.ToArray());
        file.Write(data);
    }

    private static byte[] U16(ushort v) => BitConverter.GetBytes(v);

    private static byte[] U32(uint v) => BitConverter.GetBytes(v);

    private static byte[] Rationals(params double[] values) => [.. values.SelectMany(v => U32((uint)Math.Round(v * 10000)).Concat(U32(10000)))];

    private static byte[] SRationals(params double[] values) => [.. values.SelectMany(v => BitConverter.GetBytes((int)Math.Round(v * 1000000)).Concat(U32(1000000)))];

    private static void Patch(List<(int Tag, int Type, byte[] Value)> ifd, int tag, byte[] value)
    {
        int i = ifd.FindIndex(e => e.Tag == tag);
        ifd[i] = (tag, ifd[i].Type, value);
    }

    /// <summary>Returns the bytes an IFD takes: its entries, the next-IFD link, and the values that do not fit in an entry.</summary>
    private static int IfdSize(List<(int Tag, int Type, byte[] Value)> ifd) => 2 + (ifd.Count * 12) + 4 + ifd.Sum(e => e.Value.Length > 4 ? (e.Value.Length + 1) & ~1 : 0);

    private static void WriteIfd(Stream file, List<(int Tag, int Type, byte[] Value)> ifd, int at)
    {
        int values = at + 2 + (ifd.Count * 12) + 4;
        file.Write(U16((ushort)ifd.Count));
        List<byte> outside = [];
        foreach ((int tag, int type, byte[] value) in ifd)
        {
            file.Write(U16((ushort)tag));
            file.Write(U16((ushort)type));
            file.Write(U32((uint)(value.Length / TypeSize(type))));
            if (value.Length <= 4)
            {
                byte[] field = new byte[4];
                value.CopyTo(field, 0);
                file.Write(field);
            }
            else
            {
                file.Write(U32((uint)(values + outside.Count)));
                outside.AddRange(value);
                if ((outside.Count & 1) != 0)
                {
                    outside.Add(0);
                }
            }
        }

        file.Write(U32(0));
        file.Write(outside.ToArray());
    }

    private static int TypeSize(int type) => type switch { 3 => 2, 4 => 4, 5 or 10 => 8, _ => 1 };

    [Fact]
    public void DjVuLoad()
    {
        using SampleFiles files = new();

        #region djvu-load
        // A DjVu page loads as Gray8, black text on white; Probe gives the page count, and the page's rotation as Orientation.
        EgamiContext context = EgamiContext.Default.WithDjVu();
        RasterInfo info = Raster.Probe("book.djvu", context);
        Console.WriteLine($"{info.Width}×{info.Height}, {info.ImageCount} pages");
        using Raster page = Raster.Load("book.djvu", context);
        page.Apply(ops => ops.AutoOrient());
        page.Save("page1.png");
        #endregion

        Assert.Equal((640, 3), (page.Width, info.ImageCount));
    }

    [Fact]
    public void DjVuPages()
    {
        using SampleFiles files = new();
        EgamiContext context = EgamiContext.Default.WithDjVu();

        #region djvu-pages
        // DjVuReaderOptions.Page picks a page, from 0; LoadAll reads them all. DjVuDetails says which page each is and how its
        // mask was coded.
        using Raster second = Raster.Load("book.djvu", context, new DjVuReaderOptions { Page = 1 });
        using RasterList pages = Raster.LoadAll("book.djvu", context);
        foreach (Raster page in pages)
        {
            DjVuDetails details = (DjVuDetails)page.Metadata.FormatDetails!;
            Console.WriteLine($"page {details.Page + 1}: {details.PageId}, {details.Mask}, {page.Metadata.Resolution?.X} dpi");
        }
        #endregion

        Assert.Equal(("duck.djvu", 3), (((DjVuDetails)second.Metadata.FormatDetails!).PageId, pages.Count));
    }

    [Fact]
    public void DjVuColour()
    {
        using SampleFiles files = new();
        EgamiContext context = EgamiContext.Default.WithDjVu();

        #region djvu-colour
        // A colour page loads as Rgb8 (a page whose layers are all gray or bilevel as Gray8): the background, the foreground
        // painted through the mask, and the page's gamma correction. DjVuDetails says how each layer was coded.
        using Raster cover = Raster.Load("magazine.djvu", context);
        DjVuDetails details = (DjVuDetails)cover.Metadata.FormatDetails!;
        Console.WriteLine($"{cover.Layout.ChannelOrder}: background {details.Background}, foreground {details.Foreground ?? "black"}");

        // With a minimum size the page is painted smaller, or the document's own thumbnail is read when it is big enough.
        using Raster preview = Raster.Load("magazine.djvu", context, new ReaderOptions { MinimumSize = new Size(48, 32) });
        Console.WriteLine($"{preview.Width}×{preview.Height}, thumbnail: {((DjVuDetails)preview.Metadata.FormatDetails!).Thumbnail}");
        #endregion

        Assert.IsType<Raster<Rgb8>>(cover);
        Assert.True(((DjVuDetails)preview.Metadata.FormatDetails!).Thumbnail);
    }

    [Fact]
    public void DjVuText()
    {
        using SampleFiles files = new();
        EgamiContext context = EgamiContext.Default.WithDjVu();

        #region djvu-text
        // ReadText gives each page's hidden text as an OcrResult: lines of words, each boxed in the page's pixels from its top
        // left. A page without text gives an empty result.
        IReadOnlyList<OcrResult> text = DjVuFormat.ReadText("scanned.djvu", context);
        foreach (OcrWord word in text[0].Words.Take(3))
        {
            Console.WriteLine($"{word.Text} at {word.Box.Bounds}");
        }

        // The document's metadata (title, author and the rest) is in RasterMetadata.Text; a page's own replaces the shared.
        using Raster page = Raster.Load("scanned.djvu", context);
        foreach (TextEntry entry in page.Metadata.Text)
        {
            Console.WriteLine($"{entry.Key}: {entry.Value}");
        }
        #endregion

        Assert.Equal((3, "by"), (text.Count, text[0].Words.First().Text));
        Assert.Contains(page.Metadata.Text, entry => entry is { Key: "title", Value: "Page one title" });
    }

    [Fact]
    public void DjVuTextRecipe()
    {
        using SampleFiles files = new();

        #region djvu-text-recipe
        // A scanned book's DjVu file often carries the text its OCR found. Save it as hOCR (or ALTO with Alto.Write) for a
        // search index or a PDF text layer, without running OCR again.
        IReadOnlyList<OcrResult> pages = DjVuFormat.ReadText("scanned.djvu", EgamiContext.Default.WithDjVu());
        using (FileStream hocr = File.Create("scanned.hocr"))
        {
            Hocr.Write(hocr, pages);
        }

        File.WriteAllText("scanned.txt", string.Join("\n\f", pages.Select(page => page.Text)));
        #endregion

        using FileStream written = File.OpenRead("scanned.hocr");
        Assert.Equal(3, Hocr.Read(written).Count);
    }

    [Fact]
    public void DjVuLayers()
    {
        using SampleFiles files = new();
        EgamiContext context = EgamiContext.Default.WithDjVu();

        #region djvu-layers
        // DjVuReaderOptions.Layer loads one layer of a page, scaled to the page's size as the page is: the mask (Gray8, the
        // text black on white), the foreground (its colours where the mask is black, white elsewhere) or the background.
        using Raster mask = Raster.Load("magazine.djvu", context, new DjVuReaderOptions { Layer = DjVuLayer.Mask });
        using Raster background = Raster.Load("magazine.djvu", context, new DjVuReaderOptions { Layer = DjVuLayer.Background });
        background.Save("background.png");
        #endregion

        using Raster whole = Raster.Load("magazine.djvu", context);
        Assert.Equal((whole.Width, whole.Height, whole.Width), (mask.Width, mask.Height, background.Width));
        Assert.IsType<Raster<Gray8>>(mask);
    }

    [Fact]
    public void DjVuBookParts()
    {
        using SampleFiles files = new();

        #region djvu-book
        // DjVuBook reads a document as its parts, for a converter that keeps DjVu's layers: the bookmarks, then per page the
        // JB2 shapes and where each is drawn, the colour layers at their stored size, the hidden text and the hyperlinks.
        using DjVuBook book = DjVuBook.Open("linked.djvu", EgamiContext.Default.WithDjVu());
        foreach (DjVuBookmark bookmark in book.Bookmarks)
        {
            Console.WriteLine($"{bookmark.Title} → page {bookmark.Page + 1}, {bookmark.Children.Count} below");
        }

        using DjVuPage page = book.ReadPage(0);
        Console.WriteLine($"{page.Width}×{page.Height} at {page.Resolution} dpi: {page.Blits.Count} blits of {page.Shapes.Count} shapes");
        foreach (DjVuBlit blit in page.Blits.Take(3))
        {
            DjVuShape shape = page.ShapeOf(blit);
            Console.WriteLine($"{shape.Width}×{shape.Height} shape at ({blit.X}, {blit.Y}), colour {blit.Color}");
        }

        if (page.Background is DjVuLayerImage background)
        {
            // An IW44 layer decoded at its own size; a JPEG or JPEG 2000 layer also keeps its bytes for a PDF to hold as they are.
            Console.WriteLine($"background {background.Image.Width}×{background.Image.Height} ({background.Coding}), 1/{background.Subsampling}");
        }

        foreach (DjVuLink link in page.Links)
        {
            Console.WriteLine($"{link.Shape} {link.Bounds} → {link.Url} (page {link.Page})");
        }
        #endregion

        Assert.Equal((3, 6), (book.Bookmarks.Count, page.Links.Count));
        Assert.Equal(1, page.Links[0].Page);
    }

    [Fact]
    public void FitsLoad()
    {
        using SampleFiles files = new();
        WriteFits();

        #region fits-load
        // Load stretches the values into 0 to 1 (from the smallest to the largest, or DATAMIN to DATAMAX when the header gives
        // them) as GrayF32; the first stored row is at the bottom, as astronomy viewers show it.
        EgamiContext context = EgamiContext.Default.WithFits();
        using Raster image = Raster.Load("m51.fits", context);
        image.Save("m51.png");

        // Every image HDU, and every plane of a cube, is an image of its own.
        RasterInfo info = Raster.Probe("m51.fits", context);
        Console.WriteLine($"{info.Width}×{info.Height}, {info.ImageCount} image(s)");
        #endregion

        Assert.Equal((64, 1), (image.Width, info.ImageCount));
    }

    [Fact]
    public void FitsStretchSample()
    {
        using SampleFiles files = new();
        WriteFits();
        EgamiContext context = EgamiContext.Default.WithFits();

        #region fits-stretch
        // ZScale shows faint detail the way astronomy viewers do; Asinh lifts the faint end and keeps the bright one.
        using Raster zscale = Raster.Load("m51.fits", context, new FitsReaderOptions { Stretch = FitsStretch.ZScale });

        // None keeps the physical values (BSCALE and BZERO applied, blanks as NaN) for measuring.
        using Raster<GrayF32> values = Raster.Load<GrayF32>("m51.fits", context, new FitsReaderOptions { Stretch = FitsStretch.None });

        // The header, and the values that became black and white, are in the details.
        if (zscale.Metadata.FormatDetails is FitsDetails fits)
        {
            Console.WriteLine($"{fits.Header.GetString("OBJECT")}: BITPIX {fits.Bitpix}, {fits.StretchLow} to {fits.StretchHigh}");
        }

        // A three-plane cube as one RGB image instead of three gray ones.
        using Raster colour = Raster.Load("m51-rgb.fits", context, new FitsReaderOptions { Rgb = true });
        #endregion

        FitsDetails details = Assert.IsType<FitsDetails>(zscale.Metadata.FormatDetails);
        Assert.Equal(("M51", -32), (details.Header.GetString("OBJECT"), details.Bitpix));
        Assert.InRange(values.Row(63)[0].L, -1, 1001);
        Assert.Equal(PixelChannelOrder.Rgb, colour.Layout.ChannelOrder);
    }

    [Fact]
    public void FitsFileSample()
    {
        using SampleFiles files = new();
        WriteFits();

        #region fits-file
        // FitsFile lists every HDU with its header, tables included, and reads an image's values in file order.
        FitsFile file = FitsFile.Load("m51.fits");
        foreach (FitsHdu hdu in file.Hdus)
        {
            Console.WriteLine($"HDU {hdu.Index}: {hdu.Kind}, {string.Join(" × ", hdu.Axes)}");
        }

        FitsHdu image = file.FirstImage!;
        double exposure = image.Header.GetReal("EXPTIME") ?? 0;
        double[] counts = file.ReadValues(image);
        using Raster<GrayF32> plane = file.ReadPlane(image);
        #endregion

        Assert.Equal((300d, 64 * 64, 64), (exposure, counts.Length, plane.Width));
    }

    [Fact]
    public void FitsSave()
    {
        using SampleFiles files = new();
        WriteFits();
        EgamiContext context = EgamiContext.Default.WithFits();
        using Raster<GrayF32> values = Raster.Load<GrayF32>("m51.fits", context, new FitsReaderOptions { Stretch = FitsStretch.None });
        using Raster photo = Raster.Load("duck.png");

        #region fits-save
        // BITPIX follows the pixel type: -32 for floating point, 16 for 16-bit, 8 otherwise. The cards of a loaded header go
        // with it, and Keywords adds more.
        using (FileStream output = File.Create("m51-copy.fits"))
        {
            values.Save(output, FitsFormat.Info, new FitsWriterOptions { Cards = [new FitsCard("HISTORY", null, "dark subtracted")] });
        }

        // A colour image becomes a three-plane cube; Bitpix picks the depth.
        using (FileStream output = File.Create("duck.fits"))
        {
            photo.Save(output, FitsFormat.Info, new FitsWriterOptions { Bitpix = 16 });
        }
        #endregion

        FitsHeader header = FitsFile.Load("m51-copy.fits").Hdus[0].Header;
        Assert.Equal(("M51", -32L), (header.GetString("OBJECT"), header.GetInteger("BITPIX")));
        Assert.Contains(header, c => c.Comment == "dark subtracted");
        Assert.Equal([photo.Width, photo.Height, 3L], FitsFile.Load("duck.fits").Hdus[0].Axes);
    }

    private static void WriteFits()
    {
        using Raster<GrayF32> sky = Raster.Create<GrayF32>(64, 64);
        for (int y = 0; y < 64; y++)
        {
            for (int x = 0; x < 64; x++)
            {
                double r = Math.Sqrt(((x - 32) * (x - 32)) + ((y - 32) * (y - 32)));
                sky.Row(y)[x] = new GrayF32((float)(100 + (900 * Math.Exp(-r / 6))));
            }
        }

        sky.Metadata.FormatDetails = new FitsDetails
        {
            Header = new FitsHeader([new FitsCard("OBJECT", "M51"), new FitsCard("EXPTIME", 300.0, "seconds")]),
            Stretch = FitsStretch.None,
        };
        using (FileStream output = File.Create("m51.fits"))
        {
            sky.Save(output, FitsFormat.Info);
        }

        using Raster<Rgb8> colour = Raster.Load<Rgb8>("duck.png");
        using FileStream rgb = File.Create("m51-rgb.fits");
        colour.Save(rgb, FitsFormat.Info);
    }

    private static void WriteTexture(string path, int faces, int size)
    {
        int mips = (int)Math.Log2(size) + 1;
        using MemoryStream file = new();
        byte[] header = new byte[148];
        System.Text.Encoding.ASCII.GetBytes("DDS ").CopyTo(header, 0);
        BitConverter.GetBytes(124).CopyTo(header, 4);
        BitConverter.GetBytes(0x2100F).CopyTo(header, 8);
        BitConverter.GetBytes(size).CopyTo(header, 12);
        BitConverter.GetBytes(size).CopyTo(header, 16);
        BitConverter.GetBytes(mips).CopyTo(header, 28);
        BitConverter.GetBytes(32).CopyTo(header, 76);
        BitConverter.GetBytes(4).CopyTo(header, 80);
        System.Text.Encoding.ASCII.GetBytes("DX10").CopyTo(header, 84);
        BitConverter.GetBytes(28).CopyTo(header, 128);
        BitConverter.GetBytes(3).CopyTo(header, 132);
        BitConverter.GetBytes(faces == 6 ? 4 : 0).CopyTo(header, 136);
        BitConverter.GetBytes(faces == 6 ? 1 : faces).CopyTo(header, 140);
        file.Write(header);
        using Raster<Rgba8> duck = Raster.Load<Rgba8>("duck.png");
        for (int f = 0; f < faces; f++)
        {
            for (int m = 0; m < mips; m++)
            {
                int side = size >> m;
                using Raster<Rgba8> level = duck.Derive(x => x.Resize(side, side));
                for (int y = 0; y < side; y++)
                {
                    file.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(level.Row(y)));
                }
            }
        }

        File.WriteAllBytes(path, file.ToArray());
    }

    [Fact]
    public void JpegLs()
    {
        using SampleFiles files = new();

        #region jpegls
        // JPEG-LS (.jls) is lossless or near-lossless; WithExtendedFormats() registers it too.
        EgamiContext context = EgamiContext.Default.WithJpegLs();
        using Raster duck = Raster.Load("duck.png", context);
        duck.Save("duck.jls");

        // Load gives the natural pixel type: Gray8 or Gray16, GrayAlpha, Rgb or Rgba, 8 or 16 bits as stored.
        using Raster back = Raster.Load("duck.jls", context);
        if (back.Metadata.FormatDetails is JpegLsDetails jls)
        {
            Console.WriteLine($"NEAR {jls.Near}, {jls.Interleave}, {jls.BitsPerSample} bits, {jls.Components} components, {jls.ColorTransform}");
        }
        #endregion

        Assert.Equal(duck.Width, back.Width);
        Assert.Equal(0, Assert.IsType<JpegLsDetails>(back.Metadata.FormatDetails).Near);
    }

    [Fact]
    public void JpegLsOptions()
    {
        using SampleFiles files = new();
        using Raster duck = Raster.Load("duck.png");

        #region jpegls-options
        // Near-lossless: every sample within 2 of the original, for a much smaller file. Restart markers every 64 lines let a
        // damaged file be read again from the next one.
        using (FileStream near = File.Create("duck-near.jls"))
        {
            duck.Save(near, JpegLsFormat.Info, new JpegLsWriterOptions { Near = 2, RestartInterval = 64 });
        }

        // Lossless with HP's colour transform, which shrinks most photographs further, sample-interleaved.
        using (FileStream hp = File.Create("duck-hp1.jls"))
        {
            duck.Save(hp, JpegLsFormat.Info, new JpegLsWriterOptions { ColorTransform = JpegLsColorTransform.Hp1, Interleave = JpegLsInterleave.Sample });
        }

        // 12-bit samples from a 16-bit raster, as medical images often store them.
        using Raster<Gray16> scan = duck.As<Gray16>();
        using (FileStream twelve = File.Create("scan-12.jls"))
        {
            scan.Save(twelve, JpegLsFormat.Info, new JpegLsWriterOptions { BitsPerSample = 12 });
        }
        #endregion

        Assert.True(new FileInfo("duck-near.jls").Length < new FileInfo("duck-hp1.jls").Length);
        JpegLsDetails details = Assert.IsType<JpegLsDetails>(Raster.Load("scan-12.jls", EgamiContext.Default.WithJpegLs()).Metadata.FormatDetails);
        Assert.Equal(12, details.BitsPerSample);
    }

    [Fact]
    public void Pict()
    {
        using SampleFiles files = new();

        #region pict-load
        // PICT (.pict, .pct, .pic) is the Macintosh's picture format; WithExtendedFormats() registers it too.
        EgamiContext context = EgamiContext.Default.WithPict();

        // Probe reads the size from the header. Load draws the picture the way QuickDraw does, into its frame at 72 dpi.
        RasterInfo info = Raster.Probe("shapes.pict", context);
        using Raster<Rgba8> picture = Raster.Load<Rgba8>("shapes.pict", context);
        Console.WriteLine($"{info.Width}×{info.Height}, {picture.Metadata.Resolution}");

        // Save the drawing in a format any viewer opens.
        picture.Save("shapes.png");
        #endregion

        Assert.Equal((240, 160), (picture.Width, picture.Height));
        Assert.Equal((info.Width, info.Height), (picture.Width, picture.Height));
        Assert.True(File.Exists("shapes.png"));
    }

    [Fact]
    public void PictSave()
    {
        using SampleFiles files = new();

        #region pict-save
        EgamiContext context = EgamiContext.Default.WithPict();
        using Raster<Rgba8> duck = Raster.Load<Rgba8>("duck.png", context);

        // The extension picks PICT. The pixel format follows the pixels: 1, 2, 4 or 8-bit indexed when the colors fit,
        // else 24-bit color, or 32-bit with an alpha plane when some pixel is transparent.
        duck.Save("duck.pict");

        // Choose the format, and put transparent pixels on white so the file is a plain opaque picture.
        using (FileStream output = File.Create("duck-flat.pict"))
        {
            duck.Save(output, PictFormat.Info, new PictWriterOptions
            {
                PixelFormat = PictPixelFormat.Rgb555,
                FlattenOnto = new Rgba8(255, 255, 255, 255),
            });
        }

        // The picture reads back as it was written (ask for PreserveAlpha to get an alpha plane back).
        using Raster<Rgba8> back = Raster.Load<Rgba8>("duck.pict", context);
        #endregion

        Assert.Equal((duck.Width, duck.Height), (back.Width, back.Height));
        Assert.True(File.Exists("duck-flat.pict"));
    }

    [Fact]
    public void QuickDrawPortDrawing()
    {
        using SampleFiles files = new();

        #region quickdraw-port
        // A port draws with QuickDraw's calls, pixel for pixel as the Macintosh's QuickDraw draws them.
        QuickDrawPort port = new(160, 100);
        port.DrawRect(QuickDrawVerb.Erase, port.PortRect);                    // white background pattern

        port.ForeColor = new Rgba8(200, 30, 30, 255);
        port.DrawRoundRect(QuickDrawVerb.Paint, new Rect(10, 10, 80, 50), 16, 16);

        port.ForeColor = new Rgba8(0, 0, 0, 255);
        port.PenSize = new Size(2, 2);
        port.DrawOval(QuickDrawVerb.Frame, new Rect(60, 30, 90, 60));
        port.DrawRect(QuickDrawVerb.Fill, new Rect(100, 10, 40, 20), QuickDrawPattern.Gray);

        // Regions combine like sets, and clip or fill like any shape.
        QuickDrawRegion ring = QuickDrawRegion.FromOval(new Rect(10, 60, 40, 30)).Difference(QuickDrawRegion.FromOval(new Rect(20, 66, 20, 18)));
        port.DrawRegion(QuickDrawVerb.Paint, ring);

        using Raster<Rgba8> drawing = port.ToRaster();
        #endregion

        Assert.Equal((160, 100), (drawing.Width, drawing.Height));
        Assert.Equal(new Rgba8(200, 30, 30, 255), drawing.Row(30)[30]);
        Assert.Equal(new Rgba8(255, 255, 255, 255), drawing.Row(5)[5]);
    }

    [Fact]
    public void MacFormats()
    {
        using SampleFiles files = new();

        #region mac-formats
        // MacPaint documents (.mac, .pntg, .pnt) and QuickTime image files (.qtif, .qti) are read, not written.
        EgamiContext context = EgamiContext.Default.WithMacPaint().WithQuickTimeImage();

        using Raster<Rgba8> page = Raster.Load<Rgba8>("page.mac", context);       // always 576 × 720, black on white
        using Raster<Rgba8> swatch = Raster.Load<Rgba8>("swatch.qtif", context);  // the file's ICC profile is in swatch.Metadata
        #endregion

        Assert.Equal((576, 720), (page.Width, page.Height));
        Assert.Equal((2, 1), (swatch.Width, swatch.Height));
    }

    [Fact]
    public void PictRecording()
    {
        using SampleFiles files = new();

        #region pict-record
        QuickDrawPort port = new(160, 100);

        // Recording hides the pen, so the canvas is left alone and the calls become the picture's opcodes.
        using PictureRecorder recorder = PictureRecorder.Open(port, port.PortRect);
        port.ForeColor = new Rgba8(0, 0, 200, 255);
        port.DrawOval(QuickDrawVerb.Paint, new Rect(20, 20, 100, 60));
        port.MoveTo(10, 90);
        port.LineTo(150, 10);
        byte[] pict = recorder.Close();

        // Play the picture back into a raster, or keep the bytes as a .pict file.
        using Raster<Rgba8> played = Raster.Load<Rgba8>(pict, PictFormat.Info);
        File.WriteAllBytes("oval.pict", [.. new byte[512], .. pict]);
        #endregion

        Assert.Equal((160, 100), (played.Width, played.Height));
        Assert.Equal(new Rgba8(0, 0, 200, 255), played.Row(50)[70]);
        using Raster<Rgba8> blank = port.ToRaster();
        Assert.Equal(default, blank.Row(50)[70]);
    }

    [Fact]
    public void PictOptions()
    {
        using SampleFiles files = new();

        #region pict-options
        EgamiContext context = EgamiContext.Default.WithPict();

        // Draw as the 68k ROM's QuickDraw does, on a 4-bit screen with the Macintosh's 16 colors.
        PictReaderOptions screen = new() { QuickDraw = QuickDrawVersion.MacRom, ScreenDepth = 4 };
        using Raster<Rgba8> sixteen = Raster.Load<Rgba8>("shapes.pict", context, screen);

        // Text needs the Macintosh's own bitmap fonts: add the resource forks of a font suitcase or the System file.
        FontLibrary fonts = new();
        // fonts.AddResourceFork(File.ReadAllBytes("Geneva.rsrc"));
        PictReaderOptions withFonts = new() { Fonts = fonts, Resolution = PictResolution.Native };
        using Raster<Rgba8> native = Raster.Load<Rgba8>("shapes.pict", context, withFonts);
        #endregion

        Assert.Equal((240, 160), (sixteen.Width, sixteen.Height));
        Assert.Equal((240, 160), (native.Width, native.Height));
    }

    [Fact]
    public void Sixel()
    {
        using SampleFiles files = new();

        #region sixel
        // Sixel (.six, .sixel) is the graphics many terminals draw; WithExtendedFormats() registers it too.
        EgamiContext context = EgamiContext.Default.WithSixel();
        using Raster duck = Raster.Load("duck.png", context);

        // 64 colors, dithered. Write the file's bytes to a terminal that draws Sixel to see the picture.
        using (FileStream output = File.Create("duck.six"))
        {
            duck.Save(output, SixelFormat.Info, new SixelWriterOptions { Palette = new PaletteOptions { MaxColors = 64 } });
        }

        using Raster back = Raster.Load("duck.six", context);
        SixelDetails details = (SixelDetails)back.Metadata.FormatDetails!;
        Console.WriteLine($"{back.Width}×{back.Height}, {details.ColorRegistersUsed} registers, aspect {details.PixelAspectRatio}");

        // A capture from another program may have tall pixels: ask for the shape a terminal shows.
        using Raster shown = Raster.Load("duck.six", context, new SixelReaderOptions { ApplyAspectRatio = true });
        #endregion

        Assert.Equal((duck.Width, duck.Height), (back.Width, back.Height));
        Assert.InRange(details.ColorRegistersUsed, 2, 64);
        Assert.Equal(back.Height, shown.Height);
    }

    private static byte[] SavePcx(Raster image)
    {
        using MemoryStream output = new();
        image.Save(output, PcxFormat.Info);
        return output.ToArray();
    }
}

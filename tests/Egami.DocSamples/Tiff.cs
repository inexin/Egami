using Egami.Formats;
using Egami.Formats.Tiff;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.DocSamples;

[Collection("Samples")]
public class Tiff
{
    [Fact]
    public void Load()
    {
        using SampleFiles files = new();

        #region tiff-load
        // Load reads the first full-resolution page in the pixel type that fits it: Rgb16 for 16-bit color, Cmyk8 for CMYK.
        using Raster page = Raster.Load("scan.tif");
        Console.WriteLine($"{page.Width} × {page.Height}, {page.Layout.ChannelOrder} {page.Layout.ChannelType}");

        // Probe says how many pages LoadAll would return, without decoding any.
        Console.WriteLine($"{Raster.Probe("scan.tif").ImageCount} pages");
        #endregion

        Assert.Equal(64, page.Width);
    }

    [Fact]
    public void Page()
    {
        using SampleFiles files = new();

        #region tiff-page
        // Pick another page by its index among the full-resolution pages.
        using Raster<Rgba8> third = Raster.Load<Rgba8>("scan.tif", options: new TiffReaderOptions { Page = 2 });
        #endregion

        Assert.Equal(160, third.Width);
    }

    [Fact]
    public void Pages()
    {
        using SampleFiles files = new();

        #region tiff-pages
        // Every page at its own size and pixel type. The list owns the rasters.
        using RasterList pages = Raster.LoadAll("scan.tif");
        foreach (Raster page in pages)
        {
            Console.WriteLine($"{page.Width} × {page.Height}");
        }

        // Keep one page after the list is gone.
        using Raster first = pages.Detach(0);
        #endregion

        Assert.Equal(3, pages.Count);
    }

    [Fact]
    public void SaveAll()
    {
        using SampleFiles files = new();

        #region tiff-save-all
        using RasterList pages = Raster.LoadAll("scan.tif");

        // Several rasters make a multi-page TIFF; one raster saves to any format.
        Raster.SaveAll(pages, "copy.tif");
        Raster.SaveAll([pages[1]], "second.png");
        #endregion

        Assert.Equal(3, Raster.Probe("copy.tif").ImageCount);
    }

    [Fact]
    public void Split()
    {
        using SampleFiles files = new();

        #region tiff-split
        using RasterList pages = Raster.LoadAll("scan.tif");
        for (int i = 0; i < pages.Count; i++)
        {
            pages[i].Save($"page-{i + 1}.png");
        }
        #endregion

        Assert.True(File.Exists("page-3.png"));
    }

    [Fact]
    public void Save()
    {
        using SampleFiles files = new();
        using Raster<Rgb16> photo = Raster.Load<Rgb16>("duck.png");

        #region tiff-save
        // Each pixel type is written at its own depth: 16-bit color stays 16-bit. Deflate with the predictor is the default.
        photo.Save("duck.tif");

        // Tiles, LZW, BigTIFF, or the smallest exact form the pixels allow.
        photo.Save("tiled.tif", new TiffWriterOptions { Compression = TiffCompression.Lzw, TileSize = 256, Layout = TiffLayout.Auto });
        photo.Save("small.tif", new TiffWriterOptions { Reduce = true });

        // JPEG inside TIFF: RGB is written as YCbCr 4:2:0 with the tables shared by every strip.
        photo.Save("photo.tif", new TiffWriterOptions { Compression = TiffCompression.Jpeg, Quality = 90 });
        #endregion

        Assert.Equal(16, ((TiffDetails)Raster.Load("duck.tif").Metadata.FormatDetails!).BitsPerSample);
    }

    [Fact]
    public void Fax()
    {
        using SampleFiles files = new();
        using Raster<Gray8> page = Raster.Load<Gray8>("duck.png");
        for (int y = 0; y < page.Height; y++)
        {
            foreach (ref Gray8 p in page.Row(y))
            {
                p = new Gray8(p.L < 128 ? (byte)0 : (byte)255);
            }
        }

        #region tiff-fax
        // A page where every pixel is black or white saves as a 1-bit CCITT Group 4 fax.
        page.Save("fax.tif", new TiffWriterOptions { Compression = TiffCompression.CcittGroup4 });
        #endregion

        Assert.Equal(TiffCompression.CcittGroup4, ((TiffDetails)Raster.Load("fax.tif").Metadata.FormatDetails!).Compression);
    }

    [Fact]
    public void Zstd()
    {
        using SampleFiles files = new();
        using Raster<Rgb16> photo = Raster.Load<Rgb16>("duck.png");

        #region tiff-zstd
        // Zstandard with the predictor: lossless, read by libtiff and GDAL. Level 1 writes fastest, 19 writes smallest.
        photo.Save("zstd.tif", new TiffWriterOptions { Compression = TiffCompression.Zstd });
        photo.Save("zstd-small.tif", new TiffWriterOptions { Compression = TiffCompression.Zstd, ZstdLevel = 19 });
        #endregion

        Assert.Equal(TiffCompression.Zstd, ((TiffDetails)Raster.Load("zstd.tif").Metadata.FormatDetails!).Compression);
        Assert.True(new FileInfo("zstd-small.tif").Length <= new FileInfo("zstd.tif").Length);
    }

    [Fact]
    public void LosslessJpeg()
    {
        using SampleFiles files = new();
        using Raster<Rgb16> photo = Raster.Load<Rgb16>("duck.png");

        #region tiff-lossless-jpeg
        // Lossless JPEG in each strip or tile: quality 100 asks for it, as it asks for WebP's lossless form. 16 bits stay 16.
        photo.Save("lossless-jpeg.tif", new TiffWriterOptions { Compression = TiffCompression.Jpeg, Quality = 100 });
        #endregion

        using Raster<Rgb16> back = Raster.Load<Rgb16>("lossless-jpeg.tif");
        Assert.Equal(TiffCompression.Jpeg, ((TiffDetails)back.Metadata.FormatDetails!).Compression);
        Assert.True(double.IsPositiveInfinity(Raster.Compare(photo, back).Overall.Psnr));
    }

    [Fact]
    public void JpegXl()
    {
        using SampleFiles files = new();
        using Raster<Rgb16> photo = Raster.Load<Rgb16>("duck.png");

        #region tiff-jxl
        // JPEG XL in each tile: lossless by default, 16 bits stay 16. JxlDistance asks for lossy tiles (1.0 is visually lossless).
        photo.Save("jxl.tif", new TiffWriterOptions { Compression = TiffCompression.JpegXl, TileSize = 256 });
        photo.Save("jxl-lossy.tif", new TiffWriterOptions { Compression = TiffCompression.JpegXl, TileSize = 256, JxlDistance = 1, JxlEffort = 7 });
        #endregion

        using Raster<Rgb16> back = Raster.Load<Rgb16>("jxl.tif");
        Assert.Equal(TiffCompression.JpegXl, ((TiffDetails)back.Metadata.FormatDetails!).Compression);
        Assert.True(double.IsPositiveInfinity(Raster.Compare(photo, back).Overall.Psnr));
        Assert.True(new FileInfo("jxl-lossy.tif").Length < new FileInfo("jxl.tif").Length);
    }

    [Fact]
    public void Lzma()
    {
        using SampleFiles files = new();
        using Raster<Rgb16> photo = Raster.Load<Rgb16>("duck.png");

        #region tiff-lzma
        // LZMA with the predictor: the smallest lossless TIFF, slow to write; preset 6 is libtiff's default, 9 the smallest.
        photo.Save("archive.tif", new TiffWriterOptions { Compression = TiffCompression.Lzma });
        photo.Save("archive-fast.tif", new TiffWriterOptions { Compression = TiffCompression.Lzma, LzmaPreset = 1 });
        #endregion

        Assert.Equal(TiffCompression.Lzma, ((TiffDetails)Raster.Load("archive.tif").Metadata.FormatDetails!).Compression);
        Assert.True(new FileInfo("archive.tif").Length <= new FileInfo("archive-fast.tif").Length);
    }

    [Fact]
    public void Details()
    {
        using SampleFiles files = new();

        #region tiff-details
        using Raster page = Raster.Load("scan.tif");
        TiffDetails tiff = (TiffDetails)page.Metadata.FormatDetails!;
        Console.WriteLine($"page {tiff.PageIndex}: {tiff.Photometric}, {tiff.BitsPerSample}-bit, {tiff.Compression}, {tiff.ByteOrder}, {tiff.Layout}");
        Console.WriteLine(tiff.TileWidth is int tile ? $"tiles of {tile}" : $"{tiff.RowsPerStrip} rows a strip");

        // Tags Egami does not map are kept as they were read.
        foreach (TiffTag tag in tiff.OtherTags)
        {
            Console.WriteLine($"tag {tag.Id}: {tag.Count} × {tag.Type}");
        }
        #endregion

        Assert.Equal(TiffCompression.None, tiff.Compression);
    }

    [Fact]
    public void GeoTiff()
    {
        using SampleFiles files = new();

        #region geotiff-write
        // Place a new raster on the map: 30 m pixels, north up, in WGS 84 / UTM zone 33N, with -9999 marking no data.
        using Raster<Gray16> elevation = Raster.Create<Gray16>(256, 256);
        GeoReference placed = GeoReference.FromTransform(new GeoTransform(OriginX: 500000, OriginY: 6600000, PixelWidth: 30, PixelHeight: -30), GeoCrs.FromEpsg(32633));
        placed.NoData = -9999;
        elevation.Metadata.GeoReference = placed;
        elevation.Save("dem.tif");
        #endregion

        #region geotiff-read
        // Probe reads the reference from the header; Load keeps it in the metadata, and a TIFF save writes it back.
        GeoReference geo = Raster.Probe("dem.tif").GeoReference!;
        if (geo.Transform is GeoTransform t)
        {
            Console.WriteLine($"origin {t.OriginX}, {t.OriginY}; pixels {t.PixelWidth} × {t.PixelHeight}; north up: {t.IsNorthUp}");
        }

        GeoCrs crs = geo.Crs;
        Console.WriteLine($"{crs.ModelType} EPSG:{crs.ProjectedCrs ?? crs.GeodeticCrs}, {geo.RasterSpace}, no data {geo.NoData}");

        // Every GeoKey is kept, user-defined and private ones too; GDAL's metadata items come with them.
        foreach (GeoKey key in geo.Keys)
        {
            Console.WriteLine(key.Id == GeoKeyIds.ProjectedCrs ? $"projected CRS {key.Code}" : key.ToString());
        }

        foreach (GdalMetadataItem item in geo.GdalMetadata)
        {
            Console.WriteLine($"{item.Name} = {item.Value} (band {item.Band})");
        }

        // Several tie points and no transform are ground control points.
        Console.WriteLine($"{geo.TiePoints.Count} tie point(s): {string.Join("; ", geo.TiePoints.Select((GeoTiePoint p) => $"({p.I}, {p.J}) is ({p.X}, {p.Y})"))}");
        #endregion

        Assert.Equal(GeoModelType.Projected, crs.ModelType);
        Assert.Equal(-9999, geo.NoData);
        Assert.Equal(GeoKeyType.Short, geo.Find(GeoKeyIds.ProjectedCrs)!.Type);
    }

    [Fact]
    public void Bands()
    {
        using SampleFiles files = new();
        using (Raster<GrayF32> b4 = Raster.Create(64, 64, new GrayF32(1200)))
        using (Raster<GrayF32> b8 = Raster.Create(64, 64, new GrayF32(3600)))
        {
            b4.Metadata.GeoReference = GeoReference.FromTransform(new GeoTransform(500000, 6600000, 10, -10), GeoCrs.FromEpsg(32633));
            TiffImage.WriteBands("scene.tif", [b4, b8], TiffBandType.UInt16);
        }

        #region tiff-bands
        // A multi-band GeoTIFF, such as GDAL writes: Load shows the first band as gray; ReadBand reads any band's values as stored.
        using Raster scene = Raster.Load("scene.tif");
        TiffDetails details = (TiffDetails)scene.Metadata.FormatDetails!;
        Console.WriteLine($"{details.BandCount} bands of {details.BitsPerSample}-bit {details.SampleFormat}");
        using Raster<GrayF32> red = TiffImage.ReadBand("scene.tif", 0);
        using Raster<GrayF32> nir = TiffImage.ReadBand("scene.tif", 1);

        // Work on the numbers, here a vegetation index from -1 to 1, then write the bands back, placed where they were.
        using Raster<GrayF32> ndvi = Raster.Create<GrayF32>(red.Width, red.Height);
        for (int y = 0; y < ndvi.Height; y++)
        {
            Span<GrayF32> r = red.Row(y);
            Span<GrayF32> n = nir.Row(y);
            Span<GrayF32> v = ndvi.Row(y);
            for (int x = 0; x < v.Length; x++)
            {
                v[x] = new GrayF32((n[x].L - r[x].L) / (n[x].L + r[x].L));
            }
        }

        ndvi.Metadata.GeoReference = red.Metadata.GeoReference;
        TiffImage.WriteBands("ndvi.tif", [ndvi], TiffBandType.Float32, new TiffWriterOptions { Compression = TiffCompression.Lzw });

        // With no type, WriteBands stores the values as the first band's file did: 16-bit unsigned here.
        TiffImage.WriteBands("copy.tif", [red, nir]);
        #endregion

        Assert.Equal(2, details.BandCount);
        Assert.Equal(3600, nir.Row(10)[10].L);
        using Raster<GrayF32> back = TiffImage.ReadBand("ndvi.tif", 0);
        Assert.Equal(0.5f, back.Row(0)[0].L);
        Assert.NotNull(back.Metadata.GeoReference);
        using Raster copy = Raster.Load("copy.tif");
        Assert.Equal(16, ((TiffDetails)copy.Metadata.FormatDetails!).BitsPerSample);
    }

    [Fact]
    public void SignedSamples()
    {
        using SampleFiles files = new();
        using (Raster<GrayF32> made = Raster.Create(16, 16, new GrayF32(-12)))
        {
            TiffImage.WriteBands("dem16.tif", [made], TiffBandType.Int16);
        }

        #region tiff-signed
        // Load offsets signed samples so 0 is the middle value; Save offsets them back and writes them signed again.
        using Raster dem = Raster.Load("dem16.tif");
        dem.Save("dem-copy.tif");

        // ReadBand gives the heights themselves: -12 m reads as -12.
        using Raster<GrayF32> heights = TiffImage.ReadBand("dem-copy.tif", 0);
        Console.WriteLine($"{heights.Row(0)[0].L} m");
        #endregion

        Assert.Equal(-12, heights.Row(0)[0].L);
        Assert.Equal(TiffSampleFormat.SignedInteger, ((TiffDetails)heights.Metadata.FormatDetails!).SampleFormat);
    }

    [Fact]
    public void GeoTiffOperations()
    {
        using SampleFiles files = new();
        using (Raster<Gray16> elevation = Raster.Create<Gray16>(256, 256))
        {
            elevation.Metadata.GeoReference = GeoReference.FromTransform(new GeoTransform(500000, 6600000, 30, -30), GeoCrs.FromEpsg(32633));
            elevation.Save("dem.tif");
        }

        #region geotiff-operations
        // A crop, pad, resize, flip or quarter turn moves the reference with the pixels, so the result still lies where it did.
        using Raster dem = Raster.Load("dem.tif");
        using Raster tile = dem.Derive(x => x.Crop(64, 32, 128, 128).Resize(64, 64));
        GeoTransform moved = tile.Metadata.GeoReference!.Transform!.Value;
        Console.WriteLine($"origin {moved.OriginX}, {moved.OriginY}; pixels {moved.PixelWidth} × {moved.PixelHeight}");
        tile.Save("tile.tif");

        // A region or reduced load places the pixels it returns the same way.
        using Raster preview = Raster.Load("dem.tif", options: new ReaderOptions { Region = new Rect(64, 32, 128, 128), MinimumSize = new Size(64, 64) });

        // A free-angle turn, skew or warp cannot be followed: the reference is dropped with Operation.GeoReferenceDropped.
        using Raster turned = dem.Derive(x => x.Rotate(10));
        Console.WriteLine(turned.Metadata.GeoReference is null ? "no longer placed" : "placed");
        #endregion

        Assert.Equal(new GeoTransform(501920, 6599040, 60, -60), moved);
        Assert.Equal(moved, preview.Metadata.GeoReference!.Transform);
        Assert.Null(turned.Metadata.GeoReference);
    }

    [Fact]
    public void GeoTiffCoordinates()
    {
        using SampleFiles files = new();
        using (Raster<Gray16> elevation = Raster.Create<Gray16>(256, 256))
        {
            elevation.Metadata.GeoReference = GeoReference.FromTransform(new GeoTransform(500000, 6600000, 30, -30), GeoCrs.FromEpsg(32633));
            elevation.Save("dem.tif");
        }

        #region geotiff-coordinates
        // Pixel coordinates count from the image's top-left corner: pixel (i, j)'s centre is (i + 0.5, j + 0.5), as in GDAL.
        GeoReference geo = Raster.Probe("dem.tif").GeoReference!;
        GeoPoint centre = geo.PixelToModel(10.5, 20.5)!.Value;
        GeoPoint pixel = geo.ModelToPixel(centre.X, centre.Y)!.Value;
        Console.WriteLine($"pixel (10, 20) is at {centre.X}, {centre.Y}; back to {pixel.X}, {pixel.Y}");

        // The four corners' extent in model units, and the six numbers themselves, either way.
        GeoBounds bounds = geo.ModelBounds(256, 256)!.Value;
        GeoTransform toPixels = geo.Transform!.Value.Invert()!.Value;
        Console.WriteLine($"{bounds.MinX}..{bounds.MaxX} × {bounds.MinY}..{bounds.MaxY}; model (500000, 6600000) is pixel {toPixels.Apply(500000, 6600000)}");
        #endregion

        #region geotiff-latlong
        // WGS 84, Web Mercator and WGS 84 / ETRS89 UTM convert to latitude and longitude without an EPSG database.
        if (geo.SupportsLatLong)
        {
            GeoLatLong where = geo.ToLatLong(centre)!.Value;
            Console.WriteLine($"pixel (10, 20) is at {where.Latitude:F6}°N {where.Longitude:F6}°E");

            // And back: the pixel that shows a place.
            GeoPoint oslo = geo.FromLatLong(59.9139, 10.7522)!.Value;
            Console.WriteLine($"Oslo is pixel {geo.ModelToPixel(oslo.X, oslo.Y)}");
        }
        #endregion

        Assert.Equal(new GeoPoint(500315, 6599385), centre);
        Assert.Equal(10.5, pixel.X, 1e-9);
        Assert.Equal(new GeoBounds(500000, 6600000 - 7680, 507680, 6600000), bounds);
        Assert.Equal(15, geo.ToLatLong(centre)!.Value.Longitude, 0.01);
    }

    [Fact]
    public void WorldFiles()
    {
        using SampleFiles files = new();
        using (Raster<Rgb8> map = Raster.Create<Rgb8>(64, 64))
        {
            map.Metadata.GeoReference = GeoReference.FromTransform(new GeoTransform(500000, 6600000, 30, -30), GeoCrs.FromEpsg(32633));

            #region world-files
            // Save a PNG with a world file beside it (map.pgw): six numbers, no CRS.
            map.Save("map.png", new WriterOptions { WriteWorldFile = true });

            // Load it placed again; without ReadWorldFile the sidecar is ignored.
            using Raster placed = Raster.Load("map.png", options: new ReaderOptions { ReadWorldFile = true });
            GeoReference geo = placed.Metadata.GeoReference!;
            geo.Crs = GeoCrs.FromEpsg(32633);

            // Or read and write world files yourself.
            WorldFile world = WorldFile.Read(WorldFile.SidecarPath("map.png"));
            Console.WriteLine($"{world.A} × {world.E} pixels, upper-left centre at {world.C}, {world.F}");
            GeoReference fromWorld = GeoReference.FromWorldFile(world);
            WorldFile.FromGeoReference(fromWorld)!.Write("copy.wld");
            #endregion

            Assert.Equal(new GeoTransform(500000, 6600000, 30, -30), geo.Transform);
            Assert.Equal(fromWorld.Transform, geo.Transform);
        }
    }
}

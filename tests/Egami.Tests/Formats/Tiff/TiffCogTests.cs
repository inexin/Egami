using System.Buffers.Binary;
using System.Text;

using Egami.Formats;
using Egami.Formats.Tiff;
using Egami.Metadata;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Tests.Formats.Tiff;

/// <summary>Cloud Optimized GeoTIFF writing: GDAL's COG layout, overviews made as rows arrive, and the layout check.</summary>
public class TiffCogTests
{
    private static readonly TiffWriterOptions Cog = new() { CloudOptimized = true, TileSize = 64 };

    private static Raster<TPixel> Pattern<TPixel>(int width, int height, Func<int, int, TPixel> pixel)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        Raster<TPixel> raster = Raster.Create<TPixel>(width, height);
        for (int y = 0; y < height; y++)
        {
            Span<TPixel> row = raster.Row(y);
            for (int x = 0; x < width; x++)
            {
                row[x] = pixel(x, y);
            }
        }

        return raster;
    }

    private static byte[] Save(Raster raster, TiffWriterOptions options)
    {
        using MemoryStream file = new();
        raster.Save(file, TiffFormat.Info, options);
        return file.ToArray();
    }

    private static Raster<Rgb8> Rgb(int width, int height) => Pattern(width, height, (x, y) => new Rgb8((byte)(x * 7 + y), (byte)(y * 3), (byte)((x ^ y) * 5)));

    [Fact]
    public void Rgb8RoundTripsExactlyWithItsOverviews()
    {
        using Raster<Rgb8> source = Rgb(300, 200);
        byte[] file = Save(source, Cog);
        using Raster<Rgb8> loaded = Raster.Load<Rgb8>(file);
        Assert.Equal(TiffReference.Bytes(source), TiffReference.Bytes(loaded));
        Assert.True(((TiffDetails)loaded.Metadata.FormatDetails!).IsCloudOptimized);

        // 300 × 200 in 64-pixel tiles: 150 × 100, 75 × 50, 38 × 25, the last the first to fit one tile.
        using RasterList pages = Raster.LoadAll(file, options: new TiffReaderOptions { IncludeReducedPages = true });
        Assert.Equal([(300, 200), (150, 100), (75, 50), (37, 25)], pages.Select(p => (p.Width, p.Height)));
        CloudOptimizedCheck check = TiffImage.CheckCloudOptimized(new MemoryStream(file));
        Assert.True(check.IsCloudOptimized, string.Join("; ", check.Errors));
        Assert.Empty(check.Warnings);
    }

    [Fact]
    public void OverviewsAreAResizeOfTheLevelAbove()
    {
        // Straight alpha weighs the colors as Resize does: a transparent pixel's color does not bleed into its neighbors.
        using Raster<Rgba8> source = Pattern(130, 90, (x, y) => (x / 9 + y / 7) % 3 == 0 ? new Rgba8(255, 0, 0, 0) : new Rgba8((byte)(x * 2), (byte)(y * 2), 90, (byte)(128 + (x % 2) * 127)));
        byte[] file = Save(source, Cog);
        using RasterList pages = Raster.LoadAll(file, options: new TiffReaderOptions { IncludeReducedPages = true });
        Assert.Equal(TiffReference.Bytes(source), TiffReference.Bytes(pages[0]));
        using Raster resized = source.Derive(x => x.Resize(65, 45, ResampleFilter.Bicubic), TestContext.Current.CancellationToken);
        AssertClose(resized, pages[1], 1);
    }

    [Fact]
    public void TheOverviewFilterIsUsed()
    {
        using Raster<Gray8> source = Pattern(100, 80, (x, y) => new Gray8((byte)((x * 13 + y * 7) % 256)));
        byte[] file = Save(source, new TiffWriterOptions { CloudOptimized = true, TileSize = 64, OverviewFilter = ResampleFilter.Box });
        using RasterList pages = Raster.LoadAll(file, options: new TiffReaderOptions { IncludeReducedPages = true });
        using Raster resized = source.Derive(x => x.Resize(50, 40, ResampleFilter.Box), TestContext.Current.CancellationToken);
        AssertClose(resized, pages[1], 1);
    }

    /// <summary>
    /// Asserts two images agree within <paramref name="tolerance"/> in alpha and in each color weighed by its alpha, where a
    /// nearly transparent pixel's straight color may differ by more.
    /// </summary>
    private static void AssertClose(Raster expected, Raster actual, int tolerance)
    {
        using Raster<Rgba8> e = expected.As<Rgba8>();
        using Raster<Rgba8> a = actual.As<Rgba8>();
        Assert.Equal((e.Width, e.Height), (a.Width, a.Height));
        for (int y = 0; y < e.Height; y++)
        {
            for (int x = 0; x < e.Width; x++)
            {
                Rgba8 p = e.Row(y)[x];
                Rgba8 q = a.Row(y)[x];
                Assert.True(Math.Abs(p.A - q.A) <= tolerance, $"Alpha at ({x}, {y}): {p.A} and {q.A}.");
                Assert.True(Math.Abs((p.R * p.A) - (q.R * q.A)) <= (tolerance + 1) * 255, $"Red at ({x}, {y}): {p} and {q}.");
                Assert.True(Math.Abs((p.G * p.A) - (q.G * q.A)) <= (tolerance + 1) * 255, $"Green at ({x}, {y}): {p} and {q}.");
                Assert.True(Math.Abs((p.B * p.A) - (q.B * q.A)) <= (tolerance + 1) * 255, $"Blue at ({x}, {y}): {p} and {q}.");
            }
        }
    }

    [Fact]
    public void Gray16RoundTripsExactly()
    {
        using Raster<Gray16> source = Pattern(200, 150, (x, y) => new Gray16((ushort)(x * 311 + y * 101)));
        byte[] file = Save(source, new TiffWriterOptions { CloudOptimized = true, TileSize = 64, Compression = TiffCompression.Zstd });
        using Raster<Gray16> loaded = Raster.Load<Gray16>(file);
        Assert.Equal(TiffReference.Bytes(source), TiffReference.Bytes(loaded));
        using RasterList pages = Raster.LoadAll(file, options: new TiffReaderOptions { IncludeReducedPages = true });
        Assert.All(pages, p => Assert.IsType<Raster<Gray16>>(p));
    }

    [Fact]
    public void ElevationKeepsItsGeoReferenceAndValuesOutsideZeroToOne()
    {
        using Raster<GrayF32> dem = Pattern(160, 140, (x, y) => new GrayF32(x == 5 && y == 5 ? -9999f : 1200f + x * 0.5f - y * 0.25f));
        dem.Metadata.GeoReference = GeoReference.FromTransform(new GeoTransform(500000, 6600000, 30, -30), GeoCrs.FromEpsg(32633));
        dem.Metadata.GeoReference.NoData = -9999;
        byte[] file = Save(dem, Cog);
        using Raster<GrayF32> loaded = Raster.Load<GrayF32>(file);
        Assert.Equal(TiffReference.Bytes(dem), TiffReference.Bytes(loaded));
        GeoReference geo = loaded.Metadata.GeoReference!;
        Assert.Equal(new GeoTransform(500000, 6600000, 30, -30), geo.Transform);
        Assert.Equal(-9999, geo.NoData);
        Assert.Equal(32633, geo.Crs.ProjectedCrs);

        // The overview has no geo tags of its own; its reference is the full image's, scaled. Elevations stay elevations.
        using RasterList pages = Raster.LoadAll(file, options: new TiffReaderOptions { IncludeReducedPages = true });
        Assert.Equal(new GeoTransform(500000, 6600000, 60, -60), pages[1].Metadata.GeoReference!.Transform);
        float far = ((Raster<GrayF32>)pages[1]).Row(60)[70].L;
        Assert.InRange(far, 1200f + (140 * 0.5f) - (120 * 0.25f) - 1, 1200f + (141 * 0.5f) - (120 * 0.25f) + 1);
        TiffFileView view = TiffFileView.Read(file);
        Assert.Contains(GeoKeyDirectory, view.Ifds[0].Tags.Keys);
        Assert.Contains(GdalNoData, view.Ifds[0].Tags.Keys);
        Assert.All(view.Ifds.Skip(1), ifd => Assert.DoesNotContain(ifd.Tags.Keys, t => t is >= 33550 and <= 34737 or 42112));

        // GDAL's no-data tag is on every overview too, as GDAL's COG driver writes it.
        Assert.All(view.Ifds.Skip(1), ifd => Assert.Contains(GdalNoData, ifd.Tags.Keys));
        Assert.Equal(-9999, pages[1].Metadata.GeoReference!.NoData);
    }

    private const int GeoKeyDirectory = 34735;
    private const int GdalNoData = 42113;

    [Fact]
    public void PalettePagesPickTheirOverviewPixels()
    {
        Rgb8[] colors = [new(200, 10, 10), new(10, 200, 10), new(10, 10, 200), new(240, 240, 0)];
        using Raster<Rgb8> source = Pattern(150, 100, (x, y) => colors[((x / 5) + (y / 3)) % 4]);
        byte[] file = Save(source, new TiffWriterOptions { CloudOptimized = true, TileSize = 64, Reduce = true });
        TiffFileView view = TiffFileView.Read(file);
        Assert.Equal(3, view.Ifds.Count);
        Assert.All(view.Ifds, ifd => Assert.Equal(3UL, ifd.Value(262)));
        using RasterList pages = Raster.LoadAll<Rgb8>(file, options: new TiffReaderOptions { IncludeReducedPages = true });
        Assert.Equal(TiffReference.Bytes(source), TiffReference.Bytes(pages[0]));
        foreach (Raster page in pages)
        {
            Raster<Rgb8> rgb = (Raster<Rgb8>)page;
            for (int y = 0; y < rgb.Height; y++)
            {
                Assert.All(rgb.Row(y).ToArray(), p => Assert.Contains(p, colors));
            }
        }
    }

    [Theory]
    [InlineData(TiffCompression.Deflate)]
    [InlineData(TiffCompression.CcittGroup4)]
    public void BilevelPagesStayBilevel(TiffCompression compression)
    {
        using Raster<Gray8> source = Pattern(203, 131, (x, y) => new Gray8((byte)(((x / 3) + (y / 2)) % 2 == 0 ? 0 : 255)));
        byte[] file = Save(source, new TiffWriterOptions { CloudOptimized = true, TileSize = 64, Reduce = true, Compression = compression });
        TiffFileView view = TiffFileView.Read(file);
        Assert.Equal(3, view.Ifds.Count);
        Assert.All(view.Ifds, ifd => Assert.Equal(1UL, ifd.Value(258)));
        using RasterList pages = Raster.LoadAll<Gray8>(file, options: new TiffReaderOptions { IncludeReducedPages = true });
        Assert.Equal(TiffReference.Bytes(source), TiffReference.Bytes(pages[0]));
        Assert.All(pages.Skip(1), p => Assert.All(TiffReference.Bytes(p), b => Assert.True(b is 0 or 255)));
        Assert.True(TiffImage.CheckCloudOptimized(new MemoryStream(file)).IsCloudOptimized);
    }

    [Fact]
    public void BandsWriteAsACog()
    {
        Raster<GrayF32>[] bands = [.. Enumerable.Range(0, 3).Select(b => Pattern(170, 90, (x, y) => new GrayF32(b * 1000 - x + y)))];
        try
        {
            using MemoryStream stream = new();
            TiffImage.WriteBands(stream, bands, TiffBandType.Int16, Cog);
            byte[] file = stream.ToArray();
            Assert.True(TiffImage.CheckCloudOptimized(new MemoryStream(file)).IsCloudOptimized);
            TiffFileView view = TiffFileView.Read(file);
            Assert.Equal(3, view.Ifds.Count);
            Assert.All(view.Ifds, ifd => Assert.Equal(3UL, ifd.Value(277)));
            for (int b = 0; b < 3; b++)
            {
                using Raster<GrayF32> band = TiffImage.ReadBand(new MemoryStream(file), b);
                Assert.Equal(TiffReference.Bytes(bands[b]), TiffReference.Bytes(band));
            }

            // The overview's band 2 at (40, 20) averages values about 2000 − 81 + 41.
            using Raster<GrayF32> reduced = TiffImage.ReadBand(new MemoryStream(file), 2, new TiffReaderOptions { IncludeReducedPages = true, Directory = (1, -1) });
            Assert.InRange(reduced.Row(20)[40].L, 1955, 1965);
        }
        finally
        {
            foreach (Raster<GrayF32> band in bands)
            {
                band.Dispose();
            }
        }
    }

    [Fact]
    public void BigTiffOnRequest()
    {
        using Raster<Rgb8> source = Rgb(150, 70);
        byte[] file = Save(source, new TiffWriterOptions { CloudOptimized = true, TileSize = 64, Layout = TiffLayout.Big });
        Assert.Equal(43, BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(2)));
        Assert.Equal(200UL, BinaryPrimitives.ReadUInt64LittleEndian(file.AsSpan(8)));
        using Raster<Rgb8> loaded = Raster.Load<Rgb8>(file);
        Assert.Equal(TiffReference.Bytes(source), TiffReference.Bytes(loaded));
        Assert.True(TiffImage.CheckCloudOptimized(new MemoryStream(file)).IsCloudOptimized);
        Assert.Equal(TiffLayout.Big, ((TiffDetails)loaded.Metadata.FormatDetails!).Layout);
    }

    [Fact]
    public void ClassicIsWrittenWhenItFits()
    {
        using Raster<Rgb8> source = Rgb(70, 70);
        byte[] file = Save(source, new TiffWriterOptions { CloudOptimized = true });
        Assert.Equal(42, BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(2)));
        Assert.Equal(192U, BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(4)));
    }

    [Fact]
    public void AnImageInOneTileHasNoOverviews()
    {
        using Raster<Rgb8> source = Rgb(500, 300);
        byte[] file = Save(source, new TiffWriterOptions { CloudOptimized = true });
        TiffFileView view = TiffFileView.Read(file);
        Assert.Single(view.Ifds);
        Assert.Equal(512UL, view.Ifds[0].Value(322));
        CloudOptimizedCheck check = TiffImage.CheckCloudOptimized(new MemoryStream(file));
        Assert.True(check.IsCloudOptimized);
        Assert.Empty(check.Warnings);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 2)]
    [InlineData(5, 6)]
    [InlineData(12, 9)]
    public void OverviewCountSetsTheLevels(int count, int ifds)
    {
        // 300 × 200 halves, rounded down, to 1 × 1 in 8 steps; halving stops there.
        using Raster<Rgb8> source = Rgb(300, 200);
        byte[] file = Save(source, new TiffWriterOptions { CloudOptimized = true, TileSize = 64, OverviewCount = count });
        TiffFileView view = TiffFileView.Read(file);
        Assert.Equal(ifds, view.Ifds.Count);
        Assert.True(TiffImage.CheckCloudOptimized(new MemoryStream(file)).IsCloudOptimized);
    }

    [Theory]
    [InlineData(TiffCompression.None, true)]
    [InlineData(TiffCompression.Lzw, true)]
    [InlineData(TiffCompression.Deflate, true)]
    [InlineData(TiffCompression.Zstd, true)]
    [InlineData(TiffCompression.Lzma, true)]
    [InlineData(TiffCompression.PackBits, true)]
    [InlineData(TiffCompression.Jpeg, false)]
    [InlineData(TiffCompression.Webp, false)]
    [InlineData(TiffCompression.JpegXl, true)]
    public void EveryCompressionWritesACog(TiffCompression compression, bool exact)
    {
        using Raster<Rgb8> source = Rgb(150, 100);
        byte[] file = Save(source, new TiffWriterOptions { CloudOptimized = true, TileSize = 64, Compression = compression });
        CloudOptimizedCheck check = TiffImage.CheckCloudOptimized(new MemoryStream(file));
        Assert.True(check.IsCloudOptimized, string.Join("; ", check.Errors));
        TiffFileView view = TiffFileView.Read(file);
        Assert.Equal(3, view.Ifds.Count);
        Assert.All(view.Ifds, ifd => Assert.Equal((ulong)compression, ifd.Value(259)));
        using RasterList pages = Raster.LoadAll<Rgb8>(file, options: new TiffReaderOptions { IncludeReducedPages = true });
        Assert.Equal([(150, 100), (75, 50), (37, 25)], pages.Select(p => (p.Width, p.Height)));
        if (exact)
        {
            Assert.Equal(TiffReference.Bytes(source), TiffReference.Bytes(pages[0]));
        }
    }

    [Fact]
    public void TheLayoutIsGdals()
    {
        using Raster<Rgb8> source = Rgb(300, 200);
        source.Metadata.GeoReference = GeoReference.FromTransform(new GeoTransform(10, 60, 0.001, -0.001), GeoCrs.FromEpsg(4326));
        byte[] file = Save(source, new TiffWriterOptions { CloudOptimized = true, TileSize = 64, Compression = TiffCompression.Deflate });

        // The ghost area right after the header, then the full image's IFD.
        string ghost = Encoding.ASCII.GetString(file, 8, 183);
        Assert.Equal("GDAL_STRUCTURAL_METADATA_SIZE=000140 bytes\nLAYOUT=IFDS_BEFORE_DATA\nBLOCK_ORDER=ROW_MAJOR\nBLOCK_LEADER=SIZE_AS_UINT4\nBLOCK_TRAILER=LAST_4_BYTES_REPEATED\nKNOWN_INCOMPATIBLE_EDITION=NO\n ", ghost);
        TiffFileView view = TiffFileView.Read(file);
        Assert.Equal(192, view.Ifds[0].Offset);
        Assert.Equal(4, view.Ifds.Count);
        Assert.Equal(0UL, view.Ifds[0].Value(254, 0));
        Assert.All(view.Ifds.Skip(1), ifd => Assert.Equal(1UL, ifd.Value(254)));
        Assert.All(view.Ifds.Skip(1), ifd => Assert.False(ifd.Tags.ContainsKey(282)));
        Assert.True(view.Ifds.Zip(view.Ifds.Skip(1)).All(p => p.First.Offset < p.Second.Offset));

        // Every IFD before the data; the smallest level's tiles first, each level in row order; leaders and trailers.
        long lastIfd = view.Ifds[^1].Offset;
        ulong previous = (ulong)lastIfd;
        for (int l = view.Ifds.Count - 1; l >= 0; l--)
        {
            ulong[] offsets = view.Ifds[l].Values(324);
            ulong[] counts = view.Ifds[l].Values(325);
            for (int t = 0; t < offsets.Length; t++)
            {
                Assert.True(offsets[t] > previous);
                Assert.Equal(counts[t], BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan((int)offsets[t] - 4)));
                int end = (int)(offsets[t] + counts[t]);
                Assert.Equal(file.AsSpan(end - 4, 4).ToArray(), file.AsSpan(end, 4).ToArray());
                previous = offsets[t] + counts[t] + 4;
            }
        }

        Assert.Equal((ulong)file.Length, previous);
    }

    [Fact]
    public void StreamedAndUnseekableSavesWriteTheSameFile()
    {
        using Raster<Rgba8> source = Pattern(150, 100, (x, y) => new Rgba8((byte)x, (byte)y, 7, (byte)(x + y)));
        byte[] saved = Save(source, Cog);
        using MemoryStream forward = new();
        source.Save(new ForwardOnly(forward), TiffFormat.Info, Cog);
        Assert.Equal(saved, forward.ToArray());

        using MemoryStream streamed = new();
        using (RasterEncoder<Rgba8> encoder = RasterEncoder.Create<Rgba8>(streamed, TiffFormat.Info, 150, 100, Cog))
        {
            using Raster<Rgba8> band = Raster.Create<Rgba8>(150, 32);
            for (int y = 0; y < 100; y += 32)
            {
                int rows = Math.Min(32, 100 - y);
                for (int r = 0; r < rows; r++)
                {
                    source.Row(y + r).CopyTo(band.Row(r));
                }

                encoder.WriteRows(band, rows);
            }

            encoder.Complete();
        }

        Assert.Equal(saved, streamed.ToArray());
    }

    [Fact]
    public async Task SaveAsyncWritesTheSameFile()
    {
        using Raster<Rgb8> source = Rgb(150, 100);
        byte[] saved = Save(source, Cog);
        using MemoryStream file = new();
        await source.SaveAsync(file, TiffFormat.Info, Cog, TestContext.Current.CancellationToken);
        Assert.Equal(saved, file.ToArray());
    }

    [Fact]
    public void ParallelCompressionWritesTheSameFile()
    {
        using Raster<Rgb8> source = Rgb(300, 200);
        Assert.Equal(Save(source, Cog), Save(source, new TiffWriterOptions { CloudOptimized = true, TileSize = 64, ParallelCompression = true }));
    }

    [Fact]
    public void ParallelOverviewsAreTheSameWithNoDataAndAlpha()
    {
        using Raster<GrayF32> dem = Pattern(611, 397, (x, y) => new GrayF32(Hole(x, y) ? -9999f : Valley(x, y)));
        dem.Metadata.GeoReference = GeoReference.FromTransform(new GeoTransform(0, 0, 1, -1), GeoCrs.FromEpsg(4326));
        dem.Metadata.GeoReference.NoData = -9999;
        TiffWriterOptions serial = new() { CloudOptimized = true, TileSize = 32 };
        TiffWriterOptions parallel = new() { CloudOptimized = true, TileSize = 32, ParallelCompression = true };
        Assert.Equal(Save(dem, serial), Save(dem, parallel));
        using Raster<GrayF32> twoThreads = Raster.Create<GrayF32>(dem.Width, dem.Height, EgamiContext.Default with { MaxParallelism = 2 });
        for (int y = 0; y < dem.Height; y++)
        {
            dem.Row(y).CopyTo(twoThreads.Row(y));
        }

        twoThreads.Metadata.GeoReference = dem.Metadata.GeoReference.Copy();
        Assert.Equal(Save(dem, serial), Save(twoThreads, parallel));

        using Raster<Rgba16> rgba = Pattern(533, 301, (x, y) => new Rgba16((ushort)(x * 97), (ushort)(y * 211), (ushort)(x * y), (ushort)(Hole(x, y) ? 0 : 40000 + x)));
        Assert.Equal(Save(rgba, serial), Save(rgba, parallel));
        rgba.Metadata.GeoReference = dem.Metadata.GeoReference.Copy();
        rgba.Metadata.GeoReference!.NoData = 0;
        Assert.Equal(Save(rgba, serial), Save(rgba, parallel));
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public void MetadataAndExifSubIfdsKeepTheLayout(bool big, bool bigEndian, bool geo)
    {
        // EXIF, GPS and Interoperability sub-IFDs, ICC, XMP and IPTC, with a GeoReference: the sub-IFDs go just before the full
        // image's IFD, and every offset still lands where it was placed.
        using Raster loaded = Raster.Load(TiffCorpus.Main.Read("meta-exif.tif"));
        using Raster<Rgb8> source = Rgb(300, 200);
        source.Metadata.Exif = loaded.Metadata.Exif!.Copy();
        source.Metadata.Exif.Set(new ExifKey(0x0001, ExifIfd.Interoperability), "R98");
        source.Metadata.Exif.Set(ExifKey.DateTimeOriginal, "2026:12:10 12:00:00");
        source.Metadata.Xmp = loaded.Metadata.Xmp;
        source.Metadata.Iptc = loaded.Metadata.Iptc;
        source.Metadata.IccProfile = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "images", "icc", "compact", "DisplayP3-v4.icc"));
        if (geo)
        {
            source.Metadata.GeoReference = GeoReference.FromTransform(new GeoTransform(500000, 6600000, 30, -30), GeoCrs.FromEpsg(32633));
        }

        if (bigEndian)
        {
            source.Metadata.FormatDetails = new TiffDetails { ByteOrder = TiffByteOrder.BigEndian };
        }

        byte[] file = Save(source, new TiffWriterOptions { CloudOptimized = true, TileSize = 64, Layout = big ? TiffLayout.Big : TiffLayout.Classic });
        CloudOptimizedCheck check = TiffImage.CheckCloudOptimized(new MemoryStream(file));
        Assert.True(check.IsCloudOptimized, string.Join("; ", check.Errors));
        using Raster back = Raster.Load(file);
        TiffDetails details = (TiffDetails)back.Metadata.FormatDetails!;
        Assert.True(details.IsCloudOptimized);
        Assert.Equal(big ? TiffLayout.Big : TiffLayout.Classic, details.Layout);
        Assert.Equal(bigEndian ? TiffByteOrder.BigEndian : TiffByteOrder.LittleEndian, details.ByteOrder);
        Assert.Equal(TiffReference.Bytes(source), TiffReference.Bytes(back));
        ExifData exif = back.Metadata.Exif!;
        Assert.Equal(source.Metadata.Exif.CameraMake, exif.CameraMake);
        Assert.Equal(source.Metadata.Exif.Location, exif.Location);
        Assert.Equal(source.Metadata.Exif.DateTaken, exif.DateTaken);
        Assert.NotNull(exif.Location);
        Assert.True(exif.TryGet(new ExifKey(0x0001, ExifIfd.Interoperability), out ExifEntry? interop));
        Assert.Equal("R98\0"u8.ToArray(), interop.RawValue.ToArray());
        Assert.Equal(source.Metadata.IccProfile.ToArray(), back.Metadata.IccProfile.ToArray());
        Assert.Equal(["Egami"], back.Metadata.XmpData!.Creators);
        Assert.Equal(["duck", "bird"], back.Metadata.Iptc!.Keywords);
        Assert.Equal(geo ? new GeoTransform(500000, 6600000, 30, -30) : null, back.Metadata.GeoReference?.Transform);

        // The overviews carry none of it.
        using RasterList pages = Raster.LoadAll(file, options: new TiffReaderOptions { IncludeReducedPages = true });
        Assert.Equal(4, pages.Count);
        Assert.All(pages.Skip(1), p => Assert.Null(p.Metadata.Exif));
        Assert.All(pages.Skip(1), p => Assert.True(p.Metadata.IccProfile.IsEmpty && p.Metadata.Xmp.IsEmpty));
    }

    [Fact]
    public void ACogHoldsOneImage()
    {
        using Raster<Rgb8> a = Rgb(20, 20);
        using Raster<Rgb8> b = Rgb(20, 20);
        using MemoryStream file = new();
        Assert.Throws<ArgumentException>(() => Raster.SaveAll([a, b], file, TiffFormat.Info, Cog));
        Assert.Throws<ArgumentException>(() => a.Save(new MemoryStream(), TiffFormat.Info, new TiffWriterOptions { CloudOptimized = true, TileSize = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TiffWriterOptions { OverviewCount = -1 });
    }

    [Fact]
    public void APlainTiledTiffIsNotACog()
    {
        using Raster<Rgb8> source = Rgb(600, 300);
        byte[] file = Save(source, new TiffWriterOptions { TileSize = 64 });
        CloudOptimizedCheck check = TiffImage.CheckCloudOptimized(new MemoryStream(file));
        Assert.False(check.IsCloudOptimized);
        Assert.Contains(check.Errors, e => e.Contains("before the data", StringComparison.Ordinal));
        Assert.Contains(check.Warnings, w => w.Contains("structural metadata", StringComparison.Ordinal));
        Assert.Contains(check.Warnings, w => w.Contains("no overviews", StringComparison.Ordinal));
        using Raster loaded = Raster.Load(file);
        Assert.False(((TiffDetails)loaded.Metadata.FormatDetails!).IsCloudOptimized);
    }

    [Fact]
    public void ADamagedTrailerIsFound()
    {
        using Raster<Rgb8> source = Rgb(150, 100);
        byte[] file = Save(source, Cog);
        TiffFileView view = TiffFileView.Read(file);
        ulong offset = view.Ifds[0].Values(324)[0];
        ulong count = view.Ifds[0].Values(325)[0];
        file[(int)(offset + count)] ^= 0xFF;
        CloudOptimizedCheck check = TiffImage.CheckCloudOptimized(new MemoryStream(file));
        Assert.False(check.IsCloudOptimized);
        Assert.Contains(check.Errors, e => e.Contains("BLOCK_TRAILER", StringComparison.Ordinal));
    }

    [Fact]
    public void AReducedLoadReadsOnlyTheOverview()
    {
        // Noise compresses badly, so the bytes read show which tiles were.
        Random random = new(5);
        using Raster<Gray8> source = Pattern(1024, 1024, (_, _) => new Gray8((byte)random.Next(256)));
        byte[] file = Save(source, new TiffWriterOptions { CloudOptimized = true, TileSize = 128 });
        using RasterList pages = Raster.LoadAll<Gray8>(file, options: new TiffReaderOptions { IncludeReducedPages = true });
        Assert.Equal(4, pages.Count);

        CountingStream small = new(file);
        using Raster<Gray8> reduced = Raster.Load<Gray8>(small, options: new ReaderOptions { MinimumSize = new Size(128, 128) });
        Assert.Equal(TiffReference.Bytes(pages[3]), TiffReference.Bytes(reduced));
        Assert.InRange(small.BytesRead, 1, file.Length / 16);

        CountingStream part = new(file);
        using Raster<Gray8> region = Raster.Load<Gray8>(part, options: new ReaderOptions { Region = new Rect(300, 300, 100, 100) });
        Assert.True(region.Row(10).SequenceEqual(source.Row(310).Slice(300, 100)));
        Assert.InRange(part.BytesRead, 1, file.Length / 8);
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void ALargeImageGetsDefaultTilesAndLevels()
    {
        using Raster<Rgb8> source = Rgb(5000, 3000);
        byte[] file = Save(source, new TiffWriterOptions { CloudOptimized = true, ParallelCompression = true });
        TiffFileView view = TiffFileView.Read(file);
        Assert.Equal([5000UL, 2500, 1250, 625, 312], view.Ifds.Select(i => i.Value(256)));
        Assert.True(TiffImage.CheckCloudOptimized(new MemoryStream(file)).IsCloudOptimized);
        using Raster<Rgb8> loaded = Raster.Load<Rgb8>(file);
        Assert.Equal(TiffReference.Bytes(source), TiffReference.Bytes(loaded));
    }

    /// <summary>A DEM of a valley, 1000 to about 1400 m, with no-data in a corner, a band and a disc.</summary>
    private static bool Hole(int x, int y) => (x < 70 && y < 90) || (y >= 200 && y < 230) || ((x - 220) * (x - 220)) + ((y - 120) * (y - 120)) < 30 * 30;

    private static float Valley(int x, int y) => 1000f + (MathF.Abs(x - 150) * 2f) + (y * 0.5f);

    /// <summary>Asserts that every overview sample is the no-data value or within the valid samples' range.</summary>
    private static void AssertNoBleeding(IReadOnlyList<Raster> pages, Func<float, bool> isNoData, float low, float high)
    {
        Assert.True(pages.Count >= 3);
        for (int p = 1; p < pages.Count; p++)
        {
            Raster page = pages[p];
            int noData = 0;
            for (int y = 0; y < page.Height; y++)
            {
                for (int x = 0; x < page.Width; x++)
                {
                    float v = Read(page, x, y);
                    if (isNoData(v))
                    {
                        noData++;
                        continue;
                    }

                    Assert.InRange(v, low, high);
                }
            }

            Assert.InRange(noData, 1, (page.Width * page.Height) - 1);
        }
    }

    private static float Read(Raster page, int x, int y) => page switch
    {
        Raster<GrayF32> f => f.Row(y)[x].L,
        _ => throw new InvalidOperationException(),
    };

    [Fact]
    public void NoDataEdgesDoNotBleedIntoTheOverviews()
    {
        using Raster<GrayF32> dem = Pattern(300, 260, (x, y) => new GrayF32(Hole(x, y) ? -9999f : Valley(x, y)));
        dem.Metadata.GeoReference = GeoReference.FromTransform(new GeoTransform(500000, 6600000, 10, -10), GeoCrs.FromEpsg(32633));
        dem.Metadata.GeoReference.NoData = -9999;
        byte[] file = Save(dem, new TiffWriterOptions { CloudOptimized = true, TileSize = 64, Compression = TiffCompression.Lzw, Predictor = TiffPredictor.FloatingPoint });
        Assert.True(TiffImage.CheckCloudOptimized(new MemoryStream(file)).IsCloudOptimized);
        using RasterList pages = Raster.LoadAll(file, options: new TiffReaderOptions { IncludeReducedPages = true });
        Assert.Equal(TiffReference.Bytes(dem), TiffReference.Bytes(pages[0]));
        AssertNoBleeding(pages, v => v == -9999f, 1000f, 1000f + 300f + 130f);

        // Deep inside the corner hole the overview is no data; next to its edge it is the valley, not pulled toward -9999.
        Raster<GrayF32> half = (Raster<GrayF32>)pages[1];
        Assert.Equal(-9999f, half.Row(10)[10].L);
        Assert.InRange(half.Row(10)[36].L, Valley(72, 20) - 4, Valley(72, 20) + 4);
        Assert.InRange(half.Row(46)[10].L, Valley(20, 92) - 4, Valley(20, 92) + 4);

        // Away from every hole the weighing is the plain one: the overview matches a save without no-data.
        dem.Metadata.GeoReference.NoData = null;
        using RasterList plain = Raster.LoadAll(Save(dem, Cog), options: new TiffReaderOptions { IncludeReducedPages = true });
        Assert.Equal(((Raster<GrayF32>)plain[1]).Row(64)[60].L, half.Row(64)[60].L, 0.01f);
    }

    [Fact]
    public void AnOverviewPixelOverNoDataOnlyIsNoData()
    {
        // A 2 × 2 hole at (40, 30) in a smooth surface: the overview pixel over it is no data, as GDAL makes it, though the cubic
        // filter reaches valid samples around it; its neighbours, whose footprints hold valid samples, are values.
        using Raster<GrayF32> dem = Pattern(128, 96, (x, y) => new GrayF32(x is 40 or 41 && y is 30 or 31 ? -9999f : 500f + x + y));
        dem.Metadata.GeoReference = GeoReference.FromTransform(new GeoTransform(500000, 6600000, 10, -10), GeoCrs.FromEpsg(32633));
        dem.Metadata.GeoReference.NoData = -9999;
        byte[] file = Save(dem, Cog);
        using RasterList pages = Raster.LoadAll(file, options: new TiffReaderOptions { IncludeReducedPages = true });
        Raster<GrayF32> half = (Raster<GrayF32>)pages[1];
        Assert.Equal(-9999f, half.Row(15)[20].L);
        Assert.InRange(half.Row(15)[21].L, 500f + 42 + 30 - 2, 500f + 43 + 31 + 2);
        Assert.InRange(half.Row(16)[20].L, 500f + 40 + 32 - 2, 500f + 41 + 33 + 2);
    }

    [Fact]
    public void IntegerNoDataStaysNoData()
    {
        using Raster<Gray16> dem = Pattern(300, 260, (x, y) => new Gray16(Hole(x, y) ? (ushort)0 : (ushort)Valley(x, y)));
        dem.Metadata.GeoReference = GeoReference.FromTransform(new GeoTransform(0, 0, 1, -1), GeoCrs.FromEpsg(4326));
        dem.Metadata.GeoReference.NoData = 0;
        byte[] file = Save(dem, new TiffWriterOptions { CloudOptimized = true, TileSize = 64, Compression = TiffCompression.Deflate });
        using RasterList pages = Raster.LoadAll<GrayF32>(file, options: new TiffReaderOptions { IncludeReducedPages = true });
        AssertNoBleeding(pages, v => v == 0, 1000f / 65535, 1430f / 65535);

        // Signed bands, as WriteBands stores them, with the most negative value as no-data.
        Raster<GrayF32>[] bands = [.. Enumerable.Range(0, 2).Select(b => Pattern(300, 260, (x, y) => new GrayF32(Hole(x + b, y) ? short.MinValue : Valley(x, y) - 1200)))];
        try
        {
            bands[0].Metadata.GeoReference = dem.Metadata.GeoReference.Copy();
            bands[0].Metadata.GeoReference!.NoData = short.MinValue;
            using MemoryStream stream = new();
            TiffImage.WriteBands(stream, bands, TiffBandType.Int16, new TiffWriterOptions { CloudOptimized = true, TileSize = 64 });
            Assert.True(TiffImage.CheckCloudOptimized(new MemoryStream(stream.ToArray())).IsCloudOptimized);
            for (int b = 0; b < 2; b++)
            {
                Raster<GrayF32>[] levels = [.. Enumerable.Range(0, 3).Select(level =>
                    TiffImage.ReadBand(new MemoryStream(stream.ToArray()), b, new TiffReaderOptions { IncludeReducedPages = true, Directory = (level, -1) }))];
                try
                {
                    AssertNoBleeding(levels, v => v == short.MinValue, -200f, 230f);
                }
                finally
                {
                    Array.ForEach(levels, l => l.Dispose());
                }
            }
        }
        finally
        {
            foreach (Raster<GrayF32> band in bands)
            {
                band.Dispose();
            }
        }
    }

    [Fact]
    public void AllNoDataTilesStayNoData()
    {
        using Raster<GrayF32> dem = Pattern(260, 200, (x, y) => new GrayF32(x < 130 ? -32767f : 5f + (x * 0.01f)));
        dem.Metadata.GeoReference = GeoReference.FromTransform(new GeoTransform(0, 0, 1, -1), GeoCrs.FromEpsg(4326));
        dem.Metadata.GeoReference.NoData = -32767;
        using RasterList pages = Raster.LoadAll(Save(dem, Cog), options: new TiffReaderOptions { IncludeReducedPages = true });
        Raster<GrayF32> half = (Raster<GrayF32>)pages[1];
        for (int y = 0; y < half.Height; y++)
        {
            Assert.All(half.Row(y)[..64].ToArray(), p => Assert.Equal(-32767f, p.L));
            Assert.All(half.Row(y)[66..].ToArray(), p => Assert.InRange(p.L, 6.3f, 7.6f));
        }

        using Raster<GrayF32> empty = Pattern(200, 150, (_, _) => new GrayF32(-32767f));
        empty.Metadata.GeoReference = dem.Metadata.GeoReference.Copy();
        using RasterList none = Raster.LoadAll(Save(empty, Cog), options: new TiffReaderOptions { IncludeReducedPages = true });
        Assert.All(none.Skip(1), p => Assert.All(TiffReference.Bytes(p).Chunk(4), b => Assert.Equal(-32767f, BitConverter.ToSingle(b))));
    }

    [Fact]
    public void NaNNoDataIsLeftOut()
    {
        using Raster<GrayF32> dem = Pattern(300, 260, (x, y) => new GrayF32(Hole(x, y) ? float.NaN : Valley(x, y)));
        dem.Metadata.GeoReference = GeoReference.FromTransform(new GeoTransform(0, 0, 1, -1), GeoCrs.FromEpsg(4326));
        dem.Metadata.GeoReference.NoData = double.NaN;
        byte[] file = Save(dem, Cog);
        using RasterList pages = Raster.LoadAll(file, options: new TiffReaderOptions { IncludeReducedPages = true });
        Assert.True(double.IsNaN(pages[0].Metadata.GeoReference!.NoData!.Value));
        AssertNoBleeding(pages, float.IsNaN, 1000f, 1000f + 300f + 130f);

        // NaN does not spread: next to the corner hole the overview is the valley.
        Raster<GrayF32> half = (Raster<GrayF32>)pages[1];
        Assert.True(float.IsNaN(half.Row(10)[10].L));
        Assert.InRange(half.Row(10)[36].L, Valley(72, 20) - 4, Valley(72, 20) + 4);
    }

    [Fact]
    public void AlphaStillWeighsTheColorsWithNoData()
    {
        using Raster<Rgba8> source = Pattern(200, 150, (x, y) => x < 100 ? new Rgba8(0, 0, 0, 255) : new Rgba8(200, 100, 50, (byte)(y < 75 ? 255 : 0)));
        source.Metadata.GeoReference = GeoReference.FromTransform(new GeoTransform(0, 0, 1, -1), GeoCrs.FromEpsg(4326));
        source.Metadata.GeoReference.NoData = 0;
        using RasterList pages = Raster.LoadAll<Rgba8>(Save(source, Cog), options: new TiffReaderOptions { IncludeReducedPages = true });
        Raster<Rgba8> half = (Raster<Rgba8>)pages[1];
        Assert.Equal(new Rgba8(0, 0, 0, 255), half.Row(10)[10]);
        Assert.Equal(new Rgba8(200, 100, 50, 255), half.Row(10)[80]);

        // At the edge the black no-data colors weigh nothing, while alpha, never no-data, is weighed as before.
        Assert.Equal(new Rgba8(200, 100, 50, 255), half.Row(10)[50]);
        Assert.Equal(0, half.Row(60)[80].A);
    }

    [Fact]
    public void SpilledTilesWriteTheSameFile()
    {
        string folder = Directory.CreateTempSubdirectory("egami-cog-spill").FullName;
        try
        {
            using Raster<Rgb8> source = Rgb(300, 200);
            byte[] memory = Save(source, Cog);
            byte[] spilled = Save(source, new TiffWriterOptions { CloudOptimized = true, TileSize = 64, SpillBytes = 1000, SpillDirectory = folder });
            Assert.Equal(memory, spilled);
            Assert.Empty(Directory.GetFiles(folder));

            using MemoryStream forward = new();
            source.Save(new ForwardOnly(forward), TiffFormat.Info, new TiffWriterOptions { CloudOptimized = true, TileSize = 64, SpillBytes = 0, SpillDirectory = folder, ParallelCompression = true });
            Assert.Equal(memory, forward.ToArray());
            Assert.Empty(Directory.GetFiles(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task TheSpillFileGoesWhenASaveFailsOrIsLeft()
    {
        string folder = Directory.CreateTempSubdirectory("egami-cog-spill").FullName;
        try
        {
            using Raster<Rgb8> source = Rgb(300, 200);
            TiffWriterOptions options = new TiffWriterOptions { CloudOptimized = true, TileSize = 64, SpillBytes = 1000, SpillDirectory = folder };
            Assert.Throws<IOException>(() => source.Save(new Failing(), TiffFormat.Info, options));
            Assert.Empty(Directory.GetFiles(folder));

            using (RasterEncoder<Rgb8> encoder = RasterEncoder.Create<Rgb8>(new MemoryStream(), TiffFormat.Info, 300, 200, options))
            {
                encoder.WriteRows(source, 200 - 1);
                Assert.Single(Directory.GetFiles(folder));
            }

            Assert.Empty(Directory.GetFiles(folder));

            using CancellationTokenSource cancel = new();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => source.SaveAsync(new CancelOnWrite(cancel), TiffFormat.Info, options, cancel.Token));
            Assert.Empty(Directory.GetFiles(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>A stream whose writes fail.</summary>
    private sealed class Failing : MemoryStream
    {
        public override void Write(ReadOnlySpan<byte> buffer) => throw new IOException("full");

        public override void Write(byte[] buffer, int offset, int count) => throw new IOException("full");
    }

    /// <summary>A stream that cancels its save at the first write, once every tile is held.</summary>
    private sealed class CancelOnWrite(CancellationTokenSource cancel) : MemoryStream
    {
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            cancel.Cancel();
            cancel.Token.ThrowIfCancellationRequested();
        }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Write(buffer.Span);
            return ValueTask.CompletedTask;
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Write(buffer.AsSpan(offset, count));
            return Task.CompletedTask;
        }
    }

    /// <summary>A seekable stream over bytes that counts the bytes read from it.</summary>
    private sealed class CountingStream(byte[] data) : Stream
    {
        private readonly MemoryStream _inner = new(data, writable: false);

        public long BytesRead { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => true;

        public override bool CanWrite => false;

        public override long Length => _inner.Length;

        public override long Position { get => _inner.Position; set => _inner.Position = value; }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            int n = _inner.Read(buffer);
            BytesRead += n;
            return n;
        }

        public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>A stream that cannot seek.</summary>
    private sealed class ForwardOnly(Stream inner) : Stream
    {
        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush() => inner.Flush();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);

        public override void Write(ReadOnlySpan<byte> buffer) => inner.Write(buffer);
    }

    /// <summary>The main chain of a little-endian TIFF or BigTIFF, read plainly: each IFD's offset and its entries.</summary>
    private sealed record TiffFileView(List<IfdView> Ifds)
    {
        public static TiffFileView Read(byte[] file)
        {
            bool big = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(2)) == 43;
            long next = big ? (long)BinaryPrimitives.ReadUInt64LittleEndian(file.AsSpan(8)) : BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(4));
            List<IfdView> ifds = [];
            while (next != 0)
            {
                int at = (int)next;
                long count = big ? (long)BinaryPrimitives.ReadUInt64LittleEndian(file.AsSpan(at)) : BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(at));
                int entry = big ? 20 : 12;
                int first = at + (big ? 8 : 2);
                Dictionary<int, ulong[]> tags = [];
                for (int i = 0; i < count; i++)
                {
                    ReadOnlySpan<byte> e = file.AsSpan(first + (i * entry), entry);
                    int tag = BinaryPrimitives.ReadUInt16LittleEndian(e);
                    int type = BinaryPrimitives.ReadUInt16LittleEndian(e[2..]);
                    long n = big ? (long)BinaryPrimitives.ReadUInt64LittleEndian(e[4..]) : BinaryPrimitives.ReadUInt32LittleEndian(e[4..]);
                    int size = type switch { 1 or 2 or 6 or 7 => 1, 3 or 8 => 2, 4 or 9 or 11 or 13 => 4, _ => 8 };
                    ReadOnlySpan<byte> field = e.Slice(big ? 12 : 8, big ? 8 : 4);
                    ReadOnlySpan<byte> values = n * size <= field.Length ? field
                        : file.AsSpan((int)(big ? (long)BinaryPrimitives.ReadUInt64LittleEndian(field) : BinaryPrimitives.ReadUInt32LittleEndian(field)), (int)(n * size));
                    ulong[] numbers = new ulong[type is 3 or 4 or 16 or 1 ? n : 0];
                    for (int k = 0; k < numbers.Length; k++)
                    {
                        numbers[k] = size switch
                        {
                            1 => values[k],
                            2 => BinaryPrimitives.ReadUInt16LittleEndian(values[(k * 2)..]),
                            4 => BinaryPrimitives.ReadUInt32LittleEndian(values[(k * 4)..]),
                            _ => BinaryPrimitives.ReadUInt64LittleEndian(values[(k * 8)..]),
                        };
                    }

                    tags[tag] = numbers;
                }

                ifds.Add(new IfdView(at, tags));
                int nextAt = first + (int)(count * entry);
                next = big ? (long)BinaryPrimitives.ReadUInt64LittleEndian(file.AsSpan(nextAt)) : BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(nextAt));
            }

            return new TiffFileView(ifds);
        }
    }

    private sealed record IfdView(long Offset, Dictionary<int, ulong[]> Tags)
    {
        public ulong Value(int tag) => Tags[tag][0];

        public ulong Value(int tag, ulong fallback) => Tags.TryGetValue(tag, out ulong[]? v) ? v[0] : fallback;

        public ulong[] Values(int tag) => Tags[tag];
    }

    [Fact]
    public void OverviewsAreRoundedDownAsGdalSizesThem()
    {
        // GDAL's COG driver halves 1537 × 1029 to 768 × 514 and 384 × 257: rounded down at each level.
        Assert.Equal([(768, 514), (384, 257)], TiffCog.Overviews(1537, 1029, 512, null));
        Assert.Equal([(1023, 769), (511, 384), (255, 192)], TiffCog.Overviews(2047, 1539, 256, null));
        Assert.Equal([(1, 1)], TiffCog.Overviews(3, 1, 1, null));
    }

    [Theory]
    [InlineData(150, 100)]
    [InlineData(75, 50)]
    [InlineData(37, 25)]
    public void AReducedLoadOfOddSizesReadsTheRoundedDownOverview(int width, int height)
    {
        // 301 × 203 has overviews of 150 × 101, 75 × 50 and 37 × 25, a pixel short of the ceil(size / 2^k) a reduced decode
        // gives: their last column and row repeat.
        using Raster<Rgb8> source = Rgb(301, 203);
        byte[] file = Save(source, Cog);
        using RasterList pages = Raster.LoadAll<Rgb8>(file, options: new TiffReaderOptions { IncludeReducedPages = true });
        Raster<Rgb8> level = (Raster<Rgb8>)pages.First(p => p.Width == width);
        int k = 301 / width >= 8 ? 8 : 301 / width >= 4 ? 4 : 2;

        // The pixels are the overview's (a box average of the full image would differ from its cubic filter).
        using Raster<Rgb8> reduced = Raster.Load<Rgb8>(file, options: new ReaderOptions { MinimumSize = new Size(width, height) });
        Assert.Equal(((301 + k - 1) / k, (203 + k - 1) / k), (reduced.Width, reduced.Height));
        for (int y = 0; y < reduced.Height; y++)
        {
            ReadOnlySpan<Rgb8> expected = level.Row(Math.Min(y, level.Height - 1));
            for (int x = 0; x < reduced.Width; x++)
            {
                Assert.Equal(expected[Math.Min(x, level.Width - 1)], reduced.Row(y)[x]);
            }
        }
    }

    [Theory]
    [InlineData(40, 30, 200, 150)]
    [InlineData(101, 103, 200, 100)]
    [InlineData(0, 0, 301, 203)]
    public void ARegionOfAReducedLoadMatchesTheWholeReducedLoad(int x, int y, int width, int height)
    {
        using Raster<Rgb8> source = Rgb(301, 203);
        byte[] file = Save(source, Cog);
        using Raster<Rgb8> whole = Raster.Load<Rgb8>(file, options: new ReaderOptions { MinimumSize = new Size(150, 100) });
        using Raster<Rgb8> part = Raster.Load<Rgb8>(file, options: new ReaderOptions { MinimumSize = new Size(width / 2, height / 2), Region = new Rect(x, y, width, height) });
        int x0 = x / 2, y0 = y / 2;
        Assert.Equal(((x + width + 1) / 2 - x0, (y + height + 1) / 2 - y0), (part.Width, part.Height));
        for (int r = 0; r < part.Height; r++)
        {
            Assert.True(part.Row(r).SequenceEqual(whole.Row(y0 + r).Slice(x0, part.Width)));
        }
    }

    [Fact]
    public void NearestOverviewsTakeTheTopLeftPixelAsGdalDoes()
    {
        using Raster<Rgb8> source = Rgb(256, 192);
        byte[] file = Save(source, new TiffWriterOptions { CloudOptimized = true, TileSize = 64, OverviewFilter = ResampleFilter.Nearest });
        using RasterList pages = Raster.LoadAll<Rgb8>(file, options: new TiffReaderOptions { IncludeReducedPages = true });
        Raster<Rgb8> half = (Raster<Rgb8>)pages[1];
        Raster<Rgb8> quarter = (Raster<Rgb8>)pages[2];
        for (int y = 0; y < half.Height; y++)
        {
            for (int x = 0; x < half.Width; x++)
            {
                Assert.Equal(source.Row(2 * y)[2 * x], half.Row(y)[x]);
            }
        }

        Assert.Equal(source.Row(4 * 7)[4 * 9], quarter.Row(7)[9]);

        // At an odd size the pixel under each centre, the lower one at a tie: 301 to 150 maps pixel 149 to floor(299.5 × 301 / 300 − 0.5).
        using Raster<Rgb8> odd = Rgb(301, 64);
        byte[] oddFile = Save(odd, new TiffWriterOptions { CloudOptimized = true, TileSize = 64, OverviewFilter = ResampleFilter.Nearest });
        using RasterList oddPages = Raster.LoadAll<Rgb8>(oddFile, options: new TiffReaderOptions { IncludeReducedPages = true });
        Assert.Equal(odd.Row(0)[299], ((Raster<Rgb8>)oddPages[1]).Row(0)[149]);
        Assert.Equal(odd.Row(0)[151], ((Raster<Rgb8>)oddPages[1]).Row(0)[75]);
    }

    [Fact]
    public void BoxOverviewsAtOddSizesWeighTheAreaEachPixelCovers()
    {
        // 301 to 150 across: pixel i covers source [i × 301 / 150, (i + 1) × 301 / 150), its edge pixels by the share inside it.
        using Raster<Gray16> source = Pattern(301, 64, (x, y) => new Gray16((ushort)((x * 211) + (y * 7))));
        byte[] file = Save(source, new TiffWriterOptions { CloudOptimized = true, TileSize = 64, OverviewFilter = ResampleFilter.Box });
        using RasterList pages = Raster.LoadAll<Gray16>(file, options: new TiffReaderOptions { IncludeReducedPages = true });
        Raster<Gray16> half = (Raster<Gray16>)pages[1];
        Assert.Equal(150, half.Width);
        for (int x = 0; x < half.Width; x++)
        {
            double start = x * 301.0 / 150, end = (x + 1) * 301.0 / 150, sum = 0;
            for (int j = (int)start; j < Math.Min(301, (int)Math.Ceiling(end)); j++)
            {
                double share = Math.Min(end, j + 1) - Math.Max(start, j);
                sum += share * ((source.Row(10)[j].L + source.Row(11)[j].L) / 2.0);
            }

            Assert.InRange(half.Row(5)[x].L, (sum / (end - start)) - 1, (sum / (end - start)) + 1);
        }
    }

    [Fact]
    public void EdgeTilesArePaddedWithZerosInACogAndRepeatInAPlainTiff()
    {
        // 100 × 70 in 64-pixel tiles: tile (1, 1) holds 36 × 6 pixels of the image.
        using Raster<Rgb8> source = Pattern(100, 70, (x, y) => new Rgb8(200, (byte)(x + 1), (byte)(y + 1)));
        foreach (bool cog in (ReadOnlySpan<bool>)[true, false])
        {
            byte[] file = Save(source, new TiffWriterOptions { CloudOptimized = cog, TileSize = 64, Compression = TiffCompression.None });
            TiffFileView view = TiffFileView.Read(file);
            int offset = (int)view.Ifds[0].Values(324)[3];
            ReadOnlySpan<byte> tile = file.AsSpan(offset, 64 * 64 * 3);
            ReadOnlySpan<byte> right = tile.Slice((2 * 64 * 3) + (40 * 3), 3);
            ReadOnlySpan<byte> below = tile.Slice((20 * 64 * 3) + (10 * 3), 3);
            if (cog)
            {
                Assert.Equal([0, 0, 0], right.ToArray());
                Assert.Equal([0, 0, 0], below.ToArray());
            }
            else
            {
                Assert.Equal([200, 100, 67], right.ToArray());
                Assert.Equal([200, 75, 70], below.ToArray());
            }
        }
    }
}

using Egami.Formats;
using Egami.Formats.Png;
using Egami.Formats.Tiff;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Tests.Formats.Tiff;

/// <summary>GeoTIFF read and written as OGC GeoTIFF 1.1 (OGC 19-008r4) says, with GDAL's nodata and metadata tags.</summary>
public class GeoTiffTests
{
    private const int Scale = 33550;
    private const int Tiepoint = 33922;
    private const int Matrix = 34264;
    private const int KeyDir = 34735;
    private const int DoubleParams = 34736;
    private const int AsciiParams = 34737;
    private const int GdalMetadata = 42112;
    private const int GdalNoData = 42113;

    // WGS 84 / UTM zone 33N, north up, 30 m pixels: the shape GDAL writes for a projected raster.
    private static GeoTag[] Utm() =>
    [
        GeoTag.Doubles(Scale, 30, 30, 0),
        GeoTag.Doubles(Tiepoint, 0, 0, 0, 500000, 6600000, 0),
        GeoTag.Shorts(KeyDir, GeoTiffFiles.Directory(1, 0, (1024, 0, 1, 1), (1025, 0, 1, 1), (1026, AsciiParams, 22, 0), (3072, 0, 1, 32633), (3076, 0, 1, 9001))),
        GeoTag.Ascii(AsciiParams, "WGS 84 / UTM zone 33N|"),
    ];

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void TiepointAndPixelScaleGiveATransform(bool bigEndian, bool big)
    {
        using Raster raster = Raster.Load(GeoTiffFiles.Build(Utm(), bigEndian, big));
        GeoReference geo = raster.Metadata.GeoReference!;
        Assert.Equal(new GeoTransform(500000, 6600000, 30, -30), geo.Transform);
        Assert.Equal([new GeoTiePoint(0, 0, 0, 500000, 6600000, 0)], geo.TiePoints);
        Assert.Equal(new Version(1, 0), geo.Version);
        Assert.Equal(GeoRasterSpace.PixelIsArea, geo.RasterSpace);
        GeoCrs crs = geo.Crs;
        Assert.Equal(GeoModelType.Projected, crs.ModelType);
        Assert.Equal(32633, crs.ProjectedCrs);
        Assert.Equal(9001, crs.LinearUnits);
        Assert.Equal("WGS 84 / UTM zone 33N", crs.Citation);
        Assert.Equal([1024, 1025, 1026, 3072, 3076], geo.Keys.Select(k => k.Id));

        // The typed reference is the one record: the tags are not also kept raw.
        Assert.DoesNotContain(((TiffDetails)raster.Metadata.FormatDetails!).OtherTags, t => t.Id is Scale or Tiepoint or KeyDir or AsciiParams);
    }

    [Fact]
    public void TiepointAwayFromTheCornerMovesTheOrigin()
    {
        GeoTag[] tags = [GeoTag.Doubles(Scale, 2, 4, 0), GeoTag.Doubles(Tiepoint, 10, 5, 0, 100, 200, 0)];
        using Raster raster = Raster.Load(GeoTiffFiles.Build(tags));
        Assert.Equal(new GeoTransform(80, 220, 2, -4), raster.Metadata.GeoReference!.Transform);
    }

    [Fact]
    public void ModelTransformationGivesARotatedTransform()
    {
        double[] m = [2, 0.5, 0, 1000, -0.25, -3, 0, 2000, 0, 0, 0, 0, 0, 0, 0, 1];
        using Raster raster = Raster.Load(GeoTiffFiles.Build([GeoTag.Doubles(Matrix, m)]));
        GeoTransform t = raster.Metadata.GeoReference!.Transform!.Value;
        Assert.Equal(new GeoTransform(1000, 2000, 2, -3, 0.5, -0.25), t);
        Assert.False(t.IsNorthUp);
    }

    [Fact]
    public void GeographicPointRaster()
    {
        GeoTag[] tags =
        [
            GeoTag.Doubles(Scale, 0.25, 0.25, 0),
            GeoTag.Doubles(Tiepoint, 0, 0, 0, -10, 60, 0),
            GeoTag.Shorts(KeyDir, GeoTiffFiles.Directory(1, 0, (1024, 0, 1, 2), (1025, 0, 1, 2), (2048, 0, 1, 4326), (2054, 0, 1, 9102))),
        ];
        GeoReference geo = Raster.Load(GeoTiffFiles.Build(tags)).Metadata.GeoReference!;
        Assert.Equal(GeoRasterSpace.PixelIsPoint, geo.RasterSpace);
        Assert.Equal(GeoCrs.Geographic(4326) with { AngularUnits = 9102 }, geo.Crs);
    }

    [Fact]
    public void UserDefinedKeysAndPrivateKeysAreKept()
    {
        // A user-defined transverse Mercator on a user-defined ellipsoid, with a private key holding three codes in the directory.
        ushort[] dir = GeoTiffFiles.Directory(1, 1,
            (1024, 0, 1, 1), (2048, 0, 1, 32767), (2049, AsciiParams, 8, 0), (2057, DoubleParams, 1, 0), (2059, DoubleParams, 1, 1),
            (3072, 0, 1, 32767), (3075, 0, 1, 1), (3080, DoubleParams, 1, 2), (3082, DoubleParams, 1, 3), (3092, DoubleParams, 1, 4),
            (4096, 0, 1, 5703), (60000, KeyDir, 3, 4 + (12 * 4)));
        dir = [.. dir, 7, 8, 9];
        GeoTag[] tags =
        [
            GeoTag.Doubles(Scale, 1, 1, 0),
            GeoTag.Doubles(Tiepoint, 0, 0, 0, 0, 0, 0),
            GeoTag.Shorts(KeyDir, dir),
            GeoTag.Doubles(DoubleParams, 6378137, 298.257223563, 15, 500000, 0.9996),
            GeoTag.Ascii(AsciiParams, "My datum|"),
        ];
        GeoReference geo = Raster.Load(GeoTiffFiles.Build(tags)).Metadata.GeoReference!;
        Assert.Equal(new Version(1, 1), geo.Version);
        Assert.Equal("My datum", geo.Crs.GeodeticCitation);
        Assert.Equal(32767, geo.Crs.ProjectedCrs);
        Assert.Equal(5703, geo.Crs.VerticalCrs);
        Assert.Equal(6378137, geo.Find(GeoKeyIds.EllipsoidSemiMajorAxis)!.Number);
        Assert.Equal(0.9996, geo.Find(GeoKeyIds.ProjScaleAtNatOrigin)!.Number);
        Assert.Equal(GeoKey.FromShorts(60000, 7, 8, 9), geo.Find(60000));
    }

    [Fact]
    public void GdalNoDataAndMetadataAreRead()
    {
        string xml = "<GDALMetadata>\n  <Item name=\"STATISTICS_MEAN\" sample=\"0\">12.5</Item>\n  <Item name=\"OFFSET\" sample=\"0\" role=\"offset\">-1</Item>\n"
            + "  <Item name=\"AREA\" domain=\"X\">a &amp; b</Item>\n</GDALMetadata>\n";
        GeoTag[] tags = [.. Utm(), GeoTag.Ascii(GdalNoData, "-9999"), GeoTag.Ascii(GdalMetadata, xml)];
        GeoReference geo = Raster.Load(GeoTiffFiles.Build(tags)).Metadata.GeoReference!;
        Assert.Equal(-9999, geo.NoData);
        Assert.Equal(
            [new GdalMetadataItem("STATISTICS_MEAN", "12.5", 0), new GdalMetadataItem("OFFSET", "-1", 0, "offset"), new GdalMetadataItem("AREA", "a & b", Domain: "X")],
            geo.GdalMetadata);
    }

    [Theory]
    [InlineData("nan", double.NaN)]
    [InlineData("NaN", double.NaN)]
    [InlineData(" inf", double.PositiveInfinity)]
    [InlineData("-inf", double.NegativeInfinity)]
    [InlineData("-3.4028234663852886e+38", -3.4028234663852886e+38)]
    [InlineData("0", 0)]
    public void GdalNoDataReadsSpecialValues(string text, double expected)
    {
        GeoReference geo = Raster.Load(GeoTiffFiles.Build([GeoTag.Ascii(GdalNoData, text)])).Metadata.GeoReference!;
        Assert.Equal(expected, geo.NoData);
        Assert.Null(geo.Transform);
    }

    [Fact]
    public void ProbeReadsTheReferenceWithoutPixels()
    {
        RasterInfo info = Raster.Probe(GeoTiffFiles.Build(Utm()));
        Assert.True(info.HasMetadata);
        Assert.Equal(new GeoTransform(500000, 6600000, 30, -30), info.GeoReference!.Transform);
        Assert.Null(Raster.Probe(GeoTiffFiles.Build([])).GeoReference);
    }

    [Fact]
    public void ReducedPagesTakeTheMainPageReferenceScaled()
    {
        GeoPage main = new(8, 8, Utm());
        GeoPage overview = new(4, 4, [], SubfileType: 1);
        byte[] file = GeoTiffFiles.BuildPages([main, overview]);
        using RasterList pages = Raster.LoadAll(file, options: new TiffReaderOptions { IncludeReducedPages = true });
        Assert.Equal(2, pages.Count);
        Assert.Equal(new GeoTransform(500000, 6600000, 60, -60), pages[1].Metadata.GeoReference!.Transform);
        Assert.Equal(32633, pages[1].Metadata.GeoReference!.Crs.ProjectedCrs);

        // A point raster's first overview sample is the centre of the 2×2 block it averages.
        GeoTag[] point = [.. Utm()];
        point[2] = GeoTag.Shorts(KeyDir, GeoTiffFiles.Directory(1, 0, (1024, 0, 1, 1), (1025, 0, 1, 2), (3072, 0, 1, 32633)));
        using RasterList points = Raster.LoadAll(GeoTiffFiles.BuildPages([main with { Tags = point }, overview]), options: new TiffReaderOptions { IncludeReducedPages = true });
        Assert.Equal(new GeoTransform(500015, 6599985, 60, -60), points[1].Metadata.GeoReference!.Transform);
    }

    [Fact]
    public void DamageIsAWarningLenientlyAndAnErrorStrictly()
    {
        (string Id, GeoTag[] Tags)[] cases =
        [
            ("Tiff.GeoKeysDamaged", [GeoTag.Shorts(KeyDir, 2, 1, 0, 0)]),
            ("Tiff.GeoKeysDamaged", [GeoTag.Shorts(KeyDir, 1, 1, 0, 5, 1024, 0, 1, 1)]),
            ("Tiff.GeoKeyDamaged", [GeoTag.Shorts(KeyDir, GeoTiffFiles.Directory(1, 0, (1024, 0, 1, 1), (3082, DoubleParams, 1, 9))), GeoTag.Doubles(DoubleParams, 1.0)]),
            ("Tiff.GeoKeyDamaged", [GeoTag.Shorts(KeyDir, GeoTiffFiles.Directory(1, 0, (1026, AsciiParams, 5, 0)))]),
            ("Tiff.GeoKeyDamaged", [GeoTag.Shorts(KeyDir, GeoTiffFiles.Directory(1, 0, (0, 0, 1, 1)))]),
            ("Tiff.GeoKeyRepeated", [GeoTag.Shorts(KeyDir, GeoTiffFiles.Directory(1, 0, (1024, 0, 1, 1), (1024, 0, 1, 2)))]),
            ("Tiff.GeoScaleDamaged", [GeoTag.Doubles(Scale, 1), GeoTag.Doubles(Tiepoint, 0, 0, 0, 0, 0, 0)]),
            ("Tiff.GeoTiepointMissing", [GeoTag.Doubles(Scale, 1, 1, 0)]),
            ("Tiff.GeoTiepointDamaged", [GeoTag.Doubles(Tiepoint, 0, 0, 0, 0, 0)]),
            ("Tiff.GeoTransformationDamaged", [GeoTag.Doubles(Matrix, 1, 2, 3)]),
            ("Tiff.GeoTransformInvalid", [GeoTag.Doubles(Scale, double.NaN, 1, 0), GeoTag.Doubles(Tiepoint, 0, 0, 0, 0, 0, 0)]),
            ("Tiff.GeoTagsConflict", [GeoTag.Doubles(Scale, 1, 1, 0), GeoTag.Doubles(Tiepoint, 0, 0, 0, 0, 0, 0), GeoTag.Doubles(Matrix, 1, 0, 0, 0, 0, -1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1)]),
            ("Tiff.GeoTagDamaged", [GeoTag.Ascii(Scale, "x")]),
            ("Tiff.GdalNoDataDamaged", [GeoTag.Ascii(GdalNoData, "none")]),
            ("Tiff.GdalMetadataDamaged", [GeoTag.Ascii(GdalMetadata, "<GDALMetadata><Item>")]),
        ];
        foreach ((string id, GeoTag[] tags) in cases)
        {
            byte[] file = GeoTiffFiles.Build(tags);
            using Raster raster = Raster.Load(file);
            Assert.Contains(raster.Metadata.Warnings, w => w.Id == id);
            Assert.Throws<CorruptDataException>(() => Raster.Load(file, options: new TiffReaderOptions { Recovery = RecoveryMode.Strict }).Dispose());
        }
    }

    [Fact]
    public void HugeTagsAreCappedByTheMetadataLimit()
    {
        GeoTag[] tags = [GeoTag.Doubles(Tiepoint, new double[6 * 10_000])];
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxMetadataBytes = 1000 } };
        Assert.ThrowsAny<EgamiException>(() => Raster.Load(GeoTiffFiles.Build(tags), context).Dispose());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void LoadThenSaveKeepsTheGeoTagsByteForByte(bool bigEndian, bool big)
    {
        string xml = "<GDALMetadata>\n  <Item name=\"STATISTICS_MEAN\" sample=\"0\">12.5</Item>\n</GDALMetadata>\n";
        GeoTag[] tags =
        [
            .. Utm(), GeoTag.Ascii(GdalNoData, "-3.4028234663852886e+38"), GeoTag.Ascii(GdalMetadata, xml),
        ];
        byte[] source = GeoTiffFiles.Build(tags, bigEndian, big);
        using Raster raster = Raster.Load(source);
        byte[] saved = Save(raster, new TiffWriterOptions { Layout = big ? TiffLayout.Big : TiffLayout.Classic });
        AssertSameGeoTags(source, saved);

        // A rotated transform and a GCP-only file round trip too.
        double[] m = [2, 0.5, 0, 1000, -0.25, -3, 0, 2000, 0, 0, 0, 0, 0, 0, 0, 1];
        byte[] rotated = GeoTiffFiles.Build([GeoTag.Doubles(Matrix, m), .. Utm()[2..]], bigEndian, big);
        AssertSameGeoTags(rotated, Save(Raster.Load(rotated), new TiffWriterOptions { Layout = big ? TiffLayout.Big : TiffLayout.Classic }));
        byte[] gcps = GeoTiffFiles.Build([GeoTag.Doubles(Tiepoint, 0, 0, 0, 10, 20, 0, 3, 3, 0, 13, 17, 0), .. Utm()[2..]], bigEndian, big);
        AssertSameGeoTags(gcps, Save(Raster.Load(gcps), new TiffWriterOptions { Layout = big ? TiffLayout.Big : TiffLayout.Classic }));
    }

    [Fact]
    public void UserDefinedKeysRoundTrip()
    {
        ushort[] dir = GeoTiffFiles.Directory(1, 1,
            (1024, 0, 1, 1), (2048, 0, 1, 32767), (2049, AsciiParams, 9, 0), (2057, DoubleParams, 1, 0), (3072, 0, 1, 32767),
            (3082, DoubleParams, 2, 1), (60000, KeyDir, 3, 4 + (8 * 4)), (60001, AsciiParams, 3, 9));
        GeoTag[] tags =
        [
            GeoTag.Doubles(Scale, 1, 1, 5),
            GeoTag.Doubles(Tiepoint, 0, 0, 0, 0, 0, 7),
            GeoTag.Shorts(KeyDir, [.. dir, 7, 8, 9]),
            GeoTag.Doubles(DoubleParams, 6378137, 500000, 1),
            GeoTag.Ascii(AsciiParams, "My datum|ab|"),
        ];
        byte[] source = GeoTiffFiles.Build(tags);
        AssertSameGeoTags(source, Save(Raster.Load(source), new TiffWriterOptions()));
    }

    [Fact]
    public void ANewReferenceWritesTiepointScaleAndKeys()
    {
        using Raster<Gray8> raster = Raster.Create<Gray8>(4, 4);
        raster.Metadata.GeoReference = GeoReference.FromTransform(new GeoTransform(500000, 6600000, 30, -30), GeoCrs.FromEpsg(32633));
        raster.Metadata.GeoReference.NoData = double.NaN;
        raster.Metadata.GeoReference.GdalMetadata.Add(new GdalMetadataItem("NAME", "<ø>", 0));
        byte[] file = Save(raster, new TiffWriterOptions());
        Dictionary<int, (int Type, long Count, byte[] Value)> tags = GeoTiffFiles.Tags(file);
        Assert.Equal([1, 1, 0, 3, 1024, 0, 1, 1, 1025, 0, 1, 1, 3072, 0, 1, 32633], Shorts(tags[KeyDir].Value));
        Assert.Equal([0, 0, 0, 500000, 6600000, 0], Doubles(tags[Tiepoint].Value));
        Assert.Equal([30, 30, 0], Doubles(tags[Scale].Value));
        Assert.Equal("nan\0"u8.ToArray(), tags[GdalNoData].Value);
        Assert.False(tags.ContainsKey(DoubleParams) || tags.ContainsKey(AsciiParams) || tags.ContainsKey(Matrix));

        GeoReference back = Raster.Load(file).Metadata.GeoReference!;
        Assert.Equal(raster.Metadata.GeoReference.Transform, back.Transform);
        Assert.Equal(GeoCrs.Projected(32633), back.Crs);
        Assert.True(double.IsNaN(back.NoData!.Value));
        Assert.Equal(raster.Metadata.GeoReference.GdalMetadata, back.GdalMetadata);

        // A rotated transform is a ModelTransformation; a vertical CRS needs GeoKey 1.1; text goes to the ASCII pool with '|'.
        raster.Metadata.GeoReference.Transform = new GeoTransform(1, 2, 3, -4, 0.5, 0.25);
        raster.Metadata.GeoReference.Crs = GeoCrs.Projected(32633) with { VerticalCrs = 5703, Citation = "UTM" };
        tags = GeoTiffFiles.Tags(Save(raster, new TiffWriterOptions()));
        Assert.Equal([3, 0.5, 0, 1, 0.25, -4, 0, 2, 0, 0, 0, 0, 0, 0, 0, 1], Doubles(tags[Matrix].Value));
        Assert.False(tags.ContainsKey(Scale) || tags.ContainsKey(Tiepoint));
        Assert.Equal([1, 1, 1, 5], Shorts(tags[KeyDir].Value)[..4]);
        Assert.Equal("UTM|\0"u8.ToArray(), tags[AsciiParams].Value);
    }

    [Fact]
    public void ACropKeepsTheReferenceUntilOperationsUpdateIt()
    {
        using Raster raster = Raster.Load(GeoTiffFiles.Build(Utm(), width: 8, height: 8));
        using Raster cropped = raster.Derive(x => x.Crop(new Rect(2, 2, 4, 4)), TestContext.Current.CancellationToken);
        Assert.Equal(new GeoTransform(500000, 6600000, 30, -30), cropped.Metadata.GeoReference!.Transform);
        Assert.NotNull(Raster.Load(Save(cropped, new TiffWriterOptions())).Metadata.GeoReference);
        Assert.Null(Raster.Load(Save(cropped, new TiffWriterOptions { StripMetadata = true })).Metadata.GeoReference);
    }

    [Fact]
    public void FormatsWithoutGeoReportTheLoss()
    {
        List<EgamiDiagnostic> seen = [];
        EgamiContext context = new() { Diagnostics = seen.Add };
        using Raster raster = Raster.Load(GeoTiffFiles.Build(Utm()), context);
        raster.Save(new MemoryStream(), PngFormat.Info);
        Assert.Contains("cannot hold the geo-reference", seen.Single(d => d.Id == "Save.MetadataDropped").Message, StringComparison.Ordinal);
        seen.Clear();
        raster.Save(new MemoryStream(), TiffFormat.Info);
        Assert.DoesNotContain(seen, d => d.Id == "Save.MetadataDropped");
    }

    [Fact]
    public void SettingTheCrsChangesOnlyItsKeys()
    {
        GeoReference geo = GeoReference.FromTransform(new GeoTransform(0, 0, 1, -1), GeoCrs.Projected(32767));
        geo.SetKey(GeoKey.FromShort(GeoKeyIds.ProjMethod, 1));
        geo.SetKey(GeoKey.FromDoubles(GeoKeyIds.ProjFalseEasting, 500000));
        geo.SetKey(GeoKey.FromShort(60000, 1));
        geo.Crs = geo.Crs with { Citation = "x" };
        Assert.NotNull(geo.Find(GeoKeyIds.ProjMethod));
        geo.Crs = GeoCrs.Projected(32633);
        Assert.Null(geo.Find(GeoKeyIds.ProjMethod));
        Assert.Null(geo.Find(GeoKeyIds.ProjFalseEasting));
        Assert.Null(geo.Find(GeoKeyIds.Citation));
        Assert.Equal([1024, 1025, 3072, 60000], geo.Keys.Select(k => k.Id));
        Assert.Equal(GeoModelType.Geographic, GeoCrs.FromEpsg(4326).ModelType);
        Assert.Equal(GeoModelType.Projected, GeoCrs.FromEpsg(3857).ModelType);

        GeoReference copy = geo.Copy();
        copy.Keys.Clear();
        Assert.Equal(4, geo.Keys.Count);
        Assert.Throws<ArgumentException>(() => GeoKey.FromText(1026, "a\0b"));
    }

    private static byte[] Save(Raster raster, TiffWriterOptions options)
    {
        MemoryStream stream = new();
        raster.Save(stream, TiffFormat.Info, options);
        return stream.ToArray();
    }

    private static void AssertSameGeoTags(byte[] source, byte[] saved)
    {
        Dictionary<int, (int Type, long Count, byte[] Value)> before = GeoTiffFiles.Tags(source);
        Dictionary<int, (int Type, long Count, byte[] Value)> after = GeoTiffFiles.Tags(saved);
        int[] geo = [Scale, Tiepoint, Matrix, KeyDir, DoubleParams, AsciiParams, GdalMetadata, GdalNoData];
        Assert.Equal(geo.Where(before.ContainsKey), geo.Where(after.ContainsKey));
        foreach (int tag in geo.Where(before.ContainsKey))
        {
            Assert.Equal(before[tag].Type, after[tag].Type);
            Assert.Equal(before[tag].Count, after[tag].Count);
            Assert.True(before[tag].Value.AsSpan().SequenceEqual(after[tag].Value), $"Tag {tag} changed.");
        }
    }

    private static ushort[] Shorts(byte[] le) => [.. Enumerable.Range(0, le.Length / 2).Select(i => BitConverter.ToUInt16(le, i * 2))];

    private static double[] Doubles(byte[] le) => [.. Enumerable.Range(0, le.Length / 8).Select(i => BitConverter.ToDouble(le, i * 8))];
}

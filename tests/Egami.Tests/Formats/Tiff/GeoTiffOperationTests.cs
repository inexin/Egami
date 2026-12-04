using System.Numerics;

using Egami.Formats;
using Egami.Formats.Tiff;
using Egami.Metadata;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Tests.Formats.Tiff;

/// <summary>
/// Operations keep a raster's geo-reference right (GeoTIFF stage B): every pixel's model position before an operation is the
/// model position of the pixel it became, for PixelIsArea and PixelIsPoint, north-up and rotated transforms and GCP-only files.
/// </summary>
public class GeoTiffOperationTests
{
    private const int Scale = 33550;
    private const int Tiepoint = 33922;
    private const int Matrix = 34264;
    private const int KeyDir = 34735;
    private const int Width = 8;
    private const int Height = 6;
    private const double Tolerance = 1e-9;

    public static TheoryData<string, string, bool> Cases()
    {
        TheoryData<string, string, bool> data = [];
        foreach (string op in (string[])["crop", "pad-center", "pad-bottom-right", "resize-up", "resize-down", "resize-stretch", "fit", "crop-resize",
            "flip-h", "flip-v", "rotate-90", "rotate-180", "rotate-270", "transpose", "transverse", "auto-orient-90"])
        {
            foreach (string transform in (string[])["north-up", "rotated", "gcp"])
            {
                data.Add(op, transform, false);
                data.Add(op, transform, true);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void EveryPixelKeepsItsPlaceOnTheGround(string op, string transform, bool point)
    {
        List<EgamiDiagnostic> seen = [];
        using Raster raster = Raster.Load(GeoTiffFiles.Build(Tags(transform, point), width: Width, height: Height), new EgamiContext { Diagnostics = seen.Add });
        GeoReference before = raster.Metadata.GeoReference!;
        (Action<RasterOps> build, Func<double, double, (double X, double Y)> map, int width, int height) = Operation(op);
        if (op.StartsWith("auto-orient", StringComparison.Ordinal) || op is "transpose" or "transverse")
        {
            raster.Metadata.Exif = new ExifData { Orientation = op switch { "transpose" => ImageOrientation.Transpose, "transverse" => ImageOrientation.Transverse, _ => ImageOrientation.Rotate90 } };
        }

        using Raster after = raster.Derive(build, TestContext.Current.CancellationToken);
        Assert.Equal((width, height), (after.Width, after.Height));
        Assert.DoesNotContain(seen, d => d.Id == "Operation.GeoReferenceDropped");
        GeoReference moved = after.Metadata.GeoReference!;
        AssertMoved(before, moved, map);

        // The source raster's reference is untouched, and the moved one survives a save and load through TIFF.
        Assert.Equal(before.Transform, raster.Metadata.GeoReference!.Transform);
        using Raster loaded = Raster.Load(Save(after));
        AssertSame(moved, loaded.Metadata.GeoReference!);
        if (moved.Transform is GeoTransform t && !(t.IsNorthUp && t.PixelWidth > 0 && t.PixelHeight < 0))
        {
            // A turned or mirrored image is no longer north-up, so the file says so with a matrix.
            Assert.True(GeoTiffFiles.Tags(Save(after)).ContainsKey(Matrix));
        }
    }

    [Theory]
    [InlineData("rotate-30")]
    [InlineData("skew")]
    [InlineData("quad")]
    [InlineData("transform-rotate")]
    [InlineData("warp")]
    [InlineData("offset")]
    [InlineData("tile")]
    [InlineData("custom-size")]
    public void StepsTheTransformCannotFollowDropIt(string op)
    {
        List<EgamiDiagnostic> seen = [];
        using Raster raster = Raster.Load(GeoTiffFiles.Build(Tags("north-up", point: false), width: Width, height: Height), new EgamiContext { Diagnostics = seen.Add });
        using Raster after = raster.Derive(Dropping(op), TestContext.Current.CancellationToken);
        Assert.Null(after.Metadata.GeoReference);
        Assert.Equal(DiagnosticLevel.Warning, seen.Single(d => d.Id == "Operation.GeoReferenceDropped").Level);
        Assert.NotNull(raster.Metadata.GeoReference);
        Assert.False(GeoTiffFiles.Tags(Save(after)).ContainsKey(KeyDir));
    }

    [Fact]
    public void ApplyDropsItInPlaceToo()
    {
        List<EgamiDiagnostic> seen = [];
        using Raster raster = Raster.Load(GeoTiffFiles.Build(Tags("north-up", point: false), width: Width, height: Height), new EgamiContext { Diagnostics = seen.Add });
        raster.Apply(x => x.Rotate(10), TestContext.Current.CancellationToken);
        Assert.Null(raster.Metadata.GeoReference);
        Assert.Single(seen, d => d.Id == "Operation.GeoReferenceDropped");
    }

    [Fact]
    public void PixelValueStepsKeepItUnchanged()
    {
        byte[] file = GeoTiffFiles.Build(Tags("north-up", point: false), width: Width, height: Height);
        List<EgamiDiagnostic> seen = [];
        using Raster raster = Raster.Load(file, new EgamiContext { Diagnostics = seen.Add });
        using Raster after = raster.Derive(x => x.Brightness(0.2f).Blur(1).Invert().Crop(0, 0, Width, Height), TestContext.Current.CancellationToken);
        Assert.Equal(raster.Metadata.GeoReference!.Transform, after.Metadata.GeoReference!.Transform);
        Assert.Equal(raster.Metadata.GeoReference.TiePoints, after.Metadata.GeoReference.TiePoints);
        Assert.DoesNotContain(seen, d => d.Id == "Operation.GeoReferenceDropped");

        // Unmoved, the reference writes the tags it was read from.
        byte[] saved = Save(after);
        foreach (int tag in (int[])[Scale, Tiepoint, KeyDir])
        {
            Assert.Equal(GeoTiffFiles.Tags(file)[tag].Value, GeoTiffFiles.Tags(saved)[tag].Value);
        }
    }

    [Fact]
    public void ACropSavedAndLoadedLandsWhereItWas()
    {
        using Raster raster = Raster.Load(GeoTiffFiles.Build(Tags("north-up", point: false), width: Width, height: Height));
        using Raster cropped = raster.Derive(x => x.Crop(new Rect(3, 2, 4, 3)), TestContext.Current.CancellationToken);
        using Raster loaded = Raster.Load(Save(cropped));
        GeoReference geo = loaded.Metadata.GeoReference!;

        // 30 m pixels from (500000, 6600000): the crop's corner is 3 columns east and 2 rows south.
        Assert.Equal(new GeoTransform(500090, 6599940, 30, -30), geo.Transform);
        Assert.Equal([new GeoTiePoint(0, 0, 0, 500090, 6599940, 0)], geo.TiePoints);
        Dictionary<int, (int Type, long Count, byte[] Value)> tags = GeoTiffFiles.Tags(Save(cropped));
        Assert.True(tags.ContainsKey(Scale));
        Assert.False(tags.ContainsKey(Matrix));
        Assert.Equal(Pixel(raster, 3, 2), Pixel(loaded, 0, 0));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARegionLoadMatchesACrop(bool point)
    {
        byte[] file = GeoTiffFiles.Build(Tags("rotated", point), width: Width, height: Height);
        using Raster whole = Raster.Load(file);
        using Raster region = Raster.Load(file, options: new ReaderOptions { Region = new Rect(2, 1, 5, 4) });
        AssertMoved(whole.Metadata.GeoReference!, region.Metadata.GeoReference!, (x, y) => (x - 2, y - 1));
        using RasterDecoder decoder = RasterDecoder.Open(new MemoryStream(file), options: new ReaderOptions { Region = new Rect(2, 1, 5, 4) });
        AssertMoved(whole.Metadata.GeoReference!, decoder.Metadata.GeoReference!, (x, y) => (x - 2, y - 1));
    }

    [Theory]
    [InlineData(false, 8, 6)]
    [InlineData(true, 8, 6)]
    [InlineData(false, 9, 7)]
    [InlineData(true, 9, 7)]
    public void AReducedLoadMatchesAResize(bool point, int width, int height)
    {
        // MinimumSize 4×3 averages 2×2 blocks; a 9×7 image's last column and row are blocks of one pixel, on the same grid.
        byte[] file = GeoTiffFiles.Build(Tags("north-up", point), width: width, height: height);
        using Raster whole = Raster.Load(file);
        using Raster reduced = Raster.Load(file, options: new ReaderOptions { MinimumSize = new Size(4, 3) });
        Assert.Equal(((width + 1) / 2, (height + 1) / 2), (reduced.Width, reduced.Height));
        AssertMoved(whole.Metadata.GeoReference!, reduced.Metadata.GeoReference!, (x, y) => (((x + 0.5) / 2) - 0.5, ((y + 0.5) / 2) - 0.5));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APyramidLoadMatchesAResize(bool point)
    {
        GeoPage main = new(Width, Height, Tags("rotated", point));
        GeoPage overview = new(Width / 2, Height / 2, [], SubfileType: 1);
        byte[] file = GeoTiffFiles.BuildPages([main, overview]);
        using Raster whole = Raster.Load(file);
        using Raster reduced = Raster.Load(file, options: new ReaderOptions { MinimumSize = new Size(3, 2), Region = new Rect(2, 2, 6, 4) });
        Assert.Equal((3, 2), (reduced.Width, reduced.Height));
        AssertMoved(whole.Metadata.GeoReference!, reduced.Metadata.GeoReference!, (x, y) => (((x + 0.5 - 2) / 2) - 0.5, ((y + 0.5 - 2) / 2) - 0.5));
    }

    [Fact]
    public void EachPageKeepsItsOwn()
    {
        GeoTag[] other = [GeoTag.Doubles(Scale, 2, 2, 0), GeoTag.Doubles(Tiepoint, 0, 0, 0, 10, 20, 0)];
        byte[] file = GeoTiffFiles.BuildPages([new GeoPage(Width, Height, Tags("north-up", point: false)), new GeoPage(Width, Height, other)]);
        using RasterList pages = Raster.LoadAll(file);
        GeoReference[] before = [.. pages.Select(p => p.Metadata.GeoReference!)];
        Assert.NotEqual(before[0].Transform, before[1].Transform);
        for (int i = 0; i < pages.Count; i++)
        {
            pages[i].Apply(x => x.Crop(1, 2, 3, 3).FlipHorizontal(), TestContext.Current.CancellationToken);
            AssertMoved(before[i], pages[i].Metadata.GeoReference!, (x, y) => (2 - (x - 1), y - 2));
        }
    }

    [Fact]
    public void AMirroredNorthUpTransformIsWrittenAsAMatrix()
    {
        using Raster raster = Raster.Load(GeoTiffFiles.Build(Tags("north-up", point: false), width: Width, height: Height));
        using Raster flipped = raster.Derive(x => x.FlipHorizontal(), TestContext.Current.CancellationToken);
        Assert.Equal(new GeoTransform(500000 + (30 * Width), 6600000, -30, -30), flipped.Metadata.GeoReference!.Transform);
        Dictionary<int, (int Type, long Count, byte[] Value)> tags = GeoTiffFiles.Tags(Save(flipped));
        Assert.True(tags.ContainsKey(Matrix));
        Assert.False(tags.ContainsKey(Scale));
        Assert.False(tags.ContainsKey(Tiepoint));
    }

    private static (Action<RasterOps> Build, Func<double, double, (double X, double Y)> Map, int Width, int Height) Operation(string op) => op switch
    {
        "crop" => (x => x.Crop(2, 1, 4, 3), (x, y) => (x - 2, y - 1), 4, 3),
        "pad-center" => (x => x.Pad(12, 10), (x, y) => (x + 2, y + 2), 12, 10),
        "pad-bottom-right" => (x => x.Pad(11, 9, anchor: Anchor.BottomRight), (x, y) => (x + 3, y + 3), 11, 9),
        "resize-up" => (x => x.Resize(16, 12), (x, y) => Scaled(x, y, 2, 2), 16, 12),
        "resize-down" => (x => x.Resize(4, 3), (x, y) => Scaled(x, y, 0.5, 0.5), 4, 3),
        "resize-stretch" => (x => x.Resize(5, 9), (x, y) => Scaled(x, y, 5.0 / Width, 9.0 / Height), 5, 9),
        "fit" => (x => x.Fit(4, 4), (x, y) => Scaled(x, y, 0.5, 0.5), 4, 3),
        "crop-resize" => (x => x.Crop(2, 0, 6, 6).Resize(3, 3), (x, y) => Scaled(x - 2, y, 0.5, 0.5), 3, 3),
        "flip-h" => (x => x.FlipHorizontal(), (x, y) => (Width - 1 - x, y), Width, Height),
        "flip-v" => (x => x.FlipVertical(), (x, y) => (x, Height - 1 - y), Width, Height),
        "rotate-90" => (x => x.Rotate(90), (x, y) => (Height - 1 - y, x), Height, Width),
        "rotate-180" => (x => x.Rotate(180), (x, y) => (Width - 1 - x, Height - 1 - y), Width, Height),
        "rotate-270" => (x => x.Rotate(270), (x, y) => (y, Width - 1 - x), Height, Width),
        "transpose" => (x => x.AutoOrient(), (x, y) => (y, x), Height, Width),
        "transverse" => (x => x.AutoOrient(), (x, y) => (Height - 1 - y, Width - 1 - x), Height, Width),
        "auto-orient-90" => (x => x.AutoOrient(), (x, y) => (Height - 1 - y, x), Height, Width),
        _ => throw new ArgumentOutOfRangeException(nameof(op)),
    };

    private static Action<RasterOps> Dropping(string op) => op switch
    {
        "rotate-30" => x => x.Rotate(30),
        "skew" => x => x.Skew(10, 0),
        "quad" => x => x.QuadDistort(new Vector2(0, 0), new Vector2(8, 1), new Vector2(7, 6), new Vector2(1, 5)),
        "transform-rotate" => x => x.Transform(Matrix3x2.CreateRotation(0.3f)),
        "warp" => x => x.Warp(Warps.Barrel(0.1, 0, 0)),
        "offset" => x => x.Offset(1, 2),
        "tile" => x => x.Tile(16, 12),
        "custom-size" => x => x.Add(new Doubler()),
        _ => throw new ArgumentOutOfRangeException(nameof(op)),
    };

    // A resize by (fx, fy) keeps the image's outer edges: a pixel centre at index x lands at (x + 0.5) · fx - 0.5.
    private static (double X, double Y) Scaled(double x, double y, double fx, double fy) => (((x + 0.5) * fx) - 0.5, ((y + 0.5) * fy) - 0.5);

    private static GeoTag[] Tags(string transform, bool point)
    {
        ushort space = (ushort)(point ? 2 : 1);
        GeoTag keys = GeoTag.Shorts(KeyDir, GeoTiffFiles.Directory(1, 0, (1024, 0, 1, 1), (1025, 0, 1, space), (3072, 0, 1, 32633)));
        return transform switch
        {
            "north-up" => [GeoTag.Doubles(Scale, 30, 30, 0), GeoTag.Doubles(Tiepoint, 0, 0, 0, 500000, 6600000, 0), keys],
            "rotated" => [GeoTag.Doubles(Matrix, 25.5, 7.25, 0, 431250.5, -6.5, -24.75, 0, 7012345.25, 0, 0, 0, 0, 0, 0, 0, 1), keys],
            "gcp" => [GeoTag.Doubles(Tiepoint, 0, 0, 0, 1000, 2000, 0, 7.5, 0.5, 0, 1300, 2010, 0, 3.25, 5.75, 0, 1120, 1770, 5), keys],
            _ => throw new ArgumentOutOfRangeException(nameof(transform)),
        };
    }

    /// <summary>
    /// Asserts that a pixel at index position (x, y) before has the model position of <paramref name="map"/>(x, y) after, at pixel
    /// centres and corners across the image; or, for GCPs, that each tie point moved to where its raster position went.
    /// </summary>
    private static void AssertMoved(GeoReference before, GeoReference after, Func<double, double, (double X, double Y)> map)
    {
        double h = before.RasterSpace == GeoRasterSpace.PixelIsPoint ? 0 : 0.5;
        Assert.Equal(before.RasterSpace, after.RasterSpace);
        Assert.Equal(before.Keys, after.Keys);
        if (before.Transform is GeoTransform t)
        {
            GeoTransform moved = after.Transform!.Value;
            foreach ((double x, double y) in ((double, double)[])[(0, 0), (Width - 1, 0), (0, Height - 1), (3, 2), (-0.5, -0.5), (Width - 0.5, Height - 0.5)])
            {
                (double mx, double my) = t.Map(x + h, y + h);
                (double u, double v) = map(x, y);
                (double nx, double ny) = moved.Map(u + h, v + h);
                Assert.Equal(mx, nx, Tolerance);
                Assert.Equal(my, ny, Tolerance);
            }

            return;
        }

        Assert.Null(after.Transform);
        Assert.Equal(before.TiePoints.Count, after.TiePoints.Count);
        for (int i = 0; i < before.TiePoints.Count; i++)
        {
            GeoTiePoint p = before.TiePoints[i], q = after.TiePoints[i];
            (double u, double v) = map(p.I - h, p.J - h);
            Assert.Equal(u + h, q.I, Tolerance);
            Assert.Equal(v + h, q.J, Tolerance);
            Assert.Equal((p.K, p.X, p.Y, p.Z), (q.K, q.X, q.Y, q.Z));
        }
    }

    private static void AssertSame(GeoReference expected, GeoReference actual)
    {
        Assert.Equal(expected.RasterSpace, actual.RasterSpace);
        if (expected.Transform is GeoTransform t)
        {
            GeoTransform u = actual.Transform!.Value;
            foreach ((double a, double b) in ((double, double)[])[(t.OriginX, u.OriginX), (t.OriginY, u.OriginY), (t.PixelWidth, u.PixelWidth), (t.PixelHeight, u.PixelHeight), (t.RowRotation, u.RowRotation), (t.ColumnRotation, u.ColumnRotation)])
            {
                Assert.Equal(a, b, Tolerance);
            }
        }
        else
        {
            Assert.Null(actual.Transform);
            Assert.Equal(expected.TiePoints, actual.TiePoints);
        }
    }

    private static Gray8 Pixel(Raster raster, int x, int y) => ((Raster<Gray8>)raster).GetPixel(x, y);

    private static byte[] Save(Raster raster)
    {
        MemoryStream stream = new();
        raster.Save(stream, TiffFormat.Info);
        return stream.ToArray();
    }

    /// <summary>A custom step that doubles the width, moving pixels in a way Egami cannot know.</summary>
    private sealed class Doubler : IRasterOperation
    {
        public Size OutputSize(Size input) => new(input.Width * 2, input.Height);

        public void Run<TPixel>(OperationInput<TPixel> input)
            where TPixel : unmanaged, IPixelType<TPixel>
        {
            for (int y = 0; y < input.Destination.Height; y++)
            {
                input.Destination.Row(y).Clear();
            }
        }
    }
}

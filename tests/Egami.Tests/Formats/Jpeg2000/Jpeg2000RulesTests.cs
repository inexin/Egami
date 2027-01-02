using Egami.Colors;
using Egami.Formats;
using Egami.Formats.Jpeg2000;
using Egami.Pixels;

using Xunit;

using static Egami.Tests.Formats.Jpeg2000.J2kTestData;

namespace Egami.Tests.Formats.Jpeg2000;

public class Jpeg2000RulesTests
{
    private static readonly (int, int)[] Three = [(1, 1), (1, 1), (1, 1)];

    // CIELab, T.801's default ranges and offsets for four bits, and the D65 illuminant.
    private static readonly int[] D65Lab = [14, 100, 0, 170, 8, 200, 6, 0x00443635];

    [Fact]
    public void ATileMayTurnOnTheComponentTransformForColorsThatUseOneComponent()
    {
        byte[] cod = Marker(0x52, [0, 0, 0, 1, 1, 0, 4, 4, 0, 1]);
        byte[] file = Jp2(Codestream(1, 1, Three, tileParts: [TilePart(0, cod, [0, 0, 0])]), Color(17));

        using Raster<Gray8> raster = Raster.Load<Gray8>(file);

        Assert.Equal(128, raster.GetPixel(0, 0).L);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CieLabOffsetsAndIlluminantAreTheOnesTheFileMeans(bool parameters)
    {
        // Four bits a channel and no coefficients: every sample is 8. The default offsets are 8 for a and 6 for b.
        byte[] color = parameters
            ? Box("colr", [1, 0, 0, .. D65Lab.SelectMany(BigEndian)])
            : Color(14);
        byte[] file = Jp2(Codestream(1, 1, Three, precision: 4, tileParts: [TilePart(0, data: [0, 0, 0])]), color);
        Vector3d white = (parameters ? Chromaticity.D65 : Chromaticity.D50).ToXyz();
        Vector3d linear = ColorValueMath.XyzToRgb * Matrix3d.Bradford(white, Chromaticity.D65.ToXyz())
            * Cie.LabToXyz(new Vector3d(800.0 / 15, 0, 400.0 / 15), white);

        using Raster<Rgb8> raster = Raster.Load<Rgb8>(file);

        Rgb8 pixel = raster.GetPixel(0, 0);
        Assert.Equal(255 * ColorValueMath.Encode(linear.X), pixel.R, 1.0);
        Assert.Equal(255 * ColorValueMath.Encode(linear.Y), pixel.G, 1.0);
        Assert.Equal(255 * ColorValueMath.Encode(linear.Z), pixel.B, 1.0);
    }

    [Fact]
    public void AColorSpaceWithoutAConversionGivesWayToALaterOne()
    {
        byte[] file = Jp2(Codestream(1, 1, Three, tileParts: [TilePart(0, data: [0, 0, 0])]), [.. Color(24), .. Color(16)]);

        using Raster raster = Raster.Load(file);

        Assert.Equal(Jpeg2000ColorSpace.Srgb, Assert.IsType<Jpeg2000Details>(raster.Metadata.FormatDetails).ColorSpace);
    }

    [Fact]
    public void TilePartsAreNotFrames()
    {
        byte[] file = Codestream(1, 1, tileParts: [TilePart(0, data: [0]), TilePart(0)]);
        EgamiContext context = new() { Limits = new SafetyLimits { MaxFrames = 1 } };

        using Raster raster = Raster.Load(file, context);

        Assert.Equal(1, raster.Width);
        byte[] many = Codestream(1, 1, tileParts: [.. Enumerable.Range(0, 256).Select(_ => TilePart(0))]);
        Assert.Throws<CorruptDataException>(() => Raster.Load(many).Dispose());
    }

    [Fact]
    public void StoredSamplesUnderACmykProfileAreNotCalledRgb()
    {
        byte[] profile = new byte[128];
        "CMYK"u8.CopyTo(profile.AsSpan(16));
        byte[] file = Jp2(
            Codestream(1, 1, [.. Three, (1, 1)], tileParts: [TilePart(0, data: [0, 0, 0, 0])]),
            Box("colr", [2, 0, 0, .. profile]));

        SampleImage samples = SampleImage.Load(file);

        Assert.Equal(SampleColor.Unknown, samples.Color);
    }

    [Theory]
    [InlineData(false, Jpeg2000Components.Color)]
    [InlineData(true, Jpeg2000Components.Raw)]
    public void StoredSamplesUnderAnRgbProfileAreRgbWithoutItsCopy(bool readMetadata, Jpeg2000Components components)
    {
        byte[] file = Jp2(
            Codestream(1, 1, Three, tileParts: [TilePart(0, data: [0, 0, 0])]),
            Box("colr", [2, 0, 0, .. ColorProfile.DisplayP3.ToIcc()]));

        SampleImage samples = SampleImage.Load(file, options: new Jpeg2000ReaderOptions { ReadMetadata = readMetadata, Components = components });

        Assert.Equal(SampleColor.Rgb, samples.Color);
    }

    [Fact]
    public void TheDecodedPlanesGoBackWhenTheRasterIsRefused()
    {
        byte[] file = Codestream(512, 512, tileParts: [TilePart(0, data: [0])]);
        EgamiContext context = new() { MaxParallelism = 1, Limits = new SafetyLimits { MaxTotalBytes = 12 * 512 * 512 } };
        Assert.Throws<LimitExceededException>(() => Raster.Load<RgbaF32>(file, context).Dispose());

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 20; i++)
        {
            Assert.Throws<LimitExceededException>(() => Raster.Load<RgbaF32>(file, context).Dispose());
        }

        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 20 * 512 * 1024);
    }
}

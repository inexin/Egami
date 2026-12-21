using Egami.Formats.Extended.MacGraphics;
using Egami.Formats.Extended.Pict;
using Egami.Formats.Extended.QuickDraw;
using Egami.Formats.Extended.QuickTime;

using Xunit;

namespace Egami.Formats.Extended.Tests.Pict;

// A picture's header says how big a buffer is before it supplies the bytes for it: a bitmap opcode's rowBytes and
// bounds (a pixmap holds up to 16383 × 65535 bytes), a pixel pattern's pixmap, the bitmap inside an
// UncompressedQuickTime block and a QuickTime image description (up to 65535 × 65535 pixels). Each is refused before
// it is allocated, whatever the canvas is: a one-pixel canvas passes MaxPixels and the memory budget as it is.
public class HeaderSizedAllocationTests
{
    // Allocating the claimed size would take ~1 GB; refusing it takes a few kilobytes.
    private const long Allowed = 32L * 1024 * 1024;

    // PixMap fields after the bounds: version, packType, packSize, hRes, vRes, pixelType, pixelSize 8, cmpCount, cmpSize,
    // planeBytes, pmTable, reserved, then an empty colour table.
    internal static PictBuilder PixMapFields(PictBuilder b) => b
        .U16(0).U16(0).U16(0).U16(0).U16(0x48).U16(0).U16(0x48).U16(0)
        .U16(0).U16(8).U16(1).U16(8).U16(0).U16(0).U16(0).U16(0).U16(0).U16(0)
        .U16(0).U16(0).U16(0).U16(0xFFFF);

    private static PictBuilder BigPixMap(PictBuilder b) =>
        PixMapFields(b.U16(0x8000 | 16383).Rect(-30000, 0, 30000, 16383));      // rowBytes 16383, 60000 rows: 983 MB

    internal static readonly string[] AllNames =
    [
        "bitmap-opcode", "pattern-pixmap", "uncompressed-quicktime",
        "image-description-raw", "image-description-rle", "image-description-cinepak", "image-description-planar",
        "image-description-yvu9", "image-description-png",
    ];

    public static TheoryData<string> Names() => [.. AllNames];

    // The pictures that ask for too much; the files in tests/images/pict/limits are these, as fuzz seeds.
    public static byte[] Picture(string name)
    {
        var b = PictBuilder.V2(0, 0, 1, 1);
        switch (name)
        {
            case "bitmap-opcode":
                BigPixMap(b.U16(0x0098)).Rect(-30000, 0, 30000, 16383).Rect(0, 0, 1, 1).U16(0);
                break;
            case "pattern-pixmap":
                BigPixMap(b.U16(0x0013).U16(1).Zeros(8)).U16(0x0031).Rect(0, 0, 1, 1);
                break;
            case "uncompressed-quicktime":
                {
                    var block = BigPixMap(new PictBuilder().U16(0)
                        .U16(1).U16(0).Zeros(4).Zeros(4)
                        .Zeros(4).U16(1).U16(0).Zeros(4)
                        .Zeros(4).Zeros(4).U16(0x4000).U16(0)
                        .Zeros(4).Rect(0, 0, 0, 0)
                        .U16(0x0098)).Rect(-30000, 0, 30000, 16383).Rect(0, 0, 1, 1).U16(0).ToArray();
                    b.U16(0x8201).U16(0).U16(block.Length).Bytes(block).Align();
                    break;
                }

            case "image-description-raw":
                b.Bytes(QuickTimeTests.QuickTimeOpcode("raw ", 65535, 65535, 32, new byte[16]));
                break;
            case "image-description-rle":
                b.Bytes(QuickTimeTests.QuickTimeOpcode("rle ", 65535, 30000, 32, new byte[16]));
                break;
            case "image-description-cinepak":
                b.Bytes(QuickTimeTests.QuickTimeOpcode("cvid", 40000, 40000, 24, new byte[16]));
                break;
            case "image-description-planar":
                b.Bytes(QuickTimeTests.QuickTimeOpcode("8BPS", 65535, 65535, 24, new byte[16]));
                break;
            case "image-description-yvu9":
                b.Bytes(QuickTimeTests.QuickTimeOpcode("YVU9", 65535, 65535, 9, new byte[16]));
                break;
            case "image-description-png":
                b.Bytes(QuickTimeTests.QuickTimeOpcode("png ", 65535, 65535, 32, new byte[16]));
                break;
            default:
                throw new ArgumentException(name);
        }

        return b.Align().U16(0x00FF).ToArray();
    }

    private static long Measure(Action act)
    {
        act();   // warm up: JIT and static tables
        long before = GC.GetAllocatedBytesForCurrentThread();
        act();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    private static void Refused(byte[] picture)
    {
        Exception? caught = Record.Exception(() => PictReader.Decode(picture));
        Assert.True(caught is null or EndOfStreamException or InvalidDataException or LimitExceededException, caught?.ToString());
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void TheClaimedSizeIsRefusedBeforeItIsAllocated(string name)
    {
        byte[] picture = Picture(name);

        long allocated = Measure(() => Refused(picture));

        Assert.InRange(allocated, 0, Allowed);
    }

    [Theory]
    [InlineData("bitmap-opcode")]
    [InlineData("pattern-pixmap")]
    public void ARowCountTheDataCannotHoldIsTruncatedData(string name)
    {
        Assert.Throws<EndOfStreamException>(() => PictReader.Decode(Picture(name)));
    }

    [Fact]
    public void AnUncompressedQuickTimeBlockWithTooFewRowsIsSkippedLikeAnyTruncatedBlock()
    {
        var bitmap = PictReader.Decode(Picture("uncompressed-quicktime"));

        Assert.Equal((1, 1), (bitmap.Width, bitmap.Height));
    }

    [Theory]
    [InlineData("image-description-raw")]
    [InlineData("image-description-rle")]
    [InlineData("image-description-cinepak")]
    [InlineData("image-description-planar")]
    public void AnImageDescriptionOverTheBudgetIsALimitNotAnOverflow(string name)
    {
        // 65535 × 65535 pixels is 17 GB of RGBA: more than an array holds, so the size once overflowed.
        var e = Record.Exception(() => PictReader.Decode(Picture(name)));

        Assert.True(e is LimitExceededException or InvalidDataException || e is null, e?.ToString());
        Assert.IsNotType<OverflowException>(e);
    }

    [Fact]
    public void ABitmapNoArrayHoldsIsInvalidData()
    {
        Assert.Throws<InvalidDataException>(() => new RgbaBitmap(65535, 65535));
        Assert.Throws<LimitExceededException>(() => new DecodeBudget(1000).CreateBitmap(100, 100));
        Assert.Throws<InvalidDataException>(() => DecodeBudget.Default.CreateBitmap(0, 5));
    }

    [Fact]
    public void ABudgetOfItsOwnLimitsAnAllocationTheDataSizes()
    {
        // A legitimate 64 × 64 8-bit bitmap opcode (PackBits rows) needs 4 KB for its rows: over a 1 KB budget it is refused.
        var b = PictBuilder.V2(0, 0, 64, 64).U16(0x0098).U16(0x8040).Rect(0, 0, 64, 64);
        PixMapFields(b).Rect(0, 0, 64, 64).Rect(0, 0, 64, 64).U16(0);
        for (int row = 0; row < 64; row++)
        {
            b.U8(2).U8(0xC1).U8(row);        // byteCount, repeat 64 times
        }

        byte[] picture = b.Align().U16(0x00FF).ToArray();

        Assert.Equal(64, PictReader.Decode(picture, new PictDecodeOptions { Budget = new DecodeBudget(1_000_000) }).Width);
        var e = Assert.Throws<LimitExceededException>(() => PictReader.Decode(picture, new PictDecodeOptions { Budget = new DecodeBudget(1000) }));
        Assert.Equal(1000, e.Allowed);
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void LoadReportsCorruptDataOrALimit(string name)
    {
        var context = EgamiContext.Default.WithPict();

        Exception? e = Record.Exception(() => Raster.Load<Egami.Pixels.Rgba8>(Picture(name), context));

        Assert.True(e is null or CorruptDataException or LimitExceededException, e?.ToString());
    }

    [Fact]
    public void ALoadsMemoryLimitBoundsAnImageTheDescriptionSizes()
    {
        // A 1 × 1 canvas, and a raw 'raw ' image of 1000 × 1000 pixels (4 MB): over a 1 MB total-bytes limit.
        byte[] picture = PictBuilder.V2(0, 0, 1, 1).Bytes(QuickTimeTests.QuickTimeOpcode("raw ", 1000, 1000, 32, new byte[16]))
            .Align().U16(0x00FF).ToArray();
        var limited = EgamiContext.Default.WithPict() with { Limits = SafetyLimits.Default with { MaxTotalBytes = 1 << 20 } };

        Assert.Throws<LimitExceededException>(() => Raster.Load<Egami.Pixels.Rgba8>(picture, limited));
        using Raster<Egami.Pixels.Rgba8> raster = Raster.Load<Egami.Pixels.Rgba8>(picture, EgamiContext.Default.WithPict());
        Assert.Equal((1, 1), (raster.Width, raster.Height));
    }

    [Fact]
    public void AnEmbeddedImageIsBoundByTheLoadsBudgetNotTheDefaultOne()
    {
        // 1000 × 1000 PNG: 4 MB as a bitmap. Its bitmap must carry the budget it was loaded under, so that drawing it (the
        // PixMap made from it charges the bitmap's budget) counts against that load and not against the 256 MiB default.
        using var raster = Raster.Create<Egami.Pixels.Rgba8>(1000, 1000);
        using var ms = new MemoryStream();
        raster.Save(ms, Egami.Formats.Png.PngFormat.Info);
        var charged = new List<long>();
        var budget = new DecodeBudget(1L << 30, charged.Add);

        RgbaBitmap? bitmap = EgamiImageCodec.Load(ms.ToArray(), Egami.Formats.Png.PngFormat.Info, budget);

        Assert.NotNull(bitmap);
        Assert.Same(budget, bitmap.Budget);
        charged.Clear();
        PixMap.FromBitmap(bitmap);
        Assert.Contains(4_000_000L, charged);
    }

    // A blank 8200 × 8200 picture (67.2 million pixels, over the 64M default a standalone PictReader uses): header and end only.
    private static byte[] BigBlankPicture() => PictBuilder.V2(0, 0, 8200, 8200).U16(0x00FF).ToArray();

    [Fact]
    public void ALoadsPixelLimitDecidesHowBigAPictureMayBe()
    {
        byte[] picture = BigBlankPicture();

        using (Raster<Egami.Pixels.Rgba8> raster = Raster.Load<Egami.Pixels.Rgba8>(picture, EgamiContext.Default.WithPict()))
        {
            Assert.Equal((8200, 8200), (raster.Width, raster.Height));
        }

        var stricter = EgamiContext.Default.WithPict() with { Limits = SafetyLimits.Default with { MaxPixels = 8200L * 8200 - 1 } };
        Assert.Throws<LimitExceededException>(() => Raster.Load<Egami.Pixels.Rgba8>(picture, stricter));
    }

    [Fact]
    public void AStricterPixelLimitThanTheDefaultIsHonoured()
    {
        byte[] picture = PictBuilder.V2(0, 0, 100, 100).U16(0x00FF).ToArray();
        var stricter = EgamiContext.Default.WithPict() with { Limits = SafetyLimits.Default with { MaxPixels = 9999 } };

        Assert.Throws<LimitExceededException>(() => Raster.Load<Egami.Pixels.Rgba8>(picture, stricter));
        using Raster<Egami.Pixels.Rgba8> raster = Raster.Load<Egami.Pixels.Rgba8>(picture,
            EgamiContext.Default.WithPict() with { Limits = SafetyLimits.Default with { MaxPixels = 10000 } });
        Assert.Equal((100, 100), (raster.Width, raster.Height));
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void TheSeedFilesAreThesePictures(string name)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "images", "pict", "limits", name + ".pict");

        Assert.Equal(Picture(name), File.ReadAllBytes(path));
    }
}

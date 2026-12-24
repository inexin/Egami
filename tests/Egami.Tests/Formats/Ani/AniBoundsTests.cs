using System.Buffers.Binary;

using Egami.Formats;
using Egami.Formats.Ani;
using Egami.Pixels;
using Egami.Tests.Memory;

namespace Egami.Tests.Formats.Ani;

/// <summary>What damaged bitmap frames do, and what loading an animated cursor may cost.</summary>
public class AniBoundsTests
{
    private static readonly ReaderOptions Strict = new() { Recovery = RecoveryMode.Strict };

    [Theory]
    [InlineData(26)]
    [InlineData(27)]
    [InlineData(28)]
    [InlineData(29)]
    public void ABitmapFrameThatEndsInItsHeaderIsDamaged(int length) => AssertDamaged(Bitmap(length, 1));

    [Fact]
    public void ABitmapFrameOfTheLowestHeightIsDamaged() => AssertDamaged(Bitmap(40, int.MinValue));

    [Fact]
    public void LoadAllCountsEveryDecodedFrameAgainstTheFrameLimit()
    {
        AniBuilder builder = new();
        for (int size = 1; size <= 11; size++)
        {
            builder.Frames.Add(AniBuilder.Cursor(size, default, size));
        }

        byte[] data = builder.Build();
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxFrames = 100 } };

        LimitExceededException e = Assert.Throws<LimitExceededException>(() => Raster.LoadAll(data, context));
        Assert.Equal(nameof(SafetyLimits.MaxFrames), e.LimitName);
    }

    [Fact]
    public void LoadAllCountsTheEntriesItListsAgainstTheFrameLimit()
    {
        AniBuilder builder = new();
        builder.Frames.Add(AniBuilder.Cursor(1, default, [.. Enumerable.Range(1, 150)]));
        byte[] data = builder.Build();
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxFrames = 200 } };

        LimitExceededException e = Assert.Throws<LimitExceededException>(() => Raster.LoadAll(data, context));
        Assert.Equal(nameof(SafetyLimits.MaxFrames), e.LimitName);
    }

    [Fact]
    public void DecodedFramesStayWithinTheMemoryBudget()
    {
        const long Budget = 6 << 20;
        AniBuilder builder = new();
        builder.Frames.Add(AniBuilder.Cursor(0, default, 256));
        for (int i = 1; i <= 100; i++)
        {
            builder.Frames.Add(AniBuilder.Cursor(i, default, 1));
        }

        byte[] data = builder.Build();

        MemoryPeak peak = PeakMemory.Measure(context =>
        {
            EgamiContext tight = context with { Limits = SafetyLimits.Default with { MaxTotalBytes = Budget } };
            Assert.Throws<LimitExceededException>(() => Raster.Load(data, tight));
        });

        // The source of the frame being decoded, a pixel here, comes on top of the frames held.
        Assert.InRange(peak.PeakPixelBytes, 0, Budget + 64);
    }

    private static byte[] Bitmap(int length, int height)
    {
        byte[] frame = new byte[Math.Max(length, 40)];
        "BM"u8.CopyTo(frame);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(18), 1);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(22), height);
        return frame[..length];
    }

    private static void AssertDamaged(byte[] frame)
    {
        AniBuilder builder = new();
        builder.Frames.Add(AniBuilder.Cursor(1, default, 4));
        builder.Frames.Add(frame);
        byte[] data = builder.Build();

        using Raster raster = Raster.Load(data);
        Assert.Equal(1, raster.FrameCount);
        Assert.Contains(raster.Metadata.Warnings, w => w.Id == "Ani.FrameDamaged");
        Assert.Throws<CorruptDataException>(() => Raster.Load(data, options: Strict));
    }
}

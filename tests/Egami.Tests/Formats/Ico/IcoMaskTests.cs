using System.Buffers.Binary;

using Egami.Formats;
using Egami.Formats.Ico;
using Egami.Pixels;

namespace Egami.Tests.Formats.Ico;

/// <summary>The AND mask of bit-field entries, a raster of several frames, and an icon longer than the budget.</summary>
public class IcoMaskTests
{
    [Fact]
    public void TheMaskAppliesToBitFieldsWithoutAlpha()
    {
        // A 1×1 32-bit entry: header, the three color masks, one pixel, and a mask row that says transparent.
        byte[] data = new byte[22 + 40 + 12 + 4 + 4];
        data[2] = 1;
        data[4] = 1;
        data[6] = data[7] = 1;
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(14), data.Length - 22);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(18), 22);
        Span<byte> dib = data.AsSpan(22);
        BinaryPrimitives.WriteInt32LittleEndian(dib, 40);
        BinaryPrimitives.WriteInt32LittleEndian(dib[4..], 1);
        BinaryPrimitives.WriteInt32LittleEndian(dib[8..], 2);
        dib[12] = 1;
        dib[14] = 32;
        BinaryPrimitives.WriteInt32LittleEndian(dib[16..], 3);
        BinaryPrimitives.WriteInt32LittleEndian(dib[40..], 0x00FF0000);
        BinaryPrimitives.WriteInt32LittleEndian(dib[44..], 0x0000FF00);
        BinaryPrimitives.WriteInt32LittleEndian(dib[48..], 0x000000FF);
        dib[56] = 0x80;

        using Raster<Rgba8> raster = Raster.Load<Rgba8>(data);

        Assert.Equal(0, raster.Row(0)[0].A);
    }

    [Fact]
    public void APngEntryOfAnAnimationHoldsOneStillPicture()
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(16, 16, Rgba8.White);
        raster.Frames.Add(raster.Frames[0]);
        using MemoryStream stream = new();

        raster.Save(stream, IcoFormat.Info, new IcoWriterOptions { Encoding = IcoEntryEncoding.Png });

        Assert.Equal(-1, stream.ToArray().AsSpan().IndexOf("acTL"u8));
    }

    [Fact]
    public void AnIconLongerThanTheBudgetIsNotCutShort()
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(16, 16, Rgba8.White);
        using MemoryStream stream = new();
        raster.Save(stream, IcoFormat.Info);
        byte[] data = stream.ToArray();
        Array.Resize(ref data, 140_000);
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxTotalBytes = 100_000 } };

        LimitExceededException e = Assert.Throws<LimitExceededException>(() => Raster.Load(data, context));
        Assert.Equal(nameof(SafetyLimits.MaxTotalBytes), e.LimitName);

        using Raster fits = Raster.Load(data.AsMemory(0, 100_000), context);
        Assert.Equal(16, fits.Width);
    }
}

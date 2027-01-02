using System.Buffers.Binary;

using Egami.Formats;
using Egami.Formats.Psd;
using Egami.Pixels;

using static Egami.Tests.Formats.Psd.PsdLimitTests;

namespace Egami.Tests.Formats.Psd;

/// <summary>Global blocks, masks, knockouts and large or damaged layers as the Photoshop file format has them.</summary>
public class PsdCompatibilityTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void AGlobalBlockPaddedToFourBytesIsReadPast(int length)
    {
        // One layer over an empty rectangle: its record, with an empty mask, no ranges and the name "L".
        byte[] layers =
        [
            0, 1, .. new byte[16], 0, 0, .. "8BIMnorm"u8, 255, 0, 0, 0, 0, 0, 0, 12, 0, 0, 0, 0, 0, 0, 0, 0, 1, (byte)'L', 0, 0,
        ];
        byte[] global = [.. Block("Txt2", new byte[length]), .. new byte[(4 - (length % 4)) % 4], .. Block("Lr16", layers)];

        using PsdDocument document = Read(File([], global: global));

        Assert.Equal("L", Assert.Single(document.Layers).Info.Name);
    }

    [Fact]
    public void AnInvertedLayerMaskIsInverted()
    {
        byte[] file = File(
        [
            Solid(10),
            Solid(200) with { Mask = (4, 4, 0), MaskFlags = 4, Channels = [.. Solid(200).Channels!, (-2, Raw(16, 255))] },
        ]);

        using PsdDocument document = Read(file);
        using Raster flat = document.Flatten();
        using Raster<Rgba8> pixels = flat.As<Rgba8>();

        Assert.Equal(new Rgba8(10, 10, 10, 255), pixels.Row(1)[1]);
        Assert.Equal(255, document.Layers[1].Mask!.DefaultColor);
    }

    [Fact]
    public void LoadKeepsTheHoleAKnockoutCutsThroughAnOpaqueLayer()
    {
        byte[] file = File(
        [
            Solid(10) with { Channels = [.. Solid(10).Channels!, (-1, Raw(16, 255))] },
            Solid(200),
            new Rec(2, 2, Channels: [(0, Raw(4, 0)), (1, Raw(4, 0)), (2, Raw(4, 0))], Blocks: [("knko", [2, 0, 0, 0]), ("iOpa", [0, 0, 0, 0])]),
        ]);

        using Raster loaded = Raster.Load(file, options: new PsdReaderOptions { Composite = PsdComposite.Flatten });
        using Raster<Rgba8> pixels = loaded.As<Rgba8>();

        Assert.Equal(0, pixels.Row(0)[0].A);
        Assert.Equal(new Rgba8(200, 200, 200, 255), pixels.Row(3)[3]);
    }

    [Fact]
    public void WorkingBytesOfAHugeLayerRectangleStayPositive()
    {
        byte[] file = File([new Rec(int.MaxValue, int.MaxValue)]);

        RasterInfo info = YuvRaster.Probe(new MemoryStream(file), options: new PsdReaderOptions { Composite = PsdComposite.Flatten }).Info;

        Assert.Equal(long.MaxValue, info.WorkingBytes);
    }

    [Fact]
    public void ProbingAFlattenedFileCountsItsCanvases()
    {
        byte[] file = File([new Rec(64, 64)]);

        RasterInfo info = Raster.Probe(file, options: new PsdReaderOptions { Composite = PsdComposite.Flatten });

        Assert.True(info.WorkingBytes > 3 * info.EstimatedBytes, $"{info.WorkingBytes} bytes held");
    }

    [Fact]
    public void AFlatteningThatFailsReturnsItsCanvases()
    {
        const int Size = 512;
        byte[] gray = Raw(Size * Size, 9);
        byte[] file = File(
        [
            new Rec(Size, Size, Channels: [(0, gray), (1, gray), (2, gray)]),
            new Rec(Size, Size, Channels: [(0, [0, 9]), (1, gray), (2, gray)]),
        ], Size, Size);
        PsdReaderOptions options = new() { Composite = PsdComposite.Flatten, Recovery = RecoveryMode.Strict };
        Assert.ThrowsAny<CorruptDataException>(() => Raster.Load(file, options: options));

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 4; i++)
        {
            Assert.ThrowsAny<CorruptDataException>(() => Raster.Load(file, options: options));
        }

        // A canvas of four floats a pixel is 4 MB; each load's own copy of a layer is far smaller.
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 12_000_000);
    }

    [Fact]
    public void VeryManyVectorGroupsTakeLittleMemory()
    {
        // 300 shapes a pixel wide at the right edge of a very wide canvas.
        byte[] data = Path(
        [
            .. Enumerable.Range(0, 300).SelectMany(_ => new[] { Record(0, 2, 1), Knot(0, 0.99999), Knot(1, 1) }),
        ]);
        float[] warm = PsdVectorMask.Rasterize(data, 60_000, 4)!;
        System.Buffers.ArrayPool<float>.Shared.Return(warm);

        long before = GC.GetAllocatedBytesForCurrentThread();
        float[] mask = PsdVectorMask.Rasterize(data, 60_000, 4)!;

        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 8_000_000);
        System.Buffers.ArrayPool<float>.Shared.Return(mask);
    }

    [Fact]
    public void FlatteningToInksSaysOnTheDocumentWhatWasLeftOut()
    {
        byte[] ink = Raw(16, 128);
        byte[] file = File(
        [
            new Rec(4, 4, Channels: [(0, ink), (1, ink), (2, ink), (3, ink)]),
            new Rec(Blocks: [("grdm", [])]),
        ], mode: 4);
        using PsdDocument document = Read(file);
        Assert.DoesNotContain(document.Metadata.Warnings, w => w.Id == "Psd.AdjustmentSkipped");

        using InkRaster first = document.FlattenInk();
        using InkRaster second = document.FlattenInk();

        Assert.Single(document.Metadata.Warnings, w => w.Id == "Psd.AdjustmentSkipped");
    }

    private static Rec Solid(byte value) => new(4, 4, Channels: [(0, Raw(16, value)), (1, Raw(16, value)), (2, Raw(16, value))]);

    private static byte[] Block(string key, byte[] data)
    {
        byte[] length = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
        return [.. "8BIM"u8, .. System.Text.Encoding.ASCII.GetBytes(key), .. length, .. data];
    }
}

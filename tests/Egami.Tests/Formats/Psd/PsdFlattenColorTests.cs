using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;

using Egami.Formats;
using Egami.Formats.Psd;
using Egami.Operations;
using Egami.Pixels;
using Egami.Streaming;

using static Egami.Tests.Formats.Psd.PsdLimitTests;

namespace Egami.Tests.Formats.Psd;

/// <summary>Flattening keeps the colors a document holds: bright ones, grays, and the profile that fits them.</summary>
public class PsdFlattenColorTests
{
    [Fact]
    public void BrightColorsSurviveAClippedLayer()
    {
        byte[] file = File([Floats(4f), Floats(0.5f, alpha: 0) with { Clipped = true }], depth: 32);
        Assert.Equal(4f, Pixel(file).R, 1e-4f);
    }

    [Fact]
    public void ExposureWorksOnLinearValues()
    {
        Assert.Equal(0.5f, Pixel(File([Floats(0.25f), Exposure(1)], depth: 32)).R, 1e-5f);
        Assert.Equal(1f, Pixel(File([Floats(2f), Exposure(-1)], depth: 32)).R, 1e-5f);
    }

    [Theory]
    [InlineData(1.5f, 1f, 0.5f)]
    [InlineData(3f, 1f, 0.5f)]
    public void HueTurnsKeepBrightColorsBright(float r, float g, float b)
    {
        byte[] data = new byte[4 + 12 + (6 * 14)];
        BinaryPrimitives.WriteInt16BigEndian(data, 2);
        BinaryPrimitives.WriteInt16BigEndian(data.AsSpan(10), 30);
        RgbF32 pixel = Pixel(File([Floats(r, g, b), new Rec(Blocks: [("hue2", data)])], depth: 32));

        // A turned hue keeps the lightest and darkest channels.
        Assert.Equal(r, Math.Max(pixel.R, Math.Max(pixel.G, pixel.B)), 1e-4f);
        Assert.Equal(b, Math.Min(pixel.R, Math.Min(pixel.G, pixel.B)), 1e-4f);
    }

    [Theory]
    [InlineData(BlendMode.Saturation)]
    [InlineData(BlendMode.Hue)]
    public void LabModesLeaveAGrayARoundingErrorFromNeutralGray(BlendMode mode)
    {
        const float center = 128f / 255;
        float off = MathF.BitIncrement(center);
        float[] backdrop = mode == BlendMode.Saturation ? [0.5f, off, center] : [0.5f, center + 0.2f, center];
        float[] source = mode == BlendMode.Saturation ? [0.5f, center + 0.2f, center] : [0.5f, center, off];
        float[] expected = (float[])backdrop.Clone();
        PsdFlattener.LabBlend(mode, backdrop, source, center);
        Assert.Equal(expected, backdrop);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFlattenedCmykDocumentHasTheProfileOnlyOnInks(bool opaque)
    {
        byte[] profile = new byte[128];
        "CMYK"u8.CopyTo(profile.AsSpan(16));
        byte[] resource = [.. "8BIM"u8, 4, 15, 0, 0, 0, 0, 0, 128, .. profile];
        Rec layer = new(4, 4, Channels: [(0, Raw(16, 200)), (1, Raw(16, 200)), (2, Raw(16, 200)), (3, Raw(16, 200))], Hidden: !opaque);

        using PsdDocument document = Read(File([layer], mode: 4, resources: resource));
        using Raster flat = document.Flatten();

        Assert.Equal(opaque, flat is Raster<Cmyk8>);
        Assert.Equal(opaque ? profile.Length : 0, flat.Metadata.IccProfile.Length);
    }

    [Fact]
    public void SkippedLayerBlocksDoNotCountAsMetadata()
    {
        Rec[] layers = [.. Enumerable.Range(0, 8).Select(_ => new Rec(Blocks: [("TySh", new byte[4000])]))];
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxMetadataBytes = 8000 } };
        using Raster raster = Raster.Load(new MemoryStream(File(layers)), context: context);
        Assert.Equal(4, raster.Width);
    }

    [Fact]
    public void TheGlobalLightIsReadWithMetadataOff()
    {
        byte[] resources = [.. "8BIM"u8, 4, 13, 0, 0, 0, 0, 0, 4, 0, 0, 0, 30, .. "8BIM"u8, 4, 25, 0, 0, 0, 0, 0, 4, 0, 0, 0, 60];
        using EgamiInput input = new(new MemoryStream(File([Floats(1)], depth: 32, resources: resources)), EgamiContext.Default, default);
        PsdFile file = PsdFile.Read(input, new ReaderOptions { ReadMetadata = false }, layers: true);
        Assert.Contains(file.Resources, r => r.Id == 1037);
        Assert.Contains(file.Resources, r => r.Id == 1049);
    }

    [Trait("Category", "Timing")]
    [Fact]
    public void GlobalBlocksDoNotSearchTheLayersEach()
    {
        byte[] file = File([.. Enumerable.Repeat(new Rec(), 20_000)]);

        // The global blocks follow the layer info and the global mask: 100,000 empty pattern tables.
        byte[] blocks = [.. Enumerable.Range(0, 100_000).SelectMany(_ => "8BIMPatt\0\0\0\0"u8.ToArray())];
        int section = 26 + 4 + 4;
        uint length = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(section));
        int end = section + 4 + (int)length;
        byte[] grown = [.. file[..end], .. blocks, .. file[end..]];
        BinaryPrimitives.WriteUInt32BigEndian(grown.AsSpan(section), length + (uint)blocks.Length);

        Stopwatch clock = Stopwatch.StartNew();
        using PsdDocument document = Read(grown);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"{clock.Elapsed}");
    }

    [Fact]
    public void AdjustmentsFollowTheirBlendingRanges()
    {
        Rec invert = new(Blocks: [("nvrt", [])], BlendIf: [0x0000FFFF, 0x8080FFFF]);
        Assert.Equal(40, Gray(File([Byte(40), invert])));
        Assert.Equal(55, Gray(File([Byte(200), invert])));
    }

    [Theory]
    [InlineData("sLit", 255, 70)]
    [InlineData("div ", 128, 144)]
    public void AdjustmentsBlendAsPixelLayersDo(string mode, byte fill, byte expected)
    {
        byte value = mode == "sLit" ? (byte)26 : (byte)100;
        Rec invert = new(Blocks: [("nvrt", []), ("iOpa", [fill, 0, 0, 0])], Blend: mode);
        Assert.InRange(Gray(File([Byte(value), invert])), expected - 1, expected + 1);
    }

    [Fact]
    public void MasksWithManyTallEdgesCountAgainstTheWorkBudget()
    {
        // 200 edges up and down the whole canvas: every sub-scanline crosses all of them.
        byte[] path = Path([Record(0, 200, 1), .. Enumerable.Range(0, 200).Select(i => Knot(i % 2, i / 200.0))]);
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxPixels = 10_000 } };
        Rec layer = Byte(100, 100) with { Blocks = [("vmsk", path)] };
        using PsdDocument document = Read(File([layer], 100, 100), context);
        Assert.Throws<LimitExceededException>(() => document.Flatten());
    }

    [Fact]
    public void RasterizingAVectorMaskCanBeStopped()
    {
        byte[] path = Path([Record(0, 3, 1), Knot(0, 0), Knot(0, 1), Knot(1, 0)]);
        int calls = 0;
        Assert.Throws<OperationCanceledException>(() => PsdVectorMask.Rasterize(path, 100, 1000, _ =>
        {
            if (++calls == 50)
            {
                throw new OperationCanceledException();
            }
        }));
    }

    [Fact]
    public void ClosingPsdRowsTwiceHandsEachBufferBackOnce()
    {
        byte[] file = File([], width: 64, height: 1);
        (RowSource rows, _) = FormatPipeline.OpenSource(new MemoryStream(file), EgamiContext.Default, ReaderOptions.Default, TestContext.Current.CancellationToken);
        rows.Dispose();
        rows.Dispose();

        byte[][] rented = [.. Enumerable.Range(0, 8).Select(_ => ArrayPool<byte>.Shared.Rent(64))];
        Assert.Equal(rented.Length, rented.Distinct().Count());
    }

    [Fact]
    public void ProbeAndLoadAgreeWhenTheLayerRecordsAreDamaged()
    {
        byte[] plane = PsdLimitTests.Raw(4, 100);
        byte[] file = PsdLimitTests.File(
            [
                new PsdLimitTests.Rec(2, 2, Channels: [(0, plane), (1, plane), (2, plane)]),
                new PsdLimitTests.Rec(2, 2, Channels: [.. Enumerable.Range(0, 57).Select(i => ((short)i, plane))]),
            ]);
        PsdReaderOptions options = new() { Composite = PsdComposite.Flatten };
        EgamiContext context = EgamiContext.Default;

        RasterInfo info = Raster.Probe(file, PsdFormat.Info, context, options);
        using Raster raster = Raster.Load(file, PsdFormat.Info, context, options);

        Assert.Equal(info.Layout, raster.Layout);
    }

    [Fact]
    public void ConvertedCmykLayersReturnTheirTemporaryPixels()
    {
        Live source = new();
        Rec layer = new(4, 4, Channels: [(0, Raw(16, 10)), (1, Raw(16, 20)), (2, Raw(16, 30)), (3, Raw(16, 40))]);
        using (PsdImage.ReadLayers<Rgba8>(new MemoryStream(File([layer], mode: 4)), context: EgamiContext.Default with { Memory = source }))
        {
        }

        Assert.Equal(0, source.Count);
    }

    private sealed class Live : IPixelMemorySource
    {
        private int _count;

        public int MaxBlockBytes => PooledPixelMemorySource.Shared.MaxBlockBytes;

        public int Count => _count;

        public IMemoryOwner<byte> Allocate(int byteLength, ClearMode clear)
        {
            _count++;
            return new Owner(PooledPixelMemorySource.Shared.Allocate(byteLength, clear), this);
        }

        private sealed class Owner(IMemoryOwner<byte> inner, Live source) : IMemoryOwner<byte>
        {
            private IMemoryOwner<byte>? _inner = inner;

            public Memory<byte> Memory => _inner!.Memory;

            public void Dispose()
            {
                if (_inner is not null)
                {
                    _inner.Dispose();
                    _inner = null;
                    source._count--;
                }
            }
        }
    }

    private static Rec Byte(byte value, int size = 4) =>
        new(size, size, Channels: [(0, Raw(size * size, value)), (1, Raw(size * size, value)), (2, Raw(size * size, value))]);

    private static int Gray(byte[] file)
    {
        using PsdDocument document = Read(file);
        using Raster flat = document.Flatten();
        using Raster<Rgb8> pixels = flat.As<Rgb8>();
        return pixels.Row(1)[1].R;
    }

    private static Rec Floats(float value, float alpha = 1) => Floats(value, value, value, alpha);

    private static Rec Floats(float r, float g, float b, float alpha = 1)
    {
        static byte[] Channel(float v)
        {
            byte[] data = new byte[2 + (16 * 4)];
            for (int i = 0; i < 16; i++)
            {
                BinaryPrimitives.WriteSingleBigEndian(data.AsSpan(2 + (4 * i)), v);
            }

            return data;
        }

        return new Rec(4, 4, Channels: [(-1, Channel(alpha)), (0, Channel(r)), (1, Channel(g)), (2, Channel(b))]);
    }

    private static Rec Exposure(float stops)
    {
        byte[] data = new byte[14];
        data[1] = 1;
        BinaryPrimitives.WriteSingleBigEndian(data.AsSpan(2), stops);
        BinaryPrimitives.WriteSingleBigEndian(data.AsSpan(10), 1);
        return new Rec(Blocks: [("expA", data)]);
    }

    private static RgbF32 Pixel(byte[] file)
    {
        using PsdDocument document = Read(file);
        using Raster flat = document.Flatten();
        using Raster<RgbF32> pixels = flat.As<RgbF32>();
        return pixels.Row(1)[1];
    }
}

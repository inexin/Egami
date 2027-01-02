using System.Buffers.Binary;
using System.Diagnostics;

using Egami.Formats.Layers;
using Egami.Formats.Psd;
using Egami.Metadata;
using Egami.Operations;
using Egami.Pixels;

using static Egami.Tests.Formats.Psd.PsdDescriptorWriter;

namespace Egami.Tests.Formats.Psd;

/// <summary>Layers' limits, damaged records and masks, on files written here byte by byte.</summary>
public class PsdLimitTests
{
    private static readonly Rgba8 White = new(255, 255, 255, 255);

    [Fact]
    public void EmptyDeflateDataIsDamage()
    {
        using PsdDocument document = Read(File([new(4, 4, Channels: [(0, [0, 2]), (1, Raw(16, 1)), (2, Raw(16, 1))])]));
        Assert.Contains(document.Metadata.Warnings, w => w.Id == "Psd.LayerDataDamaged");
    }

    [Fact]
    public void LayerPixelsAreLimitedTogether()
    {
        // 300 layers of 100 × 100 pixels, more than 256 times MaxPixels, with no data.
        Rec[] layers = [.. Enumerable.Range(0, 300).Select(_ => new Rec(100, 100, Channels: [(0, [0, 0])]))];
        EgamiContext context = new() { Limits = SafetyLimits.Default with { MaxPixels = 10_000 } };
        LimitExceededException error = Assert.Throws<LimitExceededException>(() => Read(File(layers), context).Dispose());
        Assert.Equal(nameof(SafetyLimits.MaxPixels), error.LimitName);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExtraPlanesCountTowardTheLimit(bool realMask)
    {
        // Each layer alone, with its mask, stays within the limit; the real mask or the channels given again take it past.
        Rec layer = realMask
            ? new(100, 100, Channels: [(0, [0, 0]), (-3, [0, 0])], Mask: (1, 1, 0), Real: (100, 100))
            : new(100, 100, Channels: [(0, [0, 0]), (0, [0, 0]), (0, [0, 0])]);
        Rec[] layers = [.. Enumerable.Range(0, 150).Select(_ => layer)];
        EgamiContext context = new() { Limits = SafetyLimits.Default with { MaxPixels = 10_000 } };
        LimitExceededException error = Assert.Throws<LimitExceededException>(() => Read(File(layers), context).Dispose());
        Assert.Equal(nameof(SafetyLimits.MaxPixels), error.LimitName);
    }

    [Trait("Category", "Timing")]
    [Fact]
    public void PatternTablesWithNoLayerToKeepThemCostLittle()
    {
        // 30,000 empty layers, none with a pattern or effects, and 200,000 pattern blocks of one byte.
        byte[] block = [.. "8BIMPatt"u8, 0, 0, 0, 1, 0, 0];
        byte[] blocks = [.. Enumerable.Range(0, 200_000).SelectMany(_ => block)];
        byte[] file = File([.. Enumerable.Range(0, 30_000).Select(_ => new Rec())], global: blocks);
        Stopwatch watch = Stopwatch.StartNew();
        using PsdDocument document = Read(file);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"Reading took {watch.Elapsed}.");
    }

    [Fact]
    public void ChannelDataIsNotHeldBeforeItArrives()
    {
        // A PSB channel said to be 200 million bytes long in a stream that cannot seek and ends after a few.
        byte[] file = File([new(4, 4, Channels: [(0, Raw(16, 1))], Length: 200_000_000)], big: true, sections: 300_000_000);
        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<CorruptDataException>(() => PsdImage.ReadLayers(new ForwardOnly(file)).Dispose());
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 40_000_000);
    }

    [Fact]
    public void ALayersPlanesCountTogether()
    {
        // Four planes of a million bytes each, under a budget of three million.
        (short, byte[])[] channels = [(-1, [0, 0]), (0, [0, 0]), (1, [0, 0]), (2, [0, 0])];
        byte[] file = File([new(1000, 1000, Channels: channels, Section: 1)]);
        EgamiContext context = new() { Limits = SafetyLimits.Default with { MaxTotalBytes = 3_000_000 } };
        LimitExceededException error = Assert.Throws<LimitExceededException>(() => Read(file, context).Dispose());
        Assert.Equal(nameof(SafetyLimits.MaxTotalBytes), error.LimitName);
    }

    [Fact]
    public void NestedListsStopAtTheDepthLimit()
    {
        object list = true;
        for (int i = 0; i < 100; i++)
        {
            list = new object[] { list };
        }

        Assert.Null(PsdDescriptor.ReadVersioned(Versioned(new Desc("null", [("test", list)]))));
        Assert.NotNull(PsdDescriptor.ReadVersioned(Versioned(new Desc("null", [("test", new object[] { new object[] { true } })]))));
    }

    [Fact]
    public void ARecordWithTooLittleExtraDataIsDamage()
    {
        byte[] file = File([Solid(4, 9) with { Extra = 0 }]);
        using (PsdDocument document = Read(file))
        {
            Assert.Contains(document.Metadata.Warnings, w => w.Id == "Psd.LayersDamaged");
        }

        Assert.Equal(4, Raster.Probe(new MemoryStream(file)).Width);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LongNamesAndRangesAreLimitedAsMetadata(bool name)
    {
        // A record of 100 million bytes of name or blending ranges in a stream that cannot seek and ends at once.
        byte[] luni = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(luni, 50_000_000);
        Rec layer = name
            ? new(4, 4, Extra: 200_000_000, Tail: [.. "8BIMluni"u8, .. U32(100_000_004), .. luni])
            : new(4, 4, Extra: 200_000_000, Ranges: 100_000_000);
        byte[] file = File([layer], sections: 300_000_000);
        LimitExceededException error = Assert.Throws<LimitExceededException>(() => PsdImage.ReadLayers(new ForwardOnly(file)).Dispose());
        Assert.Equal(nameof(SafetyLimits.MaxMetadataBytes), error.LimitName);
    }

    [Fact]
    public void CurvesForMoreChannelsThanADocumentHasAreLeftOut()
    {
        // Version 4 with a count of 1000 curves, each of no points.
        byte[] data = new byte[7 + 2000];
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(1), 4);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(3), 1000);
        Assert.Null(Adjustment("curv", data));
    }

    [Fact]
    public void AHueRangeAcrossZeroDegreesMatches()
    {
        // Reds (315, 345, 15, 45) turned by 120 degrees and lightened.
        byte[] data = new byte[4 + 12 + (6 * 14)];
        int[] reds = [315, 345, 15, 45, 120, 0, 50];
        BinaryPrimitives.WriteInt16BigEndian(data, 2);
        for (int i = 0; i < reds.Length; i++)
        {
            BinaryPrimitives.WriteInt16BigEndian(data.AsSpan(16 + (2 * i)), (short)reds[i]);
        }

        PsdAdjustment adjustment = Adjustment("hue2", data)!;
        (float r, float g, float b) = (1, 0, 0);
        adjustment.Apply(ref r, ref g, ref b);
        Assert.Equal(0.5f, r, 1e-5f);
        Assert.Equal(1f, g, 1e-5f);

        // A gray has no hue: the range leaves it.
        (r, g, b) = (0.5f, 0.5f, 0.5f);
        adjustment.Apply(ref r, ref g, ref b);
        Assert.Equal((0.5f, 0.5f, 0.5f), (r, g, b));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LayersClippedToAHiddenBaseAreHidden(bool group)
    {
        Rec[] hidden = group
            ? [new(Section: 3), Solid(4, 0), new(Section: 1, Hidden: true)]
            : [new(Hidden: true, Blocks: [("nvrt", [])])];
        byte[] file = File([Solid(4, 255), .. hidden, Solid(4, 0) with { Clipped = true }]);
        using PsdDocument document = Read(file);
        using Raster flat = document.Flatten();
        using Raster<Rgba8> pixels = flat.As<Rgba8>();
        Assert.Equal(White, pixels.Row(1)[1]);
    }

    [Fact]
    public void AnEmptyMaskThatHidesAllHidesTheLayer()
    {
        Rec masked = Solid(4, 0) with { Mask = (0, 0, 0) };
        using PsdDocument document = Read(File([Solid(4, 255), masked]));
        Assert.NotNull(document.Layers[1].Mask);
        using Raster flat = document.Flatten();
        using Raster<Rgba8> pixels = flat.As<Rgba8>();
        Assert.Equal(White, pixels.Row(1)[1]);
    }

    [Fact]
    public void AOneBitMaskIsUnpacked()
    {
        Rec layer = new(1000, 1, Channels: [(0, Raw(125, 0)), (-2, Raw(125, 0))], Mask: (1000, 1, 255));
        using PsdDocument document = Read(File([layer], 1000, 1, depth: 1, mode: 0));
        Assert.NotNull(document.Layers[0].Mask);
    }

    [Fact]
    public void LayersFlattenedTogetherAreLimited()
    {
        // 300 fill layers, each covering the canvas, more than 256 times MaxPixels.
        byte[] color = Versioned(new Desc("null", [("Clr ", new Desc("RGBC", ("Rd  ", 255.0), ("Grn ", 0.0), ("Bl  ", 0.0)))]));
        Rec[] fills = [.. Enumerable.Range(0, 300).Select(_ => new Rec(Blocks: [("SoCo", color)]))];
        EgamiContext context = new() { Limits = SafetyLimits.Default with { MaxPixels = 10_000 } };
        using PsdDocument document = Read(File(fills, 100, 100), context);
        LimitExceededException error = Assert.Throws<LimitExceededException>(() => document.Flatten().Dispose());
        Assert.Equal(nameof(SafetyLimits.MaxPixels), error.LimitName);
    }

    [Trait("Category", "Timing")]
    [Fact]
    public void EmptyGroupsCostLittle()
    {
        Rec[] groups = [.. Enumerable.Range(0, 60).SelectMany(_ => new Rec[] { new(Section: 3), new(Section: 1) })];
        using PsdDocument document = Read(File(groups, 2000, 2000));
        Stopwatch clock = Stopwatch.StartNew();
        using Raster flat = document.Flatten();
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(4), $"{clock.Elapsed}");
    }

    [Trait("Category", "Timing")]
    [Fact]
    public void EmptyStackGroupsCostLittle()
    {
        StackFlattener flattener = new(2000, 2000, EgamiContext.Default, new WarningList());
        StackLayer group = new("Group", 1, BlendMode.SourceOver, IsVisible: true);
        Stopwatch clock = Stopwatch.StartNew();
        for (int i = 0; i < 50; i++)
        {
            flattener.BeginGroup(group);
            flattener.EndGroup();
        }

        using Raster flat = flattener.Finish(8);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(4), $"{clock.Elapsed}");
    }

    [Trait("Category", "Timing")]
    [Fact]
    public void EmptyVectorSubpathsCostLittle()
    {
        // 1000 subpaths of no knots, each its own shape.
        byte[] data = Path([.. Enumerable.Range(0, 1000).Select(_ => Record(0, 0, 1))]);
        Stopwatch clock = Stopwatch.StartNew();
        float[] mask = PsdVectorMask.Rasterize(data, 2000, 2000)!;
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"{clock.Elapsed}");
        Assert.Equal(0, mask[0]);
        System.Buffers.ArrayPool<float>.Shared.Return(mask);
    }

    [Fact]
    public void FarKnotsTakeLittleMemory()
    {
        // 2000 knots, up and down by 127 times the canvas.
        byte[] data = Path(
        [
            Record(0, 2000, 1),
            .. Enumerable.Range(0, 2000).Select(i => Knot(i % 2 == 0 ? 127 : -127, (i % 100) / 100.0)),
        ]);
        float[] warm = PsdVectorMask.Rasterize(data, 100, 100)!;
        System.Buffers.ArrayPool<float>.Shared.Return(warm);
        long before = GC.GetAllocatedBytesForCurrentThread();
        float[] mask = PsdVectorMask.Rasterize(data, 100, 100)!;
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 4_000_000);
        System.Buffers.ArrayPool<float>.Shared.Return(mask);
    }

    private static PsdAdjustment? Adjustment(string key, byte[] data)
    {
        PsdLayerRecord record = new() { Info = new PsdLayer("Adjustment", default, 1, "norm", null, true, false, PsdLayerKind.Layer, 0) };
        record.Keys.Add(key);
        record.Blocks[key] = data;
        return PsdAdjustment.Of(record, false, EgamiContext.Default);
    }

    internal static byte[] Path(byte[][] records) => [0, 0, 0, 3, 0, 0, 0, 0, .. records.SelectMany(r => r)];

    internal static byte[] Record(int selector, int count, int operation)
    {
        byte[] record = new byte[26];
        BinaryPrimitives.WriteUInt16BigEndian(record, (ushort)selector);
        BinaryPrimitives.WriteUInt16BigEndian(record.AsSpan(2), (ushort)count);
        BinaryPrimitives.WriteInt16BigEndian(record.AsSpan(4), (short)operation);
        return record;
    }

    /// <summary>A knot whose three points are the same, in fractions of the canvas.</summary>
    internal static byte[] Knot(double y, double x)
    {
        byte[] record = new byte[26];
        record[1] = 1;
        for (int p = 2; p < 26; p += 8)
        {
            BinaryPrimitives.WriteInt32BigEndian(record.AsSpan(p), (int)(y * 16777216));
            BinaryPrimitives.WriteInt32BigEndian(record.AsSpan(p + 4), (int)(x * 16777216));
        }

        return record;
    }

    internal static PsdDocument Read(byte[] file, EgamiContext? context = null) => PsdImage.ReadLayers(new MemoryStream(file), context: context);

    /// <summary>A raw channel of <paramref name="count"/> bytes of <paramref name="value"/>, after its compression code.</summary>
    internal static byte[] Raw(int count, byte value) => [0, 0, .. Enumerable.Repeat(value, count)];

    /// <summary>A layer of one gray over a square canvas.</summary>
    private static Rec Solid(int size, byte value) =>
        new(size, size, Channels: [(0, Raw(size * size, value)), (1, Raw(size * size, value)), (2, Raw(size * size, value))]);

    private static byte[] U32(long value)
    {
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)value);
        return bytes;
    }

    /// <summary>
    /// A layer record at the canvas's corner: its size, channels (compression code and data), section, blocks, mask (width,
    /// height and default color; channel −2 with no data is added when it has no channel). <paramref name="Length"/> replaces
    /// the channels' declared length, <paramref name="Extra"/> the extra data's, <paramref name="Ranges"/> the blending
    /// ranges', and <paramref name="Tail"/> ends the extra data.
    /// </summary>
    internal sealed record Rec(
        int Width = 0, int Height = 0, (short Id, byte[] Data)[]? Channels = null, int Section = 0, bool Clipped = false, bool Hidden = false,
        (string Key, byte[] Data)[]? Blocks = null, (int Width, int Height, byte Color)? Mask = null, long? Length = null, long? Extra = null,
        long? Ranges = null, byte[]? Tail = null, string Blend = "norm", byte Opacity = 255, uint[]? BlendIf = null, (int Width, int Height)? Real = null, byte MaskFlags = 0);

    internal static byte[] File(Rec[] layers, int width = 4, int height = 4, int depth = 8, int mode = 3, bool big = false, long? sections = null, byte[]? resources = null, byte[]? global = null)
    {
        using MemoryStream info = new();
        void I16(int v) { Span<byte> b = stackalloc byte[2]; BinaryPrimitives.WriteInt16BigEndian(b, (short)v); info.Write(b); }
        void I32(long v) => info.Write(U32(v));
        void Length(Stream to, long v)
        {
            if (big)
            {
                to.Write(U32(v >> 32));
            }

            to.Write(U32(v));
        }

        I16(layers.Length);
        List<byte[]> data = [];
        foreach (Rec layer in layers)
        {
            List<(short Id, byte[] Data)> channels = [.. layer.Channels ?? []];
            if (layer.Mask is not null && !channels.Exists(c => c.Id == -2))
            {
                channels.Add((-2, [0, 0]));
            }

            I32(0);
            I32(0);
            I32(layer.Height);
            I32(layer.Width);
            I16(channels.Count);
            foreach ((short id, byte[] bytes) in channels)
            {
                I16(id);
                Length(info, layer.Length ?? bytes.Length);
                data.Add(bytes);
            }

            info.Write("8BIM"u8);
            info.Write(System.Text.Encoding.ASCII.GetBytes(layer.Blend));
            info.Write([layer.Opacity, (byte)(layer.Clipped ? 1 : 0), (byte)(layer.Hidden ? 2 : 0), 0]);

            using MemoryStream extra = new();
            if (layer.Mask is (int maskWidth, int maskHeight, byte color))
            {
                extra.Write(U32(layer.Real is null ? 20 : 36));
                extra.Write(U32(0));
                extra.Write(U32(0));
                extra.Write(U32(maskHeight));
                extra.Write(U32(maskWidth));
                if (layer.Real is (int realWidth, int realHeight))
                {
                    extra.Write([color, 0, 0, color, 0, 0, 0, 0, 0, 0, 0, 0]);
                    extra.Write(U32(realHeight));
                    extra.Write(U32(realWidth));
                }
                else
                {
                    extra.Write([color, layer.MaskFlags, 0, 0]);
                }
            }
            else
            {
                extra.Write(U32(0));
            }

            extra.Write(U32(layer.Ranges ?? (layer.BlendIf?.Length * 4) ?? 0));
            foreach (uint range in layer.BlendIf ?? [])
            {
                extra.Write(U32(range));
            }

            if (layer.Ranges is null)
            {
                extra.Write([1, (byte)'L', 0, 0]);
                if (layer.Section != 0)
                {
                    extra.Write("8BIMlsct"u8);
                    extra.Write(U32(4));
                    extra.Write(U32(layer.Section));
                }

                foreach ((string key, byte[] bytes) in layer.Blocks ?? [])
                {
                    extra.Write("8BIM"u8);
                    extra.Write(System.Text.Encoding.ASCII.GetBytes(key));
                    extra.Write(U32(bytes.Length));
                    extra.Write(bytes);
                }

                extra.Write(layer.Tail ?? []);
            }

            I32(layer.Extra ?? extra.Length);
            if (layer.Extra != 0)
            {
                extra.WriteTo(info);
            }
        }

        data.ForEach(bytes => info.Write(bytes));
        if (info.Length % 2 == 1)
        {
            info.WriteByte(0);
        }

        using MemoryStream file = new();
        void U16(int v) { Span<byte> b = stackalloc byte[2]; BinaryPrimitives.WriteUInt16BigEndian(b, (ushort)v); file.Write(b); }
        file.Write("8BPS"u8);
        U16(big ? 2 : 1);
        file.Write(new byte[6]);
        int colors = mode switch { 3 or 9 => 3, 4 => 4, _ => 1 };
        U16(colors);
        file.Write(U32(height));
        file.Write(U32(width));
        U16(depth);
        U16(mode);
        file.Write(U32(0));
        file.Write(U32(resources?.Length ?? 0));
        file.Write(resources ?? []);
        Length(file, sections ?? (big ? 8 : 4) + info.Length + 4 + (global?.Length ?? 0));
        Length(file, sections is long all ? all - 100 : info.Length);
        info.WriteTo(file);
        if (sections is null)
        {
            file.Write(U32(0));
            file.Write(global ?? []);
            U16(0);
            file.Write(new byte[colors * height * (depth == 1 ? (width + 7) / 8 : width * (depth / 8))]);
        }

        return file.ToArray();
    }

    private sealed class ForwardOnly(byte[] data) : MemoryStream(data, writable: false)
    {
        public override bool CanSeek => false;
    }
}

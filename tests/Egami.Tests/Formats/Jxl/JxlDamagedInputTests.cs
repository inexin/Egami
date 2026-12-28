using System.IO.Compression;

using Egami.Formats;
using Egami.Formats.Jxl;
using Egami.Pixels;
using Egami.Streaming;

namespace Egami.Tests.Formats.Jxl;

/// <summary>What the JPEG XL reader checks in a file's boxes, color profile and codestream before it works from them.</summary>
public class JxlDamagedInputTests
{
    private static readonly string Images = Path.Combine(AppContext.BaseDirectory, "images");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AProfileForOtherChannelsThanTheImagesIsLeftAside(bool lossless)
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(16, 16, new Rgb8(200, 100, 50));
        raster.Metadata.IccProfile = File.ReadAllBytes(Path.Combine(Images, "icc", "ncolor", "7clr-mab-v4.icc"));
        byte[] file = Save(raster, new JxlWriterOptions { Lossless = lossless });

        using Raster loaded = Raster.Load(file);
        using Raster linear = Raster.Load(file, options: new JxlReaderOptions { LinearOutput = true });

        Assert.True(loaded.Metadata.IccProfile.IsEmpty);
        Assert.Null(Assert.Single(loaded.Metadata.Warnings, w => w.Id == "Jxl.IccProfileIgnored").Offset);
        Assert.Null(Assert.Single(linear.Metadata.Warnings, w => w.Id == "Jxl.IccProfileIgnored").Offset);
        using Raster<Rgb8> back = loaded.As<Rgb8>();
        Assert.InRange(back.GetPixel(3, 3).R, 195, 205);
    }

    [Fact]
    public void BrobBoxesDroppedOverTheLimitAreNotAllOpened()
    {
        byte[] box = Brob("xml ", new byte[2 << 20]);
        byte[] file = Container([Box("jxlc", SmallCodestream()), .. Enumerable.Repeat(box, 8)]);
        EgamiContext context = new() { Limits = SafetyLimits.Default with { MaxMetadataBytes = 1 << 20 } };

        using Raster loaded = Raster.Load(file, context);

        Assert.Single(loaded.Metadata.Warnings, w => w.Message.Contains("opens to more", StringComparison.Ordinal));
        Assert.Contains(loaded.Metadata.Warnings, w => w.Message.Contains("was not opened", StringComparison.Ordinal));
    }

    [Fact]
    public void AGainMapThatIsAContainerIsDropped()
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(8, 8, new Rgb8(9, 9, 9));
        raster.Metadata.GainMap = new Egami.Colors.GainMap(new Egami.Colors.GainMapInfo(), Raster.Create<Gray8>(8, 8, new Gray8(77)));
        byte[] written = Save(raster, new JxlWriterOptions { Lossless = true });

        // The bundle's head (version, ISO metadata, no color encoding, no profile), then a whole container in place of the map.
        int at = written.AsSpan().IndexOf("jhgm"u8) + 4;
        int iso = (written[at + 1] << 8) | written[at + 2];
        byte[] bundle = [0, written[at + 1], written[at + 2], .. written.AsSpan(at + 3, iso), 0, 0, 0, 0, 0, .. Container([Box("jxlc", SmallCodestream())])];
        using Raster loaded = Raster.Load(Container([Box("jhgm", bundle), Box("jxlc", SmallCodestream())]));

        Assert.Null(loaded.Metadata.GainMap);
        Assert.Contains(loaded.Metadata.Warnings, w => w.Id == "Jxl.GainMapDropped");
    }

    [Fact]
    public void AProfileRebuildingPastItsSizeStopsThere()
    {
        // No tags named by count, then 200,000 commands of 36 bytes each against a declared size of 200.
        byte[] stream = IccStream(200, [1, .. Enumerable.Repeat((byte)2, 200_000)], new byte[128]);
        JxlBitReader reader = new(new byte[16], 0, 16);

        long before = GC.GetAllocatedBytesForCurrentThread();
        CorruptDataException e = Assert.Throws<CorruptDataException>(() => JxlIcc.Decode(stream, reader));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Contains("more than", e.Message, StringComparison.Ordinal);
        Assert.True(allocated < 1_000_000, $"{allocated:N0} bytes allocated");
    }

    [Fact]
    public void ManyPredictedRunsTakeNoMoreStackThanOne()
    {
        // Predicted runs of no bytes, then one byte: 129 in all.
        byte[] runs = [.. Enumerable.Range(0, 100_000).SelectMany(_ => new byte[] { 4, 0, 0 })];
        byte[] stream = IccStream(129, [0, .. runs, 1, 1], new byte[129]);
        byte[]? profile = null;
        Thread thread = new(() => profile = JxlIcc.Decode(stream, new JxlBitReader(new byte[16], 0, 16)), 256 * 1024);

        thread.Start();
        thread.Join();

        Assert.Equal(129, profile!.Length);
    }

    [Fact]
    public void TransformsMayNotMakeFarMoreSamplesThanTheStreamCodes()
    {
        JxlBitWriter w = new();
        w.WriteBool(true); // global tree
        w.WriteBool(true); // default weighted predictor
        w.WriteU32(new JxlU32(0, 0, 1, 0, 2, 4, 18, 8), 100);
        for (int i = 0; i < 100; i++)
        {
            // A palette of one channel after the meta channels before it, with one color, a delta.
            w.Write(1, 2);
            w.WriteU32(new JxlU32(0, 3, 8, 6, 72, 10, 1096, 13), (uint)i);
            w.WriteU32(new JxlU32(1, 0, 3, 0, 4, 0, 1, 13), 1);
            w.WriteU32(new JxlU32(0, 8, 256, 10, 1280, 12, 5376, 16), 1);
            w.WriteU32(new JxlU32(0, 0, 1, 8, 257, 10, 1281, 16), 1);
            w.Write(6, 4);
        }

        w.ZeroPadToByte();
        byte[] data = w.ToArray();

        CorruptDataException e = Assert.Throws<CorruptDataException>(() =>
            JxlModularImage.Read(new JxlBitReader(data, 0, data.Length), [new JxlChannel(256, 256, 0, 0)], null, 8, SafetyLimits.Default));

        Assert.Contains("transforms", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ABlockContextMapHasAtMostSixteenClusters()
    {
        JxlBitWriter w = new();
        w.WriteU32(new JxlU32(1, 11, 2049, 11, 4097, 12, 8193, 16), 100);
        w.WriteU32(new JxlU32(16, 0, 1, 5, 1, 8, 1, 16), 16);
        w.WriteBool(false); // not the default block context map
        w.Write(0, 12); // no LF thresholds
        w.Write(0, 4); // no quantization field thresholds
        JxlEntropyCode.WriteContextMap(w, [.. Enumerable.Range(0, 39).Select(i => (byte)(i % 17))], 17);
        w.WriteBool(true); // default chroma from luma
        w.ZeroPadToByte();
        byte[] data = w.ToArray();

        CorruptDataException e = Assert.Throws<CorruptDataException>(() => JxlVarDctGlobal.Read(new JxlBitReader(data, 0, data.Length)));

        Assert.Contains("clusters", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnIncrementalDownscaledDecodeGivesWhatLoadGives()
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(640, 480, new Rgb8(40, 90, 160));
        byte[] file = Save(raster, new JxlWriterOptions { Lossless = false });
        JxlReaderOptions options = new() { MaxDownscale = 8 };
        using Raster<Rgb8> loaded = Raster.Load<Rgb8>(file, options: options);

        using RasterDecoder decoder = RasterDecoder.OpenIncremental(null, options);
        decoder.Append(file.AsSpan(0, file.Length / 2));
        decoder.Append(file.AsSpan(file.Length / 2));
        decoder.EndOfInput();
        using Raster<Rgb8>? frame = decoder.ReadFrame<Rgb8>();

        Assert.Equal((loaded.Width, loaded.Height), (frame!.Width, frame.Height));
        Assert.Equal(loaded.GetPixel(5, 5), frame.GetPixel(5, 5));
    }

    /// <summary>Makes an ICC command stream: the output's size, the commands' size, the commands and the data.</summary>
    private static byte[] IccStream(int outputSize, byte[] commands, byte[] data) => [.. Varint(outputSize), .. Varint(commands.Length), .. commands, .. data];

    private static byte[] Varint(int value)
    {
        List<byte> bytes = [];
        while (value > 127)
        {
            bytes.Add((byte)(value | 128));
            value >>= 7;
        }

        bytes.Add((byte)value);
        return [.. bytes];
    }

    private static byte[] SmallCodestream()
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(1, 1, new Rgb8(1, 2, 3));
        return Save(raster, new JxlWriterOptions { Lossless = true, Effort = 1 });
    }

    private static byte[] Save(Raster raster, JxlWriterOptions options)
    {
        using MemoryStream stream = new();
        raster.Save(stream, JxlFormat.Info, options);
        return stream.ToArray();
    }

    private static byte[] Box(string type, byte[] payload)
    {
        int size = payload.Length + 8;
        return [(byte)(size >> 24), (byte)(size >> 16), (byte)(size >> 8), (byte)size, .. System.Text.Encoding.Latin1.GetBytes(type), .. payload];
    }

    private static byte[] Brob(string type, byte[] payload)
    {
        using MemoryStream packed = new();
        using (BrotliStream brotli = new(packed, CompressionLevel.Fastest, leaveOpen: true))
        {
            brotli.Write(payload);
        }

        return Box("brob", [.. System.Text.Encoding.Latin1.GetBytes(type), .. packed.ToArray()]);
    }

    private static byte[] Container(IEnumerable<byte[]> boxes) =>
        [.. JxlContainer.Signature, .. Box("ftyp", [.. "jxl "u8, 0, 0, 0, 0, .. "jxl "u8]), .. boxes.SelectMany(b => b)];
}

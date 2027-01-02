using System.Diagnostics;
using System.Text;

using Egami.Formats;
using Egami.Formats.Jpeg;
using Egami.Metadata;
using Egami.Pixels;
using Egami.Streaming;

using Xunit;

namespace Egami.Tests.Formats.Jpeg;

public class JpegRulesTests
{
    private static readonly string GainMaps = Path.Combine(AppContext.BaseDirectory, "images", "gainmap");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheReadAheadForSeveralCoresIsSkippedWhenTheLimitHasNoRoom(bool progressive)
    {
        using Raster<Rgb8> image = Raster.Create<Rgb8>(1024, 1024, new Rgb8(90, 120, 200));
        byte[] jpeg = Save(image, new JpegWriterOptions { RestartInterval = progressive ? 0 : 64, Progressive = progressive });
        byte[] file = [.. jpeg, .. new byte[8 << 20]];
        EgamiContext context = new() { MaxParallelism = 4, Limits = new SafetyLimits { MaxTotalBytes = 8 << 20 } };

        using Raster back = Raster.Load(new MemoryStream(file), context);

        Assert.Equal(1024, back.Width);
    }

    [Fact]
    public void ARefinementScanDoesNotWritePastItsBand()
    {
        byte[] quant = new byte[65];
        quant.AsSpan(1).Fill(255);
        byte[] table = new byte[18];
        table[0] = 0x10;
        table[1] = 1;
        byte[] run = [.. table];
        run[17] = 0xE1;
        using JpegBuilder builder = new JpegBuilder()
            .Segment(0xDB, quant)
            .Frame(0xC2, 8, 8, 8, (1, 1, 1))
            .Huffman(0, 0)
            .Segment(0xC4, table)
            .Segment(0xDA, [1, 1, 0x00, 0, 0, 0x00])
            .Raw(0x7F)
            .Segment(0xDA, [1, 1, 0x00, 1, 5, 0x01])
            .Raw(0x7F)
            .Segment(0xC4, run)
            .Segment(0xDA, [1, 1, 0x00, 1, 5, 0x10])
            .Raw(0x7F, 0xFF, 0xD9);

        using Raster<Gray8> back = Raster.Load<Gray8>(builder.ToArray());

        for (int y = 0; y < 8; y++)
        {
            foreach (Gray8 pixel in back.Row(y))
            {
                Assert.Equal(128, pixel.L);
            }
        }
    }

    [Fact]
    public void EmbeddedDecodesGiveTheirBuffersBack()
    {
        using MemoryStream stream = new();
        JpegLosslessWriter.Write(stream, new ushort[64], 1, 8, 8, 1);
        byte[] jpeg = stream.ToArray();
        EgamiContext context = new() { MaxParallelism = 1 };
        JpegEmbedded.DecodeLosslessSamples(default, jpeg, context, out _, TestContext.Current.CancellationToken);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            JpegEmbedded.DecodeLosslessSamples(default, jpeg, context, out _, TestContext.Current.CancellationToken);
        }

        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 100 * 32 * 1024);
    }

    [Fact]
    public void AnXmpGainMapWithAGammaOfZeroIsDroppedWithAWarning()
    {
        using Raster source = Raster.Load(Path.Combine(GainMaps, "uhdr-default.jpg"));
        using MemoryStream stream = new();
        source.Save(stream, JpegFormat.Info);
        byte[] file = stream.ToArray();

        // Without the ISO 21496-1 segments the XMP is what is read.
        for (int at; (at = file.AsSpan().IndexOf("urn:iso:std:iso:ts:21496"u8)) >= 0;)
        {
            file[at] = (byte)'x';
        }

        int gamma = file.AsSpan().IndexOf("hdrgm:Gamma>"u8);
        Assert.True(gamma > 0);
        file[gamma + "hdrgm:Gamma>".Length] = (byte)'0';

        using Raster back = Raster.Load(file);

        Assert.Null(back.Metadata.GainMap);
        Assert.Contains(back.Metadata.Warnings, w => w.Id == "Jpeg.GainMapDropped");
    }

    [Fact]
    public void AGainMapsPropertiesHaveTheirUsualPrefixes()
    {
        using Raster source = Raster.Load(Path.Combine(GainMaps, "uhdr-default.jpg"));

        string file = Encoding.Latin1.GetString(Save(source, new JpegWriterOptions()));

        foreach (string name in new[] { "hdrgm:Version", "hdrgm:GainMapMax", "Container:Directory", "Container:Item", "Item:Semantic", "Item:Length" })
        {
            Assert.Contains(name, file, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void AJfifSegmentMeansYCbCrWhateverAdobeSays()
    {
        using JpegBuilder builder = new JpegBuilder().Jfif(0, 1, 1).Adobe(0).Quant(0, 75).Frame(0xC0, 8, 8, 8, (1, 1, 1), (2, 1, 1), (3, 1, 1)).Huffman(0, 0).Huffman(1, 0);

        using Raster raster = Raster.Load(builder.Scan(1, 2, 3));

        Assert.Equal(JpegColorSpace.YCbCr, Assert.IsType<JpegDetails>(raster.Metadata.FormatDetails).ColorSpace);
    }

    [Theory]
    [InlineData(-5000)]
    [InlineData(65536)]
    [InlineData(int.MaxValue)]
    public void ARestartIntervalOutOfRangeIsRefused(int interval)
    {
        using MemoryStream stream = new();

        Assert.Throws<ArgumentOutOfRangeException>(() => JpegLosslessWriter.Write(stream, new ushort[64], 1, 8, 8, 1, interval));
        Assert.Equal(0, stream.Length);
    }

    [Fact]
    public void ARestartMarkerWithoutAnIntervalEndsALosslessScan()
    {
        using MemoryStream stream = new();
        ushort[] samples = [.. Enumerable.Range(0, 64 * 64).Select(i => (ushort)((i * 97) & 255))];
        JpegLosslessWriter.Write(stream, samples, 1, 64, 8, 1);
        byte[] file = stream.ToArray();
        int scan = file.AsSpan().IndexOf([(byte)0xFF, (byte)0xDA]);
        int data = scan + 2 + (file[scan + 2] << 8) + file[scan + 3];
        byte[] cut = [.. file[..(data + 16)], 0xFF, 0xD0, .. file[(data + 16)..]];

        Assert.Throws<CorruptDataException>(() => Raster.Load(cut, options: new ReaderOptions { Recovery = RecoveryMode.Strict }).Dispose());
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void StrayBytesArrivingInPiecesAreLookedAtOnce()
    {
        byte[] piece = new byte[2048];
        using RasterDecoder decoder = RasterDecoder.OpenIncremental();
        decoder.Append([0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x02]);
        Stopwatch watch = Stopwatch.StartNew();
        for (int i = 0; i < 1024 && watch.Elapsed < TimeSpan.FromSeconds(5); i++)
        {
            decoder.Append(piece);
        }

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"{watch.Elapsed}");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnHdrLoadKeepsTheMetadataAPlainLoadKeeps(bool read)
    {
        string guid = new('A', 32);
        string standard = Packet($"xmlns:xmpNote=\"http://ns.adobe.com/xmp/note/\" xmpNote:HasExtendedXMP=\"{guid}\"");
        byte[] extended = Encoding.UTF8.GetBytes(Packet("xmlns:crs=\"http://ns.adobe.com/camera-raw-settings/1.0/\" crs:Version=\"1.0\""));
        ExifData exif = new();
        exif.Set(ExifKey.Software, "a test");
        byte[] iptc = [0x1C, 2, 120, 0, 5, .. "hello"u8];
        using JpegBuilder builder = new JpegBuilder()
            .Segment(0xE1, [.. "Exif\0\0"u8, .. exif.ToBytes().Span])
            .Xmp(standard)
            .ExtendedXmp(guid, extended.Length, 0, extended)
            .Segment(0xED, [.. "Photoshop 3.0\0"u8, .. PhotoshopResources.Create(iptc)])
            .Comment([.. "a comment"u8]);
        byte[] file = File.ReadAllBytes(Path.Combine(GainMaps, "uhdr-default.jpg"));
        byte[] marked = [.. builder.ToArray(), .. file[2..]];
        ReaderOptions options = new() { ReadMetadata = read };

        using Raster plain = Raster.Load(marked, options: options);
        using Raster hdr = Raster.Load(marked, options: options with { Hdr = new HdrDecode { Headroom = 4 } });

        Assert.Equal(PixelChannelType.Float16, hdr.Layout.ChannelType);
        Assert.Equal(plain.Metadata.Exif is null, hdr.Metadata.Exif is null);
        Assert.Equal(read, hdr.Metadata.Exif is not null);
        Assert.Equal(plain.Metadata.IptcBytes.ToArray(), hdr.Metadata.IptcBytes.ToArray());
        Assert.Equal(read, !hdr.Metadata.IptcBytes.IsEmpty);
        Assert.Equal(plain.Metadata.Text, hdr.Metadata.Text);
        Assert.Equal(plain.Metadata.Resolution, hdr.Metadata.Resolution);
        Assert.Equal(read, hdr.Metadata.XmpData?.GetText(new XmpName("http://ns.adobe.com/camera-raw-settings/1.0/", "Version")) == "1.0");
        Assert.Equal(read, !hdr.Metadata.Xmp.IsEmpty);
    }

    [Fact]
    public void ALongCommentIsSplitBetweenCharacters()
    {
        string comment = new('é', 40000);
        using Raster<Gray8> image = Raster.Create<Gray8>(8, 8);
        image.Metadata.Text.Add(new TextEntry("Comment", comment));
        byte[] saved = Save(image, new JpegWriterOptions());
        byte[] plain = Save(Raster.Create<Gray8>(8, 8), new JpegWriterOptions());
        using MemoryStream edited = new();
        Raster.EditMetadata(new MemoryStream(plain), edited, m => m.Text.Add(new TextEntry("Comment", comment)));

        foreach (byte[] file in new[] { saved, edited.ToArray() })
        {
            using Raster back = Raster.Load(file);
            Assert.Equal(comment, string.Concat(back.Metadata.Text.Where(t => t.Key == "Comment").Select(t => t.Value)));
        }
    }

    [Fact]
    public void AnExtendedXmpPartGivenTwiceDoesNotStandInForAMissingOne()
    {
        byte[] part = new byte[100];
        using JpegBuilder builder = JpegBuilder.Baseline(8, 8, (1, 1, 1));
        builder.ExtendedXmp(new string('A', 32), 200, 0, part).ExtendedXmp(new string('A', 32), 200, 0, part).Huffman(0, 0).Huffman(1, 0);

        using Raster raster = Raster.Load(builder.Scan(1));

        Assert.Contains(raster.Metadata.Warnings, w => w.Id == "Jpeg.ExtendedXmpIncomplete");
    }

    [Fact]
    public void ATransformKeepsItsScanWithinTenBlocksAUnit()
    {
        using JpegBuilder builder = JpegBuilder.Baseline(16, 16, (1, 2, 2), (2, 2, 2), (3, 2, 2));
        builder.Huffman(0, 0).Huffman(1, 0);
        for (byte id = 1; id <= 3; id++)
        {
            builder.Segment(0xDA, [1, id, 0x00, 0, 63, 0]).Raw(0x00);
        }

        using MemoryStream turned = new();
        JpegTransform.Apply(new MemoryStream(builder.Raw(0xFF, 0xD9).ToArray()), turned, new JpegTransformOptions { Operation = JpegTransformOperation.FlipHorizontal });

        using Raster<Rgb8> back = Raster.Load<Rgb8>(turned.ToArray());
        JpegDetails details = Assert.IsType<JpegDetails>(back.Metadata.FormatDetails);
        Assert.InRange(details.Components.Sum(c => c.HorizontalSampling * c.VerticalSampling), 3, 10);
        Assert.Equal((16, 16), (back.Width, back.Height));
        Assert.Equal(new Rgb8(128, 128, 128), back.Row(15)[15]);
    }

    private static string Packet(string attributes)
        => $"<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\"><rdf:Description rdf:about=\"\" {attributes}/></rdf:RDF></x:xmpmeta>";

    private static byte[] Save(Raster raster, JpegWriterOptions options)
    {
        using MemoryStream stream = new();
        raster.Save(stream, JpegFormat.Info, options);
        return stream.ToArray();
    }
}

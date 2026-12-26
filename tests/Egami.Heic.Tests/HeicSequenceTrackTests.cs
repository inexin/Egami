using Egami.Formats;
using Egami.Formats.Heic;
using Egami.Formats.Heif;
using Egami.Heic.Hevc;
using Egami.Pixels;
using Egami.Tests.Formats.Heif;

namespace Egami.Heic.Tests;

/// <summary>What a HEIC sequence takes from its tracks' boxes: color, frame delays and alpha.</summary>
public class HeicSequenceTrackTests
{
    private static readonly EgamiContext Context = new EgamiContext().WithHeic();

    // A 64 x 64 intra picture whose VUI says BT.709, full range: its hvcC box and its sample.
    private static (byte[] Configuration, byte[] Sample) Picture(int chroma = 1, int seed = 1)
    {
        HevcEncoderSettings s = new() { Width = 64, Height = 64, ChromaFormat = chroma, MatrixCoefficients = 1, FullRange = true };
        (ushort[][] planes, int[] strides) = HevcEncoderTests.Synthetic(s, seed);
        HevcEncodedPicture p = HevcEncoder.Encode(s, planes, strides, TestContext.Current.CancellationToken);
        return (HeifWriter.Box("hvcC", HevcParameterWriter.ConfigurationRecord(s, p.Vps, p.Sps, p.Pps)), HevcParameterWriter.LengthPrefixed(p.Slice));
    }

    // A file of tracks, each of samples in one chunk after the moov box; extra is what each trak has beside TestHeif's boxes.
    private static byte[] Sequence(params (byte[] Entry, byte[][] Samples, byte[][] Table, byte[] Reference)[] tracks)
    {
        byte[] Build(long at)
        {
            List<byte[]> boxes = [];
            for (int i = 0; i < tracks.Length; i++)
            {
                (byte[] entry, byte[][] samples, byte[][] table, byte[] reference) = tracks[i];
                byte[] sizes = HeifWriter.Box("stsz", [0, 0, 0, 0, .. TestHeif.U32(0), .. TestHeif.U32(samples.Length), .. samples.SelectMany(s => TestHeif.U32(s.Length))]);
                byte[] trak = TestHeif.Track(i + 1, "hvc1", entry, [sizes, TestHeif.OneChunk((uint)samples.Length), TestHeif.Chunk(at), .. table]);
                boxes.Add(reference.Length == 0 ? trak : HeifWriter.Box("trak", [.. trak.AsSpan(8), .. HeifWriter.Box("tref", reference)]));
                at += samples.Sum(s => s.Length);
            }

            return TestHeif.Sequence("hevc", [.. boxes]);
        }

        byte[] data = [.. tracks.SelectMany(t => t.Samples).SelectMany(s => s)];
        return [.. Build(Build(0).Length + 8), .. HeifWriter.Box("mdat", data)];
    }

    private static byte[] Table(string type, params (int Count, int Value)[] entries) =>
        HeifWriter.Box(type, [0, 0, 0, 0, .. TestHeif.U32(entries.Length), .. entries.SelectMany(e => (byte[])[.. TestHeif.U32(e.Count), .. TestHeif.U32(e.Value)])]);

    [Fact]
    public void TheSampleEntrysNclxColorCountsAfterAnIccProfile()
    {
        (byte[] configuration, byte[] sample) = Picture();
        byte[] icc = HeifWriter.Box("colr", [.. "prof"u8, 1, 2, 3, 4]);
        byte[] nclx = HeifWriter.Box("colr", [.. "nclx"u8, 0, 9, 0, 16, 0, 9, 0]);
        using Raster raster = Raster.Load(Sequence(([.. configuration, .. icc, .. nclx], [sample], [], [])), Context);

        Assert.Equal(new byte[] { 1, 2, 3, 4 }, raster.Metadata.IccProfile.ToArray());
        HeicDetails details = Assert.IsType<HeicDetails>(raster.Metadata.FormatDetails);
        Assert.Equal((9, 16, 9, false), (details.CodePoints.Primaries, details.CodePoints.TransferCharacteristics, details.CodePoints.MatrixCoefficients, details.CodePoints.FullRange));
    }

    [Fact]
    public void FramesLoadedFromTheSecondOnTakeTheStreamsColor()
    {
        (byte[] configuration, byte[] sample) = Picture();
        byte[] file = Sequence((configuration, [sample, sample], [], []));
        using Raster<Rgb8> all = Raster.Load<Rgb8>(file, Context);
        using Raster<Rgb8> second = Raster.Load<Rgb8>(file, Context, new ReaderOptions { Frames = 1..2 });

        HeicDetails details = Assert.IsType<HeicDetails>(second.Metadata.FormatDetails);
        Assert.Equal((1, true), (details.CodePoints.MatrixCoefficients, details.CodePoints.FullRange));
        Assert.Equal(all.Metadata.CodePoints, second.Metadata.CodePoints);
        for (int y = 0; y < 64; y++)
        {
            Assert.True(all.Frames[1].Row(y).SequenceEqual(second.Frames[0].Row(y)), $"Row {y} differs.");
        }
    }

    [Fact]
    public void FrameDelaysFollowTheCompositionTimes()
    {
        (byte[] configuration, byte[] sample) = Picture();

        // Three samples decoded at 0, 3 and 6 (the media's timescale is 30) and composed at 3, 12 and 6.
        byte[][] table = [Table("stts", (3, 3)), Table("ctts", (1, 3), (1, 9), (1, 0))];
        using Raster<Rgb8> raster = Raster.Load<Rgb8>(Sequence((configuration, [sample, sample, sample], table, [])), Context);

        Assert.Equal([TimeSpan.FromSeconds(0.1), TimeSpan.FromSeconds(0.2), TimeSpan.FromSeconds(0.1)],
            raster.Frames.Select(f => f.Metadata.Delay));
    }

    [Fact]
    public void AFrameTheAlphaTrackHasNoSampleForIsOpaque()
    {
        (byte[] configuration, byte[] sample) = Picture();
        (byte[] alphaConfiguration, byte[] alphaSample) = Picture(chroma: 0, seed: 2);
        byte[] reference = HeifWriter.Box("auxl", TestHeif.U32(1));
        byte[] file = Sequence((configuration, [sample, sample], [], []), (alphaConfiguration, [alphaSample], [], reference));
        using Raster<Rgb8> color = Raster.Load<Rgb8>(Sequence((configuration, [sample, sample], [], [])), Context);
        using Raster<Rgba8> raster = Raster.Load<Rgba8>(file, Context);

        Assert.Equal(2, raster.Frames.Count);
        for (int y = 0; y < 64; y++)
        {
            for (int x = 0; x < 64; x++)
            {
                Rgb8 expected = color.Frames[1].Row(y)[x];
                Assert.Equal(new Rgba8(expected.R, expected.G, expected.B, 255), raster.Frames[1].Row(y)[x]);
            }
        }
    }
}

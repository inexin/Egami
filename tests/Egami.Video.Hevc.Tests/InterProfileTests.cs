using Egami.Video.Codecs;
using Egami.Video.Codecs.Hevc.Encoder;

namespace Egami.Video.Hevc.Tests;

/// <summary>
/// The inter search's settings one at a time, each against the effort's own: every stream decodes to the encoder's
/// reconstruction, whichever way the search goes.
/// </summary>
public sealed class InterProfileTests
{
    public static TheoryData<string, int> Settings => new()
    {
        { "HalvesGate:false", 4 },
        { "TransformSplit:false", 4 },
        { "FullIntra:true", 4 },
        { "EarlySkip:false", 4 },
        { "SplitStatistics:false", 4 },
        { "IntraGate:false", 2 },
        { "RdoqKeptOnly:false", 4 },
        { "SquareSubpel:true", 1 },
        { "TransformDepth:0", 4 },
        { "Amp:true", 6 },
        { "AmpGate:false", 8 },
        { "Amp:false", 10 },
    };

    [Fact]
    public void TopEffortCodesAsymmetricPartitions()
    {
        // The counting build (Debug) counts the 8x8 blocks of asymmetric units; other tests running meanwhile only add to them.
        if (!HevcEncodeStats.Enabled)
        {
            return;
        }

        long before = AsymmetricBlocks();
        VideoEncoderOptions options = new()
        {
            Width = 160,
            Height = 96,
            Effort = 10,
            KeyframeInterval = 8,
            Hevc = new HevcEncoderOptions { AdaptiveQuantization = false },
        };
        (List<EncodedPacket> packets, List<ushort[]> recon, VideoTrackInfo track) = EncoderTests.Encode(options, 6, i => EncoderTests.Picture(160, 96, i, 8));
        List<ushort[]> decoded = EncoderTests.Decode(track, packets);
        for (int i = 0; i < decoded.Count; i++)
        {
            Assert.True(decoded[i].AsSpan().SequenceEqual(recon[i]), $"Frame {i} decodes differently from the encoder's reconstruction.");
        }

        EncoderTests.Dispose(packets);
        Assert.True(AsymmetricBlocks() > before, "Effort 10 coded no asymmetric partition.");
    }

    private static long AsymmetricBlocks()
    {
        long[,] pictures = HevcEncodeStats.PictureSnapshot();
        long blocks = 0;
        for (int kind = 0; kind < pictures.GetLength(0); kind++)
        {
            blocks += pictures[kind, 2 + (int)HevcBlockShare.Asymmetric];
        }

        return blocks;
    }

    [Theory]
    [MemberData(nameof(Settings))]
    public void StreamsDecodeToTheReconstruction(string setting, int effort)
    {
        string[] parts = setting.Split(':');
        System.Reflection.PropertyInfo property = typeof(HevcInterProfile).GetProperty(parts[0],
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        object value = property.PropertyType == typeof(bool) ? bool.Parse(parts[1]) : int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
        HevcInterProfile.Adjust = profile =>
        {
            HevcInterProfile changed = profile with { };
            property.SetValue(changed, value);
            return changed;
        };
        try
        {
            VideoEncoderOptions options = new()
            {
                Width = 160,
                Height = 96,
                Effort = effort,
                KeyframeInterval = 8,
                Hevc = new HevcEncoderOptions { AdaptiveQuantization = false },
            };
            (List<EncodedPacket> packets, List<ushort[]> recon, VideoTrackInfo track) = EncoderTests.Encode(options, 6, i => EncoderTests.Picture(160, 96, i, 8));
            List<ushort[]> decoded = EncoderTests.Decode(track, packets);
            Assert.Equal(6, decoded.Count);
            for (int i = 0; i < decoded.Count; i++)
            {
                Assert.True(decoded[i].AsSpan().SequenceEqual(recon[i]), $"Frame {i} decodes differently from the encoder's reconstruction.");
            }

            EncoderTests.Dispose(packets);
        }
        finally
        {
            HevcInterProfile.Adjust = null;
        }
    }
}

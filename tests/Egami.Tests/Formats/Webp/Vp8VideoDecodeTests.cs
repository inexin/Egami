using System.Text.Json;

using Egami.Formats.Webp;
using Egami.Tests.Memory;

namespace Egami.Tests.Formats.Webp;

/// <summary>
/// VP8 video decoding against libvpx 1.14.1 (Phase 2.3.5): every packet's header fields and macroblock modes and vectors equal
/// vp8dump's, and every shown frame equals vpxdec's, on the committed clips and on the libvpx test vectors when fetched.
/// </summary>
public class Vp8VideoDecodeTests(ITestOutputHelper output)
{
    public static TheoryData<string> Files() => Vp8VideoCorpus.All();

    [Theory]
    [MemberData(nameof(Files))]
    public void HeadersAndModesMatchLibvpx(string id)
    {
        List<byte[]> packets = Vp8VideoCorpus.ReadIvf(Vp8VideoCorpus.IvfPath(id));
        List<List<string>> dump = Vp8VideoCorpus.Dump(id);
        Assert.Equal(dump.Count, packets.Count);
        using Vp8VideoDecoder video = new();
        for (int i = 0; i < packets.Count; i++)
        {
            video.Decode(packets[i], 0, packets[i].Length);
            List<string> ours = Vp8VideoCorpus.Describe(video, i, packets[i].Length);
            List<string> theirs = dump[i];
            for (int l = 0; l < Math.Max(ours.Count, theirs.Count); l++)
            {
                string? a = l < ours.Count ? ours[l] : null;
                string? b = l < theirs.Count ? theirs[l] : null;
                // The segment probabilities only mean something in a frame that updates the map; libvpx starts them at 0, Egami at 255.
                bool unused = a is not null && a.StartsWith("segment_prob", StringComparison.Ordinal) && ours.Contains("update_mb_segmentation_map = 0");
                if (a != b && !unused)
                {
                    Assert.Fail($"{id} packet {i} line {l}:\n  libvpx: {b}\n  Egami:  {a}");
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void FramesMatchLibvpx(string id) => FramesMatch(id, 1);

    [Theory]
    [MemberData(nameof(Files))]
    public void FramesMatchLibvpxOnEightThreads(string id) => FramesMatch(id, 8);

    /// <summary>
    /// With frame threads (V10 stage C) the frames equal libvpx's at every thread count, with frame threads off, and with two
    /// frames in flight at most.
    /// </summary>
    [Theory]
    [MemberData(nameof(Files))]
    public void FramesMatchLibvpxWithFrameThreads(string id)
    {
        foreach ((int threads, int frameThreads, int inFlight) in (ReadOnlySpan<(int, int, int)>)[(1, 0, 0), (2, 2, 0), (8, 8, 0), (24, 16, 0), (8, 0, 0), (8, 8, 2)])
        {
            FramesMatchSent(id, threads, frameThreads, inFlight);
        }
    }

    /// <summary>After its first key frame a video decodes on one thread with no allocation (the Phase 2.4.5 allocation gate).</summary>
    [Trait("Category", AllocationMeter.Category)]
    [Fact]
    public void FramesAfterTheFirstAllocateNothing()
    {
        AllocationMeter.SkipUnlessOnDemand();
        foreach (string file in Directory.GetFiles(Vp8VideoCorpus.Clips, "*.ivf").Order(StringComparer.Ordinal))
        {
            List<byte[]> packets = Vp8VideoCorpus.ReadIvf(file);

            // Frames decoded after the shared array pool lost its buffers (other tests running alongside) rent fresh ones, so a
            // clip during which a pool had to allocate is decoded again (see AllocationMeter).
            long bytes = 0;
            for (int attempt = 0; attempt < 5; attempt++)
            {
                using Vp8VideoDecoder video = new(1);
                video.Decode(packets[0], 0, packets[0].Length);
                int misses = AllocationMeter.PoolMisses;
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 1; i < packets.Count; i++)
                {
                    video.Decode(packets[i], 0, packets[i].Length);
                }

                bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                if (bytes == 0 || AllocationMeter.PoolMisses == misses)
                {
                    break;
                }
            }

            Assert.True(bytes == 0, $"{Path.GetFileName(file)}: {bytes} bytes allocated after the first frame");
        }
    }

    private void FramesMatchSent(string id, int threads, int frameThreads, int inFlight)
    {
        List<byte[]> packets = Vp8VideoCorpus.ReadIvf(Vp8VideoCorpus.IvfPath(id));
        JsonElement expected = Vp8VideoCorpus.Expected(id);
        int[] shown = [.. expected.GetProperty("shown").EnumerateArray().Select(e => e.GetInt32())];
        string[] md5 = [.. expected.GetProperty("md5").EnumerateArray().Select(e => e.GetString()!)];
        using Vp8VideoDecoder video = new(threads) { FrameThreads = frameThreads, MaxFramesInFlight = inFlight };
        int frame = 0;
        void Take(bool wait)
        {
            while (video.TryReceive(wait, out Vp8FrameBuffer buffer, out _, out _))
            {
                string ours = Vp8VideoCorpus.Md5(buffer);
                video.Release(buffer);
                Assert.True(ours == md5[frame], $"{id}: shown frame {frame} differs from libvpx on {threads} thread(s), {frameThreads} frame threads, {inFlight} in flight");
                frame++;
            }
        }

        for (int i = 0; i < packets.Count; i++)
        {
            video.Send(packets[i], out bool isShown, out _);
            Assert.Equal(shown.Contains(i), isShown);
            Take(false);
        }

        video.WaitForJobs();
        Take(true);
        Assert.Equal(md5.Length, frame);
        Assert.True(inFlight == 0 || video.PeakInFlight <= inFlight, $"{video.PeakInFlight} frames in flight, at most {inFlight} allowed");
        output.WriteLine($"{id}: {frame} frames equal libvpx's on {threads} thread(s), {frameThreads} frame threads, peak {video.PeakInFlight} in flight");
    }

    private void FramesMatch(string id, int threads)
    {
        List<byte[]> packets = Vp8VideoCorpus.ReadIvf(Vp8VideoCorpus.IvfPath(id));
        JsonElement expected = Vp8VideoCorpus.Expected(id);
        int[] shown = [.. expected.GetProperty("shown").EnumerateArray().Select(e => e.GetInt32())];
        string[] md5 = [.. expected.GetProperty("md5").EnumerateArray().Select(e => e.GetString()!)];
        using Vp8VideoDecoder video = new(threads);
        int frame = 0;
        for (int i = 0; i < packets.Count; i++)
        {
            video.Decode(packets[i], 0, packets[i].Length);
            Assert.Equal(shown.Contains(i), video.Shown is not null);
            if (video.Shown is Vp8FrameBuffer buffer)
            {
                string ours = Vp8VideoCorpus.Md5(buffer);
                if (ours != md5[frame])
                {
                    Assert.Fail($"{id}: shown frame {frame} (packet {i}) differs from libvpx");
                }

                frame++;
            }
        }

        Assert.Equal(md5.Length, frame);
        output.WriteLine($"{id}: {packets.Count} packets, {frame} frames equal libvpx's on {threads} thread(s)");
    }
}

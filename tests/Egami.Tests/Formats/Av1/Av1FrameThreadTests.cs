using Egami.Formats.Av1;
using Egami.Pixels;

namespace Egami.Tests.Formats.Av1;

/// <summary>
/// <see cref="Av1StreamDecoder"/> with frame threads: the repository's AV1 clips come out the same, bit for bit, at every thread
/// count and limit, and a broken unit's error comes in the same place among the frames as without frame threads.
/// </summary>
public class Av1FrameThreadTests(ITestOutputHelper output)
{
    public static TheoryData<string> Clips() => [.. Directory.GetFiles(CorpusFolder(), "*.ivf").Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal)];

    [Theory]
    [MemberData(nameof(Clips))]
    public void FramesAreTheSameAtEveryThreadCount(string clip)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(CorpusFolder(), clip));
        List<string> expected = Decode(data, null, 1, out _);
        Assert.NotEmpty(expected);
        Av1DecoderOptions threads = new() { FrameThreads = true };
        foreach ((Av1DecoderOptions options, int count, int limit) in new[]
        {
            (threads, 2, 0), (threads, 8, 0), (threads, 24, 0), (threads with { LowDelay = true }, 8, 0),
            (threads with { MaxFramesInFlight = 2 }, 8, 2),
        })
        {
            List<string> frames = Decode(data, options, count, out int peak);
            Assert.Equal(expected, frames);
            Assert.True(limit == 0 || peak <= limit, $"{peak} frames in flight, at most {limit} allowed");
            output.WriteLine($"{clip}: {frames.Count} frames the same on {count} threads (low delay {options.LowDelay}, limit {limit}), peak {peak} in flight");
        }
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void ManyDecodersAtOnceGiveTheSameFrames()
    {
        // Several decoders at once on a clip with four tile columns: the tiles' parses run on several threads, and a recording
        // once lost to a racing resize rebuilt a superblock wrong about one run in a few hundred.
        byte[] data = File.ReadAllBytes(Path.Combine(CorpusFolder(), "tiles.ivf"));
        List<string> expected = Decode(data, null, 1, out _);
        int differ = 0;
        Parallel.For(0, 600, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
        {
            if (!expected.SequenceEqual(Decode(data, new Av1DecoderOptions { FrameThreads = true }, 2 + (i % 3 * 8), out _)))
            {
                Interlocked.Increment(ref differ);
            }
        });
        Assert.Equal(0, differ);
    }

    [Theory]
    [InlineData("tools-8bit.ivf")]
    [InlineData("forward-keyframes.ivf")]
    [InlineData("switch-frames.ivf")]
    public void ABrokenUnitsErrorComesInItsTurn(string clip)
    {
        // Each unit in turn cut short, hidden frames' units too: the frames before it, its error, then what follows.
        byte[] data = File.ReadAllBytes(Path.Combine(CorpusFolder(), clip));
        int units = Av1StreamTests.IvfFrames(data).Count(), errors = 0;
        for (int broken = 1; broken < units; broken++)
        {
            List<string> one = DecodeBroken(data, broken, false);
            List<string> threads = DecodeBroken(data, broken, true);
            Assert.Equal(one, threads);
            errors += one.Count(e => e.StartsWith("error", StringComparison.Ordinal));
        }

        // A unit that only shows a frame again may still parse when cut; most fail.
        output.WriteLine($"{clip}: {errors} errors in {units - 1} broken units, in the same turns");
        Assert.True(errors >= (units - 1) / 2, $"only {errors} of {units - 1} broken units failed");
    }

    [Theory]
    [InlineData("tools-8bit.ivf")]
    [InlineData("forward-keyframes.ivf")]
    [InlineData("switch-frames.ivf")]
    [InlineData("tiles.ivf")]
    [Trait("Category", "Slow")]
    public void AFrameThatFailsToRebuildComesOutInItsTurn(string clip)
    {
        // Each frame in turn fails as a broken reconstruction would, shown or hidden: on frame threads its error comes out of
        // TryReceiveFrame after the same frames as from Send on one thread, and the frames after it still come out. Until the
        // next key frame they differ: one thread keeps the references it had, frame threads predict from the failed frame (and
        // a hidden one shown again throws again).
        byte[] data = File.ReadAllBytes(Path.Combine(CorpusFolder(), clip));
        int frames = 0;
        _ = DecodeFailing(data, _ => { frames++; return false; }, 1);
        for (int failing = 0; failing < frames; failing++)
        {
            int at = failing;
            List<string> one = DecodeFailing(data, n => n == at, 1);
            int oneError = one.IndexOf("error");
            Assert.True(oneError >= 0, $"frame {at} did not fail on one thread");
            List<string>? first = null;
            foreach (int threads in (ReadOnlySpan<int>)[2, 8, 24])
            {
                List<string> many = DecodeFailing(data, n => n == at, threads);
                int manyError = many.IndexOf("error");
                Assert.Equal(one[..oneError], many[..manyError]);

                // From the next shown key frame on, the frames are whole again, as on one thread.
                int key = many.FindIndex(manyError, e => e.StartsWith('K'));
                if (key >= 0)
                {
                    Assert.Equal(one[one.FindIndex(oneError, e => e.StartsWith('K'))..], many[key..]);
                }

                // The frames after the error predict from what the failed frame left, the same at every thread count.
                first ??= many;
                Assert.Equal(first, many);
            }
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ASequenceOfAnotherBitDepthDecodesOnTheSameDecoder(bool frameThreads, bool reset)
    {
        // Recycled frames take the new sequence's sample size: 10-bit, then 8-bit, then 10-bit again, after a new sequence
        // header or after Reset, give the frames fresh decoders give.
        byte[] deep = File.ReadAllBytes(Path.Combine(CorpusFolder(), "tools-10bit.ivf"));
        byte[][] clips = [deep, File.ReadAllBytes(Path.Combine(CorpusFolder(), "tools-8bit.ivf")), deep];
        List<string> expected = [.. clips.SelectMany(c => Decode(c, null, 1, out _))];
        using Av1StreamDecoder decoder = new(new Av1DecoderOptions { FrameThreads = frameThreads }, EgamiContext.Default with { MaxParallelism = 8 });
        List<string> frames = [];
        foreach (byte[] clip in clips)
        {
            if (reset)
            {
                decoder.Reset();
            }

            foreach ((int offset, int length) in Av1StreamTests.IvfFrames(clip))
            {
                decoder.Send(clip.AsSpan(offset, length));
                Receive(decoder, frames);
            }

            decoder.Flush();
            Receive(decoder, frames);
        }

        Assert.Equal(expected, frames);
    }

    private static List<string> DecodeFailing(byte[] data, Func<int, bool> fail, int threads)
    {
        using Av1StreamDecoder decoder = new(new Av1DecoderOptions { FrameThreads = threads > 1 }, EgamiContext.Default with { MaxParallelism = threads })
        {
            FailReconstruction = fail,
        };
        List<string> events = [];
        void Take()
        {
            while (decoder.NextFrame is Av1FrameInfo next)
            {
                using YuvRaster picture = next.BitDepth == 8
                    ? YuvRaster.Create(next.Width, next.Height, next.Chroma, YuvColor.Bt601Limited)
                    : YuvRaster.Create(next.Width, next.Height, next.Chroma, next.BitDepth, YuvColor.Bt601Limited);
                try
                {
                    Assert.True(decoder.TryReceiveFrame(picture, out Av1FrameInfo info));
                    events.Add((info.IsShownKeyFrame ? "K" : "F") + Av1StreamTests.Md5(picture));
                }
                catch (CorruptDataException)
                {
                    events.Add("error");
                }
            }
        }

        foreach ((int offset, int length) in Av1StreamTests.IvfFrames(data))
        {
            try
            {
                decoder.Send(data.AsSpan(offset, length));
            }
            catch (CorruptDataException)
            {
                Take();
                events.Add("error");
            }

            Take();
        }

        decoder.Flush();
        Take();
        return events;
    }

    private static List<string> Decode(byte[] data, Av1DecoderOptions? options, int threads, out int peak)
    {
        using Av1StreamDecoder decoder = new(options, EgamiContext.Default with { MaxParallelism = threads });
        List<string> frames = [];
        foreach ((int offset, int length) in Av1StreamTests.IvfFrames(data))
        {
            decoder.Send(data.AsSpan(offset, length));
            Receive(decoder, frames);
        }

        decoder.Flush();
        Receive(decoder, frames);
        peak = decoder.PeakInFlight;
        return frames;
    }

    private static List<string> DecodeBroken(byte[] data, int broken, bool frameThreads)
    {
        using Av1StreamDecoder decoder = new(new Av1DecoderOptions { FrameThreads = frameThreads }, EgamiContext.Default with { MaxParallelism = 8 });
        List<string> events = [];
        int index = 0;
        foreach ((int offset, int length) in Av1StreamTests.IvfFrames(data))
        {
            try
            {
                decoder.Send(data.AsSpan(offset, index == broken ? length / 2 : length));
                Receive(decoder, events);
            }
            catch (CorruptDataException)
            {
                // The frames before the error are whole: they come out first.
                decoder.Flush();
                Receive(decoder, events);
                events.Add($"error at {index}");
            }

            index++;
        }

        decoder.Flush();
        Receive(decoder, events);
        return events;
    }

    private static void Receive(Av1StreamDecoder decoder, List<string> frames)
    {
        while (decoder.NextFrame is Av1FrameInfo next)
        {
            using YuvRaster picture = next.BitDepth == 8
                ? YuvRaster.Create(next.Width, next.Height, next.Chroma, YuvColor.Bt601Limited)
                : YuvRaster.Create(next.Width, next.Height, next.Chroma, next.BitDepth, YuvColor.Bt601Limited);
            Assert.True(decoder.TryReceiveFrame(picture, out _));
            frames.Add(Av1StreamTests.Md5(picture));
        }
    }

    private static string CorpusFolder()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "tests", "video", "corpus", "av1");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException("tests/video/corpus/av1 was not found above the test binaries.");
    }
}

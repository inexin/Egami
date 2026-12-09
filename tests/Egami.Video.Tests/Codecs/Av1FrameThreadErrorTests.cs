using System.Reflection;

using Egami.Video.Codecs;
using Egami.Video.Containers;

namespace Egami.Video.Tests.Codecs;

/// <summary>
/// A frame whose reconstruction fails on a frame thread, shown or hidden: Throw, Skip and Conceal give the same frames and the
/// same reports as on one thread, where the failure comes out of <see cref="IVideoDecoder.Send"/>.
/// </summary>
public class Av1FrameThreadErrorTests
{
    [Theory]
    [InlineData("tools-8bit.webm", DecodeErrorMode.Throw)]
    [InlineData("tools-8bit.webm", DecodeErrorMode.Skip)]
    [InlineData("tools-8bit.webm", DecodeErrorMode.Conceal)]
    [InlineData("forward-keyframes.webm", DecodeErrorMode.Skip)]
    [InlineData("forward-keyframes.webm", DecodeErrorMode.Conceal)]
    public void AFailedFrameIsHandledAsOnOneThread(string clip, DecodeErrorMode mode)
    {
        string path = Av1Corpus.PathOf(clip);
        if (!File.Exists(path))
        {
            Assert.Skip($"{clip} is not in the corpus.");
        }

        int frames = 0;
        _ = Decode(path, mode, 1, _ => { frames++; return false; });
        for (int failing = 0; failing < frames; failing++)
        {
            int at = failing;
            List<string> one = Decode(path, mode, 1, n => n == at);
            Assert.Contains(one, e => e.StartsWith("report", StringComparison.Ordinal));
            foreach (int threads in (ReadOnlySpan<int>)[2, 8, 24])
            {
                List<string> many = Decode(path, mode, threads, n => n == at);
                Assert.True(one.SequenceEqual(many), $"frame {at} on {threads} threads in {mode}: one [{string.Join(",", one.Select(Short))}] many [{string.Join(",", many.Select(Short))}]");
            }
        }
    }

    private static string Short(string e) => e[..Math.Min(e.Length, 12)];

    // The reports in order, then the frames' MD5s in order and whether Throw mode threw: frames come out of the decoder later
    // with frame threads, so the two lists are compared apart.
    private static List<string> Decode(string path, DecodeErrorMode mode, int threads, Func<int, bool> fail)
    {
        List<string> events = [], frames = [];
        MediaContext context = MediaContext.Default with
        {
            Egami = EgamiContext.Default with
            {
                MaxParallelism = threads,
                Diagnostics = d => { lock (events) { events.Add($"report {d.Id} {d.Frame}"); } },
            },
        };
        using IDemuxer demuxer = MediaFile.OpenDemuxer(path);
        using IVideoDecoder decoder = VideoCodecs.CreateDecoder(demuxer.Info.VideoTrack!, new VideoDecoderOptions { Errors = mode }, context);
        object stream = decoder.GetType().GetField("_decoder", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(decoder)!;
        PropertyInfo? hook = stream.GetType().GetProperty("FailReconstruction", BindingFlags.Instance | BindingFlags.NonPublic);
        if (hook is null)
        {
            Assert.Skip("This Egami has no failure hook (released dependencies).");
        }

        hook.SetValue(stream, fail);
        void Take()
        {
            while (decoder.TryReceive(out YuvVideoFrame? frame))
            {
                using (frame)
                {
                    frames.Add(Av1Corpus.Md5(frame.Raster));
                }
            }
        }

        try
        {
            while (demuxer.ReadPacket() is { } packet)
            {
                using (packet)
                {
                    decoder.Send(packet);
                }

                Take();
            }

            decoder.Flush();
            Take();
        }
        catch (CorruptDataException)
        {
            Take();
            frames.Add("throw");
        }

        return [.. events, .. frames];
    }
}

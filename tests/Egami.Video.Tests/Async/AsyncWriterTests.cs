using Egami.Pixels;
using Egami.Video.Audio;
using Egami.Video.Audio.Codecs;
using Egami.Video.Codecs;
using Egami.Video.Containers;

namespace Egami.Video.Tests.Async;

/// <summary>
/// <see cref="VideoWriter"/> and <see cref="AudioWriter"/>'s asynchronous members: byte for byte the file the synchronous calls
/// write, with no synchronous write on the caller's stream, and refusing to go on after a cancelled write.
/// </summary>
public class AsyncWriterTests
{
    public enum Output
    {
        Seekable,
        ForwardOnly,
        Slow,
    }

    private static readonly Dictionary<string, Func<VideoWriterOptions>> Videos = new()
    {
        ["mkv"] = () => new VideoWriterOptions { Codec = VideoCodecs.MotionJpeg, AudioCodec = PcmCodec.Instance, AudioSampleRate = 8000, AudioLayout = ChannelLayout.Mono },
        ["webm"] = () => new VideoWriterOptions { Codec = VideoCodecs.Vp8, Quality = 50, AudioCodec = OpusCodec.Instance, AudioSampleRate = 8000, AudioLayout = ChannelLayout.Mono },
        ["mp4"] = () => new VideoWriterOptions { Codec = VideoCodecs.Vp9, Quality = 50, Effort = 0, AudioCodec = FlacCodec.Instance, AudioSampleRate = 8000, AudioLayout = ChannelLayout.Mono },
        ["mov"] = () => new VideoWriterOptions { Codec = VideoCodecs.MotionJpeg, AudioCodec = PcmCodec.Instance, AudioSampleRate = 8000, AudioLayout = ChannelLayout.Mono },
        ["avi"] = () => new VideoWriterOptions { Codec = VideoCodecs.MotionJpeg, AudioCodec = PcmCodec.Instance, AudioSampleRate = 8000, AudioLayout = ChannelLayout.Mono },
        ["ivf"] = () => new VideoWriterOptions { Codec = VideoCodecs.Av1, Quality = 40, Effort = 0 },
        ["mkv-ffv1"] = () => new VideoWriterOptions { Codec = VideoCodecs.Ffv1 },
    };

    private static readonly string[] Audios = ["wav", "w64", "flac", "mka", "m4a", "opus", "aiff", "caf"];

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public static TheoryData<string, Output, bool> VideoCases()
    {
        TheoryData<string, Output, bool> data = [];
        foreach (string name in Videos.Keys)
        {
            foreach (Output output in Enum.GetValues<Output>())
            {
                data.Add(name, output, false);
            }

            data.Add(name, Output.Slow, true);
        }

        return data;
    }

    public static TheoryData<string, Output> AudioCases()
    {
        TheoryData<string, Output> data = [];
        foreach (string name in Audios)
        {
            foreach (Output output in Enum.GetValues<Output>())
            {
                data.Add(name, output);
            }
        }

        return data;
    }

    /// <summary>Every WriteFrame overload, the audio and the finish: async writes the bytes sync writes.</summary>
    [Theory]
    [MemberData(nameof(VideoCases))]
    public async Task VideoWriterAsyncMatchesSync(string container, Output output, bool progress)
    {
        using Source source = Source.Read();
        string format = container.Split('-')[0];
        VideoWriterOptions options = Videos[container]() with { Progress = progress ? new Reports() : null };
        bool seekable = output != Output.ForwardOnly;
        byte[]? expected = WriteSync(format, options, source, seekable);
        if (expected is null)
        {
            return; // the container needs a seekable output
        }

        WatchedStream stream = new(seekable, output == Output.Slow) { Watch = true };
        VideoWriter writer = VideoWriter.Create(stream, format, options, leaveOpen: true);
        await using (writer)
        {
            await source.WriteAsync(writer, options.AudioCodec is not null);
            await writer.FinishAsync(Cancel);
        }

        Assert.Empty(stream.SyncCalls);
        Assert.True(expected.AsSpan().SequenceEqual(stream.ToArray()), $"{container} on {output}: {stream.ToArray().Length} bytes against {expected.Length}");
    }

    /// <summary>Packets of another track through WritePacketAsync, held until the first frame, and DisposeAsync finishing the file.</summary>
    [Theory]
    [InlineData("mkv")]
    [InlineData("mp4")]
    [InlineData("avi")]
    public async Task CopiedPacketsAndDisposeAsyncMatchSync(string format)
    {
        using Source source = Source.Read();
        VideoWriterOptions options = new() { Codec = VideoCodecs.MotionJpeg, OtherTracks = [source.AudioTrack] };
        WatchedStream sync = new(seekable: true);
        using (VideoWriter writer = VideoWriter.Create(sync, format, options, leaveOpen: true))
        {
            writer.WritePacket(source.AudioPackets[0]);
            for (int i = 0; i < source.Frames.Count; i++)
            {
                writer.WriteFrame(source.Frames[i]);
                source.AudioPackets.Skip(1 + i * 3).Take(3).ToList().ForEach(writer.WritePacket);
            }
        }

        WatchedStream stream = new(seekable: true, slow: true) { Watch = true };
        await using (VideoWriter writer = VideoWriter.Create(stream, format, options, leaveOpen: true))
        {
            await writer.WritePacketAsync(source.AudioPackets[0], Cancel);
            for (int i = 0; i < source.Frames.Count; i++)
            {
                await writer.WriteFrameAsync(source.Frames[i], Cancel);
                foreach (EncodedPacket packet in source.AudioPackets.Skip(1 + i * 3).Take(3))
                {
                    await writer.WritePacketAsync(packet, Cancel);
                }
            }
        }

        Assert.Empty(stream.SyncCalls);
        Assert.Equal(sync.ToArray(), stream.ToArray());
    }

    [Fact]
    public async Task MixedSyncAndAsyncWritesMatchSync()
    {
        using Source source = Source.Read();
        VideoWriterOptions options = Videos["mkv"]();
        MemoryStream sync = new();
        using (VideoWriter writer = VideoWriter.Create(sync, "mkv", options, leaveOpen: true))
        {
            for (int i = 0; i < source.Frames.Count; i++)
            {
                writer.WriteFrame(source.Frames[i]);
                writer.WriteAudio(source.Audio[i]);
            }
        }

        byte[] expected = sync.ToArray();
        WatchedStream stream = new(seekable: true, slow: true);
        await using (VideoWriter writer = VideoWriter.Create(stream, "mkv", options, leaveOpen: true))
        {
            for (int i = 0; i < source.Frames.Count; i++)
            {
                if (i % 2 == 0)
                {
                    writer.WriteFrame(source.Frames[i]);
                    writer.WriteAudio(source.Audio[i]);
                }
                else
                {
                    await writer.WriteFrameAsync(source.Frames[i], Cancel);
                    await writer.WriteAudioAsync(source.Audio[i], Cancel);
                }
            }
        }

        Assert.Equal(expected, stream.ToArray());
    }

    /// <summary>A cancelled write throws; the writer then refuses to go on, and disposing it closes the part-written file without throwing.</summary>
    [Theory]
    [InlineData("mkv", 3)]
    [InlineData("mp4", 1)]
    [InlineData("webm", 5)]
    public async Task ACancelledWriteLeavesTheWriterRefusing(string format, int after)
    {
        using Source source = Source.Read();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await using VideoWriter early = VideoWriter.Create(new WatchedStream(seekable: true), format, Videos[format]());
            await early.WriteFrameAsync(source.Frames[0], new CancellationToken(canceled: true));
        });

        WatchedStream stream = new(seekable: true, slow: true);
        VideoWriter writer = VideoWriter.Create(stream, format, Videos[format](), leaveOpen: true);
        await using (writer)
        {
            using CancellationTokenSource cancel = new();
            stream.CancelOnAsyncCall(cancel, after);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            {
                foreach (YuvVideoFrame frame in source.Frames)
                {
                    await writer.WriteFrameAsync(frame, cancel.Token);
                }

                await writer.FinishAsync(cancel.Token);
            });

            await Assert.ThrowsAsync<InvalidOperationException>(async () => await writer.WriteFrameAsync(source.Frames[0], Cancel));
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await writer.FinishAsync(Cancel));
        }
    }

    [Theory]
    [MemberData(nameof(AudioCases))]
    public async Task AudioWriterAsyncMatchesSync(string extension, Output output)
    {
        using Source source = Source.Read();
        bool seekable = output != Output.ForwardOnly;
        byte[]? expected;
        WatchedStream sync = new(seekable);
        try
        {
            using AudioWriter writer = AudioWriter.Create(sync, extension, leaveOpen: true);
            source.Audio.ForEach(writer.Write);
            writer.Finish();
            expected = sync.ToArray();
        }
        catch (NotSupportedException) when (!seekable)
        {
            return;
        }

        WatchedStream stream = new(seekable, output == Output.Slow) { Watch = true };
        await using (AudioWriter writer = AudioWriter.Create(stream, extension, leaveOpen: true))
        {
            foreach (AudioFrame frame in source.Audio)
            {
                await writer.WriteAsync(frame, Cancel);
            }
        }

        Assert.Empty(stream.SyncCalls);
        Assert.True(expected.AsSpan().SequenceEqual(stream.ToArray()), $"{extension} on {output}: {stream.ToArray().Length} bytes against {expected.Length}");
    }

    [Fact]
    public async Task ACancelledAudioWriteLeavesTheWriterRefusing()
    {
        using Source source = Source.Read();
        WatchedStream stream = new(seekable: true, slow: true);
        AudioWriter writer = AudioWriter.Create(stream, "flac", leaveOpen: true);
        await using (writer)
        {
            using CancellationTokenSource cancel = new();
            stream.CancelOnAsyncCall(cancel, 2);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            {
                foreach (AudioFrame frame in source.Audio)
                {
                    await writer.WriteAsync(frame, cancel.Token);
                }

                await writer.FinishAsync(cancel.Token);
            });

            await Assert.ThrowsAsync<InvalidOperationException>(async () => await writer.WriteAsync(source.Audio[0], Cancel));
        }
    }

    private static byte[]? WriteSync(string format, VideoWriterOptions options, Source source, bool seekable)
    {
        WatchedStream stream = new(seekable);
        try
        {
            using VideoWriter writer = VideoWriter.Create(stream, format, options with { Progress = options.Progress is null ? null : new Reports() }, leaveOpen: true);
            source.Write(writer, options.AudioCodec is not null);
            writer.Finish();
        }
        catch (NotSupportedException) when (!seekable)
        {
            return null;
        }

        return stream.ToArray();
    }

    /// <summary>A short clip's frames, audio and audio packets, and the five ways to give a frame, in turn.</summary>
    private sealed class Source : IDisposable
    {
        public required List<YuvVideoFrame> Frames { get; init; }

        public required List<AudioFrame> Audio { get; init; }

        public required AudioTrackInfo AudioTrack { get; init; }

        public required List<EncodedPacket> AudioPackets { get; init; }

        public static Source Read()
        {
            string path = Corpus.PathOf("mkv-mjpeg-pcm.mkv");
            using VideoReader video = VideoReader.Open(path);
            List<YuvVideoFrame> frames = [.. video.ReadFrames().Take(8)];
            using AudioReader audio = AudioReader.Open(path);
            List<AudioFrame> samples = [.. audio.ReadFrames().Take(8)];
            using IDemuxer demuxer = MediaFile.OpenDemuxer(path);
            AudioTrackInfo track = demuxer.Tracks.OfType<AudioTrackInfo>().First();
            List<EncodedPacket> packets = [];
            while (packets.Count < 30 && demuxer.ReadPacket() is { } packet)
            {
                if (packet.TrackNumber == track.Number)
                {
                    packet.TrackNumber = 1;
                    packets.Add(packet);
                }
                else
                {
                    packet.Dispose();
                }
            }

            return new Source { Frames = frames, Audio = samples, AudioTrack = track with { Number = 1 }, AudioPackets = packets };
        }

        public void Write(VideoWriter writer, bool audio)
        {
            for (int i = 0; i < Frames.Count; i++)
            {
                YuvVideoFrame frame = Frames[i];
                switch (i % 5)
                {
                    case 0:
                        writer.WriteFrame(frame);
                        break;
                    case 1:
                        writer.WriteFrame(frame.Raster, frame.Timestamp);
                        break;
                    case 2:
                        writer.WriteFrame(frame.Raster);
                        break;
                    case 3:
                        using (Raster<Rgb8> picture = frame.Raster.ToRaster<Rgb8>())
                        {
                            writer.WriteFrame(picture);
                        }

                        break;
                    default:
                        using (Raster<Rgb8> picture = frame.Raster.ToRaster<Rgb8>())
                        {
                            writer.WriteFrame(picture, frame.Timestamp);
                        }

                        break;
                }

                if (audio)
                {
                    writer.WriteAudio(Audio[i]);
                }
            }
        }

        public async Task WriteAsync(VideoWriter writer, bool audio)
        {
            for (int i = 0; i < Frames.Count; i++)
            {
                YuvVideoFrame frame = Frames[i];
                switch (i % 5)
                {
                    case 0:
                        await writer.WriteFrameAsync(frame, Cancel);
                        break;
                    case 1:
                        await writer.WriteFrameAsync(frame.Raster, frame.Timestamp, Cancel);
                        break;
                    case 2:
                        await writer.WriteFrameAsync(frame.Raster, Cancel);
                        break;
                    case 3:
                        using (Raster<Rgb8> picture = frame.Raster.ToRaster<Rgb8>())
                        {
                            await writer.WriteFrameAsync(picture, Cancel);
                        }

                        break;
                    default:
                        using (Raster<Rgb8> picture = frame.Raster.ToRaster<Rgb8>())
                        {
                            await writer.WriteFrameAsync(picture, frame.Timestamp, Cancel);
                        }

                        break;
                }

                if (audio)
                {
                    await writer.WriteAudioAsync(Audio[i], Cancel);
                }
            }
        }

        public void Dispose()
        {
            Frames.ForEach(f => f.Dispose());
            Audio.ForEach(f => f.Dispose());
            AudioPackets.ForEach(p => p.Dispose());
        }
    }

    private sealed class Reports : IProgress<MediaProgress>
    {
        public void Report(MediaProgress value)
        {
        }
    }
}

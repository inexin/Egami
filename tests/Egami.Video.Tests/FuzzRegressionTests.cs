using Egami.Video.Codecs;
using Egami.Video.Containers;
using Egami.Video.Tests.Containers;

namespace Egami.Video.Tests;

/// <summary>
/// Inputs AFL++ found crashing (tests/video/fuzz-regressions): each must now be read or rejected with an EgamiException, along the
/// same path the fuzz harness takes.
/// </summary>
public class FuzzRegressionTests
{
    public static TheoryData<string> Inputs => [.. Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "fuzz-regressions"), "*", SearchOption.AllDirectories)
        .Select(f => Path.GetRelativePath(Path.Combine(AppContext.BaseDirectory, "fuzz-regressions"), f))];

    [Theory]
    [MemberData(nameof(Inputs))]
    public void ReadsOrRejectsCleanly(string input)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fuzz-regressions", input));
        MediaContext context = MediaContext.Default with { Egami = EgamiContext.Default with { MaxParallelism = 1 } };
        if (input.StartsWith("mjpeg", StringComparison.Ordinal))
        {
            VideoTrackInfo track = new() { Number = 1, Kind = TrackKind.Video, CodecId = CodecIds.MotionJpeg, TimeBase = new Rational(1, 25), Width = 64, Height = 64 };
            try
            {
                using IVideoDecoder decoder = MotionJpegCodec.Instance.CreateDecoder(track, null, context);
                using EncodedPacket packet = new(1, data, MediaTime.Zero);
                decoder.Send(packet);
                decoder.Flush();
                while (decoder.TryReceive(out YuvVideoFrame? frame))
                {
                    frame.Dispose();
                }
            }
            catch (EgamiException)
            {
            }

            return;
        }

        if (input.StartsWith("trim", StringComparison.Ordinal))
        {
            // As the trim fuzz target: four bytes pick the mode, the start, the length and the container (V5.6).
            TrimMode mode = (TrimMode)(data[0] % 3);
            MediaTime start = new(data[1], new Rational(1, 64));
            MediaTime? end = data[2] == 0 ? null : start + new MediaTime(data[2], new Rational(1, 64));
            string format = (data[3] % 4) switch { 0 => "mkv", 1 => "webm", 2 => "mp4", _ => "ivf" };
            try
            {
                using MemoryStream output = new();
                MediaFile.Trim(new MemoryStream(data, 4, data.Length - 4), output, format, start, end, mode, context: context, leaveOpen: true, cancellationToken: TestContext.Current.CancellationToken);
            }
            catch (Exception e) when (e is EgamiException or InvalidDataException or NotSupportedException or ArgumentOutOfRangeException { ParamName: "start" })
            {
            }

            return;
        }

        if (input.StartsWith("hls", StringComparison.Ordinal))
        {
            ReadHls(data, context);
            return;
        }

        if (input.StartsWith("vp9raw", StringComparison.Ordinal))
        {
            DecodeVp9Packets(data, context);
            return;
        }

        if (input.StartsWith("vp9", StringComparison.Ordinal))
        {
            // Broken VP9 frames are reported, never thrown, in Skip and Conceal.
            foreach (DecodeErrorMode mode in (DecodeErrorMode[])[DecodeErrorMode.Skip, DecodeErrorMode.Conceal])
            {
                try
                {
                    using VideoReader reader = VideoReader.Open(new MemoryStream(data), new VideoReaderOptions { Errors = mode }, context);
                    while (reader.ReadFrame() is { } frame)
                    {
                        frame.Dispose();
                    }
                }
                catch (EgamiException e) when (e is not CorruptDataException { FormatName: "VP9" })
                {
                }
            }

            return;
        }

        if (input.StartsWith("opusraw", StringComparison.Ordinal))
        {
            Video.Audio.Codecs.Opus.OpusStreamDecoder decoder = new((data.Length > 0 ? data[0] & 1 : 0) + 1);
            float[] pcm = new float[5760 * 2];
            int p = 1;
            while (p + 2 <= data.Length)
            {
                int length = Math.Min((data[p] << 8) | data[p + 1], data.Length - p - 2);
                decoder.Decode(data.AsSpan(p + 2, length), pcm, 5760, false, false, out _);
                p += 2 + length;
            }

            return;
        }

        if (input.StartsWith("wav", StringComparison.Ordinal) || input.StartsWith("flac", StringComparison.Ordinal) || input.StartsWith("ogg", StringComparison.Ordinal)
            || input.StartsWith("aiff", StringComparison.Ordinal) || input.StartsWith("caf", StringComparison.Ordinal))
        {
            // As the fuzz target: decode converting to 16-bit stereo at 22.05 kHz, then seek.
            try
            {
                using AudioReader reader = AudioReader.Open(new MemoryStream(data), new AudioReaderOptions
                {
                    SampleFormat = Video.Audio.SampleFormat.S16,
                    SampleRate = 22050,
                    Layout = Video.Audio.ChannelLayout.Stereo,
                    Quality = Video.Audio.ResamplerQuality.Fast,
                }, context);
                for (int i = 0; i < 100 && reader.TryRead(out Video.Audio.AudioFrame? frame); i++)
                {
                    frame.Dispose();
                }

                reader.Seek(MediaTime.FromSeconds(0.25));
            }
            catch (EgamiException)
            {
            }

            return;
        }

        if (input.StartsWith("mp4mux", StringComparison.Ordinal))
        {
            RemuxMp4(data, context);
            return;
        }

        try
        {
            using IDemuxer demuxer = MediaFile.OpenDemuxer(new MemoryStream(data), context);
            Drain(demuxer);
            demuxer.Seek(MediaTime.FromSeconds(0.5));
            Drain(demuxer);
            demuxer.Seek(MediaTime.Zero);
            Drain(demuxer);
        }
        catch (EgamiException)
        {
        }

        try
        {
            using IDemuxer streaming = MediaFile.OpenDemuxer(new NonSeekableStream(data), context);
            Drain(streaming);
        }
        catch (EgamiException)
        {
        }
    }

    /// <summary>The vp9raw harness's input: a CodecPrivate after its length byte, then packets after 2-byte little-endian lengths, concealed.</summary>
    private static void DecodeVp9Packets(byte[] data, MediaContext context)
    {
        int privateLength = Math.Min(data[0], data.Length - 1);
        VideoTrackInfo track = new()
        {
            Number = 1,
            Kind = TrackKind.Video,
            CodecId = CodecIds.Vp9,
            TimeBase = new Rational(1, 30),
            Width = 64,
            Height = 64,
            CodecPrivate = data.AsSpan(1, privateLength).ToArray(),
        };
        using IVideoDecoder decoder = VideoCodecs.Vp9.CreateDecoder(track, new VideoDecoderOptions { Errors = DecodeErrorMode.Conceal }, context);
        for (int at = 1 + privateLength, i = 0; at + 2 <= data.Length; i++)
        {
            int length = Math.Min(data[at] | (data[at + 1] << 8), data.Length - at - 2);
            using EncodedPacket packet = new(1, data.AsSpan(at + 2, length).ToArray(), new MediaTime(i, track.TimeBase)) { IsKeyframe = i == 0 };
            decoder.Send(packet);
            while (decoder.TryReceive(out YuvVideoFrame? frame))
            {
                frame.Dispose();
            }

            at += 2 + length;
        }
    }

    /// <summary>The mp4mux harness: read up to 200 packets, write them to MP4, and read back the same packets.</summary>
    private static void RemuxMp4(byte[] data, MediaContext context)
    {
        List<EncodedPacket> packets = [];
        IReadOnlyList<TrackInfo> tracks;
        MediaMetadata metadata;
        try
        {
            using IDemuxer demuxer = Mp4Format.Instance.OpenDemuxer(new MemoryStream(data), context, leaveOpen: false);
            (tracks, metadata) = (demuxer.Tracks, demuxer.Info.Metadata);
            for (int i = 0; i < 200 && demuxer.ReadPacket() is { } packet; i++)
            {
                packets.Add(packet);
            }
        }
        catch (EgamiException)
        {
            packets.ForEach(p => p.Dispose());
            return;
        }

        try
        {
            MemoryStream output = new();
            using (IMuxer muxer = Mp4Format.Instance.CreateMuxer(output, tracks, metadata, context, leaveOpen: true))
            {
                packets.ForEach(muxer.WritePacket);
            }

            using IDemuxer again = Mp4Format.Instance.OpenDemuxer(new MemoryStream(output.ToArray()), context, leaveOpen: false);
            List<(int Track, byte[] Data)> read = [];
            while (again.ReadPacket() is { } packet)
            {
                using (packet)
                {
                    read.Add((tracks[packet.TrackNumber - 1].Number, packet.Data.ToArray()));
                }
            }

            Assert.Equal(packets.OrderBy(p => p.TrackNumber).Select(p => (p.TrackNumber, p.Data.ToArray())), read.OrderBy(p => p.Track));
        }
        finally
        {
            packets.ForEach(p => p.Dispose());
        }
    }

    private static void Drain(IDemuxer demuxer)
    {
        for (int i = 0; i < 1000 && demuxer.ReadPacket() is { } packet; i++)
        {
            packet.Dispose();
        }
    }

    /// <summary>
    /// As the hls and hlsasync fuzz targets: a playlist, a zero byte, the media playlist every request for one gets, a zero byte,
    /// and the bytes of every other request; read and seeked to 0.5 s, synchronously and asynchronously, with the same packets.
    /// </summary>
    private static void ReadHls(byte[] data, MediaContext context)
    {
        int first = Array.IndexOf(data, (byte)0);
        byte[] playlist = data[..first];
        byte[] rest = data[(first + 1)..];
        int second = Array.IndexOf(rest, (byte)0);
        byte[] media = rest[..second];
        byte[] blob = rest[(second + 1)..];
        HlsFormat format = new()
        {
            BaseUri = new Uri("https://fuzz.invalid/p/index.m3u8"),
            MaxStalledReloads = 2,
            Open = (request, _) =>
            {
                byte[] bytes = request.Kind switch
                {
                    HlsResourceKind.Playlist => media,
                    HlsResourceKind.Key => blob[..Math.Min(16, blob.Length)],
                    _ => blob,
                };
                MemoryStream s = new(bytes, writable: false);
                if (request.Range is { } range)
                {
                    s.Position = Math.Min(range.Offset, bytes.Length);
                }

                return Task.FromResult<Stream>(s);
            },
        };
        List<string> sync = Read(async: false);
        Assert.Equal(sync, Read(async: true));

        List<string> Read(bool async)
        {
            List<string> packets = [];
            try
            {
                using IDemuxer demuxer = async
                    ? format.OpenDemuxerAsync(new MemoryStream(playlist), context, leaveOpen: false, TestContext.Current.CancellationToken).GetAwaiter().GetResult()
                    : format.OpenDemuxer(new MemoryStream(playlist), context, leaveOpen: false);
                for (int pass = 0; pass < 2; pass++)
                {
                    while ((async ? demuxer.ReadPacketAsync(TestContext.Current.CancellationToken).AsTask().GetAwaiter().GetResult() : demuxer.ReadPacket()) is { } packet)
                    {
                        packets.Add($"{packet.TrackNumber} {packet.Timestamp} {packet.Data.Length}");
                        packet.Dispose();
                    }

                    if (pass == 0 && demuxer.CanSeek)
                    {
                        packets.Add("seek");
                        demuxer.Seek(MediaTime.FromSeconds(0.5));
                    }
                }
            }
            catch (Exception e) when (e is EgamiException or NotSupportedException)
            {
                packets.Add(e.GetType().Name);
            }

            return packets;
        }
    }
}

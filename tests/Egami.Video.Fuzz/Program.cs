using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

using Egami;
using Egami.Pixels;
using Egami.Video;
using Egami.Video.Audio;
using Egami.Video.Audio.Filters;
using Egami.Video.Codecs;
using Egami.Video.Containers;
using Egami.Video.Filters;
using Egami.Video.Hardware;
using Egami.Video.Subtitles;
using Egami.Video.Subtitles.Dvb;
using Egami.Video.Subtitles.Dvd;
using Egami.Video.Subtitles.Pgs;
using Egami.Video.Subtitles.Rendering;

using SharpFuzz;

// Fuzz targets. Each must read any input or fail with an EgamiException: any other exception is a crash, and AFL++ reports
// hangs. Limits are lowered so a valid but huge file cannot exhaust the fuzzer's memory. Instrumented code must not run
// before Fuzzer.OutOfProcess.Run sets up AFL++'s coverage map, so everything is created inside the fuzzed delegate.
//
//   dotnet run --project tests/Egami.Video.Fuzz -- avi                  run one input from stdin (used by AFL++)
//   dotnet run --project tests/Egami.Video.Fuzz -- avi file.avi         run one file, to reproduce a crash
//   dotnet run --project tests/Egami.Video.Fuzz -- replay avi dir       run every file in a directory and count failures
//   dotnet run --project tests/Egami.Video.Fuzz -- seeds dir            write the small seed files into dir/<target>
if (args is ["seeds", string seedDirectory])
{
    Seeds.Write(seedDirectory);
    return;
}

if (args is ["mutate", string mutateTarget, string seconds, string findings, .. string[] seedDirectories])
{
    Mutate(Target(mutateTarget), double.Parse(seconds, System.Globalization.CultureInfo.InvariantCulture), findings, seedDirectories);
    return;
}

if (args is ["replay", string replayTarget, string directory])
{
    Action<Stream> replay = Target(replayTarget);
    Dictionary<string, int> failures = [];
    int files = 0;
    foreach (string file in Directory.GetFiles(directory))
    {
        files++;
        try
        {
            using FileStream input = File.OpenRead(file);
            replay(input);
        }
        catch (Exception e)
        {
            string key = $"{e.GetType().Name}: {System.Text.RegularExpressions.Regex.Replace(e.Message, "[0-9]+", "#")}";
            key = key[..Math.Min(key.Length, 160)];
            failures[key] = failures.GetValueOrDefault(key) + 1;
            if (failures[key] == 1)
            {
                Console.WriteLine($"{Path.GetFileName(file)}: {e}");
            }
        }
    }

    foreach ((string key, int count) in failures.OrderByDescending(f => f.Value))
    {
        Console.WriteLine($"{count,6}  {key}");
    }

    Console.WriteLine($"{files} files, {failures.Values.Sum()} failures.");
    return;
}

string target = args.Length > 0 ? args[0] : "avi";
Action<Stream> run = Target(target);
if (args.Length > 1)
{
    using FileStream file = File.OpenRead(args[1]);
    run(file);
    Console.WriteLine("No crash.");
    return;
}

Fuzzer.OutOfProcess.Run(run);

static Action<Stream> Target(string name) => name switch
{
    "avi" or "mkv" or "y4m" or "ivf" or "webm" or "mp4" or "obu" or "ac3" or "adts" or "ts" => Demux,
    "demuxasync" => DemuxAsync,
    "hls" => Hls,
    "hlsasync" => HlsAsync,
    "mp4mux" => RemuxMp4,
    "tsmux" => RemuxTs,
    "muxasync" => MuxAsync,
    "remuxasync" => RemuxAsync,
    "mjpeg" => DecodeMotionJpeg,
    "vp8" => ReadVp8,
    "vp9" => ReadVp9,
    "vp9raw" => DecodeVp9Packets,
    "h264" => ReadH264,
    "h264threads" => CompareH264Threads,
    "hevcthreads" => CompareHevcThreads,
    "vp8threads" => CompareVp8Threads,
    "vp9threads" => CompareVp9Threads,
    "av1threads" => CompareAv1Threads,
    "hevc" => ReadHevc,
    "wav" or "flac" or "ogg" or "aiff" or "caf" => ReadAudio,
    "opusraw" => DecodeOpusPackets,
    "vorbisraw" => DecodeVorbisPackets,
    "mp3" => ReadMp3,
    "mp3raw" => DecodeMp3Packets,
    "ac3raw" => DecodeAc3Packets,
    "alac" => DecodeAlacPackets,
    "qtaudio" => DecodeQuickTimeAudioPackets,
    "av1" => ReadAv1,
    "av1raw" => DecodeAv1Packets,
    "vp8enc" => EncodeVp8,
    "opusenc" => EncodeOpus,
    "subs" => ReadSubtitles,
    "subtrack" => ReadSubtitleTracks,
    "burnin" => BurnIn,
    "vobsub" => ReadVobSub,
    "pgs" => ReadPgs,
    "dvbsub" => ReadDvbSub,
    "vp9enc" => stream => EncodeVp9OrAv1(stream, VideoCodecs.Vp9),
    "av1enc" => stream => EncodeVp9OrAv1(stream, VideoCodecs.Av1),
    "trim" => Trim,
    "ffv1" => ReadFfv1,
    "ffv1raw" => DecodeFfv1Packets,
    "qtraw" => DecodeQuickTimePackets,
    "ffv1threads" => CompareFfv1Threads,
    "ffv1enc" => EncodeFfv1,
    "h264enc" => EncodeH264,
    "hevcenc" => EncodeHevc,
    "hwdecode" => ReadHardware,
    "afilters" => FilterAudio,
    "deinterlace" => Deinterlace,
    _ => throw new ArgumentException($"Unknown fuzz target '{name}'. Targets: avi, mkv, y4m, ivf, webm, mp4, obu, ac3, adts, ts, hls, mp4mux, tsmux, mjpeg, vp8, vp9, vp9raw, h264, hevc, av1, av1raw, wav, flac, ogg, aiff, caf, opusraw, vorbisraw, vp8enc, mp3, mp3raw, ac3raw, alac, qtaudio, opusenc, subs, subtrack, burnin, vobsub, pgs, dvbsub, vp9enc, av1enc, trim, ffv1, ffv1raw, ffv1enc, qtraw, h264enc, h264threads, hevcthreads, vp8threads, vp9threads, av1threads, ffv1threads, hevcenc, hwdecode, afilters, deinterlace."),
};

static MediaContext Context() => MediaContext.Default with
{
    Egami = EgamiContext.Default with
    {
        MaxParallelism = 1,
        Limits = SafetyLimits.Default with { MaxPixels = 4_000_000, MaxTotalBytes = 256L * 1024 * 1024, MaxMetadataBytes = 1024 * 1024 },
    },
    Limits = MediaLimits.Default with { MaxPacketBytes = 8 << 20, MaxHeaderBytes = 1 << 20, MaxIndexEntries = 1_000_000, MaxTracks = 16 },
};

// The VP8 encoder: the first bytes pick the size and options, the rest fills the frames; every frame must come back out of
// Egami's decoder, and nothing may throw, since every option it can pick is valid.
static void EncodeVp8(Stream stream)
{
    byte[] data = ReadAll(stream);
    if (data.Length < 9)
    {
        return;
    }

    int width = 1 + (data[0] % 48), height = 1 + (data[1] % 48), frames = 1 + (data[2] % 12);
    RateControlMode mode = (RateControlMode)(data[3] % 4);
    VideoEncoderOptions options = new()
    {
        Width = width,
        Height = height,
        Quality = data[4] % 101,
        Effort = data[5] % 11,
        RateControl = mode,
        Bitrate = mode is RateControlMode.Bitrate or RateControlMode.ConstantBitrate ? 1000 + (data[6] * 4000L) : null,
        Quantizer = mode == RateControlMode.Quantizer ? data[6] % 128 : null,
        LatencyMode = (data[7] & 1) != 0 ? LatencyMode.Realtime : LatencyMode.Quality,
        KeyframeInterval = (data[7] & 2) != 0 ? 1 + (data[7] >> 4) : null,
        Vp8 = new Vp8EncoderOptions { Alpha = (data[7] & 4) != 0, Partitions = 1 << ((data[7] >> 3) & 3), GoldenInterval = 4 + (data[6] % 8) },
    };
    MediaContext context = Context();
    using IVideoEncoder encoder = VideoCodecs.Vp8.CreateEncoder(options, context);
    List<EncodedPacket> packets = [];
    int at = 0;
    for (int f = 0; f < frames; f++)
    {
        YuvRaster<byte> picture = YuvRaster.Create(width, height, ChromaFormat.Yuv420, YuvColor.Bt601Limited, alpha: true);
        foreach (YuvPlane<byte>? plane in (YuvPlane<byte>?[])[picture.Y, picture.U, picture.V, picture.A])
        {
            for (int y = 0; y < plane!.Height; y++)
            {
                Span<byte> row = plane.Row(y);
                for (int x = 0; x < row.Length; x++)
                {
                    row[x] = data[8 + (at++ % (data.Length - 8))];
                }
            }
        }

        using YuvVideoFrame frame = new(picture, new MediaTime(f, new Rational(1, 30)));
        encoder.Send(frame, new EncodeFrameOptions { ForceKeyframe = (data[(at + f) % data.Length] & 7) == 0 });
        while (encoder.TryReceive(out EncodedPacket? packet))
        {
            packets.Add(packet);
        }
    }

    encoder.Flush();
    while (encoder.TryReceive(out EncodedPacket? packet))
    {
        packets.Add(packet);
    }

    using IVideoDecoder decoder = VideoCodecs.Vp8.CreateDecoder(encoder.Track, null, context);
    int shown = 0;
    foreach (EncodedPacket packet in packets)
    {
        using (packet)
        {
            decoder.Send(packet);
            while (decoder.TryReceive(out YuvVideoFrame? frame))
            {
                frame.Dispose();
                shown++;
            }
        }
    }

    decoder.Flush();
    while (decoder.TryReceive(out YuvVideoFrame? frame))
    {
        frame.Dispose();
        shown++;
    }

    if (shown != frames)
    {
        throw new InvalidOperationException($"{frames} frames went in, {shown} came out of the decoder.");
    }
}

// The VP9 encoder: the first bytes pick the size, format and options, the rest fills the frames; every frame must come back out
// of Egami's decoder at the coded depth and chroma format, and nothing may throw, since every option it can pick is valid.
// VP9 or AV1 encoding of random frames with random options (AV1 smaller, as it is slower), every packet decoded again.
static void EncodeVp9OrAv1(Stream stream, VideoCodec codec)
{
    byte[] data = ReadAll(stream);
    if (data.Length < 10)
    {
        return;
    }

    bool av1 = codec == VideoCodecs.Av1;
    int width = 1 + (data[0] % (av1 ? 48 : 80)), height = 1 + (data[1] % (av1 ? 32 : 48)), frames = 1 + (data[2] % (av1 ? 8 : 10));
    RateControlMode mode = (RateControlMode)(data[3] % 4);
    int depth = (data[8] & 3) switch { 1 => 10, 2 => 12, _ => 8 };
    ChromaFormat chroma = ((data[8] >> 2) % 3) switch { 1 => ChromaFormat.Yuv422, 2 => ChromaFormat.Yuv444, _ => ChromaFormat.Yuv420 };
    VideoEncoderOptions options = new()
    {
        Width = width,
        Height = height,
        Quality = data[4] % 101,
        Effort = data[5] % 11,
        RateControl = mode,
        Bitrate = mode is RateControlMode.Bitrate or RateControlMode.ConstantBitrate ? 1000 + (data[6] * 4000L) : null,
        Quantizer = mode == RateControlMode.Quantizer ? data[6] : null,
        LatencyMode = (data[7] & 1) != 0 ? LatencyMode.Realtime : LatencyMode.Quality,
        KeyframeInterval = (data[7] & 2) != 0 ? 1 + (data[7] >> 4) : null,
        Vp9 = new Vp9EncoderOptions
        {
            Alpha = (data[7] & 4) != 0 && depth == 8,
            AdaptiveQuantization = (data[7] & 8) != 0,
            ErrorResilient = (data[8] & 16) != 0,
            GoldenInterval = 4 + (data[6] % 8),
            TileColumns = 1 << ((data[8] >> 5) & 3),
        },
        Av1 = new Av1EncoderOptions
        {
            AlternateReference = (data[7] & 4) == 0,
            Pyramid = (data[8] & 32) == 0,
            AdaptiveQuantization = (data[7] & 8) == 0,
            ErrorResilient = (data[8] & 16) != 0,
            GoldenInterval = 4 + (data[6] % 8),
            ScreenContent = ((data[8] >> 6) & 3) switch { 1 => true, 2 => false, _ => null },
        },
    };
    MediaContext context = Context();
    using IVideoEncoder encoder = codec.CreateEncoder(options, context);
    List<EncodedPacket> packets = [];
    int at = 0;
    for (int f = 0; f < frames; f++)
    {
        YuvColor color = YuvColor.Bt601Limited;
        YuvRaster picture;
        if (depth == 8)
        {
            YuvRaster<byte> bytes = YuvRaster.Create(width, height, chroma, color, alpha: true);
            foreach (YuvPlane<byte>? plane in (YuvPlane<byte>?[])[bytes.Y, bytes.U, bytes.V, bytes.A])
            {
                for (int y = 0; y < plane!.Height; y++)
                {
                    Span<byte> row = plane.Row(y);
                    for (int x = 0; x < row.Length; x++)
                    {
                        row[x] = data[9 + (at++ % (data.Length - 9))];
                    }
                }
            }

            picture = bytes;
        }
        else
        {
            YuvRaster<ushort> words = YuvRaster.Create(width, height, chroma, depth, color);
            foreach (YuvPlane<ushort>? plane in (YuvPlane<ushort>?[])[words.Y, words.U, words.V])
            {
                for (int y = 0; y < plane!.Height; y++)
                {
                    Span<ushort> row = plane.Row(y);
                    for (int x = 0; x < row.Length; x++)
                    {
                        row[x] = (ushort)((data[9 + (at++ % (data.Length - 9))] << (depth - 8)) | (data[(at + x) % data.Length] & ((1 << (depth - 8)) - 1)));
                    }
                }
            }

            picture = words;
        }

        using YuvVideoFrame frame = new(picture, new MediaTime(f, new Rational(1, 30)));
        encoder.Send(frame, new EncodeFrameOptions { ForceKeyframe = (data[(at + f) % data.Length] & 7) == 0 });
        while (encoder.TryReceive(out EncodedPacket? packet))
        {
            packets.Add(packet);
        }
    }

    encoder.Flush();
    while (encoder.TryReceive(out EncodedPacket? packet))
    {
        packets.Add(packet);
    }

    using IVideoDecoder decoder = codec.CreateDecoder(encoder.Track, null, context);
    int shown = 0;
    foreach (EncodedPacket packet in packets)
    {
        using (packet)
        {
            decoder.Send(packet);
            while (decoder.TryReceive(out YuvVideoFrame? frame))
            {
                using (frame)
                {
                    if (frame.Raster.BitDepth != depth || frame.Raster.ChromaFormat != chroma)
                    {
                        throw new InvalidOperationException($"A {depth}-bit {chroma} frame came out as {frame.Raster.BitDepth}-bit {frame.Raster.ChromaFormat}.");
                    }
                }

                shown++;
            }
        }
    }

    decoder.Flush();
    while (decoder.TryReceive(out YuvVideoFrame? frame))
    {
        frame.Dispose();
        shown++;
    }

    if (shown != frames)
    {
        throw new InvalidOperationException($"{frames} frames went in, {shown} came out of the decoder.");
    }
}

// The H.264 encoder: the first bytes pick an even size, the profile, entropy coder, effort, B-frames, slices, threads, rate
// control and QP limits, the rest fills the frames; every option it can pick is valid, so nothing may throw, and every frame
// must come back out of Egami's decoder at the coded size.
static void EncodeH264(Stream stream)
{
    byte[] data = ReadAll(stream);
    if (data.Length < 13)
    {
        return;
    }

    int width = 2 * (1 + (data[0] % 48)), height = 2 * (1 + (data[1] % 32)), frames = 1 + (data[2] % 10);
    RateControlMode mode = (RateControlMode)(data[3] % 4);
    H264Profile profile = (data[8] % 3) switch { 1 => H264Profile.Main, 2 => H264Profile.ConstrainedBaseline, _ => H264Profile.High };
    bool baseline = profile == H264Profile.ConstrainedBaseline;
    int minQp = data[9] % 30, maxQp = minQp + (data[10] % (52 - minQp));
    VideoEncoderOptions options = new()
    {
        Width = width,
        Height = height,
        Quality = data[4] % 101,
        Effort = data[5] % 11,
        RateControl = mode,
        Bitrate = mode is RateControlMode.Bitrate or RateControlMode.ConstantBitrate ? 1000 + (data[6] * 4000L) : null,
        Quantizer = mode == RateControlMode.Quantizer ? data[6] % 52 : null,
        LatencyMode = (data[7] & 1) != 0 ? LatencyMode.Realtime : LatencyMode.Quality,
        KeyframeInterval = (data[7] & 2) != 0 ? 1 + (data[7] >> 4) : null,
        SceneCutKeyframes = (data[7] & 4) == 0,
        H264 = new H264EncoderOptions
        {
            Profile = profile,
            Entropy = baseline || (data[8] & 8) != 0 ? H264EntropyCoder.Cavlc : null,
            BFrames = baseline ? null : (data[11] & 7) switch { 0 => null, var b => b - 1 },
            Slices = ((data[11] >> 3) % 5) switch { 0 => null, var n => n },
            AdaptiveQuantization = (data[7] & 8) == 0,
            AnnexB = (data[8] & 16) != 0,
            MinQuantizer = minQp,
            MaxQuantizer = maxQp,
        },
    };
    MediaContext context = Context().WithH264() with { Egami = Context().Egami with { MaxParallelism = 1 + ((data[8] >> 5) & 3) } };
    using IVideoEncoder encoder = H264Codec.Instance.CreateEncoder(options, context);
    List<EncodedPacket> packets = [];
    int at = 0;
    for (int f = 0; f < frames; f++)
    {
        YuvRaster<byte> picture = YuvRaster.Create(width, height, ChromaFormat.Yuv420, YuvColor.Bt601Limited);
        foreach (YuvPlane<byte>? plane in (YuvPlane<byte>?[])[picture.Y, picture.U, picture.V])
        {
            for (int y = 0; y < plane!.Height; y++)
            {
                Span<byte> row = plane.Row(y);
                for (int x = 0; x < row.Length; x++)
                {
                    row[x] = data[12 + (at++ % (data.Length - 12))];
                }
            }
        }

        using YuvVideoFrame frame = new(picture, new MediaTime(f, new Rational(1, 30)));
        encoder.Send(frame, new EncodeFrameOptions { ForceKeyframe = (data[(at + f) % data.Length] & 7) == 0 });
        while (encoder.TryReceive(out EncodedPacket? packet))
        {
            packets.Add(packet);
        }
    }

    encoder.Flush();
    while (encoder.TryReceive(out EncodedPacket? packet))
    {
        packets.Add(packet);
    }

    using IVideoDecoder decoder = H264Codec.Instance.CreateDecoder(encoder.Track, null, context);
    int shown = 0;
    void Take()
    {
        while (decoder.TryReceive(out YuvVideoFrame? frame))
        {
            using (frame)
            {
                if (frame.Width != width || frame.Height != height)
                {
                    throw new InvalidOperationException($"A {width}x{height} frame came out as {frame.Width}x{frame.Height}.");
                }
            }

            shown++;
        }
    }

    foreach (EncodedPacket packet in packets)
    {
        using (packet)
        {
            decoder.Send(packet);
            Take();
        }
    }

    decoder.Flush();
    Take();
    if (shown != frames)
    {
        throw new InvalidOperationException($"{frames} frames went in, {shown} came out of the decoder.");
    }
}

// The HEVC encoder: the first bytes pick an even size, the profile (8-bit or 10-bit input), effort, B-frames, threads, rate
// control and QP limits, keyframe spacing, adaptive quantization and Annex B; the rest fills the frames. Every option it can pick
// is valid, so nothing may throw, and every frame must come back out of Egami's decoder at the coded size.
static void EncodeHevc(Stream stream)
{
    byte[] data = ReadAll(stream);
    if (data.Length < 13)
    {
        return;
    }

    int width = 2 * (1 + (data[0] % 48)), height = 2 * (1 + (data[1] % 32)), frames = 1 + (data[2] % 8);
    RateControlMode mode = (RateControlMode)(data[3] % 4);
    bool main10 = (data[8] & 1) != 0, words = (data[8] & 2) != 0;
    int minQp = data[9] % 30, maxQp = minQp + (data[10] % (52 - minQp));
    VideoEncoderOptions options = new()
    {
        Width = width,
        Height = height,
        Quality = data[4] % 101,
        Effort = data[5] % 11,
        RateControl = mode,
        Bitrate = mode is RateControlMode.Bitrate or RateControlMode.ConstantBitrate ? 1000 + (data[6] * 4000L) : null,
        Quantizer = mode == RateControlMode.Quantizer ? data[6] % 52 : null,
        LatencyMode = (data[7] & 1) != 0 ? LatencyMode.Realtime : LatencyMode.Quality,
        KeyframeInterval = (data[7] & 2) != 0 ? 1 + (data[7] >> 4) : null,
        SceneCutKeyframes = (data[7] & 4) == 0,
        Hevc = new HevcEncoderOptions
        {
            Profile = main10 ? HevcProfile.Main10 : (data[8] & 4) != 0 ? HevcProfile.Main : null,
            BFrames = (data[11] & 7) switch { 0 => null, var b => b - 1 },
            AdaptiveQuantization = (data[7] & 8) == 0,
            AnnexB = (data[8] & 16) != 0,
            MinQuantizer = minQp,
            MaxQuantizer = maxQp,
        },
    };
    MediaContext context = Context().WithHevc() with { Egami = Context().Egami with { MaxParallelism = 1 + ((data[8] >> 5) & 3) } };
    using IVideoEncoder encoder = HevcCodec.Instance.CreateEncoder(options, context);
    List<EncodedPacket> packets = [];
    int at = 0;
    byte Next() => data[12 + (at++ % (data.Length - 12))];
    for (int f = 0; f < frames; f++)
    {
        YuvRaster picture;
        if (words && main10)
        {
            YuvRaster<ushort> deep = YuvRaster.Create(width, height, ChromaFormat.Yuv420, 10, YuvColor.Bt709Limited);
            foreach (YuvPlane<ushort>? plane in (YuvPlane<ushort>?[])[deep.Y, deep.U, deep.V])
            {
                for (int y = 0; y < plane!.Height; y++)
                {
                    Span<ushort> row = plane.Row(y);
                    for (int x = 0; x < row.Length; x++)
                    {
                        row[x] = (ushort)(((Next() << 8) | Next()) & 1023);
                    }
                }
            }

            picture = deep;
        }
        else
        {
            YuvRaster<byte> bytes = YuvRaster.Create(width, height, ChromaFormat.Yuv420, YuvColor.Bt601Limited);
            foreach (YuvPlane<byte>? plane in (YuvPlane<byte>?[])[bytes.Y, bytes.U, bytes.V])
            {
                for (int y = 0; y < plane!.Height; y++)
                {
                    Span<byte> row = plane.Row(y);
                    for (int x = 0; x < row.Length; x++)
                    {
                        row[x] = Next();
                    }
                }
            }

            picture = bytes;
        }

        using YuvVideoFrame frame = new(picture, new MediaTime(f, new Rational(1, 30)));
        encoder.Send(frame, new EncodeFrameOptions { ForceKeyframe = (data[(at + f) % data.Length] & 7) == 0 });
        while (encoder.TryReceive(out EncodedPacket? packet))
        {
            packets.Add(packet);
        }
    }

    encoder.Flush();
    while (encoder.TryReceive(out EncodedPacket? packet))
    {
        packets.Add(packet);
    }

    using IVideoDecoder decoder = HevcCodec.Instance.CreateDecoder(encoder.Track, null, context);
    int shown = 0;
    void Take()
    {
        while (decoder.TryReceive(out YuvVideoFrame? frame))
        {
            using (frame)
            {
                if (frame.Width != width || frame.Height != height)
                {
                    throw new InvalidOperationException($"A {width}x{height} frame came out as {frame.Width}x{frame.Height}.");
                }
            }

            shown++;
        }
    }

    foreach (EncodedPacket packet in packets)
    {
        using (packet)
        {
            decoder.Send(packet);
            Take();
        }
    }

    decoder.Flush();
    Take();
    if (shown != frames)
    {
        throw new InvalidOperationException($"{frames} frames went in, {shown} came out of the decoder.");
    }
}

// Any container: probe, read every packet (decoding Motion JPEG ones), then seek and read again; then the same bytes as a
// non-seekable stream.
static void Demux(Stream stream)
{
    byte[] data = ReadAll(stream);
    // A reference movie is followed back into the same bytes, so the follower's bounds run too.
    MediaContext context = Context().WithContainer(new MovFormat { OpenReference = (_, _) => Task.FromResult<Stream?>(new MemoryStream(data)) });
    try
    {
        using IDemuxer demuxer = MediaFile.OpenDemuxer(new MemoryStream(data), context);
        ReadAndDecode(demuxer, context, maxPackets: 200);
        demuxer.Seek(MediaTime.FromSeconds(0.5));
        ReadAndDecode(demuxer, context, maxPackets: 20);
        demuxer.Seek(MediaTime.Zero);
        ReadAndDecode(demuxer, context, maxPackets: 5);
    }
    catch (EgamiException)
    {
    }

    try
    {
        using IDemuxer streaming = MediaFile.OpenDemuxer(new ForwardOnlyStream(data), context);
        ReadAndDecode(streaming, context, maxPackets: 200);
    }
    catch (EgamiException)
    {
    }
}

// V11 stage A: ReadPacketAsync and SeekAsync against ReadPacket and Seek. The asynchronous calls fetch into a small read-ahead
// window from a stream that returns short reads, on a seekable and a forward-only stream, and must give the same packets, the
// same seek, and the same exception type as the synchronous ones.
static void DemuxAsync(Stream stream)
{
    MediaContext context = Context();
    MediaContext small = context with { ReadAheadBytes = 1 << 12 };
    byte[] data = ReadAll(stream);
    foreach (bool seekable in (bool[])[true, false])
    {
        (List<string> expected, Type? expectedError) = Packets(() => MediaFile.OpenDemuxer(seekable ? new MemoryStream(data) : new ForwardOnlyStream(data), context), demuxer =>
        {
            List<string> packets = Take(demuxer, null, 300);
            if (seekable)
            {
                demuxer.Seek(MediaTime.FromSeconds(0.5));
                packets.Add("seek");
                packets.AddRange(Take(demuxer, null, 20));
            }

            return packets;
        });
        (List<string> actual, Type? actualError) = Packets(() => MediaFile.OpenDemuxer(new ShortReadStream(data, seekable), small), demuxer =>
        {
            List<string> packets = Take(demuxer, demuxer, 300);
            if (seekable)
            {
                demuxer.SeekAsync(MediaTime.FromSeconds(0.5)).AsTask().GetAwaiter().GetResult();
                packets.Add("seek");
                packets.AddRange(Take(demuxer, demuxer, 20));
            }

            return packets;
        });
        if (expectedError != actualError || !expected.SequenceEqual(actual))
        {
            throw new InvalidOperationException($"Async packets differ ({(seekable ? "seekable" : "forward only")}): {expected.Count} sync, {actual.Count} async, errors {expectedError?.Name} and {actualError?.Name}.");
        }
    }

    static (List<string> Packets, Type? Error) Packets(Func<IDemuxer> open, Func<IDemuxer, List<string>> read)
    {
        List<string> packets = [];
        try
        {
            using IDemuxer demuxer = open();
            packets = read(demuxer);
            return (packets, null);
        }
        catch (EgamiException e)
        {
            // What was read before the error may differ only in where it stopped; the type must not.
            return ([], e.GetType());
        }
    }

    static List<string> Take(IDemuxer demuxer, IDemuxer? async, int count)
    {
        List<string> packets = [];
        for (int i = 0; i < count; i++)
        {
            using EncodedPacket? packet = async is null ? demuxer.ReadPacket() : async.ReadPacketAsync().AsTask().GetAwaiter().GetResult();
            if (packet is null)
            {
                break;
            }

            packets.Add($"{packet.TrackNumber} {packet.Timestamp} {packet.DecodeTimestamp} {packet.Duration} {packet.IsKeyframe} {packet.IsDiscardable} {Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(packet.Data.Span))}");
        }

        return packets;
    }
}

// HLS: a playlist, a zero byte, the media playlist a multivariant playlist's variants and renditions all get, a zero byte, and
// the bytes every segment, initialization section and key request gets (a key its first 16). The playlist is parsed, then
// read through HlsFormat with a resolver, as if from the network, so no URI reaches the file system: a reader may also throw
// NotSupportedException for what it refuses (SAMPLE-AES, DRM, a local file named by a remote playlist).
static void Hls(Stream stream)
{
    MediaContext context = Context();
    byte[] data = ReadAll(stream);
    int first = Array.IndexOf(data, (byte)0);
    byte[] playlist = first < 0 ? data : data[..first];
    byte[] rest = first < 0 ? [] : data[(first + 1)..];
    int second = Array.IndexOf(rest, (byte)0);
    byte[] media = second < 0 ? rest : rest[..second];
    byte[] blob = second < 0 ? [] : rest[(second + 1)..];
    if (playlist.Length > 65536 || media.Length > 65536)
    {
        return;
    }

    try
    {
        HlsPlaylist parsed = HlsPlaylist.Parse(System.Text.Encoding.UTF8.GetString(playlist), new Uri("https://fuzz.invalid/p/index.m3u8"));
        _ = parsed.Duration;
    }
    catch (EgamiException)
    {
    }

    // A live playlist is reloaded (the same media playlist each time) without waiting, and ends after two reloads bring nothing.
    HlsFormat format = new()
    {
        BaseUri = new Uri("https://fuzz.invalid/p/index.m3u8"),
        Clock = NoWait.Instance,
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
    try
    {
        using IDemuxer demuxer = format.OpenDemuxer(new MemoryStream(playlist), context, leaveOpen: false);
        ReadAndDecode(demuxer, context, maxPackets: 200);
        if (demuxer.CanSeek)
        {
            demuxer.Seek(MediaTime.FromSeconds(0.5));
            ReadAndDecode(demuxer, context, maxPackets: 20);
        }
    }
    catch (EgamiException)
    {
    }
    catch (NotSupportedException)
    {
    }
}

// HLS read asynchronously (V11 stage D): the input of the "hls" target, opened and read once with the synchronous calls and a
// resolver whose tasks are complete, and once with HlsFormat.OpenDemuxerAsync, ReadPacketAsync and SeekAsync and a resolver
// whose tasks complete later on the thread pool. The packets, and the type of any error, must be the same.
static void HlsAsync(Stream stream)
{
    MediaContext context = Context();
    byte[] data = ReadAll(stream);
    int first = Array.IndexOf(data, (byte)0);
    byte[] playlist = first < 0 ? data : data[..first];
    byte[] rest = first < 0 ? [] : data[(first + 1)..];
    int second = Array.IndexOf(rest, (byte)0);
    byte[] media = second < 0 ? rest : rest[..second];
    byte[] blob = second < 0 ? [] : rest[(second + 1)..];
    if (playlist.Length > 65536 || media.Length > 65536)
    {
        return;
    }

    (List<string> expected, Type? expectedError) = Read(Format(later: false), async: false);
    (List<string> actual, Type? actualError) = Read(Format(later: true), async: true);
    if (expectedError != actualError || !expected.SequenceEqual(actual))
    {
        int at = expected.Zip(actual).TakeWhile(p => p.First == p.Second).Count();
        throw new InvalidOperationException($"Async HLS packets differ at {at}: {expected.Count} sync, {actual.Count} async, errors {expectedError?.Name} and {actualError?.Name}.");
    }

    HlsFormat Format(bool later) => new()
    {
        BaseUri = new Uri("https://fuzz.invalid/p/index.m3u8"),
        Clock = NoWait.Instance,
        MaxStalledReloads = 2,
        Open = (request, _) =>
        {
            byte[] bytes = request.Kind switch
            {
                HlsResourceKind.Playlist => media,
                HlsResourceKind.Key => blob[..Math.Min(16, blob.Length)],
                _ => blob,
            };
            Stream Make()
            {
                MemoryStream s = new(bytes, writable: false);
                if (request.Range is { } range)
                {
                    s.Position = Math.Min(range.Offset, bytes.Length);
                }

                return s;
            }

            return later ? Task.Run(Make) : Task.FromResult(Make());
        },
    };

    (List<string> Packets, Type? Error) Read(HlsFormat format, bool async)
    {
        List<string> packets = [];
        try
        {
            using IDemuxer demuxer = async
                ? format.OpenDemuxerAsync(new MemoryStream(playlist), context, leaveOpen: false, CancellationToken.None).GetAwaiter().GetResult()
                : format.OpenDemuxer(new MemoryStream(playlist), context, leaveOpen: false);
            Take(demuxer, async, 200, packets);
            if (demuxer.CanSeek)
            {
                packets.Add("seek");
                if (async)
                {
                    demuxer.SeekAsync(MediaTime.FromSeconds(0.5)).AsTask().GetAwaiter().GetResult();
                }
                else
                {
                    demuxer.Seek(MediaTime.FromSeconds(0.5));
                }

                Take(demuxer, async, 20, packets);
            }

            return (packets, null);
        }
        catch (Exception e) when (e is EgamiException or NotSupportedException)
        {
            return (packets, e.GetType());
        }
    }

    static void Take(IDemuxer demuxer, bool async, int count, List<string> packets)
    {
        for (int i = 0; i < count; i++)
        {
            using EncodedPacket? packet = async ? demuxer.ReadPacketAsync().AsTask().GetAwaiter().GetResult() : demuxer.ReadPacket();
            if (packet is null)
            {
                break;
            }

            packets.Add($"{packet.TrackNumber} {packet.Timestamp} {packet.DecodeTimestamp} {packet.Duration} {packet.IsKeyframe} {packet.IsDiscardable} {Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(packet.Data.Span))}");
        }
    }
}

// Smart cut (V5.6): the first four bytes pick the mode, the start and end (in 1/64 s) and the output container, the rest is a
// media file. A trim may fail only as the API says: broken data, a start past the end, a stream with no keyframe, or a track
// the container cannot hold.
static void Trim(Stream stream)
{
    MediaContext context = Context();
    byte[] data = ReadAll(stream);
    if (data.Length < 5)
    {
        return;
    }

    TrimMode mode = (TrimMode)(data[0] % 3);
    MediaTime start = new(data[1], new Rational(1, 64));
    MediaTime? end = data[2] == 0 ? null : start + new MediaTime(data[2], new Rational(1, 64));
    string format = (data[3] % 4) switch { 0 => "mkv", 1 => "webm", 2 => "mp4", _ => "ivf" };
    try
    {
        using MemoryStream output = new();
        TrimResult result = MediaFile.Trim(new MemoryStream(data, 4, data.Length - 4), output, format, start, end, mode, context: context, leaveOpen: true);
        if (result.Frames < result.ReencodedFrames || result.Start < MediaTime.Zero)
        {
            throw new InvalidOperationException($"The trim reports {result.Frames} frames, {result.ReencodedFrames} encoded again, from {result.Start}.");
        }
    }
    catch (EgamiException)
    {
    }
    catch (ArgumentOutOfRangeException e) when (e.ParamName == "start")
    {
    }
    catch (InvalidDataException)
    {
    }
    catch (NotSupportedException)
    {
    }
}

// An audio file (V5.0: WAV, Wave64, RF64, FLAC; V5.9: AIFF, AIFF-C, G.711, CAF): decode it through AudioReader, converting to 16-bit stereo at 22.05 kHz so the
// resampler and mixer run too, seek and decode again; then the same bytes as a non-seekable stream with the codec's own samples.
static void ReadAudio(Stream stream)
{
    MediaContext context = Context() with { Egami = Context().Egami with { Diagnostics = _ => { } } };
    byte[] data = ReadAll(stream);
    static void Drain(Egami.Video.AudioReader reader, int maxFrames)
    {
        for (int i = 0; i < maxFrames && reader.TryRead(out Egami.Video.Audio.AudioFrame? frame); i++)
        {
            frame.Dispose();
        }
    }

    try
    {
        using Egami.Video.AudioReader reader = Egami.Video.AudioReader.Open(new MemoryStream(data), new Egami.Video.AudioReaderOptions
        {
            SampleFormat = Egami.Video.Audio.SampleFormat.S16,
            SampleRate = 22050,
            Layout = Egami.Video.Audio.ChannelLayout.Stereo,
            Quality = Egami.Video.Audio.ResamplerQuality.Fast,
        }, context);
        Drain(reader, 100);
        reader.Seek(MediaTime.FromSeconds(0.25));
        Drain(reader, 10);
    }
    catch (EgamiException)
    {
    }

    try
    {
        using Egami.Video.AudioReader streaming = Egami.Video.AudioReader.Open(new ForwardOnlyStream(data), new Egami.Video.AudioReaderOptions { SampleFormat = null, Errors = DecodeErrorMode.Conceal }, context);
        Drain(streaming, 100);
    }
    catch (EgamiException)
    {
    }
}

// An MPEG audio file (V5.8): read as any audio file (exact seeks), then with Mp3Format.FastSeek, seeking by the Xing table.
static void ReadMp3(Stream stream)
{
    byte[] data = ReadAll(stream);
    ReadAudio(new MemoryStream(data));
    MediaContext context = Context();
    try
    {
        using IDemuxer demuxer = new Mp3Format { FastSeek = true }.OpenDemuxer(new MemoryStream(data), context, leaveOpen: false);
        ReadAndDecode(demuxer, context, maxPackets: 50);
        demuxer.Seek(MediaTime.FromSeconds(0.2));
        ReadAndDecode(demuxer, context, maxPackets: 20);
    }
    catch (EgamiException)
    {
    }
}

// Raw MPEG audio bytes (V5.8): the first byte picks mono or stereo and the error mode, then chunks with 16-bit big-endian
// lengths go to the decoder as packets, so frames are cut anywhere, as AVI chunks cut them; a zero length is a lost packet.
static void DecodeMp3Packets(Stream stream)
{
    byte[] data = ReadAll(stream);
    if (data.Length < 1)
    {
        return;
    }

    MediaContext context = Context() with { Egami = Context().Egami with { Diagnostics = _ => { } } };
    Egami.Video.AudioTrackInfo track = new() { Number = 1, Kind = TrackKind.Audio, CodecId = CodecIds.Mp3, TimeBase = new Rational(1, 44100), SampleRate = 44100, Channels = (data[0] & 1) + 1 };
    Egami.Video.Audio.AudioDecoderOptions options = new() { Errors = (data[0] & 2) != 0 ? DecodeErrorMode.Skip : DecodeErrorMode.Conceal, KeepPadding = (data[0] & 4) != 0 };
    using Egami.Video.Audio.IAudioDecoder decoder = Egami.Video.Audio.Codecs.Mp3Codec.Instance.CreateDecoder(track, options, context);
    int p = 1;
    int n = 0;
    while (p + 2 <= data.Length && n < 200)
    {
        int length = Math.Min((data[p] << 8) | data[p + 1], data.Length - p - 2);
        if (length == 0)
        {
            decoder.SendLoss(new MediaTime(1152, track.TimeBase));
        }
        else
        {
            using EncodedPacket packet = EncodedPacket.Rent(1, length, new MediaTime(n * 1152L, track.TimeBase));
            data.AsSpan(p + 2, length).CopyTo(packet.GetWritableData().Span);
            packet.Duration = n % 7 == 6 ? new MediaTime(500, track.TimeBase) : null;
            decoder.Send(packet);
        }

        p += 2 + length;
        n++;
        while (decoder.TryReceive(out Egami.Video.Audio.AudioFrame? frame))
        {
            frame.Dispose();
        }
    }

    decoder.Flush();
    while (decoder.TryReceive(out Egami.Video.Audio.AudioFrame? frame))
    {
        frame.Dispose();
    }
}

// Raw AC-3 bytes (V5.9): the first byte's bits turn the CRC check on (1), pick Skip over Conceal (2), a stereo downmix (4) and half
// the dynamic range control (8); then chunks with 16-bit big-endian lengths go to the decoder as packets, so frames are cut
// anywhere; a zero length is a lost packet. Damaged frames must never throw in Skip or Conceal.
static void DecodeAc3Packets(Stream stream)
{
    byte[] data = ReadAll(stream);
    if (data.Length < 1)
    {
        return;
    }

    MediaContext context = Context() with { Egami = Context().Egami with { Diagnostics = _ => { } } };
    Egami.Video.AudioTrackInfo track = new() { Number = 1, Kind = TrackKind.Audio, CodecId = CodecIds.Ac3, TimeBase = new Rational(1, 48000), SampleRate = 48000, Channels = 6 };
    Egami.Video.Audio.AudioDecoderOptions options = new()
    {
        Errors = (data[0] & 2) != 0 ? DecodeErrorMode.Skip : DecodeErrorMode.Conceal,
        VerifyChecksums = (data[0] & 1) != 0,
        Ac3 = new Egami.Video.Audio.Codecs.Ac3DecoderOptions
        {
            Downmix = (data[0] & 4) != 0 ? Egami.Video.Audio.ChannelLayout.Stereo : null,
            DynamicRange = (data[0] & 8) != 0 ? 0.5f : 1,
        },
    };
    using Egami.Video.Audio.IAudioDecoder decoder = Egami.Video.Audio.Codecs.Ac3Codec.Instance.CreateDecoder(track, options, context);
    int p = 1;
    int n = 0;
    while (p + 2 <= data.Length && n < 200)
    {
        int length = Math.Min((data[p] << 8) | data[p + 1], data.Length - p - 2);
        if (length == 0)
        {
            decoder.SendLoss(new MediaTime(1536, track.TimeBase));
        }
        else
        {
            using EncodedPacket packet = EncodedPacket.Rent(1, length, new MediaTime(n * 1536L, track.TimeBase));
            data.AsSpan(p + 2, length).CopyTo(packet.GetWritableData().Span);
            decoder.Send(packet);
        }

        p += 2 + length;
        n++;
        while (decoder.TryReceive(out Egami.Video.Audio.AudioFrame? frame))
        {
            frame.Dispose();
        }
    }

    decoder.Flush();
    while (decoder.TryReceive(out Egami.Video.Audio.AudioFrame? frame))
    {
        frame.Dispose();
    }
}

// ALAC packets (V5.9 stage C), in the layout of tools/video/make-alac-references.py: the 24-byte ALACSpecificConfig, then each
// packet as a little-endian 32-bit length and its bytes. A config the decoder refuses is fine; a packet must never throw.
static void DecodeAlacPackets(Stream stream)
{
    byte[] data = ReadAll(stream);
    if (data.Length < 24)
    {
        return;
    }

    MediaContext context = Context() with { Egami = Context().Egami with { Diagnostics = _ => { } } };
    Egami.Video.AudioTrackInfo track = new()
    {
        Number = 1,
        Kind = TrackKind.Audio,
        CodecId = CodecIds.Alac,
        CodecPrivate = data.AsMemory(0, 24),
        TimeBase = new Rational(1, 44100),
        SampleRate = 44100,
        Channels = Math.Clamp((int)data[9], 1, 8),
    };
    Egami.Video.Audio.AudioDecoderOptions options = new() { Errors = (data[10] & 1) != 0 ? DecodeErrorMode.Skip : DecodeErrorMode.Conceal };
    Egami.Video.Audio.IAudioDecoder decoder;
    try
    {
        decoder = Egami.Video.Audio.Codecs.AlacCodec.Instance.CreateDecoder(track, options, context);
    }
    catch (UnsupportedFormatException)
    {
        return;
    }

    using (decoder)
    {
        int p = 24;
        int n = 0;
        while (p + 4 <= data.Length && n < 200)
        {
            int length = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(p)), (uint)(data.Length - p - 4));
            if (length == 0)
            {
                decoder.SendLoss(new MediaTime(4096, track.TimeBase));
            }
            else
            {
                using EncodedPacket packet = EncodedPacket.Rent(1, length, new MediaTime(n * 4096L, track.TimeBase));
                data.AsSpan(p + 4, length).CopyTo(packet.GetWritableData().Span);
                packet.Duration = n % 5 == 4 ? new MediaTime(1000, track.TimeBase) : null;
                decoder.Send(packet);
            }

            p += 4 + length;
            n++;
            while (decoder.TryReceive(out Egami.Video.Audio.AudioFrame? frame))
            {
                frame.Dispose();
            }
        }
    }
}

// QuickTime's IMA 4:1 and MACE packets: a 36-byte sound description as stored (the codec, the version and, in its low byte,
// the channel count are the input's), then each packet as a little-endian 32-bit length and its bytes. A description the
// codecs do not take or a channel count they refuse is fine; a packet must never throw.
static void DecodeQuickTimeAudioPackets(Stream stream)
{
    byte[] data = ReadAll(stream);
    if (data.Length < 36)
    {
        return;
    }

    MediaContext context = Context() with { Egami = Context().Egami with { Diagnostics = _ => { } } };
    Egami.Video.AudioTrackInfo track = new()
    {
        Number = 1,
        Kind = TrackKind.Audio,
        CodecId = CodecIds.QuickTimeAudio,
        CodecPrivate = data.AsMemory(0, 36),
        TimeBase = new Rational(1, 22050),
        SampleRate = 22050,
        Channels = data[25],
    };
    if (context.FindAudioCodec(track) is not { } codec)
    {
        return;
    }

    Egami.Video.Audio.IAudioDecoder decoder;
    try
    {
        decoder = codec.CreateDecoder(track, null, context);
    }
    catch (UnsupportedFormatException)
    {
        return;
    }

    using (decoder)
    {
        int p = 36;
        int n = 0;
        while (p + 4 <= data.Length && n < 200)
        {
            int length = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(p)), (uint)(data.Length - p - 4));
            if (length == 0)
            {
                decoder.SendLoss(new MediaTime(1024, track.TimeBase));
            }
            else
            {
                using EncodedPacket packet = EncodedPacket.Rent(1, length, new MediaTime(n * 1024L, track.TimeBase));
                data.AsSpan(p + 4, length).CopyTo(packet.GetWritableData().Span);
                packet.Duration = n % 5 == 4 ? new MediaTime(100, track.TimeBase) : null;
                decoder.Send(packet);
            }

            p += 4 + length;
            n++;
            while (decoder.TryReceive(out Egami.Video.Audio.AudioFrame? frame))
            {
                frame.Dispose();
            }

            if (n % 7 == 0)
            {
                decoder.Reset();
            }
        }
    }
}

// Opus encoding (V5.7): the first bytes pick the channels (1 to 8), the rate (the five Opus rates, or 44.1 kHz through the
// resampler) and every encoder setting; the rest is 16-bit audio, encoded in odd-sized frames, then decoded again. Every
// packet must parse and the decoder must give back exactly the samples that went in.
static void EncodeOpus(Stream stream)
{
    byte[] data = ReadAll(stream);
    if (data.Length < 8)
    {
        return;
    }

    int channels = 1 + (data[0] % 8);
    int rate = (data[1] % 6) switch { 0 => 8000, 1 => 12000, 2 => 16000, 3 => 24000, 4 => 44100, _ => 48000 };
    double[] durations = [2.5, 5, 10, 20, 40, 60, 80, 100, 120];
    Egami.Video.Audio.Codecs.OpusEncoderOptions opus = new()
    {
        Bitrate = (data[2] & 0x80) != 0 ? null : 500 + (data[2] * 2000 * channels),
        RateMode = (Egami.Video.Audio.Codecs.OpusRateMode)(data[3] % 3),
        Application = (Egami.Video.Audio.Codecs.OpusApplication)((data[3] >> 2) % 3),
        FrameDuration = TimeSpan.FromMilliseconds(durations[data[4] % durations.Length]),
        Effort = data[5] % 11,
        Bandwidth = (data[6] & 7) is var b && b < 5 ? (Egami.Video.Audio.Codecs.OpusBandwidth)(1101 + b) : null,
        InbandFec = (data[6] & 8) != 0,
        Dtx = (data[6] & 16) != 0,
        ExpectedLoss = data[7] % 101,
    };
    Egami.Video.Audio.ChannelLayout layout = Egami.Video.Audio.ChannelLayout.ForChannelCount(channels);
    MediaContext context = Context();
    using Egami.Video.Audio.IAudioEncoder encoder = Egami.Video.Audio.AudioCodecs.Opus.CreateEncoder(
        new Egami.Video.Audio.AudioEncoderOptions { SampleRate = rate, Layout = layout, Opus = opus }, context);
    int samples = Math.Min((data.Length - 8) / 2 / channels, 48000);
    List<EncodedPacket> packets = [];
    int at = 0;
    while (at < samples)
    {
        int n = Math.Min(samples - at, 1 + (data[8 + (at % (data.Length - 8))] * 7));
        using Egami.Video.Audio.AudioFrame frame = new(Egami.Video.Audio.SampleFormat.S16, layout, rate, n, new MediaTime(at, new Rational(1, rate)), context);
        data.AsSpan(8 + (at * 2 * channels), n * 2 * channels).CopyTo(frame.GetBytes(0));
        encoder.Send(frame);
        at += n;
        while (encoder.TryReceive(out EncodedPacket? packet))
        {
            packets.Add(packet);
        }
    }

    encoder.Flush();
    while (encoder.TryReceive(out EncodedPacket? packet))
    {
        packets.Add(packet);
    }

    using Egami.Video.Audio.IAudioDecoder decoder = Egami.Video.Audio.AudioCodecs.CreateDecoder(encoder.Track, null, context);
    long decoded = 0;
    foreach (EncodedPacket packet in packets)
    {
        using (packet)
        {
            if (Egami.Video.Audio.Codecs.Opus.OpusPacket.SampleCount(packet.Data.Span, 48000) <= 0)
            {
                throw new InvalidOperationException($"The encoder made a packet that does not parse ({packet.Data.Length} bytes).");
            }

            decoder.Send(packet);
            while (decoder.TryReceive(out Egami.Video.Audio.AudioFrame? frame))
            {
                // The decoder starts at minus the pre-skip; AudioReader drops that part, so count only what follows 0.
                long start = frame.Timestamp.Rescale(new Rational(1, 48000)).Ticks;
                decoded += Math.Max(0, Math.Min(frame.SampleCount, start + frame.SampleCount));
                frame.Dispose();
            }
        }
    }

    long expected = rate == 44100 ? -1 : samples * 48000L / rate;
    if (expected >= 0 && decoded != expected)
    {
        throw new InvalidOperationException($"{samples} samples at {rate} Hz went in, {decoded} at 48 kHz came out.");
    }
}

// Raw Opus packets (V5.1): the first byte picks mono or stereo, then packets with 16-bit big-endian lengths go to the
// decoder; a zero length is a lost packet (concealment), and every third packet is also decoded as in-band FEC.
static void DecodeOpusPackets(Stream stream)
{
    byte[] data = ReadAll(stream);
    if (data.Length < 1)
    {
        return;
    }

    Egami.Video.Audio.Codecs.Opus.OpusStreamDecoder decoder = new((data[0] & 1) + 1);
    float[] pcm = new float[5760 * 2];
    int p = 1;
    int n = 0;
    while (p + 2 <= data.Length && n++ < 200)
    {
        int length = Math.Min((data[p] << 8) | data[p + 1], data.Length - p - 2);
        ReadOnlySpan<byte> packet = data.AsSpan(p + 2, length);
        p += 2 + length;
        if (length == 0)
        {
            decoder.Decode([], pcm, Math.Max(120, decoder.LastPacketDuration), false, false, out _);
            continue;
        }

        if (n % 3 == 0)
        {
            decoder.Decode(packet, pcm, 5760, true, false, out _);
        }

        decoder.Decode(packet, pcm, 5760, false, false, out _);
    }
}

// Vorbis packets, each after a 16-bit big-endian length: the first three are the headers, the rest audio packets decoded in
// turn (V5.5); a corrupt packet must leave the decoder able to take the next.
static void DecodeVorbisPackets(Stream stream)
{
    byte[] data = ReadAll(stream);
    List<byte[]> packets = [];
    int p = 0;
    while (p + 2 <= data.Length && packets.Count < 200)
    {
        int length = Math.Min((data[p] << 8) | data[p + 1], data.Length - p - 2);
        packets.Add(data.AsSpan(p + 2, length).ToArray());
        p += 2 + length;
    }

    if (packets.Count < 3)
    {
        return;
    }

    Egami.Video.Audio.Codecs.Vorbis.VorbisDecoder decoder;
    try
    {
        decoder = new(packets[..3]);
    }
    catch (EgamiException)
    {
        return;
    }

    int previous = 0;
    for (int i = 3; i < packets.Count; i++)
    {
        decoder.PacketSamples(packets[i], ref previous);
        try
        {
            int count = decoder.Decode(packets[i]);
            for (int c = 0; c < decoder.Channels; c++)
            {
                _ = decoder.GetSamples(c)[..count];
            }
        }
        catch (CorruptDataException)
        {
        }

        if (i % 50 == 0)
        {
            decoder.Reset();
        }
    }
}

// An MP4 file (V4.1): read up to 200 packets, write them to MP4 three ways (moov first in place and from a temporary file,
// moov at the end), and read each back: it must open and give the same number of packets, each with the same bytes.
// A transport stream's first packets copied into MP4, QuickTime and Matroska, which convert Annex B video, and read back.
static void RemuxTs(Stream stream)
{
    MediaContext context = Context();
    byte[] data = ReadAll(stream);
    List<EncodedPacket> packets = [];
    IReadOnlyList<TrackInfo> tracks;
    try
    {
        using IDemuxer demuxer = MpegTsFormat.Instance.OpenDemuxer(new MemoryStream(data), context, leaveOpen: false);
        tracks = demuxer.Tracks;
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
        foreach (ContainerFormat format in new ContainerFormat[] { Mp4Format.Instance, MovFormat.Instance, MatroskaFormat.Instance })
        {
            MemoryStream output = new();
            try
            {
                using IMuxer muxer = format.CreateMuxer(output, tracks, context, leaveOpen: true);
                foreach (EncodedPacket packet in packets)
                {
                    muxer.WritePacket(packet);
                }

                muxer.Finish();
            }
            catch (NotSupportedException)
            {
                // A codec the container cannot hold.
                continue;
            }

            using IDemuxer again = (format is MatroskaFormat ? MatroskaFormat.Instance : (ContainerFormat)Mp4Format.Instance).OpenDemuxer(new MemoryStream(output.ToArray()), context, leaveOpen: false);
            int count = 0;
            while (again.ReadPacket() is { } read)
            {
                read.Dispose();
                count++;
            }

            if (count > packets.Count)
            {
                throw new InvalidOperationException($"{packets.Count} packets were written, {count} read back.");
            }
        }
    }
    finally
    {
        packets.ForEach(p => p.Dispose());
    }
}

static void RemuxMp4(Stream stream)
{
    MediaContext context = Context();
    byte[] data = ReadAll(stream);
    List<EncodedPacket> packets = [];
    IReadOnlyList<TrackInfo> tracks;
    MediaMetadata metadata;
    try
    {
        using IDemuxer demuxer = Mp4Format.Instance.OpenDemuxer(new MemoryStream(data), context, leaveOpen: false);
        tracks = demuxer.Tracks;
        metadata = demuxer.Info.Metadata;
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
        foreach (Mp4Format format in new[] { Mp4Format.Instance, new Mp4Format { MoovAtEnd = true } })
        {
            foreach (bool seekable in new[] { true, false })
            {
                if (format.MoovAtEnd && !seekable)
                {
                    continue;
                }

                MemoryStream output = new();
                try
                {
                    using IMuxer muxer = format.CreateMuxer(seekable ? output : new Seeds.UnseekableWriter(output), tracks, metadata, context, leaveOpen: true);
                    foreach (EncodedPacket packet in packets)
                    {
                        muxer.WritePacket(packet);
                    }
                }
                catch (NotSupportedException)
                {
                    // A track MP4 cannot hold, such as one read without its sample description.
                    return;
                }

                using IDemuxer again = Mp4Format.Instance.OpenDemuxer(new MemoryStream(output.ToArray()), context, leaveOpen: false);
                int count = 0;
                Dictionary<int, Queue<EncodedPacket>> byTrack = packets.GroupBy(p => p.TrackNumber).ToDictionary(g => g.Key, g => new Queue<EncodedPacket>(g));
                Dictionary<int, int> numbers = tracks.Select((t, i) => (i + 1, t.Number)).ToDictionary();
                while (again.ReadPacket() is { } read)
                {
                    using (read)
                    {
                        count++;
                        EncodedPacket written = byTrack[numbers[read.TrackNumber]].Dequeue();

                        // H.264 and HEVC without a configuration record are taken as Annex B and converted on the way in.
                        if (!read.Data.Span.SequenceEqual(written.Data.Span) && !Egami.Video.Codecs.AnnexBSamples.Applies(tracks[read.TrackNumber - 1]))
                        {
                            throw new InvalidOperationException($"Packet {count} came back with other bytes.");
                        }
                    }
                }

                if (count != packets.Count)
                {
                    throw new InvalidOperationException($"{packets.Count} packets were written, {count} read back.");
                }
            }
        }
    }
    finally
    {
        packets.ForEach(p => p.Dispose());
    }
}

static void MuxAsync(Stream stream)
{
    // The packets of any file Egami reads, written into each container synchronously and asynchronously, on seekable and
    // forward-only outputs: the same bytes, or the same error, and no synchronous call on the output once the muxer is made.
    MediaContext context = Context();
    byte[] data = ReadAll(stream);
    List<EncodedPacket> packets = [];
    IReadOnlyList<TrackInfo> tracks;
    MediaMetadata metadata;
    try
    {
        using IDemuxer demuxer = MediaFile.OpenDemuxer(new MemoryStream(data), context);
        tracks = demuxer.Tracks;
        metadata = demuxer.Info.Metadata;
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
        ContainerFormat[] formats =
        [
            MatroskaFormat.Instance, Mp4Format.Instance, new Mp4Format { MoovAtEnd = true }, new Mp4Format { NonSeekable = Mp4NonSeekableLayout.TempFile },
            new Mp4Format { Fragments = new Mp4FragmentOptions { Duration = TimeSpan.FromSeconds(0.2) } }, MovFormat.Instance, AviFormat.Instance,
            OggFormat.Instance, WavFormat.Instance, AiffFormat.Instance, CafFormat.Instance, FlacFormat.Instance, Mp3Format.Instance,
            AdtsFormat.Instance, Ac3Format.Instance, IvfFormat.Instance, Y4mFormat.Instance, Av1ObuFormat.Instance,
        ];
        foreach (ContainerFormat format in formats)
        {
            foreach (bool seekable in (bool[])[true, false])
            {
                (byte[]? expected, Type? expectedError, bool made) = Write(format, seekable, async: false);
                if (!made)
                {
                    continue;
                }

                (byte[]? actual, Type? actualError, _) = Write(format, seekable, async: true);
                if (expectedError != actualError || (expected is not null && !expected.AsSpan().SequenceEqual(actual)))
                {
                    throw new InvalidOperationException($"{format.Name} ({(seekable ? "seekable" : "forward only")}): async output differs, errors {expectedError?.Name} and {actualError?.Name}, {expected?.Length} and {actual?.Length} bytes.");
                }
            }
        }
    }
    finally
    {
        packets.ForEach(p => p.Dispose());
    }

    (byte[]? Bytes, Type? Error, bool Made) Write(ContainerFormat format, bool seekable, bool async)
    {
        AsyncOutput output = new(seekable);
        IMuxer muxer;
        try
        {
            muxer = format.CreateMuxer(output, tracks, metadata, context, leaveOpen: true);
        }
        catch (Exception e) when (e is NotSupportedException or ArgumentException)
        {
            return (null, null, false);
        }

        output.Strict = async;
        try
        {
            if (async)
            {
                Run(muxer).AsTask().GetAwaiter().GetResult();
            }
            else
            {
                using (muxer)
                {
                    packets.ForEach(muxer.WritePacket);
                    muxer.Finish();
                }
            }

            return (output.ToArray(), null, true);
        }
        catch (Exception e) when (e is EgamiException or NotSupportedException or ArgumentException)
        {
            // A packet the container refuses; the async run must refuse it the same way.
            return (null, e.GetType(), true);
        }
    }

    async ValueTask Run(IMuxer muxer)
    {
        await using (muxer)
        {
            foreach (EncodedPacket packet in packets)
            {
                await muxer.WritePacketAsync(packet);
            }

            await muxer.FinishAsync();
        }
    }
}

static void RemuxAsync(Stream stream)
{
    // Any file remuxed with MediaFile.RemuxAsync from a stream that returns short reads, seekable and forward only, into
    // Matroska, MP4 and AVI outputs whose synchronous calls fail (forward-only ones too): the same bytes, or the same error,
    // as MediaFile.Remux.
    MediaContext context = Context() with { ReadAheadBytes = 1 << 12 };
    byte[] data = ReadAll(stream);
    foreach (string format in (string[])["mkv", "mp4", "avi"])
    {
        foreach (bool seekable in (bool[])[true, false])
        {
            (byte[]? expected, Type? expectedError) = Remux(seekable ? new MemoryStream(data) : new ForwardOnlyStream(data), new AsyncOutput(seekable), format, async: false);
            (byte[]? actual, Type? actualError) = Remux(new ShortReadStream(data, seekable), new AsyncOutput(seekable) { Strict = true }, format, async: true);
            if (expectedError == typeof(UnsupportedFormatException) && actualError != expectedError && !seekable)
            {
                // The async open reads a forward-only input's headers ahead, so it opens what a forward-only sync open
                // refuses (an MP4 with its moov after the media): that matches the sync job on a seekable input.
                (expected, expectedError) = Remux(new MemoryStream(data), new AsyncOutput(seekable), format, async: false);
            }

            if (expectedError != actualError || (expected is not null && !expected.AsSpan().SequenceEqual(actual)))
            {
                throw new InvalidOperationException($"{format} ({(seekable ? "seekable" : "forward only")}): RemuxAsync differs, errors {expectedError?.Name} and {actualError?.Name}, {expected?.Length} and {actual?.Length} bytes.");
            }
        }
    }

    (byte[]? Bytes, Type? Error) Remux(Stream input, AsyncOutput output, string format, bool async)
    {
        try
        {
            if (async)
            {
                MediaFile.RemuxAsync(input, output, format, context: context, leaveOpen: true).GetAwaiter().GetResult();
            }
            else
            {
                MediaFile.Remux(input, output, format, context: context, leaveOpen: true);
            }

            return (output.ToArray(), null);
        }
        catch (Exception e) when (e is EgamiException or NotSupportedException or ArgumentException or InvalidDataException or EndOfStreamException)
        {
            return (null, e.GetType());
        }
    }
}

static void ReadAndDecode(IDemuxer demuxer, MediaContext context, int maxPackets)
{
    Dictionary<int, IVideoDecoder> decoders = [];
    try
    {
        foreach (VideoTrackInfo track in demuxer.Tracks.OfType<VideoTrackInfo>())
        {
            if (context.FindCodec(track) is { } codec && track.Width is > 0 and <= 2048 && track.Height is > 0 and <= 2048)
            {
                decoders[track.Number] = codec.CreateDecoder(track, null, context);
            }
        }

        for (int i = 0; i < maxPackets && demuxer.ReadPacket() is { } packet; i++)
        {
            using (packet)
            {
                _ = packet.Timestamp.ToTimeSpanOrZero();
                foreach (TrackInfo track in demuxer.Tracks)
                {
                    _ = track.Tags.Count;
                }

                _ = demuxer.Info.Chapters.Sum(c => c.Start.ToTimeSpanOrZero().Ticks);
                _ = demuxer.Info.Attachments.Sum(a => a.Data.Length);
                if (demuxer.Tracks.FirstOrDefault(t => t.Number == packet.TrackNumber) is { } owner && CodecHeaders.CanDescribe(owner))
                {
                    try
                    {
                        _ = CodecHeaders.Describe(owner, packet).Sum(f => f.Value);
                    }
                    catch (EgamiException)
                    {
                    }
                }

                if (decoders.TryGetValue(packet.TrackNumber, out IVideoDecoder? decoder))
                {
                    try
                    {
                        decoder.Send(packet);
                        while (decoder.TryReceive(out YuvVideoFrame? frame))
                        {
                            frame.Dispose();
                        }
                    }
                    catch (EgamiException)
                    {
                    }
                    catch (NotSupportedException)
                    {
                        // A CMYK, YCCK or RGB JPEG has no planes.
                    }
                }
            }
        }
    }
    finally
    {
        foreach (IVideoDecoder decoder in decoders.Values)
        {
            decoder.Dispose();
        }
    }
}

// A VP8 file (IVF or WebM, alpha included) read through VideoReader in each error mode: Skip and Conceal must never throw for
// broken frames; then an exact seek.
static void ReadVp8(Stream stream)
{
    MediaContext context = Context() with { Egami = Context().Egami with { Diagnostics = _ => { } } };
    byte[] data = ReadAll(stream);
    foreach (DecodeErrorMode mode in (DecodeErrorMode[])[DecodeErrorMode.Skip, DecodeErrorMode.Conceal, DecodeErrorMode.Throw])
    {
        try
        {
            using VideoReader reader = VideoReader.Open(new MemoryStream(data), new VideoReaderOptions { Errors = mode }, context);
            if (reader.Track.Width > 2048 || reader.Track.Height > 2048)
            {
                return;
            }

            int frames = 0;
            while (frames++ < 60 && reader.ReadFrame() is { } frame)
            {
                frame.Dispose();
            }

            reader.Seek(MediaTime.FromSeconds(0.3));
            reader.ReadFrame()?.Dispose();
        }
        catch (EgamiException) when (mode == DecodeErrorMode.Throw)
        {
        }
        catch (EgamiException e) when (e is not CorruptDataException { FormatName: "VP8" })
        {
            // Broken containers, unsupported files and safety limits, in any mode; broken VP8 frames only in Throw mode.
        }
    }
}

// A VP9 file (IVF, WebM or Matroska, alpha and HDR10+ included) read through VideoReader in each error mode, as for VP8; then an
// exact seek, and the frames converted to RGB.
static void ReadVp9(Stream stream) => ReadVideo(stream, "VP9");

// An AV1 file (IVF, WebM, Matroska, low-overhead OBUs or Annex B), as for VP9.
static void ReadAv1(Stream stream) => ReadVideo(stream, "AV1");

// A raw H.264 stream, MP4 or Matroska file with Egami.Video.H264 registered, as for VP9; then decoded again on two threads.
static void ReadH264(Stream stream)
{
    byte[] data = ReadAll(stream);
    ReadVideo(new MemoryStream(data), "H.264", Context().WithH264());
    MediaContext threaded = Context().WithH264() with { Egami = Context().Egami with { MaxParallelism = 2 } };
    ReadVideo(new MemoryStream(data), "H.264", threaded);
}

// A raw H.264 stream, MP4 or Matroska file decoded in Conceal mode on one thread and with frame threads on 2 and 8 (V10): every
// frame must be the same, the frame workers waiting for the rows they read whatever the stream does. Then 8 threads in Throw
// and Skip mode, which may fail only with H.264's own errors.
static void CompareH264Threads(Stream stream) => CompareThreads(stream, "H.264");

// The same for a raw HEVC stream, MP4 or Matroska file (V10 stage B): one thread, then frame threads on 2 and 8, in Conceal mode,
// where damaged slice data is concealed the same way however many threads decode; then 8 threads in Throw and Skip mode.
static void CompareHevcThreads(Stream stream) => CompareThreads(stream, "HEIC");

// The same for a VP8 IVF or WebM file (alpha included; V10 stage C): frames in flight wait for the reference rows their vectors
// reach and for the segment map of the frame before, and damage is concealed the same way however many threads decode.
static void CompareVp8Threads(Stream stream) => CompareThreads(stream, "VP8");

// The same for a VP9 IVF, WebM or Matroska file (V10 stage D): frames are parsed in order on the calling thread and rebuilt on frame
// workers, each waiting for the reference rows its vectors reach, so broken frames are found where one thread finds them.
static void CompareVp9Threads(Stream stream) => CompareThreads(stream, "VP9");

// AV1 IVF, WebM, MP4 and OBU files on one thread and with frame threads (V10 stage E): the same frames, errors in their turn.
static void CompareAv1Threads(Stream stream) => CompareThreads(stream, "AV1");

// FFV1 Matroska and AVI files on one thread and with frame threads for keyframes (V10 stage F): the same frames, damage in turn.
static void CompareFfv1Threads(Stream stream) => CompareThreads(stream, "FFV1");

static void CompareThreads(Stream stream, string format)
{
    byte[] data = ReadAll(stream);
    List<string>? one = VideoFrames(data, 1, DecodeErrorMode.Conceal, format);
    if (one is null)
    {
        return;
    }

    foreach (int threads in (ReadOnlySpan<int>)[2, 8])
    {
        List<string>? many = VideoFrames(data, threads, DecodeErrorMode.Conceal, format);
        if (many is null || !one.SequenceEqual(many))
        {
            throw new InvalidOperationException($"{threads} threads gave {many?.Count.ToString(CultureInfo.InvariantCulture) ?? "no"} frames, one thread {one.Count}, or other samples.");
        }
    }

    VideoFrames(data, 8, DecodeErrorMode.Throw, format);
    VideoFrames(data, 8, DecodeErrorMode.Skip, format);
}

// The MD5 of each frame's planes, up to 40 frames, or null when the file cannot be opened or a frame throws in Throw mode.
// The format is the name of the codec's own CorruptDataException: H.264, HEIC for HEVC, or VP8 (built in).
static List<string>? VideoFrames(byte[] data, int threads, DecodeErrorMode mode, string format)
{
    MediaContext codecs = format switch { "H.264" => Context().WithH264(), "HEIC" => Context().WithHevc(), _ => Context() };
    MediaContext context = codecs with { Egami = Context().Egami with { MaxParallelism = threads, Diagnostics = _ => { } } };
    List<string> hashes = [];
    VideoReader reader;
    try
    {
        reader = VideoReader.Open(new MemoryStream(data), new VideoReaderOptions { Errors = mode }, context);
    }
    catch (EgamiException)
    {
        // A file that cannot be opened in any mode, an FFV1 track whose configuration record cannot be read among them.
        return null;
    }

    try
    {
        using (reader)
        {
            if (reader.Track.Width > 2048 || reader.Track.Height > 2048)
            {
                return null;
            }

            while (hashes.Count < 40 && reader.ReadFrame() is { } frame)
            {
                using (frame)
                {
                    using IncrementalHash md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
                    switch (frame.Raster)
                    {
                        case YuvRaster<byte> r8:
                            foreach (YuvPlane<byte>? plane in new[] { r8.Y, r8.U, r8.V })
                            {
                                for (int y = 0; plane is not null && y < plane.Height; y++)
                                {
                                    md5.AppendData(plane.Row(y));
                                }
                            }

                            break;
                        case YuvRaster<ushort> r16:
                            foreach (YuvPlane<ushort>? plane in new[] { r16.Y, r16.U, r16.V })
                            {
                                for (int y = 0; plane is not null && y < plane.Height; y++)
                                {
                                    md5.AppendData(MemoryMarshal.AsBytes(plane.Row(y)));
                                }
                            }

                            break;
                    }

                    hashes.Add(Convert.ToHexString(md5.GetHashAndReset()));
                }
            }
        }
    }
    catch (EgamiException e) when (mode == DecodeErrorMode.Throw || !(e is CorruptDataException corrupt && corrupt.FormatName == format))
    {
        // Broken containers, unsupported streams and safety limits in any mode; broken frames only in Throw mode.
        return null;
    }

    return hashes;
}

// A raw HEVC stream, MP4 or Matroska file with Egami.Video.Hevc registered, as for H.264; then decoded again on two threads.
static void ReadHevc(Stream stream)
{
    byte[] data = ReadAll(stream);
    ReadVideo(new MemoryStream(data), "HEIC", Context().WithHevc());
    MediaContext threaded = Context().WithHevc() with { Egami = Context().Egami with { MaxParallelism = 2 } };
    ReadVideo(new MemoryStream(data), "HEIC", threaded);
}

// A raw H.264 or HEVC stream, MP4 or Matroska file decoded on the GPU (Egami.Video.Hardware): through WithHardwareCodecs,
// with the software decoders as the fallback, and again with the hardware codecs alone, each as for H.264. Needs a GPU with
// Vulkan Video; AFL++ in Docker has none, so this target runs with "mutate" on the host instead.
static void ReadHardware(Stream stream)
{
    byte[] data = ReadAll(stream);
    string codec = "H.264";
    try
    {
        using IDemuxer demuxer = MediaFile.OpenDemuxer(new MemoryStream(data), Context().WithH264().WithHevc());
        codec = demuxer.Info.VideoTrack?.CodecId == CodecIds.Hevc ? "HEVC" : "H.264";
    }
    catch (EgamiException)
    {
    }

    ReadVideo(new MemoryStream(data), codec, Context().WithH264().WithHevc().WithHardwareCodecs());
    ReadVideo(new MemoryStream(data), codec, Context().WithH264().WithHevc().WithCodec(HardwareVideoCodecs.H264).WithCodec(HardwareVideoCodecs.Hevc));
}

// A fuzz loop without AFL++, for targets AFL++ cannot run (the GPU ones): seeds mutated at random (bit flips, bytes set,
// chunks cut, copied and spliced from another seed), each run on a worker thread. Inputs that throw anything but an
// EgamiException, or take over 30 s, are saved in the findings directory.
static void Mutate(Action<Stream> run, double seconds, string findings, string[] seedDirectories)
{
    byte[][] seeds = [.. seedDirectories.SelectMany(Directory.GetFiles).Select(File.ReadAllBytes)];
    Directory.CreateDirectory(findings);
    Random random = new(Environment.TickCount);
    System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    int runs = 0, crashes = 0, hangs = 0;
    while (clock.Elapsed.TotalSeconds < seconds)
    {
        byte[] input = Mutated(seeds, random);
        Exception? failure = null;
        Thread worker = new(() =>
        {
            try
            {
                run(new MemoryStream(input));
            }
            catch (EgamiException)
            {
            }
            catch (Exception e)
            {
                failure = e;
            }
        }, 16 << 20);
        worker.Start();
        runs++;
        if (!worker.Join(TimeSpan.FromSeconds(30)))
        {
            hangs++;
            File.WriteAllBytes(Path.Combine(findings, $"hang-{runs}.bin"), input);
            Console.WriteLine($"Run {runs}: hang, saved; stopping, as the worker still runs.");
            break;
        }

        if (failure is not null)
        {
            crashes++;
            File.WriteAllBytes(Path.Combine(findings, $"crash-{runs}.bin"), input);
            Console.WriteLine($"Run {runs}: {failure.GetType().Name}: {failure.Message}");
        }

        if (runs % 200 == 0)
        {
            Console.WriteLine($"{clock.Elapsed.TotalSeconds:F0}s {runs} runs, {crashes} crashes, {hangs} hangs");
        }
    }

    Console.WriteLine($"{runs} runs in {clock.Elapsed.TotalSeconds:F0}s: {crashes} crashes, {hangs} hangs.");
}

static byte[] Mutated(byte[][] seeds, Random random)
{
    List<byte> data = [.. seeds[random.Next(seeds.Length)]];
    int edits = 1 << random.Next(5);
    for (int i = 0; i < edits && data.Count > 0; i++)
    {
        int at = random.Next(data.Count);
        switch (random.Next(6))
        {
            case 0:
                data[at] ^= (byte)(1 << random.Next(8));
                break;
            case 1:
                data[at] = (byte)(random.Next(3) switch { 0 => 0, 1 => 0xFF, _ => random.Next(256) });
                break;
            case 2:
                data.RemoveRange(at, Math.Min(data.Count - at, 1 + random.Next(64)));
                break;
            case 3:
                int from = random.Next(data.Count), length = Math.Min(data.Count - from, 1 + random.Next(256));
                data.InsertRange(at, data.GetRange(from, length));
                break;
            case 4:
                byte[] other = seeds[random.Next(seeds.Length)];
                int start = random.Next(other.Length);
                data.InsertRange(at, other.AsSpan(start, Math.Min(other.Length - start, 1 + random.Next(512))).ToArray());
                break;
            default:
                data[at] = (byte)(data[at] + random.Next(-4, 5));
                break;
        }
    }

    return [.. data];
}

static void ReadVideo(Stream stream, string codec, MediaContext? baseContext = null)
{
    baseContext ??= Context();
    MediaContext context = baseContext with { Egami = baseContext.Egami with { Diagnostics = _ => { } } };
    byte[] data = ReadAll(stream);
    foreach (DecodeErrorMode mode in (DecodeErrorMode[])[DecodeErrorMode.Skip, DecodeErrorMode.Conceal, DecodeErrorMode.Throw])
    {
        try
        {
            using VideoReader reader = VideoReader.Open(new MemoryStream(data), new VideoReaderOptions { Errors = mode }, context);
            if (reader.Track.Width > 2048 || reader.Track.Height > 2048)
            {
                return;
            }

            int frames = 0;
            while (frames++ < 40 && reader.ReadFrame() is { } frame)
            {
                using (frame)
                {
                    if (frames == 1)
                    {
                        using Raster<Rgba8> rgb = frame.ToRaster<Rgba8>(context.Egami);
                    }
                }
            }

            reader.Seek(MediaTime.FromSeconds(0.3));
            reader.ReadFrame()?.Dispose();
        }
        catch (EgamiException) when (mode == DecodeErrorMode.Throw)
        {
        }
        catch (EgamiException e) when (!(e is CorruptDataException corrupt && corrupt.FormatName == codec))
        {
            // Broken containers, unsupported files and safety limits, in any mode; broken frames only in Throw mode.
        }
    }
}

// An FFV1 file (Matroska or AVI) read through VideoReader with Skip, Conceal and Throw, as for VP9; then checked with
// Ffv1Codec.Verify and every packet's headers described. Only a broken configuration record or container may fail outside
// Throw mode: damaged frames must be skipped or concealed.
static void ReadFfv1(Stream stream)
{
    byte[] data = ReadAll(stream);
    MediaContext context = Context() with { Egami = Context().Egami with { Diagnostics = _ => { } } };
    foreach (DecodeErrorMode mode in (DecodeErrorMode[])[DecodeErrorMode.Skip, DecodeErrorMode.Conceal, DecodeErrorMode.Throw])
    {
        VideoReader reader;
        try
        {
            reader = VideoReader.Open(new MemoryStream(data), new VideoReaderOptions { Errors = mode }, context);
        }
        catch (EgamiException)
        {
            return;
        }

        using (reader)
        {
            if (reader.Track.Width > 2048 || reader.Track.Height > 2048)
            {
                return;
            }

            try
            {
                int frames = 0;
                while (frames++ < 40 && reader.ReadFrame() is { } frame)
                {
                    using (frame)
                    {
                        if (frames == 1)
                        {
                            using Raster<Rgba8> rgb = frame.ToRaster<Rgba8>(context.Egami);
                        }
                    }
                }
            }
            catch (EgamiException) when (mode == DecodeErrorMode.Throw)
            {
            }
            catch (EgamiException e) when (!(e is CorruptDataException corrupt && corrupt.FormatName == "FFV1"))
            {
            }
        }
    }

    try
    {
        _ = Ffv1Codec.Verify(new MemoryStream(data), context).Errors.Count;
    }
    catch (EgamiException)
    {
    }

    try
    {
        using IDemuxer demuxer = MediaFile.OpenDemuxer(new MemoryStream(data), context);
        TrackInfo? track = demuxer.Tracks.FirstOrDefault(t => Ffv1Codec.Instance.CanDecode(t));
        for (int i = 0; track is not null && i < 20 && demuxer.ReadPacket() is { } packet; i++)
        {
            using (packet)
            {
                if (packet.TrackNumber == track.Number)
                {
                    try
                    {
                        _ = CodecHeaders.Describe(track, packet).Sum(f => f.Value);
                    }
                    catch (EgamiException)
                    {
                    }
                }
            }
        }
    }
    catch (EgamiException)
    {
    }
}

// FFV1 frames without a container, straight into the decoder: a byte each for the width and height, a 2-byte little-endian
// length and the configuration record (empty for versions 0 and 1), then frames of a 3-byte little-endian length and the data.
// Decoded with Skip and with Conceal on one thread and on two, which must give the same frames; a damaged frame must never
// throw outside Throw mode.
// Classic QuickTime video without a container: the picture size, the sample description (the stsd entry) and
// length-prefixed samples. A damaged sample may only be CorruptDataException, a large picture a safety limit.
static void DecodeQuickTimePackets(Stream stream)
{
    byte[] data = ReadAll(stream);
    if (data.Length < 4)
    {
        return;
    }

    int width = 1 + data[0], height = 1 + data[1];
    int entryLength = Math.Min(data[2] | (data[3] << 8), data.Length - 4);
    VideoTrackInfo track = new()
    {
        Number = 1,
        Kind = TrackKind.Video,
        CodecId = CodecIds.QuickTimeVideo,
        TimeBase = new Rational(1, 10),
        Width = width,
        Height = height,
        CodecPrivate = data.AsMemory(4, entryLength),
    };
    if (!VideoCodecs.QuickTime.CanDecode(track))
    {
        return;
    }

    MediaContext context = Context() with { Egami = Context().Egami with { Diagnostics = _ => { } } };
    using IVideoDecoder decoder = VideoCodecs.QuickTime.CreateDecoder(track, null, context);
    for (int at = 4 + entryLength, i = 0; at + 2 <= data.Length && i < 32; i++)
    {
        int length = Math.Min(data[at] | (data[at + 1] << 8), data.Length - at - 2);
        using EncodedPacket packet = new(1, data.AsSpan(at + 2, length).ToArray(), new MediaTime(i, track.TimeBase));
        at += 2 + length;

        // A frame said to be full must give the same picture whatever came before it, or an exact seek would not.
        bool full = decoder is ISyncChecking { ChecksSyncSamples: true, HasFullFrames: true } checking
            && checking.IsFullFrame(packet.Data.Span);
        try
        {
            decoder.Send(packet);
        }
        catch (CorruptDataException e) when (!full && e.FormatName == "QuickTime video")
        {
        }

        while (decoder.TryReceive(out YuvVideoFrame? frame))
        {
            using (frame)
            {
                if (full)
                {
                    using IVideoDecoder fresh = VideoCodecs.QuickTime.CreateDecoder(track, null, context);
                    fresh.Send(packet);
                    if (!fresh.TryReceive(out YuvVideoFrame? alone) || !SamePicture(frame, alone))
                    {
                        throw new InvalidOperationException("A full frame decodes differently on its own.");
                    }

                    alone.Dispose();
                }
            }
        }

        if (i % 5 == 4)
        {
            decoder.Reset();
        }
    }
}

static bool SamePicture(YuvVideoFrame a, YuvVideoFrame b)
{
    var x = (YuvRaster<byte>)a.Raster;
    var y = (YuvRaster<byte>)b.Raster;
    foreach ((YuvPlane<byte>? p, YuvPlane<byte>? q) in ((YuvPlane<byte>?, YuvPlane<byte>?)[])[(x.Y, y.Y), (x.U, y.U), (x.V, y.V), (x.A, y.A)])
    {
        for (int row = 0; p is not null && row < p.Height; row++)
        {
            if (!p.Row(row).SequenceEqual(q!.Row(row)))
            {
                return false;
            }
        }
    }

    return true;
}

static void DecodeFfv1Packets(Stream stream)
{
    byte[] data = ReadAll(stream);
    if (data.Length < 4)
    {
        return;
    }

    int width = 1 + data[0], height = 1 + data[1];
    int recordLength = Math.Min(data[2] | (data[3] << 8), data.Length - 4);
    byte[] record = data.AsSpan(4, recordLength).ToArray();
    List<byte[]> packets = [];
    for (int at = 4 + recordLength; at + 3 <= data.Length && packets.Count < 20;)
    {
        int length = Math.Min(data[at] | (data[at + 1] << 8) | (data[at + 2] << 16), data.Length - at - 3);
        packets.Add(data.AsSpan(at + 3, length).ToArray());
        at += 3 + length;
    }

    VideoTrackInfo track = new() { Number = 1, Kind = TrackKind.Video, CodecId = CodecIds.Ffv1, TimeBase = new Rational(1, 25), Width = width, Height = height, CodecPrivate = record };
    foreach (DecodeErrorMode mode in (DecodeErrorMode[])[DecodeErrorMode.Skip, DecodeErrorMode.Conceal])
    {
        List<byte[]>? first = null;
        foreach (int threads in (int[])[1, 2])
        {
            MediaContext context = Context() with { Egami = Context().Egami with { MaxParallelism = threads, Diagnostics = _ => { } } };
            IVideoDecoder decoder;
            try
            {
                decoder = VideoCodecs.Ffv1.CreateDecoder(track, new VideoDecoderOptions { Errors = mode }, context);
            }
            catch (EgamiException)
            {
                return;
            }

            List<byte[]> frames = [];
            using (decoder)
            {
                for (int i = 0; i < packets.Count; i++)
                {
                    using EncodedPacket packet = new(1, packets[i], new MediaTime(i, track.TimeBase));
                    try
                    {
                        decoder.Send(packet);
                    }
                    catch (EgamiException e) when (e is not CorruptDataException { FormatName: "FFV1" })
                    {
                        // An unsupported layout or a safety limit.
                        return;
                    }

                    while (decoder.TryReceive(out YuvVideoFrame? frame))
                    {
                        using (frame)
                        {
                            frames.Add(Bytes(frame.Raster));
                        }
                    }
                }
            }

            if (first is null)
            {
                first = frames;
            }
            else if (first.Count != frames.Count || first.Zip(frames).Any(p => !p.First.AsSpan().SequenceEqual(p.Second)))
            {
                throw new InvalidOperationException("FFV1 frames differ between one thread and two.");
            }
        }
    }

    static byte[] Bytes(YuvRaster raster)
    {
        MemoryStream bytes = new();
        if (raster is YuvRaster<byte> b)
        {
            foreach (YuvPlane<byte>? plane in (YuvPlane<byte>?[])[b.Y, b.U, b.V, b.A])
            {
                for (int y = 0; plane is not null && y < plane.Height; y++)
                {
                    bytes.Write(plane.Row(y));
                }
            }
        }
        else if (raster is YuvRaster<ushort> w)
        {
            foreach (YuvPlane<ushort>? plane in (YuvPlane<ushort>?[])[w.Y, w.U, w.V, w.A])
            {
                for (int y = 0; plane is not null && y < plane.Height; y++)
                {
                    bytes.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(plane.Row(y)));
                }
            }
        }

        return bytes.ToArray();
    }
}

// The FFV1 encoder: the first bytes pick the size, layout, depth, coder, context model, slices, CRCs and keyframe spacing;
// the rest fills the frames. Every frame must come back out of the decoder unchanged, and nothing may throw, since every
// setting it can pick is valid.
static void EncodeFfv1(Stream stream)
{
    byte[] data = ReadAll(stream);
    if (data.Length < 8)
    {
        return;
    }

    int width = 1 + (data[0] % 64), height = 1 + (data[1] % 48), frames = 1 + (data[2] % 4);
    ChromaFormat chroma = (data[3] % 6) switch
    {
        1 => ChromaFormat.Yuv422,
        2 => ChromaFormat.Yuv444,
        3 => ChromaFormat.Yuv400,
        4 => ChromaFormat.Yuv411,
        5 => ChromaFormat.Yuv410,
        _ => ChromaFormat.Yuv420,
    };
    bool rgb = (data[3] & 64) != 0;
    if (rgb)
    {
        chroma = ChromaFormat.Yuv444;
    }

    int depth = ((data[4] >> 2) & 3) switch { 1 => 10, 2 => 12, 3 => 16, _ => 8 };
    int bits = depth == 8 ? 8 : depth - ((data[4] >> 4) & 1);
    Ffv1Coder coder = depth == 8 && (data[4] & 3) == 2 ? Ffv1Coder.GolombRice : (data[4] & 1) == 1 ? Ffv1Coder.RangeDefaultTable : Ffv1Coder.RangeCustomTable;
    bool alpha = (data[3] & 128) != 0;
    VideoEncoderOptions options = new()
    {
        Width = width,
        Height = height,
        KeyframeInterval = 1 + (data[5] % 3),
        Ffv1 = new Ffv1EncoderOptions
        {
            Coder = coder,
            ContextModel = (data[5] & 8) != 0 ? Ffv1ContextModel.Large : Ffv1ContextModel.Small,
            Slices = 1 + (data[6] % 12),
            SliceCrc = (data[5] & 16) == 0,
            BitDepth = bits,
        },
    };
    MediaContext context = Context();
    YuvColor color = rgb ? new YuvColor(YuvMatrix.Identity, YuvRange.Full, ChromaSiting.Center) : YuvColor.Bt601Limited;
    List<YuvRaster> sources = [];
    int at = 0;
    try
    {
        for (int f = 0; f < frames; f++)
        {
            if (depth == 8)
            {
                YuvRaster<byte> bytes = YuvRaster.Create(width, height, chroma, color, alpha);
                foreach (YuvPlane<byte>? plane in (YuvPlane<byte>?[])[bytes.Y, bytes.U, bytes.V, bytes.A])
                {
                    for (int y = 0; plane is not null && y < plane.Height; y++)
                    {
                        Span<byte> row = plane.Row(y);
                        for (int x = 0; x < row.Length; x++)
                        {
                            row[x] = data[7 + (at++ % (data.Length - 7))];
                        }
                    }
                }

                sources.Add(bytes);
            }
            else
            {
                YuvRaster<ushort> words = YuvRaster.Create(width, height, chroma, depth, color, alpha);
                int shift = depth - bits;
                foreach (YuvPlane<ushort>? plane in (YuvPlane<ushort>?[])[words.Y, words.U, words.V, words.A])
                {
                    for (int y = 0; plane is not null && y < plane.Height; y++)
                    {
                        Span<ushort> row = plane.Row(y);
                        for (int x = 0; x < row.Length; x++)
                        {
                            int v = data[7 + (at++ % (data.Length - 7))] | (data[7 + (at++ % (data.Length - 7))] << 8);
                            row[x] = (ushort)((v & ((1 << bits) - 1)) << shift);
                        }
                    }
                }

                sources.Add(words);
            }
        }

        using IVideoEncoder encoder = VideoCodecs.Ffv1.CreateEncoder(options, context);
        List<EncodedPacket> packets = [];
        for (int f = 0; f < frames; f++)
        {
            // The frame would own the planes; they are disposed at the end instead, after the comparison.
            encoder.Send(new YuvVideoFrame(sources[f], new MediaTime(f, new Rational(1, 30))));
            while (encoder.TryReceive(out EncodedPacket? packet))
            {
                packets.Add(packet);
            }
        }

        using IVideoDecoder check = VideoCodecs.Ffv1.CreateDecoder(encoder.Track, new VideoDecoderOptions { Errors = DecodeErrorMode.Throw }, context);
        for (int f = 0; f < packets.Count; f++)
        {
            using (packets[f])
            {
                check.Send(packets[f]);
            }

            if (!check.TryReceive(out YuvVideoFrame? back))
            {
                throw new InvalidOperationException($"FFV1 frame {f} did not decode.");
            }

            using (back)
            {
                if (!Same(sources[f], back.Raster))
                {
                    throw new InvalidOperationException($"FFV1 frame {f} came back different.");
                }
            }
        }
    }
    finally
    {
        foreach (YuvRaster source in sources)
        {
            source.Dispose();
        }
    }

    static bool Same(YuvRaster a, YuvRaster b)
    {
        if (a.ChromaFormat != b.ChromaFormat || a.BitDepth != b.BitDepth || a.HasAlpha != b.HasAlpha)
        {
            return false;
        }

        if (a is YuvRaster<byte> ab && b is YuvRaster<byte> bb)
        {
            return Planes(ab.Y, bb.Y) && Planes(ab.U, bb.U) && Planes(ab.V, bb.V) && Planes(ab.A, bb.A);
        }

        var aw = (YuvRaster<ushort>)a;
        var bw = (YuvRaster<ushort>)b;
        return Planes(aw.Y, bw.Y) && Planes(aw.U, bw.U) && Planes(aw.V, bw.V) && Planes(aw.A, bw.A);
    }

    static bool Planes<T>(YuvPlane<T>? a, YuvPlane<T>? b)
        where T : unmanaged, IEquatable<T>
    {
        if (a is null || b is null)
        {
            return a is null && b is null;
        }

        for (int y = 0; y < a.Height; y++)
        {
            if (!a.Row(y).SequenceEqual(b.Row(y)))
            {
                return false;
            }
        }

        return true;
    }
}

// VP9 packets without a container, straight into the decoder: a byte giving the CodecPrivate's length, the CodecPrivate, then
// packets of a 2-byte little-endian length and the data. Each packet is described, split and joined as a superframe, and
// decoded on one thread and on two.
static void DecodeVp9Packets(Stream stream)
{
    MediaContext context = Context();
    byte[] data = ReadAll(stream);
    if (data.Length == 0)
    {
        return;
    }

    int privateLength = Math.Min(data[0], data.Length - 1);
    byte[] codecPrivate = data.AsSpan(1, privateLength).ToArray();
    List<byte[]> packets = [];
    for (int at = 1 + privateLength; at + 2 <= data.Length && packets.Count < 30;)
    {
        int length = Math.Min(data[at] | (data[at + 1] << 8), data.Length - at - 2);
        packets.Add(data.AsSpan(at + 2, length).ToArray());
        at += 2 + length;
    }

    VideoTrackInfo track = new() { Number = 1, Kind = TrackKind.Video, CodecId = CodecIds.Vp9, TimeBase = new Rational(1, 30), Width = 64, Height = 64, CodecPrivate = codecPrivate };
    foreach (byte[] packet in packets)
    {
        using EncodedPacket encoded = new(1, packet, MediaTime.Zero);
        try
        {
            _ = CodecHeaders.Describe(track, encoded).Sum(f => f.Value);
        }
        catch (EgamiException)
        {
        }

        try
        {
            List<ReadOnlyMemory<byte>> frames = Egami.Video.Codecs.Vp9.Vp9Superframe.Split(packet);
            if (frames.Count is >= 1 and <= 8)
            {
                _ = Egami.Video.Codecs.Vp9.Vp9Superframe.Merge(frames).Length;
            }

            _ = Egami.Video.Codecs.Vp9.Vp9Superframe.IsLoneHiddenFrame(packet);
        }
        catch (EgamiException)
        {
        }
    }

    foreach (int threads in (int[])[1, 2])
    {
        MediaContext threaded = context with { Egami = context.Egami with { MaxParallelism = threads, Diagnostics = _ => { } } };
        try
        {
            using IVideoDecoder decoder = VideoCodecs.Vp9.CreateDecoder(track, new VideoDecoderOptions { Errors = DecodeErrorMode.Conceal }, threaded);
            for (int i = 0; i < packets.Count; i++)
            {
                using EncodedPacket encoded = new(1, packets[i], new MediaTime(i, track.TimeBase)) { IsKeyframe = i == 0 };
                decoder.Send(encoded);
                while (decoder.TryReceive(out YuvVideoFrame? frame))
                {
                    frame.Dispose();
                }
            }
        }
        catch (EgamiException e) when (e is not CorruptDataException { FormatName: "VP9" })
        {
            // Unsupported subsampling and safety limits; broken frames are concealed.
        }
    }
}

// AV1 temporal units without a container, as for VP9: a byte giving the av1C's length, the av1C, then units of a 2-byte
// little-endian length and the data. Each unit is split into frames and merged back, its sequence header taken out as an av1C,
// described with and without the references, and decoded on one thread and on two.
static void DecodeAv1Packets(Stream stream)
{
    MediaContext context = Context() with { Egami = Context().Egami with { Diagnostics = _ => { } } };
    byte[] data = ReadAll(stream);
    if (data.Length == 0)
    {
        return;
    }

    int privateLength = Math.Min(data[0], data.Length - 1);
    byte[] codecPrivate = data.AsSpan(1, privateLength).ToArray();
    List<byte[]> packets = [];
    for (int at = 1 + privateLength; at + 2 <= data.Length && packets.Count < 30;)
    {
        int length = Math.Min(data[at] | (data[at + 1] << 8), data.Length - at - 2);
        packets.Add(data.AsSpan(at + 2, length).ToArray());
        at += 2 + length;
    }

    VideoTrackInfo track = new() { Number = 1, Kind = TrackKind.Video, CodecId = CodecIds.Av1, TimeBase = new Rational(1, 30), Width = 64, Height = 64, CodecPrivate = codecPrivate };
    using (CodecHeaderReader headers = new(track, context))
    {
        foreach (byte[] packet in packets)
        {
            using EncodedPacket encoded = new(1, packet, MediaTime.Zero);
            try
            {
                _ = CodecHeaders.Describe(track, encoded).Sum(f => f.Value);
            }
            catch (EgamiException)
            {
            }

            try
            {
                _ = headers.Describe(encoded).Sum(f => f.Value);
            }
            catch (EgamiException)
            {
            }

            try
            {
                IReadOnlyList<ReadOnlyMemory<byte>> frames = Egami.Video.Codecs.Av1Packets.SplitFrames(packet);
                _ = Egami.Video.Codecs.Av1Packets.MergeFrames(frames).Length;
                _ = Egami.Video.Codecs.Av1Packets.ExtractConfig(packet)?.Length;
            }
            catch (EgamiException)
            {
            }
        }
    }

    foreach (int threads in (int[])[1, 2])
    {
        MediaContext threaded = context with { Egami = context.Egami with { MaxParallelism = threads } };
        try
        {
            using IVideoDecoder decoder = VideoCodecs.Av1.CreateDecoder(track, new VideoDecoderOptions { Errors = DecodeErrorMode.Conceal }, threaded);
            for (int i = 0; i < packets.Count; i++)
            {
                using EncodedPacket encoded = new(1, packets[i], new MediaTime(i, track.TimeBase)) { IsKeyframe = i == 0 };
                decoder.Send(encoded);
                while (decoder.TryReceive(out YuvVideoFrame? frame))
                {
                    frame.Dispose();
                }
            }
        }
        catch (EgamiException e) when (e is not CorruptDataException { FormatName: "AV1" })
        {
            // Safety limits; broken frames are concealed.
        }
    }
}

// Blu-ray subtitles: the bytes read as a .sup file, then as one Matroska block or transport stream packet. Every cue's
// pictures are decoded.
static void ReadPgs(Stream stream)
{
    byte[] data = ReadAll(stream);
    MediaContext context = Context();
    PgsStream file = new(context, null);
    file.ReadFile(new MemoryStream(data));
    foreach (PictureEntry entry in file.Finish().Take(16))
    {
        foreach (SubtitlePicture picture in entry.Look.Draw(file.Canvas, context))
        {
            picture.Dispose();
        }
    }

    TrackInfo track = new() { Number = 1, Kind = TrackKind.Subtitle, CodecId = CodecIds.Pgs, TimeBase = new Rational(1, 1000) };
    PictureSubtitles subtitles = PictureSubtitles.FromPackets(track, [new EncodedPacket(1, data, new MediaTime(0, new Rational(1, 1000)))], context);
    for (int i = 0; i < Math.Min(subtitles.Cues.Count, 16); i++)
    {
        foreach (SubtitlePicture picture in subtitles.Decode(i))
        {
            picture.Dispose();
        }
    }
}

// DVB subtitles: five bytes of codec private data (the page ids and the service type), then packets, each two bytes of
// length and that much data. Every cue's pictures are decoded, in their SDR and their HDR colours.
static void ReadDvbSub(Stream stream)
{
    byte[] data = ReadAll(stream);
    if (data.Length < 5)
    {
        return;
    }

    MediaContext context = Context();
    DvbStream decoder = new(context, null, data.AsSpan(0, 5));
    Rational clock = new(1, 1000);
    for (int at = 5, i = 0; at + 2 <= data.Length && i < 256; i++)
    {
        int length = Math.Min(BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at)), data.Length - at - 2);
        decoder.Read(data.AsSpan(at + 2, length), new MediaTime(i * 1000L, clock));
        at += 2 + length;
    }

    foreach (PictureEntry entry in decoder.Finish().Take(16))
    {
        foreach (SubtitlePicture picture in entry.Look.Draw(decoder.Canvas, context))
        {
            picture.Dispose();
        }

        foreach (int transfer in (int[])[16, 18])
        {
            foreach (HdrSubtitlePicture picture in entry.Look.DrawHdr(decoder.Canvas, context, transfer) ?? [])
            {
                picture.Dispose();
            }
        }
    }
}

// DVD subtitles: two bytes of length, that much .idx text (also a Matroska track's codec private), then bytes read both as a
// .sub file, at its start and where the text says, and as one subpicture unit. Every cue's picture is decoded.
static void ReadVobSub(Stream stream)
{
    byte[] data = ReadAll(stream);
    if (data.Length < 2)
    {
        return;
    }

    MediaContext context = Context();
    int length = Math.Min(BinaryPrimitives.ReadUInt16BigEndian(data), data.Length - 2);
    byte[] settings = data[2..(2 + length)], payload = data[(2 + length)..];
    VobSubIndex index = VobSubIndex.Parse(System.Text.Encoding.UTF8.GetString(settings), 64);

    List<byte[]> units = [payload];
    MemoryStream file = new(payload);
    byte[] buffer = new byte[1 << 16];
    foreach (long position in index.Tracks.SelectMany(t => t.Entries).Select(e => e.Position).Prepend(0).Take(16))
    {
        if (VobSubStream.ReadUnit(file, position, -1, buffer) is byte[] unit)
        {
            units.Add(unit);
        }
    }

    TrackInfo track = new() { Number = 1, Kind = TrackKind.Subtitle, CodecId = CodecIds.VobSub, CodecPrivate = settings, TimeBase = new Rational(1, 1000) };
    PictureSubtitles subtitles = PictureSubtitles.FromPackets(
        track, units.Select((u, i) => new EncodedPacket(1, u, new MediaTime(i * 100, new Rational(1, 1000)))), context);
    for (int i = 0; i < Math.Min(subtitles.Cues.Count, 16); i++)
    {
        foreach (SubtitlePicture picture in subtitles.Decode(i))
        {
            picture.Dispose();
        }
    }
}

// A subtitle file (V1.2): read leniently, which only fails when the format is not recognised; a file read without repairs or an
// encoding guess must save back to the same bytes, and retimed must save to a file with as many cues. Then converted to every
// format and read back, and read strictly.
// Subtitle burn-in (Egami.Video.Drawing): an SRT, WebVTT, ASS or SSA file drawn at the start, middle and end of its first cues,
// and at a few fixed times, into 8-bit 4:2:0 planes and onto an RGBA raster, at a size the file's last byte picks. Placement,
// \move, \fad, collisions, WebVTT settings, regions and ::cue CSS all run; nothing may throw.
static void BurnIn(Stream stream)
{
    byte[] data = ReadAll(stream);
    MediaContext context = Context();
    SubtitleDocument document;
    try
    {
        document = SubtitleDocument.Load(data, context: context);
    }
    catch (UnsupportedFormatException)
    {
        return;
    }

    if (document.Cues.Count > 48)
    {
        document.Cues.RemoveRange(48, document.Cues.Count - 48);
    }

    SubtitleRenderOptions options = new() { Fonts = BurnInFonts.Collection, UseSystemFonts = false };
    using SubtitleRenderer renderer = new(document, options, context);
    List<MediaTime> times = [MediaTime.Zero, MediaTime.FromSeconds(1), MediaTime.FromSeconds(2.5)];
    foreach (SubtitleCue cue in document.Cues.Take(6))
    {
        times.Add(cue.Start);
        times.Add(cue.Start + new MediaTime((cue.End - cue.Start).Ticks / 2, cue.End.TimeBase));
        times.Add(cue.Start + MediaTime.FromSeconds(0.2));
    }

    (int width, int height) = (data.Length > 0 ? data[^1] % 4 : 0) switch
    {
        0 => (96, 54),
        1 => (160, 90),
        2 => (33, 17),
        _ => (128, 128),
    };
    using YuvRaster yuv = YuvRaster.Create(width, height, ChromaFormat.Yuv420, YuvColor.Bt709Limited);
    using Raster<Rgba8> rgba = Raster.Create(width, height, new Rgba8(0, 0, 0, 255));
    foreach (MediaTime time in times)
    {
        renderer.Draw(new YuvVideoFrame(yuv, time));
        renderer.Draw(rgba, time);
    }
}

static void ReadSubtitles(Stream stream)
{
    List<EgamiDiagnostic> reported = [];
    MediaContext context = Context() with { Egami = Context().Egami with { Diagnostics = reported.Add } };
    byte[] data = ReadAll(stream);
    SubtitleDocument document;
    try
    {
        document = SubtitleDocument.Load(data, context: context);
    }
    catch (UnsupportedFormatException)
    {
        return;
    }

    bool clean = !reported.Any(d => d.Id is "Subtitle.Repaired" or "Subtitle.Encoding");
    if (clean && document.Format != SubtitleFormat.Ssa)
    {
        using MemoryStream saved = new();
        document.Save(saved, context: context);
        if (!saved.ToArray().AsSpan().SequenceEqual(data))
        {
            throw new InvalidOperationException("An unchanged document saved to other bytes than it was read from.");
        }
    }

    try
    {
        SubtitleDocument.Load(data, new SubtitleReaderOptions { Strict = true }, context);
    }
    catch (CorruptDataException)
    {
    }

    SubtitleDocument retimed = document.Clone();
    retimed.Shift(MediaTime.FromSeconds(1.5));
    retimed.Scale(new Rational(1001, 1000));
    retimed.Clip(MediaTime.FromSeconds(1), MediaTime.FromSeconds(3600));
    retimed.FixOverlaps();
    retimed.Sort();
    foreach (SubtitleFormat format in (SubtitleFormat[])[SubtitleFormat.Srt, SubtitleFormat.WebVtt, SubtitleFormat.Ass])
    {
        foreach (SubtitleDocument source in (SubtitleDocument[])[document, retimed])
        {
            string text = source.ToText(format, context: context);
            SubtitleDocument back = SubtitleDocument.Parse(text, format, context: context);
            if (clean && format == source.Format && back.Cues.Count != source.Cues.Count)
            {
                throw new InvalidOperationException($"{format} written and read again has {back.Cues.Count} cues, not {source.Cues.Count}.");
            }
        }
    }
}

// A container's text subtitle tracks (V1.2): each read into a document, then written as a track in Matroska, WebM and MP4 and
// read back from the file.
static void ReadSubtitleTracks(Stream stream)
{
    MediaContext context = Context() with { Egami = Context().Egami with { Diagnostics = _ => { } } };
    byte[] data = ReadAll(stream);
    List<SubtitleDocument> documents = [];
    try
    {
        using IDemuxer demuxer = MediaFile.OpenDemuxer(new MemoryStream(data), context);
        foreach (TrackInfo track in demuxer.Tracks.Where(t => SubtitleDocument.IsTextCodec(t.CodecId)))
        {
            demuxer.Seek(MediaTime.Zero);
            try
            {
                documents.Add(SubtitleDocument.ReadTrack(demuxer, track, context: context));
            }
            catch (CorruptDataException)
            {
            }
        }
    }
    catch (EgamiException)
    {
    }

    foreach (SubtitleDocument document in documents.Take(2))
    {
        foreach (string container in (string[])["mkv", "webm", "mp4"])
        {
            SubtitleTrackWriter writer = new(document, 1, SubtitleTrackWriter.CodecIdFor(container, document.Format), context);
            MemoryStream file = new();
            using (IMuxer muxer = MediaFile.CreateMuxer(file, container, [writer.Track], leaveOpen: true, context: context))
            {
                foreach (EncodedPacket packet in writer.Packets)
                {
                    using (packet)
                    {
                        muxer.WritePacket(packet);
                    }
                }

                muxer.Finish();
            }

            file.Position = 0;
            using IDemuxer again = MediaFile.OpenDemuxer(file, context);
            SubtitleDocument.ReadTrack(again, again.Tracks[0], context: context);
        }
    }
}

// A Motion JPEG packet: decoded at full and reduced scale, then converted and encoded back.
static void DecodeMotionJpeg(Stream stream)
{
    MediaContext context = Context();
    byte[] data = ReadAll(stream);
    VideoTrackInfo track = new() { Number = 1, Kind = TrackKind.Video, CodecId = CodecIds.MotionJpeg, TimeBase = new Rational(1, 25), Width = 64, Height = 64 };
    foreach (int scale in (int[])[1, 4])
    {
        try
        {
            using IVideoDecoder decoder = MotionJpegCodec.Instance.CreateDecoder(track, new VideoDecoderOptions { ScaleDenominator = scale }, context);
            using EncodedPacket packet = new(1, data, MediaTime.Zero);
            decoder.Send(packet);
            decoder.Flush();
            while (decoder.TryReceive(out YuvVideoFrame? frame))
            {
                using (frame)
                {
                    using Raster<Rgb8> rgb = frame.ToRaster<Rgb8>(context.Egami);
                    using IVideoEncoder encoder = MotionJpegCodec.Instance.CreateEncoder(new VideoEncoderOptions { Width = frame.Width, Height = frame.Height }, context);
                    encoder.Send(frame);
                    while (encoder.TryReceive(out EncodedPacket? encoded))
                    {
                        encoded.Dispose();
                    }
                }
            }
        }
        catch (EgamiException)
        {
        }
        catch (NotSupportedException)
        {
            // A CMYK, YCCK or RGB JPEG has no planes.
        }
    }
}

// V9.1's audio filters (stage D, task 19): the first bytes pick the rate, the channels, a chain of up to six filters with
// parameters inside their documented ranges, and the frame sizes; the rest is 16-bit audio, sent in uneven frames with a
// Reset now and then. Nothing may throw, and every sample out must be finite.
static void FilterAudio(Stream stream)
{
    byte[] data = ReadAll(stream);
    if (data.Length < 24)
    {
        return;
    }

    int at = 0;
    byte Next() => data[at++ % 24];
    double Unit() => Next() / 255.0;
    int rate = (Next() % 5) switch { 0 => 8000, 1 => 16000, 2 => 44100, 3 => 48000, _ => 96000 };
    ChannelLayout layout = (Next() % 3) switch { 0 => ChannelLayout.Mono, 1 => ChannelLayout.Stereo, _ => ChannelLayout.Surround51 };
    MediaTime Time(double most) => MediaTime.FromSeconds(Unit() * most);
    double Frequency() => 20 + (Unit() * ((rate / 2.0 * 0.95) - 20));
    BiquadKind Kind() => (BiquadKind)(Next() % 8);
    MediaContext context = Context();
    using AudioFilterChain chain = new(rate, layout, context);
    int count = 1 + (Next() % 6);
    for (int i = 0; i < count; i++)
    {
        chain.Add((Next() % 18) switch
        {
            0 => new Gain((Unit() * 60) - 40),
            1 => new AudioFade(Next() % 2 == 0 ? FadeDirection.In : FadeDirection.Out, Time(0.5), Time(0.5), (FadeCurve)(Next() % 5)),
            2 => new Pan((Unit() * 2) - 1) { Balance = (Unit() * 2) - 1 },
            3 => new Delay(Time(0.2)),
            4 => new Tempo(0.25 + (Unit() * 3.75), Next() % 2 == 0 ? TempoPreset.Music : TempoPreset.Speech),
            5 => new Speed(0.25 + (Unit() * 3.75)),
            6 => new Biquad(Kind(), Frequency(), 0.1 + (Unit() * 20), (Unit() * 48) - 24),
            7 => Biquad.FromBandwidth(Kind(), Frequency(), 0.05 + (Unit() * 4), (Unit() * 48) - 24),
            8 => new Butterworth(Next() % 2 == 0 ? BiquadKind.LowPass : BiquadKind.HighPass, Frequency(), 2 + (Next() % 7)),
            9 => new ParametricEqualizer(new EqualizerBand(Kind(), Frequency(), (Unit() * 48) - 24, 0.1 + (Unit() * 10)), new EqualizerBand(Kind(), Frequency(), (Unit() * 48) - 24)),
            10 => new Compressor { Threshold = -Unit() * 120, Ratio = 1 + (Unit() * 99), Knee = Unit() * 24, Attack = Time(1), Release = Time(1), Makeup = Unit() * 48, Detection = (LevelDetection)(Next() % 2) },
            11 => new Gate { Threshold = -Unit() * 120, Ratio = 1 + (Unit() * 99), Range = -Unit() * 120, Knee = Unit() * 24, Attack = Time(1), Release = Time(1) },
            12 => new Limiter { Ceiling = -Unit() * 60, Release = MediaTime.FromSeconds(0.001 + Unit()), TruePeak = Next() % 2 == 0 },
            13 => LoudnessNormalizer.Dynamic(new LoudnessTarget(-70 + (Unit() * 65), -Unit() * 9, 1 + (Unit() * 49))),
            14 => new SilenceRemover(Next() % 2 == 0 ? SilenceRemoval.Trim : SilenceRemoval.Shorten) { Threshold = -Unit() * 120, KeepGap = MediaTime.FromSeconds(0.1 + (Unit() * 0.4)), MaxGap = MediaTime.FromSeconds(0.5 + Unit()) },
            15 => new Trim(Time(0.3), Next() % 2 == 0 ? null : MediaTime.FromSeconds(0.3) + Time(1)),
            16 => new Pad(Time(0.3)),
            _ => new Retime(Time(1)),
        });
    }

    int channels = layout.ChannelCount, sizes = Next();
    long sample = 0;
    int resetAt = Next();
    void Check()
    {
        while (chain.TryReceive(out AudioFrame? output))
        {
            using (output)
            {
                for (int c = 0; c < output.ChannelCount; c++)
                {
                    foreach (float value in output.GetSpan<float>(c))
                    {
                        if (!float.IsFinite(value))
                        {
                            throw new InvalidOperationException($"A filter gave {value}.");
                        }
                    }
                }
            }
        }
    }

    int position = 24, frame = 0;
    while (position + 2 <= data.Length)
    {
        int n = Math.Min(1 + ((sizes * (frame + 7)) % 1500), (data.Length - position) / (2 * channels));
        if (n <= 0)
        {
            break;
        }

        using AudioFrame input = new(SampleFormat.S16, layout, rate, n, new MediaTime(sample, new Rational(1, rate)), context);
        data.AsSpan(position, n * 2 * channels).CopyTo(System.Runtime.InteropServices.MemoryMarshal.AsBytes(input.GetSpan<short>(0)));
        position += n * 2 * channels;
        sample += n;
        chain.Send(input);
        Check();
        if (++frame == 1 + (resetAt % 40))
        {
            chain.Reset();
            sample = 0;
        }
    }

    chain.Flush();
    Check();
}

// The deinterlacer (Video 1.2.0): the first 16 bytes pick the size, chroma format, depth, alpha, mode, rate, frame selection,
// field order, each frame's flag, a size change and a Reset; the rest fills the planes. Nothing may throw, every frame out must
// have the input's layout, every sample must stay within the depth, and the frame count must be one or two per frame in.
static void Deinterlace(Stream stream)
{
    byte[] data = ReadAll(stream);
    if (data.Length < 16)
    {
        return;
    }

    int width = 1 + (data[0] % 72), height = 1 + (data[1] % 48);
    ChromaFormat chroma = (ChromaFormat)(data[2] % 6);
    int depth = (data[3] % 4) switch { 0 => 8, 1 => 10, 2 => 12, _ => 16 };
    bool alpha = (data[4] & 1) != 0 && chroma != ChromaFormat.Yuv400;
    DeinterlacerOptions options = new()
    {
        Mode = (DeinterlaceMode)(data[5] % 2),
        Rate = (DeinterlaceRate)(data[6] % 2),
        Frames = (DeinterlaceFrames)(data[7] % 2),
        FieldOrder = (data[8] % 3) switch { 0 => null, 1 => FieldOrder.TopFieldFirst, _ => FieldOrder.BottomFieldFirst },
    };
    int frames = 1 + (data[9] % 8), resetAt = data[11] % 10, resizeAt = data[12] % 10;
    MediaContext context = Context();
    YuvColor color = new(YuvMatrix.Bt709, YuvRange.Limited, ChromaSiting.Left);
    int max = (1 << depth) - 1;
    int position = 16;
    YuvVideoFrame Make(int index, int w, int h)
    {
        YuvRaster raster = depth == 8
            ? YuvRaster.Create(w, h, chroma, color, alpha, context.Egami)
            : YuvRaster.Create(w, h, chroma, depth, color, alpha, context.Egami);
        foreach ((Func<int, int> sample, int pw, int ph, Action<int, int, int> set) in Planes(raster))
        {
            for (int y = 0; y < ph; y++)
            {
                for (int x = 0; x < pw; x++)
                {
                    int value = data[position++ % data.Length] | (data[position++ % data.Length] << 8);
                    set(x, y, value & max);
                }
            }
        }

        FieldOrder flag = ((data[10] >> (index % 8)) & 1) == 0 ? FieldOrder.Progressive : index % 3 == 0 ? FieldOrder.BottomFieldFirst : FieldOrder.TopFieldFirst;
        return new YuvVideoFrame(raster, new MediaTime(index, new Rational(1, 25)), index % 4 == 0 ? null : new MediaTime(1, new Rational(1, 25))) { FieldOrder = flag };
    }

    using Deinterlacer deinterlacer = new(options, context);
    int sent = 0, received = 0, sinceReset = 0;
    void Drain()
    {
        while (deinterlacer.TryReceive(out YuvVideoFrame? output))
        {
            using (output)
            {
                received++;
                YuvRaster r = output.Raster;
                if (r.ChromaFormat != chroma || r.BitDepth != depth || r.HasAlpha != alpha)
                {
                    throw new InvalidOperationException($"A {chroma} {depth}-bit frame came out as {r.ChromaFormat} {r.BitDepth}-bit.");
                }

                foreach ((Func<int, int> sample, int pw, int ph, _) in Planes(r))
                {
                    for (int y = 0; y < ph; y++)
                    {
                        for (int x = 0; x < pw; x++)
                        {
                            if (sample(y * pw + x) > max)
                            {
                                throw new InvalidOperationException($"A sample went over {max}.");
                            }
                        }
                    }
                }
            }
        }
    }

    for (int i = 0; i < frames; i++)
    {
        bool small = i >= resizeAt && resizeAt < frames;
        using YuvVideoFrame frame = Make(i, small ? Math.Max(1, width / 2) : width, small ? Math.Max(1, height / 3) : height);
        deinterlacer.Send(frame);
        sent++;
        sinceReset++;
        Drain();
        if (i == resetAt)
        {
            deinterlacer.Reset();
            sinceReset = 0;
        }
    }

    deinterlacer.Flush();
    Drain();

    int perFrame = options.Rate == DeinterlaceRate.Field ? 2 : 1;
    if (received > perFrame * sent || received < perFrame * sinceReset)
    {
        throw new InvalidOperationException($"{sent} frames in ({sinceReset} since the reset) gave {received} out.");
    }

    // A plane's samples as ints: a reader by index, the size, and a writer by position.
    static IEnumerable<(Func<int, int> Sample, int Width, int Height, Action<int, int, int> Set)> Planes(YuvRaster raster)
    {
        if (raster is YuvRaster<byte> bytes)
        {
            foreach (YuvPlane<byte>? plane in new[] { bytes.Y, bytes.U, bytes.V, bytes.A })
            {
                if (plane is not null)
                {
                    YuvPlane<byte> p = plane;
                    yield return (i => p.Row(i / p.Width)[i % p.Width], p.Width, p.Height, (x, y, v) => p.Row(y)[x] = (byte)v);
                }
            }

            yield break;
        }

        YuvRaster<ushort> words = (YuvRaster<ushort>)raster;
        foreach (YuvPlane<ushort>? plane in new[] { words.Y, words.U, words.V, words.A })
        {
            if (plane is not null)
            {
                YuvPlane<ushort> p = plane;
                yield return (i => p.Row(i / p.Width)[i % p.Width], p.Width, p.Height, (x, y, v) => p.Row(y)[x] = (ushort)v);
            }
        }
    }
}

static byte[] ReadAll(Stream stream)
{
    using MemoryStream copy = new();
    stream.CopyTo(copy);
    return copy.ToArray();
}

internal static class MediaTimeExtensions
{
    /// <summary>Converts to a TimeSpan, or zero when the time is outside its range (the fuzzer reads every field).</summary>
    public static TimeSpan ToTimeSpanOrZero(this MediaTime time)
    {
        try
        {
            return time.ToTimeSpan();
        }
        catch (OverflowException)
        {
            return TimeSpan.Zero;
        }
    }
}

/// <summary>A stream that returns at most 777 bytes a read, synchronous or not, seekable or not.</summary>
internal sealed class ShortReadStream(byte[] data, bool seekable) : Stream
{
    private long _position;

    public override bool CanRead => true;

    public override bool CanSeek => seekable;

    public override bool CanWrite => false;

    public override long Length => seekable ? data.Length : throw new NotSupportedException();

    public override long Position
    {
        get => seekable ? _position : throw new NotSupportedException();
        set => _position = seekable ? value : throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        int n = (int)Math.Clamp(data.Length - _position, 0, Math.Min(buffer.Length, 777));
        data.AsSpan((int)_position, n).CopyTo(buffer);
        _position += n;
        return n;
    }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromResult(Read(buffer.Span));

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => Task.FromResult(Read(buffer.AsSpan(offset, count)));

    public override long Seek(long offset, SeekOrigin origin)
    {
        if (!seekable)
        {
            throw new NotSupportedException();
        }

        _position = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => _position + offset, _ => data.Length + offset };
        return _position;
    }

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

internal sealed class ForwardOnlyStream(byte[] data) : Stream
{
    private readonly MemoryStream _inner = new(data);

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Flush()
    {
    }

    public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>The fonts the burnin target draws with, loaded once per process.</summary>
internal static class BurnInFonts
{
    private static Egami.Fonts.FontCollection? s_collection;

    public static Egami.Fonts.FontCollection Collection => s_collection ??= Load();

    private static Egami.Fonts.FontCollection Load()
    {
        Egami.Fonts.FontCollection fonts = new();
        string folder = Path.Combine(AppContext.BaseDirectory, "fonts");
        if (Directory.Exists(folder))
        {
            fonts.AddDirectory(folder);
        }

        return fonts;
    }
}

/// <summary>An HLS clock that never waits, so a live playlist's reloads run at once.</summary>
internal sealed class NoWait : Egami.Video.Containers.Hls.HlsClock
{
    public static NoWait Instance { get; } = new();

    public override void Wait(TimeSpan time, CancellationToken cancellation) => cancellation.ThrowIfCancellationRequested();

    public override async ValueTask WaitAsync(TimeSpan time, CancellationToken cancellation)
    {
        await Task.Yield();
        cancellation.ThrowIfCancellationRequested();
    }
}

/// <summary>A muxer's output in memory; strict, a synchronous write, read or flush fails, and each async write yields first.</summary>
internal sealed class AsyncOutput(bool seekable) : Stream
{
    private readonly MemoryStream _bytes = new();

    public bool Strict { get; set; }

    public override bool CanRead => seekable;

    public override bool CanSeek => seekable;

    public override bool CanWrite => true;

    public override long Length => _bytes.Length;

    public override long Position
    {
        get => seekable ? _bytes.Position : throw new NotSupportedException();
        set => _bytes.Position = seekable ? value : throw new NotSupportedException();
    }

    public byte[] ToArray() => _bytes.ToArray();

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        ThrowIfStrict();
        _bytes.Write(buffer);
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        _bytes.Write(buffer.Span);
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        ThrowIfStrict();
        return _bytes.Read(buffer);
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => new(_bytes.Read(buffer.Span));

    public override void Flush() => ThrowIfStrict();

    public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public override long Seek(long offset, SeekOrigin origin) => seekable ? _bytes.Seek(offset, origin) : throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    private void ThrowIfStrict()
    {
        if (Strict)
        {
            throw new InvalidOperationException("A synchronous call on an output written asynchronously.");
        }
    }
}

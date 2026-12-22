using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

using Egami.Video.Audio;
using Egami.Video.Audio.Codecs;
using Egami.Video.Containers;

namespace Egami.Video.Tests.Audio;

/// <summary>
/// IMA 4:1 and MACE in QuickTime movies, on the files of tools/video/make-quicktime-fixtures.py: the ima4 files FFmpeg writes
/// (a sample table entry a packet), and hand-built ones laid out as classic QuickTime writes compressed sound (the tables count
/// uncompressed samples), with sound descriptions of version 0 and 1.
/// </summary>
public class QuickTimeAudioTests
{
    private static readonly string Folder = Path.Combine(Corpus.Directory, "quicktime");

    public static TheoryData<string> Files =>
    [
        "ima4-mono.mov", "ima4-stereo.mov", "av.mov", "ima4-classic-mono-v0.mov", "ima4-classic-stereo-v1.mov",
        "mace3-mono-v0.mov", "mace3-mono-v1.mov", "mace3-stereo-v0.mov", "mace3-stereo-v1.mov",
        "mace6-mono-v0.mov", "mace6-mono-v1.mov", "mace6-stereo-v0.mov", "mace6-stereo-v1.mov",
    ];

    [Theory]
    [InlineData("ima4-mono.mov")]
    [InlineData("ima4-stereo.mov")]
    [InlineData("av.mov")]
    [InlineData("ima4-classic-mono-v0.mov")]
    [InlineData("ima4-classic-stereo-v1.mov")]
    public void Ima4DecodesLikeFfmpeg(string name)
    {
        Reference expected = Reference.Of(name);
        short[] samples = Decode(Path.Combine(Folder, name), keepAll: true);
        Assert.Equal(expected.Samples * expected.Channels, samples.Length);
        Assert.Equal(expected.Sha256, Hash(samples));
    }

    [Theory]
    [InlineData("mace3-mono-v0.mov")]
    [InlineData("mace3-mono-v1.mov")]
    [InlineData("mace3-stereo-v0.mov")]
    [InlineData("mace3-stereo-v1.mov")]
    public void Mace3DecodesLikeFfmpeg(string name)
    {
        Reference expected = Reference.Of(name);
        byte[] samples = DecodeBytes(Path.Combine(Folder, name));
        Assert.Equal(expected.Samples * expected.Channels, samples.Length);

        // The same 8-bit samples; FFmpeg widens one to 16 bits by writing its byte twice.
        short[] widened = [.. samples.Select(b => (short)(((b ^ 0x80) << 8) | (b ^ 0x80)))];
        Assert.Equal(expected.Sha256, Hash(widened));
    }

    // MACE 6:1's interpolation rounds differently in FFmpeg, by one step in a few samples. The hashes are of the output of
    // ClassicMac's decoder, which Egami.Video's was moved from, and which was checked against the Mac OS Sound Manager's output.
    [Theory]
    [InlineData("mace6-mono-v0.mov", "1bdb9e94bc78142c532993747093740a074c0c65610f18ee15876f0f22b09ae4")]
    [InlineData("mace6-mono-v1.mov", "1e50b4896bec4e6507e3ecb31f2c018bc12a0f355c172689864e43c8cc58b59a")]
    [InlineData("mace6-stereo-v0.mov", "8e959ec7a467d5cabf21a623e4c43fef61956472b806a856fd639489fd8bed04")]
    [InlineData("mace6-stereo-v1.mov", "95fbdf3f5d769e72eeb32c43cb8010136f1c50b8c59c25e9fbb17d0bfde9002a")]
    public void Mace6DecodesAsTheSoundManagerAndWithinAStepOfFfmpeg(string name, string soundManager)
    {
        byte[] samples = DecodeBytes(Path.Combine(Folder, name));
        Assert.Equal(soundManager, Convert.ToHexStringLower(SHA256.HashData(samples)));

        byte[] ffmpeg = File.ReadAllBytes(Path.Combine(Folder, name + ".u8"));
        Assert.Equal(ffmpeg.Length, samples.Length);
        Assert.All(samples.Zip(ffmpeg), pair => Assert.InRange(pair.First - pair.Second, -1, 1));
        Assert.InRange(samples.Zip(ffmpeg).Count(pair => pair.First != pair.Second), 0, samples.Length / 200);
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void TracksKeepTheirIdAndDescriptionAndSayWhatTheyHold(string name)
    {
        Reference expected = Reference.Of(name);
        AudioTrackInfo track = MediaFile.Probe(Path.Combine(Folder, name)).Tracks.OfType<AudioTrackInfo>().Single();
        Assert.Equal(CodecIds.QuickTimeAudio, track.CodecId);
        Assert.Equal(expected.Rate, track.SampleRate);
        Assert.Equal(expected.Channels, track.Channels);
        Assert.Equal(expected.FourCC, System.Text.Encoding.ASCII.GetString(track.CodecPrivate.Span.Slice(4, 4)));
        AudioCodec codec = expected.FourCC == "ima4" ? AudioCodecs.Ima4 : AudioCodecs.Mace;
        Assert.Same(codec, MediaContext.Default.FindAudioCodec(track));
        Assert.False(codec.CanEncode);
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void PacketsFollowOnWithWholeCompressedPackets(string name)
    {
        Reference expected = Reference.Of(name);
        (int samplesPerPacket, int bytes) = expected.FourCC switch { "ima4" => (64, 34), "MAC3" => (6, 2), _ => (6, 1) };
        using IDemuxer demuxer = MediaFile.OpenDemuxer(Path.Combine(Folder, name));
        AudioTrackInfo track = demuxer.Tracks.OfType<AudioTrackInfo>().Single();
        Rational sample = new(1, expected.Rate);
        long next = 0, total = 0, trimmed = 0;
        while (demuxer.ReadPacket() is { } packet)
        {
            using (packet)
            {
                if (packet.TrackNumber != track.Number)
                {
                    continue;
                }

                Assert.Equal(0, packet.Data.Length % (bytes * expected.Channels));
                long samples = packet.Data.Length / (bytes * expected.Channels) * samplesPerPacket;
                Assert.InRange(samples, samplesPerPacket, 1024);
                Assert.Equal(next, packet.Timestamp.Rescale(sample).Ticks);
                long duration = packet.Duration!.Value.Rescale(sample).Ticks;
                Assert.InRange(duration, 1, samples);
                trimmed += samples - duration;
                next += samples;
                total += duration;
                Assert.True(packet.IsKeyframe);
            }
        }

        Assert.Equal(expected.Samples, next);

        // Only FFmpeg's ima4 files end inside a packet: their last sample table entry is shorter.
        Assert.Equal(next - trimmed, total);
        if (name.Contains("classic", StringComparison.Ordinal) || name.StartsWith("mace", StringComparison.Ordinal))
        {
            Assert.Equal(0, trimmed);
        }
    }

    [Fact]
    public void ClassicLayoutGroupsEachChunkIntoPacketsOfAtMost1024Samples()
    {
        // The chunks hold 200, 200, 200 and 77 packets of 6 samples.
        using IDemuxer demuxer = MediaFile.OpenDemuxer(Path.Combine(Folder, "mace3-stereo-v1.mov"));
        List<int> sizes = [];
        while (demuxer.ReadPacket() is { } packet)
        {
            using (packet)
            {
                sizes.Add(packet.Data.Length);
            }
        }

        Assert.Equal([680, 120, 680, 120, 680, 120, 308], sizes);
        Assert.Equal(677 * 6 / 22050.0, demuxer.Info.Duration!.Value.Seconds, 2);
    }

    [Theory]
    [InlineData("ima4-mono.mov", 5513)]
    [InlineData("ima4-stereo.mov", 11025)]
    [InlineData("ima4-classic-stereo-v1.mov", 11072)]
    [InlineData("mace6-mono-v1.mov", 8130)]
    public void ReadingStopsWhereTheFileSaysTheSoundEnds(string name, int samples)
    {
        Reference expected = Reference.Of(name);
        string path = Path.Combine(Folder, name);
        short[] read = Decode(path, keepAll: false);
        Assert.Equal(samples * expected.Channels, read.Length);
        Assert.Equal(Decode(path, keepAll: true).AsSpan(0, read.Length).ToArray(), read);
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void SeeksToTheSample(string name)
    {
        string path = Path.Combine(Folder, name);
        Reference expected = Reference.Of(name);
        int channels = expected.Channels;
        short[] whole = Decode(path, keepAll: false);
        using AudioReader reader = AudioReader.Open(path, new AudioReaderOptions { SampleFormat = SampleFormat.S16, Errors = DecodeErrorMode.Throw });
        foreach (int target in (int[])[3999, 1, 0, 1020, expected.Samples - 100, 2047])
        {
            MediaTime time = new(target, new Rational(1, expected.Rate));
            reader.Seek(time);
            using AudioFrame frame = reader.ReadFrame()!;
            Assert.Equal(target, frame.Timestamp.Rescale(new Rational(1, expected.Rate)).Ticks);
            ReadOnlySpan<short> got = frame.AsSpan<short>();
            ReadOnlySpan<short> wanted = whole.AsSpan(target * channels, got.Length);
            if (expected.FourCC == "ima4")
            {
                // A packet's header holds only the top of the predictor: decoding begun there is off by less than 128.
                for (int i = 0; i < got.Length; i++)
                {
                    Assert.InRange(got[i] - wanted[i], -127, 127);
                }
            }
            else
            {
                Assert.True(got.SequenceEqual(wanted), $"Seek to {target} differs from decoding from the start.");
            }
        }
    }

    [Theory]
    [InlineData("ima4-classic-stereo-v1.mov", "mov")]
    [InlineData("ima4-classic-mono-v0.mov", "mp4")]
    [InlineData("ima4-stereo.mov", "mkv")]
    [InlineData("mace3-stereo-v1.mov", "mov")]
    [InlineData("mace3-mono-v0.mov", "mkv")]
    [InlineData("mace6-mono-v1.mov", "mp4")]
    [InlineData("mace6-stereo-v0.mov", "mkv")]
    public void RemuxesWithTheSameDescriptionAndSound(string name, string extension)
    {
        string source = Path.Combine(Folder, name);
        string path = AudioRoundTripTests.OutputPath($"qt-{Path.GetFileNameWithoutExtension(name)}.{extension}");
        MediaFile.Remux(source, path, cancellationToken: TestContext.Current.CancellationToken);
        AudioTrackInfo before = MediaFile.Probe(source).Tracks.OfType<AudioTrackInfo>().Single();
        AudioTrackInfo after = MediaFile.Probe(path).Tracks.OfType<AudioTrackInfo>().Single();
        Assert.Equal(CodecIds.QuickTimeAudio, after.CodecId);
        Assert.Equal(before.CodecPrivate.ToArray(), after.CodecPrivate.ToArray());
        Assert.Equal(Decode(source, keepAll: true), Decode(path, keepAll: true));
    }

    [Fact]
    public void OtherQuickTimeSoundIsLeftToOtherCodecs()
    {
        AudioTrackInfo ima4 = Track("ima4-mono.mov");
        byte[] version2 = ima4.CodecPrivate.ToArray();
        version2[17] = 2;
        Assert.Null(MediaContext.Default.FindAudioCodec(ima4 with { CodecPrivate = version2 }));
        byte[] other = ima4.CodecPrivate.ToArray();
        "QDM2"u8.CopyTo(other.AsSpan(4));
        Assert.Null(MediaContext.Default.FindAudioCodec(ima4 with { CodecPrivate = other }));
        Assert.Null(MediaContext.Default.FindAudioCodec(ima4 with { CodecPrivate = ima4.CodecPrivate[..35] }));
        Assert.False(AudioCodecs.Ima4.CanDecode(ima4 with { CodecId = CodecIds.Flac }));
        Assert.Throws<UnsupportedFormatException>(() => AudioCodecs.Ima4.CreateDecoder(Track("mace3-mono-v0.mov"), null, MediaContext.Default));
        Assert.Throws<UnsupportedFormatException>(() => AudioCodecs.Mace.CreateDecoder(ima4, null, MediaContext.Default));
    }

    [Fact]
    public void AnotherQuickTimeCodecKeepsTheseRegistered()
    {
        MediaContext context = MediaContext.Default.WithCodec(new Qdm2Codec());
        Assert.Same(AudioCodecs.Ima4, context.FindAudioCodec(Track("ima4-mono.mov")));
        Assert.Same(AudioCodecs.Mace, context.FindAudioCodec(Track("mace3-mono-v0.mov")));
        Assert.Equal(context.AudioCodecs.Count, context.WithCodec(AudioCodecs.Mace).AudioCodecs.Count);
    }

    [Theory]
    [InlineData(0, 22050)]
    [InlineData(3, 22050)]
    [InlineData(65535, 22050)]
    [InlineData(2, 0)]
    [InlineData(2, -1)]
    public void BadChannelCountsAndRatesAreRefused(int channels, int rate)
    {
        foreach (string name in (string[])["ima4-mono.mov", "mace6-mono-v0.mov"])
        {
            AudioTrackInfo track = Track(name) with { Channels = channels, SampleRate = rate };
            Assert.Throws<UnsupportedFormatException>(() => AudioCodecs.CreateDecoder(track));
        }
    }

    [Theory]
    [InlineData("ima4-mono.mov", 1, 34, 64)]
    [InlineData("ima4-stereo.mov", 2, 68, 64)]
    [InlineData("mace3-stereo-v1.mov", 2, 4, 6)]
    [InlineData("mace6-mono-v1.mov", 1, 1, 6)]
    public void TruncatedPacketsGiveTheirWholeBlocks(string name, int channels, int block, int samples)
    {
        using IAudioDecoder decoder = AudioCodecs.CreateDecoder(Track(name));
        byte[] data = new byte[(3 * block) + 7];
        new Random(1).NextBytes(data);
        foreach (int length in (int[])[0, 1, block - 1, block, block + 1, 3 * block, data.Length])
        {
            using EncodedPacket packet = EncodedPacket.Rent(1, length, default);
            data.AsSpan(0, length).CopyTo(packet.GetWritableData().Span);
            decoder.Send(packet);
            int got = 0;
            while (decoder.TryReceive(out AudioFrame? frame))
            {
                using (frame)
                {
                    got += frame.SampleCount;
                    Assert.Equal(channels, frame.ChannelCount);
                }
            }

            Assert.Equal(length / block * samples, got);
        }
    }

    [Theory]
    [InlineData("ima4-mono.mov", SampleFormat.S16)]
    [InlineData("mace3-mono-v0.mov", SampleFormat.U8)]
    public void ALostPacketIsSilence(string name, SampleFormat format)
    {
        AudioTrackInfo track = Track(name);
        using IAudioDecoder decoder = AudioCodecs.CreateDecoder(track);
        using (EncodedPacket packet = EncodedPacket.Rent(1, 34, default))
        {
            packet.GetWritableData().Span.Clear();
            decoder.Send(packet);
        }

        decoder.SendLoss(new MediaTime(100, new Rational(1, track.SampleRate)));
        Assert.True(decoder.TryReceive(out AudioFrame? first));
        Assert.True(decoder.TryReceive(out AudioFrame? gap));
        using (first)
        using (gap)
        {
            Assert.Equal(format, gap.Format);
            Assert.Equal(100, gap.SampleCount);
            Assert.Equal(first.Timestamp + first.Duration, gap.Timestamp);
            Assert.All(gap.GetBytes().ToArray(), b => Assert.Equal(format == SampleFormat.U8 ? 128 : 0, b));
        }
    }

    [Theory]
    [InlineData("ima4-classic-stereo-v1.mov")]
    [InlineData("mace3-stereo-v0.mov")]
    public void HugeSizesInTheSampleTablesAreRefusedOrCutOff(string name)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Folder, name));
        foreach (uint value in (uint[])[0, 1, 5, 0x7FFF_FFFF, 0xFFFF_FFFF])
        {
            // stts' count, stsc's samples per chunk, stsz's size and count.
            foreach ((string box, int at) in ((string, int)[])[("stts", 12), ("stsc", 16), ("stsz", 8), ("stsz", 12)])
            {
                byte[] broken = (byte[])file.Clone();
                BinaryPrimitives.WriteUInt32BigEndian(broken.AsSpan(broken.AsSpan().LastIndexOf(System.Text.Encoding.ASCII.GetBytes(box)) + at), value);
                ReadBroken(broken);
            }
        }
    }

    [Theory]
    [InlineData("ima4-classic-mono-v0.mov")]
    [InlineData("ima4-stereo.mov")]
    [InlineData("mace3-mono-v1.mov")]
    [InlineData("mace6-stereo-v1.mov")]
    public void BrokenFilesThrowOnlyEgamiErrors(string name)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Folder, name));
        Random random = new(7);
        for (int cut = file.Length - 1; cut > 8; cut -= Math.Max(1, file.Length / 97))
        {
            ReadBroken(file[..cut]);
        }

        for (int i = 0; i < 400; i++)
        {
            byte[] broken = (byte[])file.Clone();
            for (int flips = 1 + random.Next(4); flips > 0; flips--)
            {
                broken[random.Next(broken.Length)] = (byte)random.Next(256);
            }

            ReadBroken(broken);
        }
    }

    private static void ReadBroken(byte[] file)
    {
        MediaContext context = MediaContext.Default with { Limits = MediaLimits.Default with { MaxPacketBytes = 1 << 20, MaxIndexEntries = 100_000 } };
        try
        {
            using AudioReader reader = AudioReader.Open(new MemoryStream(file), context: context);
            for (int i = 0; i < 2000 && reader.ReadFrame() is { } frame; i++)
            {
                frame.Dispose();
            }

            reader.Seek(MediaTime.FromSeconds(0.1));
            reader.ReadFrame()?.Dispose();
        }
        catch (EgamiException)
        {
        }
    }

    private static AudioTrackInfo Track(string name) => MediaFile.Probe(Path.Combine(Folder, name)).Tracks.OfType<AudioTrackInfo>().Single();

    private static string Hash(short[] samples) => Convert.ToHexStringLower(SHA256.HashData(MemoryMarshal.AsBytes(samples.AsSpan())));

    /// <summary>Decodes a file to interleaved 16-bit samples.</summary>
    private static short[] Decode(string path, bool keepAll)
    {
        using AudioReader reader = AudioReader.Open(path, new AudioReaderOptions { SampleFormat = SampleFormat.S16, KeepAllSamples = keepAll, Errors = DecodeErrorMode.Throw });
        List<short> samples = [];
        foreach (AudioFrame frame in reader.ReadFrames())
        {
            using (frame)
            {
                samples.AddRange(frame.AsSpan<short>());
            }
        }

        return [.. samples];
    }

    /// <summary>Decodes a MACE file to its interleaved 8-bit samples.</summary>
    private static byte[] DecodeBytes(string path)
    {
        using AudioReader reader = AudioReader.Open(path, new AudioReaderOptions { SampleFormat = null, Errors = DecodeErrorMode.Throw });
        List<byte> samples = [];
        foreach (AudioFrame frame in reader.ReadFrames())
        {
            using (frame)
            {
                Assert.Equal(SampleFormat.U8, frame.Format);
                samples.AddRange(frame.AsSpan<byte>());
            }
        }

        return [.. samples];
    }

    private sealed class Qdm2Codec : AudioCodec
    {
        public override string Name => "QDM2";

        public override string CodecId => CodecIds.QuickTimeAudio;

        public override bool CanDecode(TrackInfo track) => false;

        public override IAudioDecoder CreateDecoder(AudioTrackInfo track, AudioDecoderOptions? options, MediaContext context) => throw new NotSupportedException();
    }

    private sealed record Reference(string FourCC, int Rate, int Channels, int Samples, string Sha256)
    {
        public static Reference Of(string name)
        {
            using JsonDocument json = JsonDocument.Parse(File.ReadAllText(Path.Combine(Folder, name + ".json")));
            JsonElement audio = json.RootElement.GetProperty("audio");
            return new(audio.GetProperty("fourcc").GetString()!, audio.GetProperty("rate").GetInt32(), audio.GetProperty("channels").GetInt32(),
                audio.GetProperty("samples").GetInt32(), audio.GetProperty("pcm_sha256").GetString()!);
        }
    }
}

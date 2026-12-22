using Egami.Video.Audio.Codecs.QuickTime;

namespace Egami.Video.Audio.Codecs;

/// <summary>
/// QuickTime's IMA 4:1 ('ima4'), decode only: mono and stereo <see cref="CodecIds.QuickTimeAudio"/> tracks whose sample
/// description in <see cref="TrackInfo.CodecPrivate"/> is 'ima4', version 0 or 1. Frames come out interleaved as
/// <see cref="SampleFormat.S16"/>.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Audio.cs" region="audio-read"/>
/// </example>
public sealed class Ima4Codec : AudioCodec
{
    private Ima4Codec()
    {
    }

    /// <summary>Gets the IMA 4:1 codec.</summary>
    public static Ima4Codec Instance { get; } = new();

    /// <inheritdoc/>
    public override string Name => "IMA 4:1";

    /// <inheritdoc/>
    public override string CodecId => CodecIds.QuickTimeAudio;

    /// <summary>Returns whether the track is QuickTime audio with an 'ima4' sample description of version 0 or 1.</summary>
    /// <param name="track">The track.</param>
    /// <returns>Whether the codec decodes it.</returns>
    public override bool CanDecode(TrackInfo track)
    {
        ArgumentNullException.ThrowIfNull(track);
        return QuickTimeSoundDescription.TryRead(track, out QuickTimeSoundDescription description) && description.Compression == QuickTimeCompression.Ima4;
    }

    /// <inheritdoc/>
    /// <example>
    /// <code language="csharp" source="../../../../tests/Egami.DocSamples/Audio.cs" region="audio-codecs"/>
    /// </example>
    public override IAudioDecoder CreateDecoder(AudioTrackInfo track, AudioDecoderOptions? options, MediaContext context)
    {
        ArgumentNullException.ThrowIfNull(track);
        ArgumentNullException.ThrowIfNull(context);
        if (!QuickTimeSoundDescription.TryRead(track, out QuickTimeSoundDescription description) || description.Compression != QuickTimeCompression.Ima4)
        {
            throw new UnsupportedFormatException($"Track {track.Number} has no 'ima4' sample description of version 0 or 1.");
        }

        return new Ima4Decoder(track, description, options ?? AudioDecoderOptions.Default, context);
    }
}

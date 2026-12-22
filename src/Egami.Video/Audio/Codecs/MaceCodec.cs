using Egami.Video.Audio.Codecs.QuickTime;

namespace Egami.Video.Audio.Codecs;

/// <summary>
/// Apple's MACE 3:1 and 6:1 ('MAC3', 'MAC6'), decode only: mono and stereo <see cref="CodecIds.QuickTimeAudio"/> tracks whose
/// sample description in <see cref="TrackInfo.CodecPrivate"/> is one of the two, version 0 or 1. It decodes as the Mac OS
/// Sound Manager does: MACE is an 8-bit format, so frames come out interleaved as <see cref="SampleFormat.U8"/>.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Audio.cs" region="audio-read"/>
/// </example>
public sealed class MaceCodec : AudioCodec
{
    private MaceCodec()
    {
    }

    /// <summary>Gets the MACE codec, for both ratios.</summary>
    public static MaceCodec Instance { get; } = new();

    /// <inheritdoc/>
    public override string Name => "MACE";

    /// <inheritdoc/>
    public override string CodecId => CodecIds.QuickTimeAudio;

    /// <summary>Returns whether the track is QuickTime audio with a 'MAC3' or 'MAC6' sample description of version 0 or 1.</summary>
    /// <param name="track">The track.</param>
    /// <returns>Whether the codec decodes it.</returns>
    public override bool CanDecode(TrackInfo track)
    {
        ArgumentNullException.ThrowIfNull(track);
        return QuickTimeSoundDescription.TryRead(track, out QuickTimeSoundDescription description) && description.Compression != QuickTimeCompression.Ima4;
    }

    /// <inheritdoc/>
    /// <example>
    /// <code language="csharp" source="../../../../tests/Egami.DocSamples/Audio.cs" region="audio-codecs"/>
    /// </example>
    public override IAudioDecoder CreateDecoder(AudioTrackInfo track, AudioDecoderOptions? options, MediaContext context)
    {
        ArgumentNullException.ThrowIfNull(track);
        ArgumentNullException.ThrowIfNull(context);
        if (!QuickTimeSoundDescription.TryRead(track, out QuickTimeSoundDescription description) || description.Compression == QuickTimeCompression.Ima4)
        {
            throw new UnsupportedFormatException($"Track {track.Number} has no 'MAC3' or 'MAC6' sample description of version 0 or 1.");
        }

        return new MaceDecoder(track, description, options ?? AudioDecoderOptions.Default, context);
    }
}

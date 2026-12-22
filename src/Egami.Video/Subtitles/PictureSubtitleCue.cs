namespace Egami.Video.Subtitles;

/// <summary>When one picture subtitle of <see cref="PictureSubtitles"/> shows.</summary>
/// <param name="Start">When it appears.</param>
/// <param name="End">When it goes.</param>
/// <param name="Forced">Whether the disc shows it even when subtitles are off, as for a sign or a line in another language.</param>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/PictureSubtitles.cs" region="picture-subtitles"/>
/// </example>
public readonly record struct PictureSubtitleCue(MediaTime Start, MediaTime End, bool Forced);

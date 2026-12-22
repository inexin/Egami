namespace Egami.Video.Subtitles.Rendering;

/// <summary>
/// Where <see cref="SubtitleRenderer"/> puts picture subtitles when the video is not the size of the disc's frame they were
/// placed on (<see cref="PictureSubtitles.Canvas"/>), as after cropping or resizing. That frame is scaled to the video's width
/// and centred.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/SubtitleBurnIn.cs" region="burnin-pictures"/>
/// </example>
public enum PictureFit
{
    /// <summary>A subtitle that then falls outside the video is moved back inside it.</summary>
    Inside,

    /// <summary>Every subtitle stays where the disc put it; what falls outside the video is cut off.</summary>
    Keep,

    /// <summary>The disc's frame is scaled to the video's height too, so the letters change shape but nothing falls outside.</summary>
    Squeeze,
}

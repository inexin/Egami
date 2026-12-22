namespace Egami.Video.Codecs;

/// <summary>
/// A decoder whose containers may mark as sync samples frames that depend on earlier ones: an exact seek of
/// <see cref="VideoReader"/> asks it where decoding may start.
/// </summary>
internal interface ISyncChecking
{
    /// <summary>Gets whether this track's sync samples need checking.</summary>
    bool ChecksSyncSamples { get; }

    /// <summary>Gets whether some frames depend on nothing before them; when none do, decoding starts at the first frame.</summary>
    bool HasFullFrames { get; }

    /// <summary>Gets whether a frame depends on nothing before it. Asked only when <see cref="HasFullFrames"/>.</summary>
    bool IsFullFrame(ReadOnlySpan<byte> data);
}

using Egami.Formats;

namespace Egami.Metadata;

/// <summary>The kinds of metadata a lossless edit can change.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/MetadataEditing.cs" region="options"/>
/// </example>
[Flags]
public enum MetadataBlocks
{
    /// <summary>Nothing.</summary>
    None = 0,

    /// <summary><see cref="RasterMetadata.Exif"/>.</summary>
    Exif = 1,

    /// <summary><see cref="RasterMetadata.Xmp"/>.</summary>
    Xmp = 2,

    /// <summary><see cref="RasterMetadata.Iptc"/>.</summary>
    Iptc = 4,

    /// <summary><see cref="RasterMetadata.IccProfile"/>.</summary>
    Icc = 8,

    /// <summary><see cref="RasterMetadata.Text"/>: comments and text chunks.</summary>
    Text = 16,

    /// <summary><see cref="RasterMetadata.Resolution"/>, wherever the format keeps it.</summary>
    Resolution = 32,

    /// <summary>All of them.</summary>
    All = Exif | Xmp | Iptc | Icc | Text | Resolution,
}

/// <summary>What a lossless metadata edit does with the file's Content Credentials (C2PA).</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="edit"/>
/// </example>
public enum ContentCredentialsEdit
{
    /// <summary>
    /// The manifest store stays as it is. It no longer verifies if the file changes, and the edit says so in a warning that
    /// also says whether it verified before.
    /// </summary>
    Keep,

    /// <summary>
    /// The manifest store is taken out of the file. An XMP <c>dcterms:provenance</c> property that names a remote store is
    /// metadata like any other and stays.
    /// </summary>
    Remove,
}

/// <summary>How <see cref="Raster.EditMetadata(string, Action{RasterMetadata}, MetadataEditOptions?, EgamiContext?)"/> edits a file.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/MetadataEditing.cs" region="options"/>
/// </example>
public sealed record MetadataEditOptions
{
    /// <summary>Gets the blocks that may change; the others keep their bytes whatever the edit does. Defaults to <see cref="MetadataBlocks.All"/>.</summary>
    public MetadataBlocks Blocks { get; init; } = MetadataBlocks.All;

    /// <summary>Gets whether the EXIF thumbnail is kept. Defaults to <see langword="true"/>.</summary>
    public bool KeepExifThumbnail { get; init; } = true;

    /// <summary>
    /// Gets whether a JPEG keeps what is neither its main image nor metadata: the images and video after the first image's end (HDR
    /// gain maps, depth maps, motion-photo video) and the application segments that are not a metadata block, the JFIF header or
    /// Adobe's color marker, such as a camera's own. When <see langword="false"/>, they are left out whatever
    /// <see cref="Blocks"/> says, as are the Photoshop resources other than IPTC. Other formats keep everything. Defaults to
    /// <see langword="true"/>.
    /// </summary>
    public bool KeepOtherData { get; init; } = true;

    /// <summary>
    /// Gets whether the file's Content Credentials (C2PA) are kept, though they no longer verify once the file changes, or
    /// taken out. Defaults to <see cref="ContentCredentialsEdit.Keep"/>.
    /// </summary>
    public ContentCredentialsEdit ContentCredentials { get; init; } = ContentCredentialsEdit.Keep;

    /// <summary>Gets how a damaged file is handled. Defaults to <see cref="RecoveryMode.Lenient"/>.</summary>
    public RecoveryMode Recovery { get; init; } = RecoveryMode.Lenient;
}

/// <summary>What a lossless metadata edit did.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/MetadataEditing.cs" region="result"/>
/// </example>
public sealed class MetadataEditResult
{
    internal MetadataEditResult(
        MetadataBlocks changed, bool dropped, bool removedContentCredentials, long before, long after,
        IReadOnlyList<EgamiDiagnostic> warnings)
    {
        RemovedContentCredentials = removedContentCredentials;
        DroppedOtherData = dropped;
        ChangedBlocks = changed;
        BytesBefore = before;
        BytesAfter = after;
        Warnings = warnings;
    }

    /// <summary>
    /// Gets the blocks that were rewritten or removed. <see cref="MetadataBlocks.None"/>, with <see cref="DroppedOtherData"/>
    /// <see langword="false"/> and <see cref="RemovedContentCredentials"/> too, means nothing changed.
    /// </summary>
    public MetadataBlocks ChangedBlocks { get; }

    /// <summary>Gets whether data was left out because <see cref="MetadataEditOptions.KeepOtherData"/> is <see langword="false"/>.</summary>
    public bool DroppedOtherData { get; }

    /// <summary>Gets whether <see cref="MetadataEditOptions.ContentCredentials"/> took a manifest store out of the file.</summary>
    public bool RemovedContentCredentials { get; }

    /// <summary>Gets the source file's size in bytes.</summary>
    public long BytesBefore { get; }

    /// <summary>Gets the written file's size in bytes.</summary>
    public long BytesAfter { get; }

    /// <summary>
    /// Gets what the caller should know: damage found in the source, values the format could not hold, and data that no longer
    /// matches the file, such as Content Credentials.
    /// </summary>
    public IReadOnlyList<EgamiDiagnostic> Warnings { get; }
}

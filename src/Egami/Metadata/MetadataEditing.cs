using Egami.ContentCredentials;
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

/// <summary>
/// Signs the file an edit writes with Content Credentials (C2PA): a new manifest that opens the file as it was, records the
/// metadata edit as <c>c2pa.edited.metadata</c> and is signed with your key. See <see cref="MetadataEditOptions.Sign"/>.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs" region="edit-sign"/>
/// </example>
public sealed class MetadataEditSigning
{
    /// <summary>Initializes a new instance of the <see cref="MetadataEditSigning"/> class.</summary>
    /// <param name="signer">The key and certificates to sign with.</param>
    /// <exception cref="ArgumentNullException"><paramref name="signer"/> is <see langword="null"/>.</exception>
    public MetadataEditSigning(C2paSigner signer)
    {
        ArgumentNullException.ThrowIfNull(signer);
        Signer = signer;
    }

    /// <summary>Gets the key and certificates to sign with.</summary>
    public C2paSigner Signer { get; }

    /// <summary>
    /// Gets what else to record, such as a title or actions of your own, or <see langword="null"/> for the opening of the file and
    /// the metadata edit only. The edit's own action, <c>c2pa.edited.metadata</c>, is added after the ones you name.
    /// </summary>
    public C2paManifestBuilder? Manifest { get; init; }

    /// <summary>Gets how to sign, or <see langword="null"/> for the defaults. A sidecar is not written: the store goes in the file.</summary>
    public C2paSigningOptions? Options { get; init; }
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

    /// <summary>
    /// Gets how to sign the edited file with Content Credentials, or <see langword="null"/> to write it unsigned. The credentials the
    /// file holds are checked first and kept as the parent of a new manifest, so the file verifies after the edit instead of
    /// holding stale credentials. The metadata is written once and the manifest once; no pixel is decoded or encoded.
    /// This replaces <see cref="ContentCredentials"/>, and the edit's <c>Metadata.ContentCredentialsInvalid</c> warning does not
    /// apply. The file is signed even when the edit changes nothing. Defaults to <see langword="null"/>.
    /// </summary>
    /// <remarks>
    /// The manifest is a standard manifest, not an update manifest: C2PA does not allow an update manifest for a change to
    /// the metadata that a hard binding covers (11.3.3).
    /// </remarks>
    public MetadataEditSigning? Sign { get; init; }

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
        IReadOnlyList<EgamiDiagnostic> warnings, C2paSigningResult? signing = null)
    {
        Signing = signing;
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

    /// <summary>Gets what <see cref="MetadataEditOptions.Sign"/> signed, or <see langword="null"/> when the edit did not sign.</summary>
    public C2paSigningResult? Signing { get; }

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

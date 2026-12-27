using System.Diagnostics.CodeAnalysis;

namespace Egami.Formats.Extended.Dicom;

/// <summary>
/// What <see cref="DicomAnonymizer"/> does beyond the Basic Application Level Confidentiality Profile (PS3.15 E.2): the options of
/// PS3.15 E.3 that keep or clean what the profile removes, the key that makes new UIDs and shifted dates repeatable, and the
/// caller's own values. The default is the basic profile with a random key.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Dicom.cs" region="dicom-anonymize"/>
/// </example>
[Experimental(DicomFile.DiagnosticId, UrlFormat = DicomFile.DiagnosticUrl)]
public sealed class DicomAnonymizerOptions
{
    /// <summary>Gets the basic profile with a random key.</summary>
    public static DicomAnonymizerOptions Default { get; } = new();

    /// <summary>
    /// Gets the secret key, at least 16 bytes, that new UIDs (HMAC-SHA256 of the old UID) and the days dates shift by are made
    /// from. The same key gives the same new UIDs and shifts for every file and every run, so studies anonymized apart still link
    /// up. Empty (the default) makes a random key for each <see cref="DicomAnonymizer"/>. Keep the key secret: anyone who holds it
    /// can test a guessed UID or Patient ID against the output.
    /// </summary>
    public ReadOnlyMemory<byte> Key { get; init; }

    /// <summary>
    /// Gets whether private attributes PS3.15 lists as safe (table E.3.10-1) are kept, with the Private Creator elements their
    /// blocks need: the Retain Safe Private Option. Other private attributes are removed; a private sequence that is not listed
    /// is kept only for the safe attributes inside it. A sequence has the profile applied to its items, also when the file does
    /// not say it is one; a safe sequence that does not read as one is removed.
    /// </summary>
    public bool RetainSafePrivate { get; init; }

    /// <summary>Gets whether Study, Series, SOP Instance, Frame of Reference and other instance UIDs are kept: the Retain UIDs Option.</summary>
    public bool RetainUids { get; init; }

    /// <summary>
    /// Gets whether the identity of the device (station name, serial numbers, detector IDs) is kept: the Retain Device Identity
    /// Option. Application Entity Titles it keeps are cleaned through <see cref="Cleaner"/>.
    /// </summary>
    public bool RetainDeviceIdentity { get; init; }

    /// <summary>Gets whether the identity of the institution (name, address, department) is kept: the Retain Institution Identity Option.</summary>
    public bool RetainInstitutionIdentity { get; init; }

    /// <summary>
    /// Gets whether the patient's age, sex, size, weight and other characteristics are kept: the Retain Patient Characteristics
    /// Option. Allergies, state, pre-medication and special needs are cleaned through <see cref="Cleaner"/>.
    /// </summary>
    public bool RetainPatientCharacteristics { get; init; }

    /// <summary>
    /// Gets what happens to the dates and times the profile lists: removed or emptied (the default), kept, or dates moved by the
    /// same whole number of days for every file of one patient. Records the choice in Longitudinal Temporal Information Modified
    /// (0028,0303).
    /// </summary>
    public DicomDateRetention Dates { get; init; }

    /// <summary>
    /// Gets whether the descriptions and comments the profile removes (Study Description, Series Description, comments) are kept
    /// cleaned by <see cref="Cleaner"/> instead: the Clean Descriptors Option.
    /// </summary>
    public bool CleanDescriptors { get; init; }

    /// <summary>
    /// Gets whether the Content Sequence of structured reports, the Acquisition Context Sequence and the Specimen Preparation
    /// Sequence are kept cleaned by <see cref="Cleaner"/> instead of replaced: the Clean Structured Content Option.
    /// </summary>
    public bool CleanStructuredContent { get; init; }

    /// <summary>
    /// Gets whether overlays, curves and graphic annotations are kept cleaned by <see cref="Cleaner"/> instead of removed: the
    /// Clean Graphics Option.
    /// </summary>
    public bool CleanGraphics { get; init; }

    /// <summary>
    /// Gets the function that cleans the attributes the chosen options say to clean (action C of PS3.15 table E.1-1). Without
    /// one, or when it answers <see cref="DicomCleanResult.Basic"/>, such an attribute gets the basic profile's action, and the
    /// anonymized file says so in a <c>Dicom.NoCleaner</c> warning (only when there is no cleaner). It is called on the thread
    /// that anonymizes, once for each attribute to clean, inside sequences too.
    /// </summary>
    public Func<DicomCleanRequest, DicomCleanResult>? Cleaner { get; init; }

    /// <summary>
    /// Gets the rectangles of burned-in text to black out in the pixel data: the Clean Pixel Data Option. When there are any,
    /// every frame is decoded, its stored values in each rectangle set to black, and encoded again; Burned In Annotation
    /// (0028,0301) becomes <c>NO</c>. Empty (the default) leaves the pixel data as it is.
    /// </summary>
    public IReadOnlyList<DicomPixelRegion> PixelRegions { get; init; } = [];

    /// <summary>
    /// Gets values to give the anonymized file's top-level dataset by PS3.6 keyword, such as <c>PatientID</c> or
    /// <c>PatientName</c> set to a study code; each value as text (several separated by <c>\</c>), parsed by the element's VR.
    /// They replace what the profile left, or are added. The file meta information, the pixel data and its Image Pixel elements,
    /// Specific Character Set and the de-identification record cannot be given.
    /// </summary>
    public IReadOnlyDictionary<string, string> Attributes { get; init; } = new Dictionary<string, string>();

    /// <summary>
    /// Gets PS3.6 keywords of attributes to keep as they are, wherever they are, whatever the profile and options say, such as
    /// <c>StudyDescription</c>. A kept sequence still has the profile applied to its items.
    /// </summary>
    public IReadOnlyCollection<string> Keep { get; init; } = [];
}

/// <summary>What happens to dates and times (the Retain Longitudinal Temporal Information Options of PS3.15 E.3.6).</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Dicom.cs" region="dicom-anonymize"/>
/// </example>
[Experimental(DicomFile.DiagnosticId, UrlFormat = DicomFile.DiagnosticUrl)]
public enum DicomDateRetention
{
    /// <summary>The basic profile: dates and times are removed, emptied or given dummy values (0028,0303 <c>REMOVED</c>).</summary>
    Remove,

    /// <summary>Every date and time is kept (0028,0303 <c>UNMODIFIED</c>): the Full Dates Option.</summary>
    Full,

    /// <summary>
    /// Every date (DA, and the date of DT) moves back by the same 1 to 3650 days, made from the key and the original Patient ID,
    /// so intervals between a patient's studies stay; times of day are kept (0028,0303 <c>MODIFIED</c>): the Modified Dates Option.
    /// A value the option cannot move, such as a date that is not a full date or a time stamp held as bytes, gets the basic
    /// profile's action and a <c>Dicom.BadDate</c> warning.
    /// </summary>
    Modified,
}

/// <summary>A rectangle of pixels to black out, in one frame or in every frame.</summary>
/// <param name="X">The left column, from 0.</param>
/// <param name="Y">The top row, from 0.</param>
/// <param name="Width">The width in pixels; the part outside the image is ignored.</param>
/// <param name="Height">The height in pixels; the part outside the image is ignored.</param>
/// <param name="Frame">The frame, from 0, or <see langword="null"/> for every frame.</param>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Dicom.cs" region="dicom-anonymize-pixels"/>
/// </example>
[Experimental(DicomFile.DiagnosticId, UrlFormat = DicomFile.DiagnosticUrl)]
public readonly record struct DicomPixelRegion(int X, int Y, int Width, int Height, int? Frame = null);

/// <summary>The option that asks for an attribute to be cleaned.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Dicom.cs" region="dicom-anonymize-clean"/>
/// </example>
[Experimental(DicomFile.DiagnosticId, UrlFormat = DicomFile.DiagnosticUrl)]
public enum DicomCleanOption
{
    /// <summary>Retain Device Identity: an Application Entity Title kept with the device.</summary>
    DeviceIdentity,

    /// <summary>Retain Patient Characteristics: allergies, patient state, pre-medication, special needs.</summary>
    PatientCharacteristics,

    /// <summary>Clean Descriptors: a description or comment.</summary>
    Descriptors,

    /// <summary>Clean Structured Content: the Content, Acquisition Context or Specimen Preparation Sequence.</summary>
    StructuredContent,

    /// <summary>Clean Graphics: overlays, curves and graphic annotations.</summary>
    Graphics,
}

/// <summary>An attribute <see cref="DicomAnonymizerOptions.Cleaner"/> is asked to clean.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Dicom.cs" region="dicom-anonymize-clean"/>
/// </example>
[Experimental(DicomFile.DiagnosticId, UrlFormat = DicomFile.DiagnosticUrl)]
public sealed class DicomCleanRequest
{
    internal DicomCleanRequest(DicomCleanOption option, DicomElement element, DicomDataset dataset)
    {
        Option = option;
        Element = element;
        Dataset = dataset;
    }

    /// <summary>Gets the option that asks for the clean.</summary>
    public DicomCleanOption Option { get; }

    /// <summary>Gets the attribute as the original file has it.</summary>
    public DicomElement Element { get; }

    /// <summary>Gets the original dataset the attribute is in: the file's, or a sequence item's.</summary>
    public DicomDataset Dataset { get; }
}

/// <summary>What <see cref="DicomAnonymizerOptions.Cleaner"/> answers for an attribute.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Dicom.cs" region="dicom-anonymize-clean"/>
/// </example>
[Experimental(DicomFile.DiagnosticId, UrlFormat = DicomFile.DiagnosticUrl)]
public sealed class DicomCleanResult
{
    private DicomCleanResult(DicomCleanKind kind, string? text)
    {
        Kind = kind;
        Text = text;
    }

    /// <summary>Gets the answer that gives the attribute the basic profile's action, as if the option were not chosen.</summary>
    public static DicomCleanResult Basic { get; } = new(DicomCleanKind.Basic, null);

    /// <summary>
    /// Gets the answer that keeps the attribute as it is, because it holds nothing identifying. A sequence is kept with the
    /// profile applied to its items.
    /// </summary>
    public static DicomCleanResult Keep { get; } = new(DicomCleanKind.Keep, null);

    internal DicomCleanKind Kind { get; }

    internal string? Text { get; }

    /// <summary>Returns the answer that replaces the value with cleaned text, parsed by the attribute's VR (several values separated by <c>\</c>).</summary>
    /// <param name="text">The cleaned value. A sequence or a value of bytes (OB, OW, UN) cannot be given as text; it gets the basic action and a <c>Dicom.CleanValue</c> warning.</param>
    /// <returns>The answer.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    public static DicomCleanResult Replace(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new DicomCleanResult(DicomCleanKind.Replace, text);
    }
}

/// <summary>The kinds of <see cref="DicomCleanResult"/>.</summary>
internal enum DicomCleanKind
{
    Basic,
    Keep,
    Replace,
}

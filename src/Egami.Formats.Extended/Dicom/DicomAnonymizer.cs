using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace Egami.Formats.Extended.Dicom;

/// <summary>
/// De-identifies DICOM files by the Basic Application Level Confidentiality Profile of PS3.15 annex E and the options of
/// <see cref="DicomAnonymizerOptions"/>: every attribute PS3.15 table E.1-1 lists gets its action (removed, emptied, a dummy value,
/// a new UID, kept or cleaned), in the top-level dataset and inside sequence items at any depth; private attributes are removed;
/// what was done is recorded in Patient Identity Removed (0012,0062), De-identification Method (0012,0063) and its code
/// sequence (0012,0064). One anonymizer serves many files, also on several threads at once: its key gives the same new UID for
/// the same old UID in every file, so a study stays a study. In preview: the API may change before it is stable.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Dicom.cs" region="dicom-anonymize"/>
/// </example>
[Experimental(DicomFile.DiagnosticId, UrlFormat = DicomFile.DiagnosticUrl)]
public sealed class DicomAnonymizer
{
    private const int MaxShiftDays = 3650;

    private static readonly DicomTag PatientId = new(0x0010, 0x0020);
    private static readonly DicomTag Modality = new(0x0008, 0x0060);
    private static readonly DicomTag SopClassUid = new(0x0008, 0x0016);
    private static readonly DicomTag SopInstanceUid = new(0x0008, 0x0018);
    private static readonly DicomTag BurnedInAnnotation = new(0x0028, 0x0301);
    private static readonly DicomTag TemporalModified = new(0x0028, 0x0303);
    private static readonly DicomTag IdentityRemoved = new(0x0012, 0x0062);
    private static readonly DicomTag Method = new(0x0012, 0x0063);
    private static readonly DicomTag MethodCodes = new(0x0012, 0x0064);
    private static readonly DicomTag CodeValue = new(0x0008, 0x0100);
    private static readonly DicomTag CodingScheme = new(0x0008, 0x0102);
    private static readonly DicomTag CodeMeaning = new(0x0008, 0x0104);

    /// <summary>Modalities whose images often carry burned-in text: ultrasound, secondary capture, endoscopy, photographs, other.</summary>
    private static readonly HashSet<string> BurnsIn = new(StringComparer.Ordinal) { "US", "SC", "ES", "XC", "OT", "GM", "SM" };

    private readonly byte[] _key;
    private readonly HashSet<uint> _keep = [];
    private readonly List<(DicomTag Tag, string Value)> _attributes = [];

    /// <summary>Initializes an anonymizer.</summary>
    /// <param name="options">The options and key, or <see langword="null"/> for the basic profile with a random key.</param>
    /// <exception cref="ArgumentException">
    /// The key is shorter than 16 bytes; a keyword is not in PS3.6 or names an attribute that cannot be given; or a pixel region
    /// is empty or names a negative frame.
    /// </exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Dicom.cs" region="dicom-anonymize"/>
    /// </example>
    public DicomAnonymizer(DicomAnonymizerOptions? options = null)
    {
        Options = options ?? DicomAnonymizerOptions.Default;
        if (Options.Key.IsEmpty)
        {
            _key = RandomNumberGenerator.GetBytes(32);
        }
        else if (Options.Key.Length < 16)
        {
            throw new ArgumentException("The key needs at least 16 bytes.", nameof(options));
        }
        else
        {
            _key = Options.Key.ToArray();
        }

        foreach (string keyword in Options.Keep)
        {
            _keep.Add(Tag(keyword).Value);
        }

        foreach ((string keyword, string value) in Options.Attributes)
        {
            DicomTag tag = Tag(keyword);
            if (tag.Group is 0x0002 or 0x7FE0 || DicomFileWriter.ImagePixel.Contains(tag.Value) || tag == DicomTag.SpecificCharacterSet
                || tag == IdentityRemoved || tag == Method || tag == MethodCodes || tag == TemporalModified)
            {
                throw new ArgumentException($"{keyword} {tag} is set by the anonymizer; it cannot be given.", nameof(options));
            }

            _attributes.Add((tag, value ?? ""));
        }

        foreach (DicomPixelRegion region in Options.PixelRegions)
        {
            if (region.Width <= 0 || region.Height <= 0 || region.Frame < 0)
            {
                throw new ArgumentException($"The pixel region {region} is empty or names a negative frame.", nameof(options));
            }
        }

        static DicomTag Tag(string keyword)
        {
            return DicomTag.TryFromKeyword(keyword, out DicomTag tag) ? tag : throw new ArgumentException($"PS3.6 has no keyword '{keyword}'.", nameof(options));
        }
    }

    /// <summary>Gets the options.</summary>
    public DicomAnonymizerOptions Options { get; }

    /// <summary>Gets the PS3.15 edition whose table E.1-1 the anonymizer follows, such as <c>DICOM PS3.15 2026e</c>.</summary>
    public static string ProfileEdition => DicomDeidentification.Edition;

    /// <summary>
    /// Returns the UID a UID becomes: <c>2.25.</c> and a 128-bit number (a version 8 UUID, PS3.5 B.2) from HMAC-SHA256 of the UID
    /// under the key, at most 44 characters. The same key always gives the same UID; another key, an unrelated one.
    /// </summary>
    /// <param name="uid">The UID; padding is ignored.</param>
    /// <returns>The new UID.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="uid"/> is <see langword="null"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Dicom.cs" region="dicom-anonymize"/>
    /// </example>
    public string MapUid(string uid)
    {
        ArgumentNullException.ThrowIfNull(uid);
        Span<byte> hash = stackalloc byte[32];
        Hash("uid", uid.Trim(' ', '\0'), hash);
        hash[6] = (byte)((hash[6] & 0x0F) | 0x80); // version 8 (RFC 9562)
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80); // the RFC variant
        BigInteger value = new(hash[..16], isUnsigned: true, isBigEndian: true);
        return "2.25." + value.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Returns a de-identified copy of a file; the file itself is not changed. Save it with
    /// <see cref="DicomFile.Save(Stream, DicomWriterOptions?, EgamiContext?)"/>. The copy's <see cref="DicomFile.Warnings"/> say
    /// what could not be done as asked: <c>Dicom.BurnedInAnnotation</c> (the image may show burned-in text and no pixel regions
    /// were given), <c>Dicom.NoCleaner</c>, <c>Dicom.CleanValue</c>, <c>Dicom.BadDate</c> (a date to move did not parse; it got
    /// the basic action) and <c>Dicom.NoPixelData</c>.
    /// </summary>
    /// <param name="file">The file.</param>
    /// <param name="context">The context whose safety limits apply while pixel data is cleaned, or <see langword="null"/> for the default.</param>
    /// <returns>The de-identified file, with new file meta information and the transfer syntax of <paramref name="file"/>, or
    /// Explicit VR Little Endian when pixel regions were blacked out in pixel data that cannot be coded again losslessly in it.
    /// Save it in that transfer syntax to copy compressed pixel data as it is.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="file"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A value of <see cref="DicomAnonymizerOptions.Attributes"/> does not parse by its VR.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A pixel region names a frame the file does not have.</exception>
    /// <exception cref="NotSupportedException">Pixel regions were given and the pixel data cannot be decoded or coded again.</exception>
    /// <exception cref="CorruptDataException">Pixel regions were given and the pixel data is damaged.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Dicom.cs" region="dicom-anonymize"/>
    /// </example>
    public DicomFile Anonymize(DicomFile file, EgamiContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(file);
        return new Run(this, file).Anonymize(context ?? EgamiContext.Default);
    }

    /// <summary>Writes HMAC-SHA256 under the key of a domain and a text to <paramref name="hash"/>.</summary>
    private void Hash(string domain, string text, Span<byte> hash)
    {
        byte[] message = Encoding.UTF8.GetBytes(domain + "\0" + text);
        HMACSHA256.HashData(_key, message, hash);
    }

    /// <summary>The state of anonymizing one file.</summary>
    private sealed class Run(DicomAnonymizer owner, DicomFile file)
    {
        private readonly DicomAnonymizerOptions _options = owner.Options;
        private readonly List<EgamiDiagnostic> _warnings = [];
        private readonly HashSet<string> _warned = new(StringComparer.Ordinal);
        private int? _shift;
        private bool _utf8;
        private int _depth;
        private EgamiContext _context = EgamiContext.Default;

        public DicomFile Anonymize(EgamiContext context)
        {
            _context = context;
            List<DicomElement> elements = Rebuild(file.Dataset);
            DicomTransferSyntax syntax = file.TransferSyntax;
            List<(string Code, string Meaning)> codes = [("113100", "Basic Application Confidentiality Profile")];

            foreach ((DicomTag tag, string value) in owner._attributes)
            {
                DicomVR vr = Find(elements, tag)?.VR ?? DicomDictionary.Find(tag)?.VRs.FirstOrDefault() ?? DicomVR.UN;
                Set(elements, Text(tag, vr, value, CharacterSet(elements)));
            }

            if (_options.PixelRegions.Count > 0)
            {
                if (file.Dataset[DicomTag.PixelData] is null)
                {
                    Warn("Dicom.NoPixelData", "Pixel regions were given but the file has no pixel data.");
                }
                else
                {
                    syntax = CleanPixels(elements, context);
                    Set(elements, DicomValue.Text(BurnedInAnnotation, DicomVR.CS, "NO"));
                    codes.Add(("113101", "Clean Pixel Data Option"));
                }
            }
            else if (BurnedIn(file.Dataset))
            {
                Warn("Dicom.BurnedInAnnotation", "The image may show burned-in identifying text (Burned In Annotation or its modality says so) and no pixel regions were given to black out.");
            }

            if (_options.CleanGraphics)
            {
                codes.Add(("113103", "Clean Graphics Option"));
            }

            if (_options.CleanStructuredContent)
            {
                codes.Add(("113104", "Clean Structured Content Option"));
            }

            if (_options.CleanDescriptors)
            {
                codes.Add(("113105", "Clean Descriptors Option"));
            }

            if (_options.Dates == DicomDateRetention.Full)
            {
                codes.Add(("113106", "Retain Longitudinal Temporal Information Full Dates Option"));
            }
            else if (_options.Dates == DicomDateRetention.Modified)
            {
                codes.Add(("113107", "Retain Longitudinal Temporal Information Modified Dates Option"));
            }

            if (_options.RetainPatientCharacteristics)
            {
                codes.Add(("113108", "Retain Patient Characteristics Option"));
            }

            if (_options.RetainDeviceIdentity)
            {
                codes.Add(("113109", "Retain Device Identity Option"));
            }

            if (_options.RetainUids)
            {
                codes.Add(("113110", "Retain UIDs Option"));
            }

            if (_options.RetainSafePrivate)
            {
                codes.Add(("113111", "Retain Safe Private Option"));
            }

            if (_options.RetainInstitutionIdentity)
            {
                codes.Add(("113112", "Retain Institution Identity Option"));
            }

            Record(elements, codes);
            if (_utf8)
            {
                elements = ToUtf8(elements);
                Set(elements, DicomValue.Text(DicomTag.SpecificCharacterSet, DicomVR.CS, "ISO_IR 192"));
            }

            string sopClass = Find(elements, SopClassUid)?.LooseText() ?? "";
            string sopInstance = Find(elements, SopInstanceUid)?.LooseText() ?? "";
            List<DicomElement> meta = DicomFileWriter.Meta(sopClass, sopInstance, syntax, null);
            return new DicomFile(new DicomDataset(meta), new DicomDataset([.. DicomStreamWriter.Sorted(elements)]), syntax, _warnings);
        }

        /// <summary>Applies the profile to the elements of one dataset: the file's, or a sequence item's.</summary>
        private List<DicomElement> Rebuild(DicomDataset dataset)
        {
            List<DicomElement> output = new(dataset.Count);
            _depth++;
            Dictionary<uint, (DicomElement Element, string Creator)>? creators = null;
            HashSet<uint>? usedBlocks = null;
            foreach (DicomElement element in dataset)
            {
                DicomTag tag = element.Tag;
                if (tag.IsPrivate && tag.Element is >= 0x10 and <= 0xFF)
                {
                    creators ??= [];
                    creators.TryAdd(((uint)tag.Group << 8) | tag.Element, (element, element.LooseText() ?? ""));
                }
            }

            foreach (DicomElement element in dataset)
            {
                DicomTag tag = element.Tag;
                if (tag.Element == 0x0000 || tag.Group is 0x0002 or 0x0004)
                {
                    // Group lengths would no longer be right; group 0004 belongs to DICOMDIR files only (PS3.15 E.1.1).
                    continue;
                }

                if (tag.IsPrivate)
                {
                    if (!_options.RetainSafePrivate || tag.Element < 0x1000)
                    {
                        continue;
                    }

                    uint block = ((uint)tag.Group << 8) | (uint)(tag.Element >> 8);
                    string? creator = creators?.GetValueOrDefault(block).Creator;
                    DicomElement? kept = null;
                    if (creator is not null && DicomDeidentification.IsSafe(tag.Group, (byte)tag.Element, creator))
                    {
                        // An implicit VR file does not say a private element is a sequence; the table does.
                        kept = element.VR == DicomVR.SQ ? Recurse(element)
                            : DicomDeidentification.IsSafeSequence(tag.Group, (byte)tag.Element, creator) ? ReadSequence(element)
                            : element;
                    }
                    else if (element.VR == DicomVR.SQ)
                    {
                        // PS3.15 E.3.10: a private sequence not known to be safe is kept for the safe attributes inside it.
                        List<DicomDataset> items = [.. element.Items.Select(i => new DicomDataset(Rebuild(i)))];
                        kept = items.Any(i => i.Count > 0) ? Items(element, items) : null;
                    }

                    if (kept is not null && creator is not null)
                    {
                        output.Add(kept);
                        (usedBlocks ??= []).Add(block);
                    }

                    continue;
                }

                DicomElement? result;
                if (owner._keep.Contains(tag.Value))
                {
                    result = Act(DicomAction.Keep, element);
                }
                else if (DicomDeidentification.Find(tag) is DicomDeidentificationRow row)
                {
                    result = Apply(row, element, dataset);
                }
                else
                {
                    // Not in table E.1-1: kept, as the standard says; a sequence still has the profile applied to its items.
                    result = Act(DicomAction.Keep, element);
                }

                if (result is not null)
                {
                    output.Add(result);
                }
            }

            if (usedBlocks is not null)
            {
                foreach (uint block in usedBlocks)
                {
                    output.Add(creators![block].Element);
                }
            }

            _depth--;
            return output;
        }

        /// <summary>
        /// Returns a sequence that was read as bytes with the profile applied to each of its items, or <see langword="null"/>,
        /// which removes it, when it does not read as a sequence or nests too deep.
        /// </summary>
        private DicomElement? ReadSequence(DicomElement element)
        {
            if (element.Fragments is null && element.RawValue.IsEmpty)
            {
                return element;
            }

            if (element.Fragments is not null || _depth >= DicomParser.MaxDepth)
            {
                return null;
            }

            using EgamiInput input = new(Stream.Null, _context, default);
            List<DicomDataset>? items = DicomParser.TryReadItems(element.RawValue, element.Characters, _depth, input);
            return items is null ? null : Items(element, [.. items.Select(i => new DicomDataset(Rebuild(i)))]);
        }

        /// <summary>Returns a sequence with the profile applied to each of its items.</summary>
        private DicomElement Recurse(DicomElement element)
        {
            return Items(element, [.. element.Items.Select(i => new DicomDataset(Rebuild(i)))]);
        }

        private static DicomElement Items(DicomElement element, IReadOnlyList<DicomDataset> items)
        {
            return new DicomElement(element.Tag, DicomVR.SQ, ReadOnlyMemory<byte>.Empty, false, element.Characters, -1, items);
        }

        /// <summary>Applies a row of table E.1-1, the options chosen deciding over the basic profile.</summary>
        private DicomElement? Apply(DicomDeidentificationRow row, DicomElement element, DicomDataset dataset)
        {
            bool keep = false;
            DicomProfileOption? clean = null;
            Check(DicomProfileOption.Uids, _options.RetainUids);
            Check(DicomProfileOption.DeviceIdentity, _options.RetainDeviceIdentity);
            Check(DicomProfileOption.InstitutionIdentity, _options.RetainInstitutionIdentity);
            Check(DicomProfileOption.PatientCharacteristics, _options.RetainPatientCharacteristics);
            Check(DicomProfileOption.FullDates, _options.Dates == DicomDateRetention.Full);
            Check(DicomProfileOption.ModifiedDates, _options.Dates == DicomDateRetention.Modified);
            Check(DicomProfileOption.Descriptors, _options.CleanDescriptors);
            Check(DicomProfileOption.StructuredContent, _options.CleanStructuredContent);
            Check(DicomProfileOption.Graphics, _options.CleanGraphics);

            if (clean is DicomProfileOption option)
            {
                return Clean(row, option, element, dataset);
            }

            return Act(keep ? DicomAction.Keep : row.Basic, element);

            void Check(DicomProfileOption option, bool chosen)
            {
                if (!chosen)
                {
                    return;
                }

                // A clean wins over a keep: it removes more of what could identify.
                switch (row.Option(option))
                {
                    case 'K':
                        keep = true;
                        break;
                    case 'C':
                        clean ??= option;
                        break;
                }
            }
        }

        /// <summary>Applies action C: dates moved for Modified Dates, otherwise what the caller's cleaner answers.</summary>
        private DicomElement? Clean(DicomDeidentificationRow row, DicomProfileOption option, DicomElement element, DicomDataset dataset)
        {
            if (option == DicomProfileOption.ModifiedDates)
            {
                DicomVR vr = Known(element.Tag, element.VR);
                if (vr is DicomVR.TM or DicomVR.SH || element.IsEmpty)
                {
                    // Times of day and the time zone offset (the option's one SH) stay: dates move by whole days.
                    return Act(DicomAction.Keep, element);
                }

                // Any other VR, such as a time stamp held as bytes, dates the object but cannot be moved.
                string? moved = vr is DicomVR.DA or DicomVR.DT ? Shift(element, vr) : null;
                if (moved is null)
                {
                    Warn("Dicom.BadDate", $"{row.Name} {element.Tag} is not a full date; it got the basic profile's action instead of being moved.");
                    return Act(row.Basic, element);
                }

                return Text(element.Tag, vr, moved, element.Characters);
            }

            DicomCleanOption reason = option switch
            {
                DicomProfileOption.DeviceIdentity => DicomCleanOption.DeviceIdentity,
                DicomProfileOption.PatientCharacteristics => DicomCleanOption.PatientCharacteristics,
                DicomProfileOption.Descriptors => DicomCleanOption.Descriptors,
                DicomProfileOption.StructuredContent => DicomCleanOption.StructuredContent,
                _ => DicomCleanOption.Graphics,
            };
            if (_options.Cleaner is not Func<DicomCleanRequest, DicomCleanResult> cleaner)
            {
                Warn("Dicom.NoCleaner", $"{row.Name} {element.Tag} is to be cleaned for the {reason} option but no cleaner was given; it got the basic profile's action.");
                return Act(row.Basic, element);
            }

            DicomCleanResult result = cleaner(new DicomCleanRequest(reason, element, dataset)) ?? DicomCleanResult.Basic;
            switch (result.Kind)
            {
                case DicomCleanKind.Keep:
                    return Act(DicomAction.Keep, element);
                case DicomCleanKind.Replace when element.VR is not (DicomVR.SQ or DicomVR.OB or DicomVR.OW or DicomVR.OF or DicomVR.OD
                    or DicomVR.OL or DicomVR.OV or DicomVR.UN) && element.Fragments is null:
                    try
                    {
                        return Text(element.Tag, element.VR, result.Text!, element.Characters);
                    }
                    catch (ArgumentException)
                    {
                        Warn("Dicom.CleanValue", $"The cleaned value of {row.Name} {element.Tag} does not parse as {element.VR}; it got the basic profile's action.");
                        return Act(row.Basic, element);
                    }

                case DicomCleanKind.Replace:
                    Warn("Dicom.CleanValue", $"{row.Name} {element.Tag} is {element.VR}, which cannot be given as text; it got the basic profile's action.");
                    return Act(row.Basic, element);
                default:
                    return Act(row.Basic, element);
            }
        }

        /// <summary>Applies an action other than C to an element.</summary>
        private DicomElement? Act(DicomAction action, DicomElement element)
        {
            bool sequence = element.VR == DicomVR.SQ;
            switch (action)
            {
                case DicomAction.Remove:
                    return null;
                case DicomAction.Keep:
                    return sequence ? Recurse(element) : element;
                case DicomAction.Zero:
                case DicomAction.RemoveOrZero:
                    // X/Z: emptied rather than removed, which every IOD allows (type 2 needs it present; type 3 may be empty).
                    return sequence ? Items(element, []) : Empty(element);
                case DicomAction.Dummy:
                    return sequence ? Items(element, [DicomDataset.Empty]) : Dummy(element);
                case DicomAction.RemoveOrDummy:
                case DicomAction.ZeroOrDummy:
                case DicomAction.RemoveOrZeroOrDummy:
                    // Without the IOD's types at hand: an empty value stays empty, a value gets a dummy, so the dataset conforms as it did.
                    return Act(element.IsEmpty ? DicomAction.Zero : DicomAction.Dummy, element);
                case DicomAction.Uid:
                case DicomAction.RemoveOrZeroOrUid:
                    if (sequence)
                    {
                        // X/Z/U*: the sequence kept, the instance UIDs inside it replaced by their own rows.
                        return Act(DicomAction.Keep, element);
                    }

                    return Known(element.Tag, element.VR) == DicomVR.UI ? Uids(element) : Act(action == DicomAction.Uid ? DicomAction.Dummy : DicomAction.Zero, element);
                default:
                    return Act(DicomAction.Remove, element);
            }
        }

        private static DicomElement Empty(DicomElement element)
        {
            return new DicomElement(element.Tag, element.VR, ReadOnlyMemory<byte>.Empty, false, element.Characters, -1);
        }

        /// <summary>Returns a dummy value of the element's VR, not empty; Patient ID becomes a pseudonym made from the key, the same for the same ID.</summary>
        private DicomElement Dummy(DicomElement element)
        {
            DicomVR vr = Known(element.Tag, element.VR);
            if (element.Tag == PatientId)
            {
                Span<byte> hash = stackalloc byte[32];
                owner.Hash("patient", element.LooseText() ?? "", hash);
                return Text(element.Tag, vr, Convert.ToHexString(hash[..8]), element.Characters);
            }

            string? text = vr switch
            {
                DicomVR.AE or DicomVR.CS or DicomVR.LO or DicomVR.LT or DicomVR.PN or DicomVR.SH or DicomVR.ST or DicomVR.UC or DicomVR.UT => "ANONYMOUS",
                DicomVR.AS => "000Y",
                DicomVR.DA => "19000101",
                DicomVR.DT => "19000101000000",
                DicomVR.TM => "000000",
                DicomVR.DS or DicomVR.IS => "0",
                DicomVR.UR => "about:blank",
                DicomVR.UI => owner.MapUid(element.Tag.ToString()),
                _ => null,
            };
            if (text is not null)
            {
                return Text(element.Tag, vr, text, element.Characters);
            }

            int size = vr switch
            {
                DicomVR.UL or DicomVR.SL or DicomVR.FL or DicomVR.AT or DicomVR.OF or DicomVR.OL => 4,
                DicomVR.FD or DicomVR.SV or DicomVR.UV or DicomVR.OD or DicomVR.OV => 8,
                _ => 2,
            };
            return DicomValue.Bytes(element.Tag, vr, new byte[size]);
        }

        /// <summary>Returns the VR a value is written in: the element's, or PS3.6's for an element read as UN.</summary>
        private static DicomVR Known(DicomTag tag, DicomVR vr)
        {
            return vr == DicomVR.UN ? DicomDictionary.Find(tag)?.VRs.FirstOrDefault(DicomVR.UN) ?? DicomVR.UN : vr;
        }

        /// <summary>Replaces each UID of a UI element by its mapped one.</summary>
        private DicomElement Uids(DicomElement element)
        {
            string[] values = Values(element);
            if (values.Length == 0)
            {
                return element;
            }

            return DicomValue.Text(element.Tag, DicomVR.UI, string.Join('\\', values.Select(v => v.Length == 0 ? v : owner.MapUid(v))));
        }

        /// <summary>
        /// Returns a value made from text by its VR: text in the dataset's character set when it holds it, else in UTF-8 (the whole
        /// dataset then goes to UTF-8); numbers and tags parsed.
        /// </summary>
        private DicomElement Text(DicomTag tag, DicomVR vr, string text, DicomCharacterSet characters)
        {
            vr = Known(tag, vr);
            if (vr == DicomVR.UN)
            {
                return DicomValue.Bytes(tag, vr, Encoding.ASCII.GetBytes(text));
            }

            if (!DicomElement.IsText(vr))
            {
                return DicomValue.Bytes(tag, vr, DicomValue.Parse(vr, text, Encoding.ASCII));
            }

            if (!DicomElement.UsesCharacterSet(vr))
            {
                return new DicomElement(tag, vr, Encoding.ASCII.GetBytes(text), false, characters, -1);
            }

            byte[]? bytes = characters.Encode(text);
            if (bytes is not null)
            {
                return new DicomElement(tag, vr, bytes, false, characters, -1);
            }

            _utf8 = true;
            return new DicomElement(tag, vr, Encoding.UTF8.GetBytes(text), false, DicomCharacterSet.Utf8, -1);
        }

        /// <summary>Returns the character set of the top-level dataset as rebuilt.</summary>
        private static DicomCharacterSet CharacterSet(List<DicomElement> elements)
        {
            DicomElement? first = elements.FirstOrDefault(e => DicomElement.UsesCharacterSet(e.VR));
            return first?.Characters ?? DicomCharacterSet.Default;
        }

        /// <summary>Moves every date of a DA or DT value, ranges included, back by the patient's whole days; null when one is not a full date.</summary>
        private string? Shift(DicomElement element, DicomVR vr)
        {
            int days = _shift ??= ShiftDays();
            string[] values = Values(element);
            for (int i = 0; i < values.Length; i++)
            {
                // A DT may hold a UTC offset with '-' (such as 20240102-0500), which is not a range.
                string[] ends = vr == DicomVR.DA ? values[i].Split('-') : DtParts(values[i]);

                for (int j = 0; j < ends.Length; j++)
                {
                    if (ends[j].Length == 0 && ends.Length == 2)
                    {
                        continue;
                    }

                    string? moved = MoveDate(ends[j], days);
                    if (moved is null)
                    {
                        return null;
                    }

                    ends[j] = moved;
                }

                values[i] = string.Join('-', ends);
            }

            return string.Join('\\', values);
        }

        /// <summary>Returns the values of an ASCII value (UI, DA, DT), also one read as UN, padding removed.</summary>
        private static string[] Values(DicomElement element)
        {
            string text = element.LooseText() ?? "";
            return text.Length == 0 ? [] : [.. text.Split('\\').Select(v => v.Trim(' ', '\0'))];
        }

        /// <summary>Splits a DT value at a range's '-', not at a UTC offset's.</summary>
        private static string[] DtParts(string value)
        {
            int dash = value.IndexOf('-', StringComparison.Ordinal);
            while (dash >= 0)
            {
                // An offset's '-' is followed by exactly 4 digits and then the end or another '-'.
                string after = value[(dash + 1)..];
                bool offset = after.Length >= 4 && after[..4].All(char.IsAsciiDigit) && (after.Length == 4 || after[4] == '-');
                if (!offset)
                {
                    return [value[..dash], value[(dash + 1)..]];
                }

                dash = value.IndexOf('-', dash + 1);
            }

            return [value];
        }

        /// <summary>Moves the leading <c>YYYYMMDD</c> (or <c>YYYY.MM.DD</c>) of a value by days; null when it has none.</summary>
        private static string? MoveDate(string value, int days)
        {
            string digits = value.Length >= 10 && value[4] == '.' && value[7] == '.' ? string.Concat(value.AsSpan(0, 4), value.AsSpan(5, 2), value.AsSpan(8, 2)) + value[10..] : value;
            if (digits.Length < 8 || !DateOnly.TryParseExact(digits[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date))
            {
                return null;
            }

            DateOnly moved;
            try
            {
                moved = date.AddDays(days);
            }
            catch (ArgumentOutOfRangeException)
            {
                return null;
            }

            return moved.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + digits[8..];
        }

        /// <summary>Returns the days dates move by: back 1 to 3650, from the key and the original Patient ID.</summary>
        private int ShiftDays()
        {
            Span<byte> hash = stackalloc byte[32];
            owner.Hash("dates", file.Dataset[PatientId]?.LooseText() ?? "", hash);
            return -(int)(1 + (BinaryPrimitives.ReadUInt32BigEndian(hash) % MaxShiftDays));
        }

        /// <summary>Returns whether the image may hold burned-in text: Burned In Annotation YES, or absent in a modality that often burns text in.</summary>
        private static bool BurnedIn(DicomDataset dataset)
        {
            if (dataset[DicomTag.PixelData] is null)
            {
                return false;
            }

            string? burned = dataset[BurnedInAnnotation]?.LooseText();
            if (burned is not null && burned.Length > 0)
            {
                return burned.Equals("YES", StringComparison.OrdinalIgnoreCase);
            }

            return dataset[Modality]?.LooseText() is string modality && BurnsIn.Contains(modality);
        }

        /// <summary>Blacks out the pixel regions in every frame and sets the pixel data coded again.</summary>
        private DicomTransferSyntax CleanPixels(List<DicomElement> elements, EgamiContext context)
        {
            int frames = file.FrameCount;
            foreach (DicomPixelRegion region in _options.PixelRegions)
            {
                if (region.Frame >= frames)
                {
                    throw new ArgumentOutOfRangeException(nameof(context), $"The pixel region {region} names a frame the file does not have ({frames} frames).");
                }
            }

            DicomTransferSyntax target = LosslessTarget(file.TransferSyntax);
            DicomEncodedPixels encoded = DicomFileWriter.Reencode(file, target, new DicomWriterOptions { TransferSyntax = target }, context, Blank);
            elements.RemoveAll(e => e.Tag.Value is 0x7FE00001 or 0x7FE00002);
            foreach (DicomElement element in encoded.Elements)
            {
                Set(elements, element);
            }

            DicomFileWriter.UncompressNested(file, elements, target, context);
            return target;
        }

        /// <summary>Returns the transfer syntax cleaned pixels go into: the file's when it is lossless and written, else Explicit VR Little Endian.</summary>
        private static DicomTransferSyntax LosslessTarget(DicomTransferSyntax syntax)
        {
            return syntax.Uid switch
            {
                "1.2.840.10008.1.2" or "1.2.840.10008.1.2.1" or "1.2.840.10008.1.2.1.99" or "1.2.840.10008.1.2.5" or "1.2.840.10008.1.2.4.70"
                    or "1.2.840.10008.1.2.4.80" or "1.2.840.10008.1.2.4.110" => syntax,
                _ => DicomTransferSyntax.ExplicitVRLittleEndian,
            };
        }

        /// <summary>Sets the stored values of each region in a frame to black for its photometric interpretation.</summary>
        private void Blank(int frame, int[] samples, DicomPixelLayout layout)
        {
            int components = layout.SamplesPerPixel;
            Span<int> black = stackalloc int[components];
            long half = 1L << Math.Clamp(layout.BitsStored - 1, 0, 31);
            for (int c = 0; c < components; c++)
            {
                black[c] = layout.Photometric switch
                {
                    "MONOCHROME1" => (int)Math.Min(layout.IsSigned ? half - 1 : (half * 2) - 1, int.MaxValue),
                    "MONOCHROME2" => layout.IsSigned ? (int)Math.Max(-half, int.MinValue) : 0,
                    _ when layout.Photometric.StartsWith("YBR", StringComparison.Ordinal) && c > 0 => (int)Math.Min(half, int.MaxValue),
                    _ => 0,
                };
            }

            foreach (DicomPixelRegion region in _options.PixelRegions)
            {
                if (region.Frame is int only && only != frame)
                {
                    continue;
                }

                int x0 = Math.Max(region.X, 0), y0 = Math.Max(region.Y, 0);
                int x1 = (int)Math.Min((long)region.X + region.Width, layout.Columns), y1 = (int)Math.Min((long)region.Y + region.Height, layout.Rows);
                if (x1 <= x0)
                {
                    continue;
                }

                for (int y = y0; y < y1; y++)
                {
                    Span<int> row = samples.AsSpan(((y * layout.Columns) + x0) * components, (x1 - x0) * components);
                    for (int i = 0; i < row.Length; i++)
                    {
                        row[i] = black[i % components];
                    }
                }
            }
        }

        /// <summary>Records the de-identification (PS3.15 E.1.1 and E.2): Patient Identity Removed, the method and its CID 7050 codes, and what happened to dates.</summary>
        private void Record(List<DicomElement> elements, List<(string Code, string Meaning)> codes)
        {
            Set(elements, DicomValue.Text(TemporalModified, DicomVR.CS, _options.Dates switch
            {
                DicomDateRetention.Full => "UNMODIFIED",
                DicomDateRetention.Modified => "MODIFIED",
                _ => "REMOVED",
            }));
            Set(elements, DicomValue.Text(IdentityRemoved, DicomVR.CS, "YES"));

            List<string> methods = Find(elements, Method) is { } old && !old.IsEmpty ? [.. old.GetStrings()] : [];
            methods.Add($"Basic Application Confidentiality Profile ({ProfileEdition})");
            Set(elements, Text(Method, DicomVR.LO, string.Join('\\', methods), CharacterSet(elements)));

            List<DicomDataset> items = Find(elements, MethodCodes) is { VR: DicomVR.SQ } existing ? [.. existing.Items] : [];
            foreach ((string code, string meaning) in codes)
            {
                items.Add(new DicomDataset(
                [
                    DicomValue.Text(CodeValue, DicomVR.SH, code),
                    DicomValue.Text(CodingScheme, DicomVR.SH, "DCM"),
                    DicomValue.Text(CodeMeaning, DicomVR.LO, meaning),
                ]));
            }

            Set(elements, new DicomElement(MethodCodes, DicomVR.SQ, ReadOnlyMemory<byte>.Empty, false, DicomCharacterSet.Default, -1, items));
        }

        /// <summary>Returns the elements with every text of the character set VRs in UTF-8, nested Specific Character Sets dropped.</summary>
        private static List<DicomElement> ToUtf8(List<DicomElement> elements)
        {
            List<DicomElement> output = new(elements.Count);
            foreach (DicomElement element in elements)
            {
                if (element.Tag == DicomTag.SpecificCharacterSet)
                {
                    continue;
                }

                if (element.VR == DicomVR.SQ)
                {
                    output.Add(Items(element, [.. element.Items.Select(i => new DicomDataset(ToUtf8([.. i])))]));
                }
                else if (DicomElement.UsesCharacterSet(element.VR) && element.Fragments is null && !ReferenceEquals(element.Characters, DicomCharacterSet.Utf8)
                    && (!Ascii.IsValid(element.RawValue.Span) || element.RawValue.Span.Contains((byte)0x1B))) // ISO 2022 text can be all 7-bit
                {
                    output.Add(new DicomElement(element.Tag, element.VR, Encoding.UTF8.GetBytes(element.RawText()), false, DicomCharacterSet.Utf8, -1));
                }
                else
                {
                    output.Add(element);
                }
            }

            return output;
        }

        private static DicomElement? Find(List<DicomElement> elements, DicomTag tag) => elements.Find(e => e.Tag == tag);

        private static void Set(List<DicomElement> elements, DicomElement element)
        {
            elements.RemoveAll(e => e.Tag == element.Tag);
            elements.Add(element);
        }

        private void Warn(string id, string message)
        {
            if (_warned.Add(id + message))
            {
                _warnings.Add(new EgamiDiagnostic(DiagnosticLevel.Warning, "Dicom", id, message, null, null));
            }
        }
    }
}

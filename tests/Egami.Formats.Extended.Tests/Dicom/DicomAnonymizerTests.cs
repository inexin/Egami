using System.Globalization;
using System.Text;

using Egami.Formats.Extended.Dicom;

namespace Egami.Formats.Extended.Tests.Dicom;

/// <summary>
/// DICOM de-identification (PS3.15 annex E): every row of table E.1-1 against its action, the options of E.3, sequences at
/// depth, private attributes, repeating groups, the UID map and date shift, the de-identification record, pixel regions in
/// multi-frame and compressed images, caller overrides and character sets. Files are built by hand and read back strictly.
/// </summary>
public class DicomAnonymizerTests
{
    private const string Explicit = "1.2.840.10008.1.2.1";
    private const string StudyUid = "1.2.826.0.1.3680043.2.1125.7.1";
    private const string SopUid = "1.2.826.0.1.3680043.2.1125.7.2";

    private static readonly byte[] Key = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];
    private static readonly EgamiContext Context = new EgamiContext().WithDicom();

    [Fact]
    public void AppliesEveryRowOfTheTable()
    {
        // One dataset with every public attribute of table E.1-1 that PS3.6 names, each with a value.
        List<(DicomTag Tag, DicomVR VR, string Text)> rows = [];
        DicomImageBuilder image = Image();
        int n = 0;
        foreach ((DicomTag tag, DicomDeidentificationRow row) in TableRows())
        {
            if (tag.Group is 0x0002 or 0x0004 or 0x7FE0 || tag.Value is 0x00080005 or 0x00080016 or 0x00280010 or 0x00280011)
            {
                continue;
            }

            DicomVR vr = DicomDictionary.Find(tag)!.VRs.FirstOrDefault(DicomVR.UN);
            string text = Value(vr, n++);
            rows.Add((tag, vr, text));
            Add(image, tag, vr, text);
        }

        DicomAnonymizer anonymizer = new(new DicomAnonymizerOptions { Key = Key });
        DicomFile source = DicomFile.Load(image.File(Explicit));
        DicomFile result = RoundTrip(anonymizer.Anonymize(source));
        Assert.True(rows.Count > 600);

        foreach ((DicomTag tag, DicomVR vr, string text) in rows)
        {
            DicomDeidentificationRow row = DicomDeidentification.Find(tag)!;
            DicomElement? element = result.Dataset[tag];
            DicomElement original = source.Dataset[tag]!;
            string where = $"{tag} {row.Name} ({row.Basic})";
            switch (row.Basic)
            {
                case DicomAction.Remove:
                    Assert.True(element is null, where);
                    break;
                case DicomAction.Zero:
                case DicomAction.RemoveOrZero:
                    Assert.True(element is { IsEmpty: true }, where);
                    break;
                case DicomAction.Dummy:
                case DicomAction.RemoveOrDummy:
                case DicomAction.ZeroOrDummy:
                case DicomAction.RemoveOrZeroOrDummy:
                    Assert.True(element is not null, where);
                    if (vr == DicomVR.SQ)
                    {
                        Assert.True(element!.Items.Count == 1 && element.Items[0].Count == 0, where);
                    }
                    else
                    {
                        Assert.False(element!.IsEmpty, where);
                        Assert.False(element.RawValue.Span.SequenceEqual(original.RawValue.Span), where);
                    }

                    break;
                case DicomAction.Uid:
                    Assert.Equal(anonymizer.MapUid(text), element?.GetString());
                    break;
                case DicomAction.RemoveOrZeroOrUid:
                    // The sequence stays, its items de-identified: the Patient's Name inside is emptied.
                    Assert.True(element is { VR: DicomVR.SQ, Items.Count: 1 }, where);
                    Assert.Equal("", element!.Items[0].GetString("PatientName"));
                    break;
                default:
                    Assert.Fail($"{where}: no basic action is K or C.");
                    break;
            }
        }
    }

    [Fact]
    public void ReplacesIdentityAndRecordsIt()
    {
        DicomFile source = DicomFile.Load(Image()
            .Text(0x0008, 0x0050, "SH", "ACC123")
            .Text(0x0008, 0x0080, "LO", "General Hospital")
            .Text(0x0008, 0x0081, "ST", "1 Main Street")
            .Text(0x0010, 0x0020, "LO", "PID-42")
            .Text(0x0010, 0x0030, "DA", "19700101")
            .Text(0x0018, 0x0050, "DS", "2.5")
            .Add(0x0004, 0x1130, b => b.Text(0x0004, 0x1130, "CS", "FILESET"))
            .File(Explicit));
        DicomAnonymizer anonymizer = new(new DicomAnonymizerOptions { Key = Key });

        DicomFile result = RoundTrip(anonymizer.Anonymize(source));

        DicomDataset d = result.Dataset;
        Assert.Equal("", d.GetString("PatientName"));
        Assert.Equal("", d.GetString("AccessionNumber"));
        Assert.Equal("", d.GetString("PatientBirthDate"));
        Assert.Matches("^[0-9A-F]{16}$", d.GetString("PatientID"));
        Assert.Equal("ANONYMOUS", d.GetString("InstitutionName"));
        Assert.Null(d["InstitutionAddress"]);
        Assert.Null(d[new DicomTag(0x0004, 0x1130)]);
        Assert.Equal("2.5", d.GetString("SliceThickness"));
        Assert.Equal(anonymizer.MapUid(StudyUid), d.GetString("StudyInstanceUID"));
        Assert.Equal(anonymizer.MapUid(SopUid), d.GetString("SOPInstanceUID"));
        Assert.Equal(d.GetString("SOPInstanceUID"), result.FileMetaInformation.GetString("MediaStorageSOPInstanceUID"));
        Assert.Equal("YES", d.GetString("PatientIdentityRemoved"));
        Assert.Equal("REMOVED", d.GetString("LongitudinalTemporalInformationModified"));
        Assert.StartsWith("Basic Application Confidentiality Profile (DICOM PS3.15 ", d.GetString("DeidentificationMethod"), StringComparison.Ordinal);
        Assert.Equal(["113100"], Codes(d));
        Assert.Equal("DCM", d["DeidentificationMethodCodeSequence"]!.Items[0].GetString("CodingSchemeDesignator"));
        Assert.Equal(source.Dataset[DicomTag.PixelData]!.RawValue.ToArray(), d[DicomTag.PixelData]!.RawValue.ToArray());
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void SameKeyGivesTheSameFileAndAnotherKeyAnother()
    {
        byte[] source = Image().Text(0x0010, 0x0020, "LO", "PID-42").File(Explicit);
        byte[] first = Save(new DicomAnonymizer(new DicomAnonymizerOptions { Key = Key }).Anonymize(DicomFile.Load(source)));
        byte[] second = Save(new DicomAnonymizer(new DicomAnonymizerOptions { Key = Key }).Anonymize(DicomFile.Load(source)));
        byte[] other = Save(new DicomAnonymizer().Anonymize(DicomFile.Load(source)));

        Assert.Equal(first, second);
        Assert.NotEqual(first, other);
    }

    [Fact]
    public void LinksTheFilesOfAStudy()
    {
        DicomAnonymizer anonymizer = new(new DicomAnonymizerOptions { Key = Key });
        DicomFile a = anonymizer.Anonymize(DicomFile.Load(Image(sop: "1.2.3.100").File(Explicit)));
        DicomFile b = anonymizer.Anonymize(DicomFile.Load(Image(sop: "1.2.3.101").File(Explicit)));

        Assert.Equal(a.Dataset.GetString("StudyInstanceUID"), b.Dataset.GetString("StudyInstanceUID"));
        Assert.NotEqual(a.Dataset.GetString("SOPInstanceUID"), b.Dataset.GetString("SOPInstanceUID"));
    }

    [Fact]
    public void MakesVersion8UuidUids()
    {
        DicomAnonymizer anonymizer = new(new DicomAnonymizerOptions { Key = Key });
        foreach (string uid in new[] { "1.2.3", "1.2.840.10008.5.1.4.1.1.2", SopUid, "" })
        {
            string mapped = anonymizer.MapUid(uid);
            Assert.Matches("^2\\.25\\.(0|[1-9][0-9]*)$", mapped);
            Assert.True(mapped.Length <= 64);
            byte[] bytes = System.Numerics.BigInteger.Parse(mapped[5..], CultureInfo.InvariantCulture).ToByteArray(isUnsigned: true, isBigEndian: true);
            byte[] uuid = [.. new byte[16 - bytes.Length], .. bytes];
            Assert.Equal(0x80, uuid[6] & 0xF0);
            Assert.Equal(0x80, uuid[8] & 0xC0);
        }

        Assert.Equal(anonymizer.MapUid("1.2.3"), anonymizer.MapUid("1.2.3\0"));
    }

    [Fact]
    public void RetainOptionsKeepWhatTheyName()
    {
        DicomFile source = DicomFile.Load(Image()
            .Text(0x0008, 0x0020, "DA", "20200115")
            .Text(0x0008, 0x0030, "TM", "101500")
            .Text(0x0008, 0x0080, "LO", "General Hospital")
            .Text(0x0010, 0x0040, "CS", "F")
            .Text(0x0010, 0x1010, "AS", "045Y")
            .Text(0x0018, 0x1000, "LO", "SN-1234")
            .File(Explicit));
        DicomAnonymizerOptions all = new()
        {
            Key = Key,
            RetainUids = true,
            RetainDeviceIdentity = true,
            RetainInstitutionIdentity = true,
            RetainPatientCharacteristics = true,
            Dates = DicomDateRetention.Full,
        };

        DicomDataset kept = RoundTrip(new DicomAnonymizer(all).Anonymize(source)).Dataset;
        DicomDataset basic = RoundTrip(new DicomAnonymizer(new DicomAnonymizerOptions { Key = Key }).Anonymize(source)).Dataset;

        foreach (string keyword in new[] { "StudyInstanceUID", "SOPInstanceUID", "SeriesInstanceUID", "StudyDate", "StudyTime", "InstitutionName", "PatientSex", "PatientAge", "DeviceSerialNumber" })
        {
            Assert.Equal(source.Dataset.GetString(keyword), kept.GetString(keyword));
            Assert.NotEqual(source.Dataset.GetString(keyword), basic[keyword]?.GetString());
        }

        Assert.Equal("UNMODIFIED", kept.GetString("LongitudinalTemporalInformationModified"));
        Assert.Equal(["113100", "113106", "113108", "113109", "113110", "113112"], Codes(kept));
    }

    [Fact]
    public void ModifiedDatesMoveByTheSameDaysForAPatient()
    {
        DicomAnonymizer anonymizer = new(new DicomAnonymizerOptions { Key = Key, Dates = DicomDateRetention.Modified });
        DicomDataset a = anonymizer.Anonymize(DicomFile.Load(Dated("PID-1", "20200115", "20200115093000.5+0100").File(Explicit))).Dataset;
        DicomDataset b = anonymizer.Anonymize(DicomFile.Load(Dated("PID-1", "20200301", "20200301-20200302").File(Explicit))).Dataset;

        int days = Days("20200115", a.GetString("StudyDate")!);
        Assert.InRange(days, -3650, -1);
        Assert.Equal(days, Days("20200301", b.GetString("StudyDate")!));
        Assert.Equal("101500", a.GetString("StudyTime"));
        Assert.EndsWith("093000.5+0100", a.GetString("AcquisitionDateTime"), StringComparison.Ordinal);
        Assert.Equal(days, Days("20200115", a.GetString("AcquisitionDateTime")![..8]));
        string[] range = b.GetString("AcquisitionDateTime")!.Split('-');
        Assert.Equal(days, Days("20200301", range[0]));
        Assert.Equal(days, Days("20200302", range[1]));
        Assert.Equal("MODIFIED", a.GetString("LongitudinalTemporalInformationModified"));
        Assert.Contains("113107", Codes(a));

        // Another patient almost surely moves by other days; a date that is not a full date gets the basic action and a warning.
        int others = Enumerable.Range(0, 8).Count(i => Days("20200115", anonymizer.Anonymize(DicomFile.Load(Dated($"P{i}", "20200115", "2020").File(Explicit))).Dataset.GetString("StudyDate")!) != days);
        Assert.True(others >= 7);
        DicomFile partial = anonymizer.Anonymize(DicomFile.Load(Dated("PID-1", "20200115", "2020").File(Explicit)));
        Assert.Equal("19000101000000", partial.Dataset.GetString("AcquisitionDateTime")); // X/Z/D: a dummy for a value
        Assert.Contains(partial.Warnings, w => w.Id == "Dicom.BadDate");
    }

    [Fact]
    public void CleanOptionsAskTheCleaner()
    {
        List<DicomCleanRequest> asked = [];
        DicomFile source = DicomFile.Load(Image()
            .Text(0x0008, 0x1030, "LO", "CT chest - Dr. Smith")
            .Text(0x0018, 0x1030, "LO", "Protocol for Jane")
            .Text(0x0038, 0x0500, "LO", "Anxious")
            .Add(0x0040, 0xA730, b => b.Sequence(0x0040, 0xA730, true, true, i => i.Text(0x0040, 0xA123, "PN", "Doe^John").Text(0x0040, 0xA160, "UT", "Seen by Dr. Smith")))
            .File(Explicit));
        DicomAnonymizerOptions options = new()
        {
            Key = Key,
            CleanDescriptors = true,
            CleanStructuredContent = true,
            RetainPatientCharacteristics = true,
            Cleaner = request =>
            {
                asked.Add(request);
                return request.Element.Tag.Value switch
                {
                    0x00081030 => DicomCleanResult.Replace("CT chest"),
                    0x0040A730 => DicomCleanResult.Keep,
                    0x00380500 => DicomCleanResult.Replace("Æ ø"),
                    _ => DicomCleanResult.Basic,
                };
            },
        };

        DicomFile result = RoundTrip(new DicomAnonymizer(options).Anonymize(source));

        Assert.Equal("CT chest", result.Dataset.GetString("StudyDescription"));
        Assert.Equal("ANONYMOUS", result.Dataset.GetString("ProtocolName"));
        Assert.Equal("Æ ø", result.Dataset.GetString("PatientState"));
        Assert.Equal("ISO_IR 192", result.Dataset.GetString("SpecificCharacterSet"));
        DicomDataset content = Assert.Single(result.Dataset["ContentSequence"]!.Items);
        Assert.Equal("ANONYMOUS", content.GetString("PersonName"));
        Assert.Equal(DicomCleanOption.PatientCharacteristics, asked.Single(r => r.Element.Tag.Value == 0x00380500).Option);
        Assert.Equal(DicomCleanOption.StructuredContent, asked.Single(r => r.Element.Tag.Value == 0x0040A730).Option);
        Assert.Equal(DicomCleanOption.Descriptors, asked.Single(r => r.Element.Tag.Value == 0x00081030).Option);
        Assert.Equal(["113100", "113104", "113105", "113108"], Codes(result.Dataset));
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void CleanWithoutCleanerTakesTheBasicActionAndWarns()
    {
        DicomFile source = DicomFile.Load(Image()
            .Text(0x0008, 0x1030, "LO", "CT chest - Dr. Smith")
            .Add(0x6000, 0x3000, b => b.Bytes(0x6000, 0x3000, "OW", new byte[8]))
            .Add(0x0040, 0xA730, b => b.Sequence(0x0040, 0xA730, true, true, i => i.Text(0x0040, 0xA160, "UT", "Seen by Dr. Smith")))
            .File(Explicit));
        DicomAnonymizerOptions options = new() { Key = Key, CleanDescriptors = true, CleanGraphics = true, CleanStructuredContent = true };

        DicomFile result = new DicomAnonymizer(options).Anonymize(source);

        Assert.Null(result.Dataset["StudyDescription"]);
        Assert.Null(result.Dataset[new DicomTag(0x6000, 0x3000)]);
        Assert.Empty(Assert.Single(result.Dataset["ContentSequence"]!.Items));
        Assert.Equal(3, result.Warnings.Count(w => w.Id == "Dicom.NoCleaner"));
        Assert.DoesNotContain(result.Warnings, w => w.Message.Contains("Smith", StringComparison.Ordinal));
    }

    [Fact]
    public void CleanGraphicsKeepsOverlaysTheCleanerKeeps()
    {
        DicomFile source = DicomFile.Load(Image()
            .Add(0x6002, 0x3000, b => b.Bytes(0x6002, 0x3000, "OW", [1, 2, 3, 4]))
            .Add(0x6002, 0x4000, b => b.Text(0x6002, 0x4000, "LT", "overlay"))
            .Add(0x6002, 0x0010, b => b.UInt16(0x6002, 0x0010, "US", 2))
            .Add(0x5004, 0x3000, b => b.Bytes(0x5004, 0x3000, "OW", [9, 9]))
            .File(Explicit));

        DicomDataset basic = new DicomAnonymizer(new DicomAnonymizerOptions { Key = Key }).Anonymize(source).Dataset;
        DicomDataset clean = new DicomAnonymizer(new DicomAnonymizerOptions { Key = Key, CleanGraphics = true, Cleaner = _ => DicomCleanResult.Keep }).Anonymize(source).Dataset;

        Assert.Null(basic[new DicomTag(0x6002, 0x3000)]);
        Assert.Null(basic[new DicomTag(0x6002, 0x4000)]);
        Assert.Null(basic[new DicomTag(0x5004, 0x3000)]);
        Assert.NotNull(basic[new DicomTag(0x6002, 0x0010)]);
        Assert.Equal([1, 2, 3, 4], clean[new DicomTag(0x6002, 0x3000)]!.RawValue.ToArray());
        Assert.NotNull(clean[new DicomTag(0x5004, 0x3000)]);
        Assert.Contains("113103", Codes(clean));
    }

    [Fact]
    public void AppliesTheProfileInsideSequencesAtAnyDepth()
    {
        DicomTag outer = DicomTag.FromKeyword("RadiopharmaceuticalInformationSequence");
        DicomTag inner = DicomTag.FromKeyword("RadionuclideCodeSequence");
        Assert.Null(DicomDeidentification.Find(outer));
        Assert.Null(DicomDeidentification.Find(inner));
        DicomFile source = DicomFile.Load(Image()
            .Add(outer.Group, outer.Element, b => b.Sequence(outer.Group, outer.Element, true, false,
                i => i.Text(0x0008, 0x1155, "UI", SopUid)
                    .Sequence(inner.Group, inner.Element, false, true, j => j.Text(0x0008, 0x0100, "SH", "C-111A1").Text(0x0010, 0x0010, "PN", "Doe^Jane")
                        .Sequence(0x0040, 0xA730, true, true, k => k.Text(0x0040, 0xA123, "PN", "Doe^John")))
                    .Text(0x0009, 0x0010, "LO", "ACME")
                    .Text(0x0009, 0x1001, "LO", "secret")))
            .File(Explicit));
        DicomAnonymizer anonymizer = new(new DicomAnonymizerOptions { Key = Key });

        DicomFile result = RoundTrip(anonymizer.Anonymize(source));

        DicomDataset item = Assert.Single(result.Dataset[outer]!.Items);
        Assert.Equal(anonymizer.MapUid(SopUid), item.GetString("ReferencedSOPInstanceUID"));
        Assert.DoesNotContain(item, e => e.Tag.IsPrivate);
        DicomDataset code = Assert.Single(item[inner]!.Items);
        Assert.Equal("C-111A1", code.GetString("CodeValue"));
        Assert.Equal("", code.GetString("PatientName"));
        Assert.Empty(Assert.Single(code["ContentSequence"]!.Items));
    }

    [Fact]
    public void RetainSafePrivateKeepsOnlyListedAttributes()
    {
        DicomFile source = DicomFile.Load(Image()
            .Text(0x0009, 0x0010, "LO", "ACME 1.0")
            .Text(0x0009, 0x1001, "LO", "Doe^Jane")
            .Text(0x7053, 0x0010, "LO", "Philips PET Private Group")
            .Text(0x7053, 0x1000, "DS", "0.00123")
            .Text(0x7053, 0x1009, "DS", "4.5")
            .Text(0x7053, 0x1050, "LO", "unknown")
            .Text(0x7053, 0x0011, "LO", "Someone Else")
            .Text(0x7053, 0x1100, "DS", "1")
            .File(Explicit));

        DicomDataset safe = RoundTrip(new DicomAnonymizer(new DicomAnonymizerOptions { Key = Key, RetainSafePrivate = true }).Anonymize(source)).Dataset;
        DicomDataset basic = RoundTrip(new DicomAnonymizer(new DicomAnonymizerOptions { Key = Key }).Anonymize(source)).Dataset;

        Assert.Equal(
            [new DicomTag(0x7053, 0x0010), new DicomTag(0x7053, 0x1000), new DicomTag(0x7053, 0x1009)],
            safe.Where(e => e.Tag.IsPrivate).Select(e => e.Tag));
        Assert.Equal("0.00123", safe[new DicomTag(0x7053, 0x1000)]!.GetString());
        Assert.DoesNotContain(basic, e => e.Tag.IsPrivate);
        Assert.Contains("113111", Codes(safe));
    }

    [Fact]
    public void BlacksOutRegionsInEveryFrameOrOne()
    {
        const int Width = 16, Height = 12;
        int[][] frames = [.. Enumerable.Range(0, 3).Select(f => Enumerable.Range(0, Width * Height).Select(i => 1000 + i + (f * 7)).ToArray())];
        DicomImageBuilder image = Image(Width, Height, frames, "MONOCHROME2").Text(0x0028, 0x0301, "CS", "YES");
        DicomAnonymizerOptions options = new()
        {
            Key = Key,
            PixelRegions = [new DicomPixelRegion(0, 0, 4, 2), new DicomPixelRegion(10, 8, 100, 100, 1)],
        };

        DicomFile result = RoundTrip(new DicomAnonymizer(options).Anonymize(DicomFile.Load(image.File(Explicit))));

        for (int f = 0; f < 3; f++)
        {
            int[] samples = Samples(result, f);
            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    bool black = (x < 4 && y < 2) || (f == 1 && x >= 10 && y >= 8);
                    Assert.Equal(black ? 0 : frames[f][(y * Width) + x], samples[(y * Width) + x]);
                }
            }
        }

        Assert.Equal("NO", result.Dataset.GetString("BurnedInAnnotation"));
        Assert.Contains("113101", Codes(result.Dataset));
        Assert.Empty(result.Warnings);
    }

    [Theory]
    [InlineData("MONOCHROME1", false, 4095)]
    [InlineData("MONOCHROME2", true, -2048)]
    public void BlackFollowsThePhotometricInterpretation(string photometric, bool isSigned, int black)
    {
        int[] values = [.. Enumerable.Range(0, 64).Select(i => isSigned ? i - 30 : i * 9)];
        DicomImageBuilder image = new DicomImageBuilder(8, 8, 16, 12, 11, isSigned, photometric: photometric)
            .Text(0x0008, 0x0016, "UI", "1.2.840.10008.5.1.4.1.1.7")
            .Text(0x0008, 0x0018, "UI", SopUid)
            .Native16([.. values.Select(v => (ushort)(v & 0xFFF))]);
        DicomAnonymizerOptions options = new() { Key = Key, PixelRegions = [new DicomPixelRegion(0, 0, 1, 1)] };

        int[] samples = Samples(RoundTrip(new DicomAnonymizer(options).Anonymize(DicomFile.Load(image.File(Explicit)))), 0);

        Assert.Equal(black, samples[0]);
        Assert.Equal(values[1..], samples[1..]);
    }

    [Theory]
    [InlineData("1.2.840.10008.1.2.4.80", "1.2.840.10008.1.2.4.80")]
    [InlineData("1.2.840.10008.1.2.5", "1.2.840.10008.1.2.5")]
    [InlineData("1.2.840.10008.1.2.4.50", Explicit)]
    [InlineData("1.2.840.10008.1.2", "1.2.840.10008.1.2")]
    public void CleansCompressedPixelsLosslessly(string from, string to)
    {
        int[] gray = [.. Enumerable.Range(0, 32 * 16).Select(i => (i * 5) % 250)];
        DicomFile native = DicomFile.Load(Image(32, 16, [gray], "MONOCHROME2", bits: 8).File(Explicit));
        using MemoryStream coded = new();
        native.Save(coded, new DicomWriterOptions { TransferSyntax = DicomTransferSyntax.FromUid(from), Quality = 100 });
        DicomFile source = DicomFile.Load(coded.ToArray());
        int[] before = Samples(source, 0);
        DicomAnonymizerOptions options = new() { Key = Key, PixelRegions = [new DicomPixelRegion(2, 3, 5, 4)] };

        DicomFile result = RoundTrip(new DicomAnonymizer(options).Anonymize(source));

        Assert.Equal(to, result.TransferSyntax.Uid);
        int[] after = Samples(result, 0);
        for (int i = 0; i < after.Length; i++)
        {
            int x = i % 32, y = i / 32;
            Assert.Equal(x is >= 2 and < 7 && y is >= 3 and < 7 ? 0 : before[i], after[i]);
        }
    }

    [Fact]
    public void WarnsOfBurnedInTextWithoutRegions()
    {
        DicomAnonymizer anonymizer = new(new DicomAnonymizerOptions { Key = Key });
        Assert.Contains(anonymizer.Anonymize(DicomFile.Load(Image().Text(0x0008, 0x0060, "CS", "US").File(Explicit))).Warnings, w => w.Id == "Dicom.BurnedInAnnotation");
        Assert.Contains(anonymizer.Anonymize(DicomFile.Load(Image().Text(0x0028, 0x0301, "CS", "YES").File(Explicit))).Warnings, w => w.Id == "Dicom.BurnedInAnnotation");
        Assert.Empty(anonymizer.Anonymize(DicomFile.Load(Image().Text(0x0008, 0x0060, "CS", "US").Text(0x0028, 0x0301, "CS", "NO").File(Explicit))).Warnings);
        Assert.Empty(anonymizer.Anonymize(DicomFile.Load(Image().Text(0x0008, 0x0060, "CS", "CT").File(Explicit))).Warnings);
    }

    [Fact]
    public void RegionsNeedAFrameThatExists()
    {
        DicomAnonymizer anonymizer = new(new DicomAnonymizerOptions { Key = Key, PixelRegions = [new DicomPixelRegion(0, 0, 1, 1, 5)] });
        Assert.Throws<ArgumentOutOfRangeException>(() => anonymizer.Anonymize(DicomFile.Load(Image().File(Explicit))));
    }

    [Fact]
    public void CallerOverridesSetAndKeep()
    {
        DicomFile source = DicomFile.Load(Image()
            .Text(0x0008, 0x1030, "LO", "Knee MRI")
            .Text(0x0010, 0x0020, "LO", "PID-42")
            .File(Explicit));
        DicomAnonymizerOptions options = new()
        {
            Key = Key,
            Attributes = new Dictionary<string, string> { ["PatientID"] = "TRIAL-007", ["PatientName"] = "Subject^007", ["ClinicalTrialSubjectID"] = "007" },
            Keep = ["StudyDescription"],
        };

        DicomDataset d = RoundTrip(new DicomAnonymizer(options).Anonymize(source)).Dataset;

        Assert.Equal("TRIAL-007", d.GetString("PatientID"));
        Assert.Equal("Subject^007", d.GetString("PatientName"));
        Assert.Equal("007", d.GetString("ClinicalTrialSubjectID"));
        Assert.Equal("Knee MRI", d.GetString("StudyDescription"));
    }

    [Theory]
    [InlineData("PatientIdentityRemoved")]
    [InlineData("Rows")]
    [InlineData("TransferSyntaxUID")]
    [InlineData("NoSuchKeyword")]
    public void RejectsAttributesItSetsItself(string keyword)
    {
        Assert.Throws<ArgumentException>(() => new DicomAnonymizer(new DicomAnonymizerOptions { Attributes = new Dictionary<string, string> { [keyword] = "x" } }));
    }

    [Fact]
    public void RejectsShortKeysAndEmptyRegions()
    {
        Assert.Throws<ArgumentException>(() => new DicomAnonymizer(new DicomAnonymizerOptions { Key = new byte[15] }));
        Assert.Throws<ArgumentException>(() => new DicomAnonymizer(new DicomAnonymizerOptions { PixelRegions = [new DicomPixelRegion(0, 0, 0, 5)] }));
        Assert.Throws<ArgumentException>(() => new DicomAnonymizer(new DicomAnonymizerOptions { Keep = ["NoSuchKeyword"] }));
    }

    [Fact]
    public void ConvertsTheDatasetToUtf8ForTextItsCharacterSetLacks()
    {
        byte[] latin = Encoding.Latin1.GetBytes("Søren");
        DicomFile source = DicomFile.Load(Image()
            .Text(0x0008, 0x0005, "CS", "ISO_IR 100")
            .Add(0x0008, 0x1030, b => b.Raw(0x0008, 0x1030, "LO", latin))
            .File(Explicit));
        DicomAnonymizerOptions options = new()
        {
            Key = Key,
            Keep = ["StudyDescription"],
            Attributes = new Dictionary<string, string> { ["PatientName"] = "Ωmega" },
        };

        DicomDataset d = RoundTrip(new DicomAnonymizer(options).Anonymize(source)).Dataset;

        Assert.Equal("ISO_IR 192", d.GetString("SpecificCharacterSet"));
        Assert.Equal("Ωmega", d.GetString("PatientName"));
        Assert.Equal("Søren", d.GetString("StudyDescription"));

        // Text the character set holds stays in it.
        DicomDataset latinKept = RoundTrip(new DicomAnonymizer(new DicomAnonymizerOptions { Key = Key, Attributes = new Dictionary<string, string> { ["PatientName"] = "Åse" } }).Anonymize(source)).Dataset;
        Assert.Equal("ISO_IR 100", latinKept.GetString("SpecificCharacterSet"));
        Assert.Equal("Åse", latinKept.GetString("PatientName"));
    }

    [Fact]
    public void AddsToAnEarlierRecord()
    {
        DicomFile source = DicomFile.Load(Image()
            .Text(0x0012, 0x0063, "LO", "Earlier tool")
            .Add(0x0012, 0x0064, b => b.Sequence(0x0012, 0x0064, true, true, i => i.Text(0x0008, 0x0100, "SH", "113100").Text(0x0008, 0x0102, "SH", "DCM").Text(0x0008, 0x0104, "LO", "Basic Application Confidentiality Profile")))
            .File(Explicit));

        DicomDataset d = RoundTrip(new DicomAnonymizer(new DicomAnonymizerOptions { Key = Key }).Anonymize(source)).Dataset;

        Assert.Equal("Earlier tool", d["DeidentificationMethod"]!.GetStrings()[0]);
        Assert.Equal(2, d["DeidentificationMethod"]!.GetStrings().Length);
        Assert.Equal(["113100", "113100"], Codes(d));
    }

    [Fact]
    public void AnonymizesBigEndianAndImplicitFiles()
    {
        foreach (string syntax in new[] { "1.2.840.10008.1.2.2", "1.2.840.10008.1.2" })
        {
            DicomFile source = DicomFile.Load(Image().Text(0x0010, 0x0020, "LO", "PID-42").File(syntax));
            DicomFile result = RoundTrip(new DicomAnonymizer(new DicomAnonymizerOptions { Key = Key }).Anonymize(source));
            Assert.Equal("", result.Dataset.GetString("PatientName"));
            Assert.Equal(Samples(source, 0), Samples(result, 0));
        }
    }

    [Fact]
    public void ReadsValuesWrittenAsUnknownByTheirDictionaryVR()
    {
        DicomFile source = DicomFile.Load(Image()
            .Add(0x0010, 0x0020, b => b.Bytes(0x0010, 0x0020, "UN", Encoding.ASCII.GetBytes("PID-42")))
            .Add(0x0020, 0x000D, b => b.Bytes(0x0020, 0x000D, "UN", [.. Encoding.ASCII.GetBytes(StudyUid), 0]))
            .Add(0x0008, 0x0020, b => b.Bytes(0x0008, 0x0020, "UN", Encoding.ASCII.GetBytes("20200115")))
            .File(Explicit));
        DicomAnonymizer anonymizer = new(new DicomAnonymizerOptions { Key = Key, Dates = DicomDateRetention.Modified });

        DicomDataset d = RoundTrip(anonymizer.Anonymize(source)).Dataset;

        Assert.Matches("^[0-9A-F]{16}$", d.GetString("PatientID"));
        Assert.Equal(anonymizer.MapUid(StudyUid), d.GetString("StudyInstanceUID"));
        Assert.Equal(DicomVR.DA, d["StudyDate"]!.VR);
        Assert.InRange(Days("20200115", d.GetString("StudyDate")!), -3650, -1);
    }

    [Fact]
    public void ReachesIntoSequencesWrittenAsUnknown()
    {
        // Referenced RT Plan Sequence written as UN of defined length, as a writer that does not know it writes it: one item in
        // implicit VR little endian holding a Referenced SOP Instance UID.
        byte[] uid = [.. Encoding.ASCII.GetBytes(StudyUid), 0];
        byte[] inner = [0x08, 0x00, 0x55, 0x11, .. BitConverter.GetBytes(uid.Length), .. uid];
        byte[] item = [0xFE, 0xFF, 0x00, 0xE0, .. BitConverter.GetBytes(inner.Length), .. inner];
        DicomFile source = DicomFile.Load(Image().Add(0x300C, 0x0002, b => b.Bytes(0x300C, 0x0002, "UN", item)).File(Explicit));
        Assert.Equal(DicomVR.SQ, source.Dataset["ReferencedRTPlanSequence"]!.VR);
        DicomAnonymizer anonymizer = new(new DicomAnonymizerOptions { Key = Key });

        DicomDataset d = RoundTrip(anonymizer.Anonymize(source)).Dataset;

        DicomDataset reference = Assert.Single(d["ReferencedRTPlanSequence"]!.Items);
        Assert.Equal(anonymizer.MapUid(StudyUid), reference.GetString("ReferencedSOPInstanceUID"));
    }

    private static IEnumerable<(DicomTag Tag, DicomDeidentificationRow Row)> TableRows()
    {
        using Stream stream = typeof(DicomAnonymizer).Assembly.GetManifestResourceStream("Egami.Formats.Extended.Dicom.DicomDeidentification.txt")!;
        using StreamReader reader = new(stream);
        while (reader.ReadLine() is string line)
        {
            string[] f = line.Split('\t');
            if (f[0] != "E" || f[1].Contains('x', StringComparison.Ordinal) || f[1] == "private")
            {
                continue;
            }

            DicomTag tag = new(ushort.Parse(f[1][..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture), ushort.Parse(f[1][4..], NumberStyles.HexNumber, CultureInfo.InvariantCulture));
            if (DicomDictionary.Find(tag) is { VRs.Length: > 0 })
            {
                yield return (tag, DicomDeidentification.Find(tag)!);
            }
        }
    }

    private static string Value(DicomVR vr, int n) => vr switch
    {
        DicomVR.DA => "20200115",
        DicomVR.TM => "101010",
        DicomVR.DT => "20200115101010",
        DicomVR.AS => "045Y",
        DicomVR.DS => "1.5",
        DicomVR.IS => "7",
        DicomVR.UI => "1.2.3.4." + n.ToString(CultureInfo.InvariantCulture),
        DicomVR.CS or DicomVR.AE => "VALUE",
        DicomVR.PN => "Doe^John",
        DicomVR.UR => "http://example.com/a",
        _ => "Value " + n.ToString(CultureInfo.InvariantCulture),
    };

    private static void Add(DicomImageBuilder image, DicomTag tag, DicomVR vr, string text)
    {
        string code = vr.ToString();
        switch (vr)
        {
            case DicomVR.SQ:
                image.Add(tag.Group, tag.Element, b => b.Sequence(tag.Group, tag.Element, true, true, i => i.Text(0x0010, 0x0010, "PN", "Doe^Jane")));
                break;
            case DicomVR.US or DicomVR.SS:
                image.Add(tag.Group, tag.Element, b => b.UInt16(tag.Group, tag.Element, code, 7));
                break;
            case DicomVR.UL or DicomVR.SL or DicomVR.FL or DicomVR.AT or DicomVR.OL or DicomVR.OF:
                image.Add(tag.Group, tag.Element, b => b.UInt32(tag.Group, tag.Element, code, 7));
                break;
            case DicomVR.FD or DicomVR.OD or DicomVR.SV or DicomVR.UV or DicomVR.OV:
                image.Add(tag.Group, tag.Element, b => b.Bytes(tag.Group, tag.Element, code, [7, 0, 0, 0, 0, 0, 0, 0]));
                break;
            case DicomVR.OB or DicomVR.OW or DicomVR.UN:
                image.Add(tag.Group, tag.Element, b => b.Bytes(tag.Group, tag.Element, code, [7, 7]));
                break;
            default:
                image.Add(tag.Group, tag.Element, b => b.Text(tag.Group, tag.Element, code, text));
                break;
        }
    }

    private static DicomImageBuilder Image(string sop = SopUid) => Image(4, 2, [[1, 2, 3, 4, 5, 6, 7, 8]], "MONOCHROME2", sop: sop);

    private static DicomImageBuilder Image(int width, int height, int[][] frames, string photometric, int bits = 16, string sop = SopUid)
    {
        DicomImageBuilder image = new DicomImageBuilder(height, width, bits, photometric: photometric, frames: frames.Length)
            .Text(0x0008, 0x0016, "UI", "1.2.840.10008.5.1.4.1.1.7")
            .Text(0x0008, 0x0018, "UI", sop)
            .Text(0x0010, 0x0010, "PN", "Doe^Jane")
            .Text(0x0020, 0x000D, "UI", StudyUid)
            .Text(0x0020, 0x000E, "UI", StudyUid + ".1");
        return bits == 8
            ? image.Native([.. frames.SelectMany(f => f).Select(v => (byte)v)], "OB")
            : image.Native16([.. frames.SelectMany(f => f).Select(v => (ushort)v)]);
    }

    private static DicomImageBuilder Dated(string patient, string date, string dateTime)
    {
        return Image()
            .Text(0x0008, 0x0020, "DA", date)
            .Text(0x0008, 0x0030, "TM", "101500")
            .Text(0x0008, 0x002A, "DT", dateTime)
            .Text(0x0010, 0x0020, "LO", patient);
    }

    private static int Days(string from, string to)
    {
        return DateOnly.ParseExact(to, "yyyyMMdd", CultureInfo.InvariantCulture).DayNumber - DateOnly.ParseExact(from, "yyyyMMdd", CultureInfo.InvariantCulture).DayNumber;
    }

    private static string[] Codes(DicomDataset dataset) => [.. dataset["DeidentificationMethodCodeSequence"]!.Items.Select(i => i.GetString("CodeValue")!)];

    private static byte[] Save(DicomFile file)
    {
        using MemoryStream output = new();
        file.Save(output, new DicomWriterOptions { TransferSyntax = file.TransferSyntax.IsBigEndian ? DicomTransferSyntax.ExplicitVRLittleEndian : file.TransferSyntax });
        return output.ToArray();
    }

    /// <summary>Saves a file and reads it back strictly, so every element written is checked by the reader.</summary>
    private static DicomFile RoundTrip(DicomFile file)
    {
        DicomFile read = DicomFile.Load(Save(file), null, new ReaderOptions { Recovery = RecoveryMode.Strict });
        Assert.Empty(read.Warnings);
        return new DicomFile(read.FileMetaInformation, read.Dataset, read.TransferSyntax, file.Warnings);
    }

    private static int[] Samples(DicomFile file, int frame)
    {
        using EgamiInput input = new(Stream.Null, Context, default);
        DicomPixelDecoder decoder = new(DicomImageInfo.Read(file), input, new ReaderOptions { Recovery = RecoveryMode.Strict }, (name, message) => Assert.Fail($"{name}: {message}"));
        return decoder.Decode(frame).Samples;
    }
}

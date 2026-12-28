using Egami.Formats.Extended;
using Egami.Formats.Extended.Dicom;

namespace Egami.Cli.Tests;

/// <summary>
/// <c>egami dicom anonymize</c> (DICOM anonymization design, Q5): the library's anonymizer over files and folders, with the
/// profile options as flags and the key from a file.
/// </summary>
#pragma warning disable EGAMIX001 // DICOM is in preview.
public sealed class DicomCommandTests : IDisposable
{
    private const string Png = "pngsuite/basn6a08.png";

    private readonly Tool _tool = new();

    public void Dispose() => _tool.Dispose();

    [Fact]
    public void AnonymizesAFolderTreeAsTheLibraryDoes()
    {
        string scan = Scan("scans/a/IM1");
        Directory.CreateDirectory(_tool.PathOf("scans/b"));
        File.Copy(_tool.PathOf(scan), _tool.PathOf("scans/b/IM1"));
        File.WriteAllText(_tool.PathOf("scans/b/notes.txt"), "not DICOM");
        File.WriteAllBytes(_tool.PathOf("study.key"), [.. Enumerable.Range(0, 32).Select(i => (byte)(i * 7))]);

        ToolRun run = _tool.Run("dicom", "anonymize", "scans", "-r", "-o", "out/{dir}/{name}.dcm", "--key", "study.key");
        Assert.True(run.Code == 0, run.Error);

        DicomAnonymizer library = new(new DicomAnonymizerOptions { Key = File.ReadAllBytes(_tool.PathOf("study.key")) });
        byte[] expected = Save(library.Anonymize(DicomFile.Load(_tool.PathOf(scan))));
        Assert.Equal(expected, File.ReadAllBytes(_tool.PathOf("out/a/IM1.dcm")));
        Assert.Equal(expected, File.ReadAllBytes(_tool.PathOf("out/b/IM1.dcm")));
        Assert.False(File.Exists(_tool.PathOf("out/b/notes.dcm")));
        Assert.Equal("YES", DicomFile.Load(_tool.PathOf("out/a/IM1.dcm")).Dataset.GetString("PatientIdentityRemoved"));
    }

    [Fact]
    public void ASavedKeyGivesTheSameResultAgain()
    {
        string scan = Scan("scan.dcm");
        ToolRun first = _tool.Run("dicom", "anonymize", scan, "-o", "first.dcm", "--save-key", "keys/new.key", "--dates", "modified");
        Assert.True(first.Code == 0, first.Error);
        Assert.Equal(32, new FileInfo(_tool.PathOf("keys/new.key")).Length);

        ToolRun second = _tool.Run("dicom", "anonymize", scan, "-o", "second.dcm", "--key", "keys/new.key", "--dates", "modified");
        Assert.True(second.Code == 0, second.Error);
        Assert.Equal(File.ReadAllBytes(_tool.PathOf("first.dcm")), File.ReadAllBytes(_tool.PathOf("second.dcm")));

        // Without a key every run draws a new one, so the UIDs differ.
        Assert.Equal(0, _tool.Run("dicom", "anonymize", scan, "-o", "third.dcm").Code);
        Assert.NotEqual(Uid("first.dcm"), Uid("third.dcm"));
    }

    [Fact]
    public void FlagsSetTheOptions()
    {
        string scan = Scan("scan.dcm");
        DicomDataset source = DicomFile.Load(_tool.PathOf(scan)).Dataset;
        ToolRun run = _tool.Run(
            "dicom", "anonymize", scan, "-o", "out.dcm", "--retain", "uids,patient-characteristics", "--dates", "full",
            "--set", "PatientID=TRIAL-007", "--set", "PatientName=Subject^7", "--keep", "StudyDescription", "--region", "0,0,8,4", "--region", "2,2,2,2@0");
        Assert.True(run.Code == 0, run.Error);

        DicomDataset result = DicomFile.Load(_tool.PathOf("out.dcm")).Dataset;
        Assert.Equal("TRIAL-007", result.GetString("PatientID"));
        Assert.Equal("Subject^7", result.GetString("PatientName"));
        Assert.Equal(source.GetString("SOPInstanceUID"), result.GetString("SOPInstanceUID"));
        Assert.Equal(source.GetString("StudyDate"), result.GetString("StudyDate"));
        Assert.Equal("NO", result.GetString("BurnedInAnnotation"));
        using Raster<Pixels.Rgb8> pixels = Raster.Load<Pixels.Rgb8>(_tool.PathOf("out.dcm"), EgamiContext.Default.WithDicom());
        Assert.Equal(default, pixels.Row(1)[3]);
    }

    [Theory]
    [InlineData("fuzz/dicom-seeds/encapsulated.dcm")]
    [InlineData("fuzz/dicom-seeds/bigendian.dcm")]
    [InlineData("fuzz/dicom-seeds/implicit.dcm")]
    public void KeepsPixelDataAsItIs(string seed)
    {
        string scan = _tool.Copy(seed, "in.dcm");
        DicomFile source = DicomFile.Load(_tool.PathOf(scan));
        ToolRun run = _tool.Run("dicom", "anonymize", scan, "-o", "out.dcm");
        Assert.True(run.Code == 0, run.Error);

        DicomFile result = DicomFile.Load(_tool.PathOf("out.dcm"));
        Assert.Equal(source.TransferSyntax.IsBigEndian ? DicomTransferSyntax.ExplicitVRLittleEndian.Uid : source.TransferSyntax.Uid, result.TransferSyntax.Uid);
        if (source.Dataset["PixelData"] is { Fragments: { } fragments })
        {
            Assert.Equal(
                fragments.Fragments.SelectMany(f => f.ToArray()),
                result.Dataset["PixelData"]!.Fragments!.Fragments.SelectMany(f => f.ToArray()));
        }
    }

    [Fact]
    public void WritesStandardOutputFromStandardInput()
    {
        string scan = Scan("scan.dcm");
        ToolRun run = _tool.Run(["dicom", "anonymize", "-", "-o", "-"], File.ReadAllBytes(_tool.PathOf(scan)));
        Assert.True(run.Code == 0, run.Error);
        Assert.Equal("YES", DicomFile.Load(run.Bytes).Dataset.GetString("PatientIdentityRemoved"));
    }

    [Fact]
    public void WarnsOfBurnedInTextLeftAlone()
    {
        string scan = Scan("scan.dcm");
        ToolRun run = _tool.Run("dicom", "anonymize", scan, "-o", "out.dcm");
        Assert.True(run.Code == 0, run.Error);
        Assert.Contains("burned", run.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("--retain", "everything")]
    [InlineData("--dates", "later")]
    [InlineData("--region", "1,2,3")]
    [InlineData("--region", "0,0,4,4@x")]
    [InlineData("--set", "NoSuchKeyword=1")]
    [InlineData("--set", "PatientID")]
    [InlineData("--keep", "NoSuchKeyword")]
    [InlineData("--set", "PixelData=0")]
    [InlineData("--key", "missing.key")]
    public void RejectsBadOptionsBeforeWriting(string option, string value)
    {
        string scan = Scan("scan.dcm");
        ToolRun run = _tool.Run("dicom", "anonymize", scan, "-o", "out.dcm", option, value);
        Assert.Equal(2, run.Code);
        Assert.False(File.Exists(_tool.PathOf("out.dcm")));
    }

    [Fact]
    public void RefusesOutputsThatClash()
    {
        string scan = Scan("a/IM1");
        Directory.CreateDirectory(_tool.PathOf("b"));
        File.Copy(_tool.PathOf(scan), _tool.PathOf(Path.Combine("b", "IM1")));
        Assert.Equal(2, _tool.Run("dicom", "anonymize", "a/IM1", "b/IM1", "-o", "out/").Code);
        Assert.Equal(2, _tool.Run("dicom", "anonymize", "a/IM1", "b/IM1", "-o", "one.dcm").Code);
        Assert.Equal(2, _tool.Run("dicom", "anonymize", "a/IM1").Code);
        Assert.Equal(2, _tool.Run("dicom", "anonymize", "a/IM1", "-o", "a/IM1").Code);
        Assert.Equal(2, _tool.Run("dicom", "anonymize", "a/IM1", "-o", "x.dcm", "--key", "k", "--save-key", "k2").Code);
        Assert.Equal(0, _tool.Run("dicom", "anonymize", "a/IM1", "--in-place").Code);
        Assert.Equal("YES", DicomFile.Load(_tool.PathOf("a/IM1")).Dataset.GetString("PatientIdentityRemoved"));
    }

    [Fact]
    public void ReportsAFileThatIsNotDicom()
    {
        string png = _tool.Copy(Png);
        ToolRun run = _tool.Run("dicom", "anonymize", png, "-o", "out.dcm");
        Assert.Equal(1, run.Code);
    }

    /// <summary>Writes a DICOM file with patient, study and UID attributes and burned-in-text-prone SC pixels to <paramref name="name"/>.</summary>
    [Fact]
    public void AnOutputThatIsAnotherInputIsRefused()
    {
        string first = Scan("1.dcm");
        File.Copy(_tool.PathOf(first), _tool.PathOf("2.dcm"));
        byte[] before = File.ReadAllBytes(_tool.PathOf(first));

        ToolRun run = _tool.Run("dicom", "anonymize", "1.dcm", "2.dcm", "-o", "{index}.dcm");

        Assert.Equal(ExitCodes.Usage, run.Code);
        Assert.Equal(before, File.ReadAllBytes(_tool.PathOf(first)));
    }

    private string Scan(string name)
    {
        string png = _tool.Copy(Png);
        ToolRun convert = _tool.Run("convert", png, "-o", "made.dcm", "--preview-formats");
        Assert.True(convert.Code == 0, convert.Error);
        Directory.CreateDirectory(Path.GetDirectoryName(_tool.PathOf(name))!);
        DicomAnonymizer adder = new(new DicomAnonymizerOptions
        {
            RetainUids = true,
            Dates = DicomDateRetention.Full,
            Attributes = new Dictionary<string, string>
            {
                ["PatientName"] = "Doe^Jane",
                ["PatientID"] = "123456",
                ["StudyDate"] = "20240131",
                ["StudyDescription"] = "Chest",
                ["StudyInstanceUID"] = "1.2.3.4.5",
            },
        });

        // The anonymizer sets attributes after its profile, which makes a file with identifying values for the tests.
        File.WriteAllBytes(_tool.PathOf(name), Save(adder.Anonymize(DicomFile.Load(_tool.PathOf("made.dcm")))));
        return name;
    }

    private string? Uid(string file) => DicomFile.Load(_tool.PathOf(file)).Dataset.GetString("SOPInstanceUID");

    private static byte[] Save(DicomFile file)
    {
        using MemoryStream stream = new();
        file.Save(stream);
        return stream.ToArray();
    }
}
#pragma warning restore EGAMIX001

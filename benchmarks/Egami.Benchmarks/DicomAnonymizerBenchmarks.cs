#pragma warning disable EGAMIX001 // DICOM is a preview API.

using BenchmarkDotNet.Attributes;

using Egami.Formats.Extended;
using Egami.Formats.Extended.Dicom;
using Egami.Pixels;

namespace Egami.Benchmarks;

/// <summary>
/// DICOM anonymization (hub step 2.3.15), one thread: a 1024 × 1024 16-bit Secondary Capture file with a patient, study and
/// institution header, saved again as it is (<see cref="Save"/>, the baseline: the pixel data copied), anonymized
/// (<see cref="Anonymize"/>), anonymized and saved (<see cref="AnonymizeSave"/>), and anonymized with a pixel region blacked out
/// and saved (<see cref="CleanPixelsSave"/>, which decodes and codes the frame again). The file is read once in setup.
/// </summary>
[MemoryDiagnoser]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "BenchmarkDotNet calls GlobalCleanup, which frees the fields.")]
public class DicomAnonymizerBenchmarks
{
    private const int Size = 1024;

    private readonly EgamiContext _context = EgamiContext.Default.WithDicom() with { MaxParallelism = 1 };
    private readonly MemoryStream _output = new();
    private DicomFile _file = null!;
    private DicomAnonymizer _anonymizer = null!;
    private DicomAnonymizer _pixels = null!;

    [GlobalSetup]
    public void Setup()
    {
        using Raster<Gray16> raster = Raster.Create<Gray16>(Size, Size, _context);
        for (int y = 0; y < Size; y++)
        {
            Span<Gray16> row = raster.Row(y);
            for (int x = 0; x < Size; x++)
            {
                row[x] = new Gray16((ushort)(1000 + ((x * 7 + y * 13) % 2000)));
            }
        }

        using MemoryStream file = new();
        raster.Save(file, DicomFormat.Info, new DicomWriterOptions
        {
            Attributes = new Dictionary<string, string>
            {
                ["PatientName"] = "Doe^Jane",
                ["PatientID"] = "PID-0042",
                ["PatientBirthDate"] = "19700101",
                ["PatientSex"] = "F",
                ["PatientAge"] = "054Y",
                ["StudyDate"] = "20261201",
                ["StudyTime"] = "101500",
                ["AccessionNumber"] = "ACC123456",
                ["StudyDescription"] = "CT chest",
                ["SeriesDescription"] = "Axial 1 mm",
                ["InstitutionName"] = "General Hospital",
                ["InstitutionAddress"] = "1 Main Street",
                ["ReferringPhysicianName"] = "Smith^John",
                ["OperatorsName"] = "Jones^Ann",
                ["StationName"] = "CT01",
                ["DeviceSerialNumber"] = "SN-1234",
                ["FrameOfReferenceUID"] = DicomUid.Generate(),
                ["Modality"] = "CT",
                ["BurnedInAnnotation"] = "NO",
            },
        });
        _file = DicomFile.Load(file.ToArray(), _context);
        byte[] key = [.. Enumerable.Range(0, 32).Select(i => (byte)i)];
        _anonymizer = new DicomAnonymizer(new DicomAnonymizerOptions { Key = key });
        _pixels = new DicomAnonymizer(new DicomAnonymizerOptions { Key = key, PixelRegions = [new DicomPixelRegion(0, 0, 400, 60)] });
    }

    [GlobalCleanup]
    public void Cleanup() => _output.Dispose();

    /// <summary>Saves the opened file again in its transfer syntax: every element and the pixel data copied.</summary>
    [Benchmark(Baseline = true)]
    public long Save()
    {
        _output.SetLength(0);
        _file.Save(_output, null, _context);
        return _output.Length;
    }

    /// <summary>Anonymizes the opened file: the profile applied to every element, nothing written.</summary>
    [Benchmark]
    public int Anonymize() => _anonymizer.Anonymize(_file, _context).Dataset.Count;

    /// <summary>Anonymizes the opened file and saves it.</summary>
    [Benchmark]
    public long AnonymizeSave()
    {
        _output.SetLength(0);
        _anonymizer.Anonymize(_file, _context).Save(_output, null, _context);
        return _output.Length;
    }

    /// <summary>Anonymizes with a 400 × 60 region blacked out (the frame decoded and written native again) and saves.</summary>
    [Benchmark]
    public long CleanPixelsSave()
    {
        _output.SetLength(0);
        _pixels.Anonymize(_file, _context).Save(_output, null, _context);
        return _output.Length;
    }
}

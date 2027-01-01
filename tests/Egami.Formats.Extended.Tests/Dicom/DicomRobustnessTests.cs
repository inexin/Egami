using System.Buffers.Binary;
using System.Text;

using Egami.Formats.Extended.Dicom;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.Dicom;

/// <summary>Unusual and damaged DICOM input: what is checked, limited or read leniently, and what a transcode keeps.</summary>
public sealed class DicomRobustnessTests
{
    private const string Implicit = "1.2.840.10008.1.2";
    private const string Explicit = "1.2.840.10008.1.2.1";
    private const string BigEndian = "1.2.840.10008.1.2.2";

    private static readonly EgamiContext Context = new EgamiContext().WithDicom();

    [Fact]
    public void RetainSafePrivateAppliesTheProfileInsideASafeSequenceReadAsUnknown()
    {
        DicomImageBuilder image = new DicomImageBuilder(1, 1, 8).Native([0])
            .Text(0x2001, 0x0010, "LO", "Philips Imaging DD 129")
            .Add(0x2001, 0x1001, b => b.Sequence(0x2001, 0x1001, false, false, i =>
            {
                i.Text(0x0008, 0x0060, "CS", "CT");
                i.Text(0x0010, 0x0010, "PN", "Sample^Person");
            }));
        DicomFile source = DicomFile.Load(image.File(Implicit));
        Assert.Equal(DicomVR.UN, source.Dataset[new DicomTag(0x2001, 0x1001)]!.VR);

        DicomFile result = new DicomAnonymizer(new DicomAnonymizerOptions { RetainSafePrivate = true }).Anonymize(source);

        using MemoryStream saved = new();
        result.Save(saved);
        Assert.DoesNotContain("Sample^Person", Encoding.Latin1.GetString(saved.ToArray()), StringComparison.Ordinal);
        DicomElement kept = result.Dataset[new DicomTag(0x2001, 0x1001)]!;
        DicomDataset item = Assert.Single(kept.Items);
        Assert.Equal("CT", item.GetString("Modality"));
        Assert.Equal("", item.GetString("PatientName"));
    }

    [Fact]
    public void RetainSafePrivateDropsASafeSequenceThatDoesNotParse()
    {
        DicomImageBuilder image = new DicomImageBuilder(1, 1, 8).Native([0])
            .Text(0x2001, 0x0010, "LO", "Philips Imaging DD 129")
            .Text(0x2001, 0x1001, "LO", "Sample^Person, not a sequence");

        DicomFile result = new DicomAnonymizer(new DicomAnonymizerOptions { RetainSafePrivate = true })
            .Anonymize(DicomFile.Load(image.File(Implicit)));

        Assert.Null(result.Dataset[new DicomTag(0x2001, 0x1001)]);
    }

    [Theory]
    [InlineData(1u << 30, 1u << 30)]
    [InlineData(uint.MaxValue / 2, uint.MaxValue / 2)]
    public void SaveRefusesFramesLargerThanThePixelData(uint rows, uint columns)
    {
        byte[] file = new DicomImageBuilder(1, 1, 16)
            .Add(0x0028, 0x0010, b => b.UInt32(0x0028, 0x0010, "UL", rows))
            .Add(0x0028, 0x0011, b => b.UInt32(0x0028, 0x0011, "UL", columns))
            .Native([0, 0])
            .File(Explicit);

        DicomWriterOptions options = new() { TransferSyntax = DicomTransferSyntax.RleLossless };
        Assert.Throws<CorruptDataException>(() => DicomFile.Load(file).Save(Stream.Null, options));
    }

    [Fact]
    public void LoadAllChecksTheFrameCountBeforeListingTheFrames()
    {
        byte[] file = new DicomImageBuilder(1, 1, 8, frames: 200_000).Native([0]).File(Explicit);

        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<LimitExceededException>(() => Raster.LoadAll(new MemoryStream(file), Context));
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 8_000_000);
    }

    [Fact]
    public void SegmentedPaletteStopsCopyingSegmentsThatAddNothing()
    {
        List<ushort> words = [.. new ushort[2 * 3000]];
        for (int i = 0; i < 100; i++)
        {
            words.AddRange([2, 3000, 0, 0]);
        }

        words.AddRange([0, 1, 500]);
        Assert.Null(Segmented(16, words));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void SegmentedPaletteWithManyIndirectSegmentsReadsQuickly()
    {
        List<ushort> words = [.. new ushort[2 * 50_000]];
        for (int i = 0; i < 50_000; i++)
        {
            words.AddRange([2, 50_000, 0, 0]);
        }

        Thread reader = new(() => Segmented(256, words)) { IsBackground = true };
        reader.Start();
        Assert.True(reader.Join(TimeSpan.FromSeconds(5)), "Reading the lookup table took more than 5 seconds.");
    }

    [Fact]
    public void SegmentedPaletteCopiesATruncatedSegmentUpToTheEndOfTheData()
    {
        DicomLut? lut = Segmented(256, [2, 1, 8, 0, 0, 100, 5]);

        Assert.Equal([5, 5], lut!.Entries);
    }

    [Theory]
    [InlineData(0x1063, "1E300")]
    [InlineData(0x1065, "0\\1E300")]
    public void FrameTimeTooLargeForATimeSpanIsLeftOut(int element, string value)
    {
        byte[] file = new DicomImageBuilder(1, 1, 8).Native([0]).Text(0x0018, (ushort)element, "DS", value).File(Explicit);

        using Raster raster = Raster.Load(file, Context);

        Assert.Null(Assert.IsType<DicomDetails>(raster.Metadata.FormatDetails).FrameTime);
    }

    [Fact]
    public void RepeatedStrayDelimitersAreReportedOnce()
    {
        byte[] delimiter = [0xFE, 0xFF, 0x0D, 0xE0, 0, 0, 0, 0];
        byte[] dataset = [.. new DicomImageBuilder(1, 1, 8).Native([0]).Dataset(), .. Enumerable.Repeat(delimiter, 1000).SelectMany(d => d)];

        DicomFile file = DicomFile.Load(DicomBuilder.Part10(Explicit, dataset));

        Assert.Single(file.Warnings, w => w.Id == "Dicom.StrayDelimiter");
    }

    [Fact]
    public void ReadsPrivateSequenceOfUndefinedLengthInImplicitVR()
    {
        byte[] file = new DicomImageBuilder(2, 2, 8).Native([10, 20, 30, 40])
            .Text(0x0009, 0x0010, "LO", "EXAMPLE CREATOR")
            .Add(0x0009, 0x1001, b => b.Sequence(0x0009, 0x1001, true, true, i => i.Text(0x0008, 0x0060, "CS", "CT")))
            .File(Implicit);

        DicomFile read = DicomFile.Load(file, options: new ReaderOptions { Recovery = RecoveryMode.Strict });

        Assert.Equal(DicomVR.SQ, read.Dataset[new DicomTag(0x0009, 0x1001)]!.VR);
        Assert.NotNull(read.Dataset[DicomTag.PixelData]);
    }

    [Fact]
    public void ShowsYbrFullJpegLosslessAsTheNativeFile()
    {
        byte[] samples = [.. Enumerable.Range(0, 4 * 4 * 3).Select(i => (byte)((i * 37) % 256))];
        byte[] native = new DicomImageBuilder(4, 4, 8, samples: 3, photometric: "YBR_FULL").Native(samples).File(Explicit);
        using MemoryStream coded = new();
        DicomFile.Load(native).Save(coded, new DicomWriterOptions { TransferSyntax = DicomTransferSyntax.JpegLossless });

        using Raster<Rgb8> expected = Raster.Load<Rgb8>(native, Context);
        using Raster<Rgb8> actual = Raster.Load<Rgb8>(coded.ToArray(), Context);

        TestImages.AssertEqual(expected, actual);
    }

    [Theory]
    [InlineData("1.2.840.10008.1.2.1", 50_000_000)]
    [InlineData("1.2.840.10008.1.2.5", 2_000_000)]
    public void TranscodeChecksTheFramesAreThereBeforeAllocating(string target, int frames)
    {
        DicomFile file = DicomFile.Load(new DicomImageBuilder(1, 1, 8, frames: frames).Native([0]).File(BigEndian));
        DicomWriterOptions options = new() { TransferSyntax = DicomTransferSyntax.FromUid(target) };

        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<CorruptDataException>(() => file.Save(Stream.Null, options, Context));
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 8_000_000);
    }

    [Fact]
    public void TranscodeToNativeKeepsToTheMemoryLimit()
    {
        byte[] native = new DicomImageBuilder(256, 256, 16, frames: 8).Native(new byte[256 * 256 * 2 * 8]).File(Explicit);
        using MemoryStream packed = new();
        DicomFile.Load(native).Save(packed, new DicomWriterOptions { TransferSyntax = DicomTransferSyntax.RleLossless });
        DicomFile file = DicomFile.Load(packed.ToArray());
        EgamiContext small = Context with { Limits = new SafetyLimits { MaxTotalBytes = 600_000 } };

        Assert.Throws<LimitExceededException>(() => file.Save(Stream.Null, new DicomWriterOptions(), small));
    }

    [Fact]
    public void NearLosslessOfSignedDataKeepsTheErrorBoundAtTheEndsOfTheRange()
    {
        Random random = new(1);
        short[] values = [.. Enumerable.Range(0, 64 * 64).Select(i => (short)(random.Next(2) == 0 ? 2047 - random.Next(4) : -2048 + random.Next(4)))];

        Assert.All(RoundTripNearLossless(values).Zip(values), p => Assert.InRange(p.First - p.Second, -2, 2));
    }

    [Fact]
    public void NearLosslessOfSignedDataAwayFromTheEndsStaysLossy()
    {
        Random random = new(1);
        short[] values = [.. Enumerable.Range(0, 64 * 64).Select(i => (short)(random.Next(200) - 100))];

        int[] back = [.. RoundTripNearLossless(values)];

        Assert.All(back.Zip(values), p => Assert.InRange(p.First - p.Second, -2, 2));
        Assert.NotEqual(values.Select(v => (int)v), back);
    }

    private static List<int> RoundTripNearLossless(short[] values)
    {
        byte[] bytes = new byte[values.Length * 2];
        for (int i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2), (ushort)(values[i] & 0xFFF));
        }

        byte[] native = new DicomImageBuilder(64, 64, 16, bitsStored: 12, signed: true).Native(bytes).File(Explicit);
        using MemoryStream coded = new();
        DicomFile.Load(native).Save(coded, new DicomWriterOptions { TransferSyntax = DicomTransferSyntax.JpegLsNearLossless });
        using Raster<GrayF32> back = Raster.Load<GrayF32>(coded.ToArray(), Context, new DicomReaderOptions { Values = DicomValues.Stored });
        List<int> stored = [];
        for (int y = 0; y < back.Height; y++)
        {
            foreach (GrayF32 value in back.Row(y))
            {
                stored.Add((int)value.L);
            }
        }

        return stored;
    }

    private static DicomLut? Segmented(ushort count, IReadOnlyList<ushort> words)
    {
        return DicomLut.ReadSegmented(Words(DicomVR.US, [count, 0, 16]), Words(DicomVR.OW, words), false, false);

        static DicomElement Words(DicomVR vr, IReadOnlyList<ushort> values)
        {
            byte[] bytes = new byte[values.Count * 2];
            for (int i = 0; i < values.Count; i++)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2), values[i]);
            }

            return DicomValue.Bytes(new DicomTag(0x0028, 0x1221), vr, bytes);
        }
    }
}

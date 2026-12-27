using System.Runtime.InteropServices;
using System.Text;

using Egami.Formats.Extended.Dicom;
using Egami.Formats.Jpeg;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.Dicom;

/// <summary>
/// What DICOM files load, save and anonymize to in the less common corners of PS3.3, PS3.5 and PS3.15: character sets, date
/// options, windows and palettes, nested and unusual pixel data, and the size a file can hold. Files are built by hand.
/// </summary>
public class DicomCorrectnessTests
{
    private const string Implicit = "1.2.840.10008.1.2";
    private const string Explicit = "1.2.840.10008.1.2.1";
    private const string BigEndian = "1.2.840.10008.1.2.2";
    private const string Baseline = "1.2.840.10008.1.2.4.50";

    private static readonly EgamiContext Context = new EgamiContext().WithDicom();
    private static readonly DicomTag IconSequence = new(0x0088, 0x0200);

    [Fact]
    public void ModifiedDatesDoNotKeepBinaryTimeStamps()
    {
        byte[] stamp = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10];
        DicomFile source = DicomFile.Load(Image()
            .Text(0x0008, 0x0030, "TM", "101500")
            .Text(0x0008, 0x0201, "SH", "+0100")
            .Add(0x0034, 0x0007, b => b.Bytes(0x0034, 0x0007, "OB", stamp))
            .Add(0x0400, 0x0310, b => b.Bytes(0x0400, 0x0310, "OB", stamp))
            .File(Explicit));

        DicomFile result = new DicomAnonymizer(new DicomAnonymizerOptions { Dates = DicomDateRetention.Modified }).Anonymize(source);

        // Times of day and the time zone stay; a time stamp that dates the object gets the basic profile's action.
        Assert.Equal("101500", result.Dataset.GetString("StudyTime"));
        Assert.Equal("+0100", result.Dataset.GetString("TimezoneOffsetFromUTC"));
        DicomElement origin = result.Dataset[new DicomTag(0x0034, 0x0007)]!;
        Assert.False(origin.RawValue.Span.SequenceEqual(stamp));
        Assert.Null(result.Dataset[new DicomTag(0x0400, 0x0310)]);
        Assert.Equal(2, result.Warnings.Count(w => w.Id == "Dicom.BadDate"));
    }

    [Theory]
    [InlineData(10)]
    [InlineData(4)]
    [InlineData(int.MaxValue)]
    public void PixelRegionBesideTheImageChangesNothing(int x)
    {
        byte[] samples = [.. Enumerable.Range(1, 16).Select(i => (byte)i)];
        DicomFile source = DicomFile.Load(Image(4, 4, samples).File(Explicit));
        DicomAnonymizerOptions options = new() { PixelRegions = [new DicomPixelRegion(x, 0, 200, 600)] };

        DicomFile result = new DicomAnonymizer(options).Anonymize(source);

        Assert.Equal(samples, result.Dataset[DicomTag.PixelData]!.RawValue.ToArray());
    }

    [Fact]
    public void ConvertingToUtf8DecodesEscapedSevenBitText()
    {
        // 山田 in JIS X 0208 between escapes: every byte is below 0x80.
        byte[] yamada = [0x1B, 0x24, 0x42, 0x3B, 0x33, 0x45, 0x44, 0x1B, 0x28, 0x42];
        DicomFile source = DicomFile.Load(Image()
            .Text(0x0008, 0x0005, "CS", "\\ISO 2022 IR 87")
            .Add(0x0008, 0x1030, b => b.Raw(0x0008, 0x1030, "LO", yamada))
            .File(Explicit));
        DicomAnonymizerOptions options = new()
        {
            Keep = ["StudyDescription"],
            Attributes = new Dictionary<string, string> { ["InstitutionName"] = "Zürich" },
        };

        DicomFile result = new DicomAnonymizer(options).Anonymize(source);

        Assert.Equal("ISO_IR 192", result.Dataset.GetString("SpecificCharacterSet"));
        Assert.Equal("山田", result.Dataset.GetString("StudyDescription"));
    }

    [Theory]
    [InlineData("東京", "ISO_IR 192")]
    [InlineData("ﾔﾏﾀﾞ", "ISO_IR 13")]
    public void JisX0201HoldsOnlyItsSingleByteCharacters(string name, string characterSet)
    {
        DicomFile source = DicomFile.Load(Image()
            .Text(0x0008, 0x0005, "CS", "ISO_IR 13")
            .Text(0x0010, 0x0010, "PN", "Doe^Jane")
            .File(Explicit));
        DicomAnonymizerOptions options = new() { Attributes = new Dictionary<string, string> { ["InstitutionName"] = name } };

        DicomFile result = new DicomAnonymizer(options).Anonymize(source);

        Assert.Equal(characterSet, result.Dataset.GetString("SpecificCharacterSet"));
        Assert.Equal(name, result.Dataset.GetString("InstitutionName"));
    }

    [Theory]
    [InlineData("LO", "=")]
    [InlineData("LO", "^")]
    [InlineData("LT", "\\")]
    [InlineData("LT", "=")]
    [InlineData("ST", "\\")]
    [InlineData("UT", "^")]
    public void OnlyPersonNamesResetTheCharacterSetAtNameDelimiters(string vr, string delimiter)
    {
        // PS3.5 6.1.2.5.3: '^' and '=' delimit in PN only, and '\' only where an element may hold several values.
        byte[] value = [0x1B, 0x24, 0x29, 0x43, 0xC8, 0xAB, (byte)delimiter[0], 0xB1, 0xE6];
        DicomFile file = DicomFile.Load(Image()
            .Text(0x0008, 0x0005, "CS", "\\ISO 2022 IR 149")
            .Add(0x0008, 0x103E, b => b.Raw(0x0008, 0x103E, vr, value))
            .File(Explicit));

        Assert.Equal($"홍{delimiter}길", file.Dataset[new DicomTag(0x0008, 0x103E)]!.GetString());
    }

    [Theory]
    [InlineData(DicomValues.Display)]
    [InlineData(DicomValues.Modality)]
    public void PaletteImageWithoutTablesLoadsItsIndices(DicomValues values)
    {
        byte[] file = new DicomImageBuilder(1, 4, 8, photometric: "PALETTE COLOR").Native([0, 3, 7, 10], "OB").File(Explicit);

        using Raster<GrayF32> raster = Raster.Load<GrayF32>(file, Context, new DicomReaderOptions { Values = values });

        Assert.Equal([0f, 3f, 7f, 10f], MemoryMarshal.Cast<GrayF32, float>(raster.Row(0)).ToArray());
        Assert.Contains(raster.Metadata.Warnings, w => w.Id == "Dicom.PaletteMissing");
    }

    [Theory]
    [InlineData("0", "0")]
    [InlineData("0\\2000", "0\\4001")]
    public void WindowWithoutAWidthIsNotUsed(string center, string width)
    {
        byte[] file = new DicomImageBuilder(1, 3, 16)
            .Text(0x0028, 0x1050, "DS", center)
            .Text(0x0028, 0x1051, "DS", width)
            .Native16(1000, 2000, 3000)
            .File(Explicit);

        using Raster<Gray16> raster = Raster.Load<Gray16>(file, Context);

        // The frame's range, or the next usable window, not a threshold at the center.
        ushort middle = raster.Row(0)[1].L;
        Assert.InRange(middle, 30000, 35000);
        Assert.True(raster.Row(0)[0].L < middle && raster.Row(0)[2].L > middle);
    }

    [Theory]
    [InlineData(Explicit)]
    [InlineData("1.2.840.10008.1.2.5")]
    [InlineData(Implicit)]
    public void TranscodeWritesNestedCompressedPixelDataNative(string target)
    {
        DicomFile source = DicomFile.Load(WithIcon(out byte[] icon));
        using MemoryStream output = new();

        source.Save(output, new DicomWriterOptions { TransferSyntax = DicomTransferSyntax.FromUid(target) }, Context);

        AssertIcon(DicomFile.Load(output.ToArray(), options: new ReaderOptions { Recovery = RecoveryMode.Strict }), icon);
    }

    [Fact]
    public void TranscodeKeepsNestedPixelDataOfTheSameTransferSyntax()
    {
        DicomFile source = DicomFile.Load(WithIcon(out byte[] icon));
        using MemoryStream output = new();

        source.Save(output, new DicomWriterOptions { TransferSyntax = DicomTransferSyntax.FromUid(Baseline) }, Context);

        DicomElement nested = DicomFile.Load(output.ToArray()).Dataset[IconSequence]!.Items[0][DicomTag.PixelData]!;
        Assert.Equal(icon, nested.Fragments!.Fragments[0].ToArray());
    }

    [Fact]
    public void AnonymizedPixelRegionsWriteNestedCompressedPixelDataNative()
    {
        DicomFile source = DicomFile.Load(WithIcon(out byte[] icon));
        DicomAnonymizerOptions options = new() { Keep = ["IconImageSequence"], PixelRegions = [new DicomPixelRegion(0, 0, 1, 1)] };

        DicomFile result = new DicomAnonymizer(options).Anonymize(source);

        AssertIcon(result, icon);
    }

    [Theory]
    [InlineData("YBR_PARTIAL_422", Explicit)]
    [InlineData("YBR_PARTIAL_422", "1.2.840.10008.1.2.5")]
    public void SubsampledPartialRangeColourIsNotReencoded(string photometric, string target)
    {
        DicomFile source = DicomFile.Load(new DicomImageBuilder(1, 2, 8, samples: 3, photometric: photometric)
            .Native([50, 60, 70, 80], "OB").File(BigEndian));
        DicomWriterOptions options = new() { TransferSyntax = DicomTransferSyntax.FromUid(target) };

        Assert.Throws<NotSupportedException>(() => source.Save(Stream.Null, options, Context));
    }

    [Theory]
    [InlineData(65536, 1)]
    [InlineData(1, 65536)]
    public void SavingPastRowsAndColumnsOfSixteenBitsIsRefused(int width, int height)
    {
        using Raster<Gray8> raster = Raster.Create<Gray8>(width, height);

        ArgumentException e = Assert.Throws<ArgumentException>(() => raster.Save(Stream.Null, DicomFormat.Info));

        Assert.Contains("65535", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SavesTheWidestImageDicomHolds()
    {
        using Raster<Gray8> raster = Raster.Create<Gray8>(65535, 1);
        using MemoryStream output = new();

        raster.Save(output, DicomFormat.Info);

        Assert.Equal(65535, DicomFile.Load(output.ToArray()).Dataset.GetNumber("Columns"));
    }

    [Theory]
    [InlineData("1.2.840.10008.1.2.4.100", false)]
    [InlineData(Explicit, false)]
    [InlineData(Baseline, true)]
    public void LoadThatFailsReturnsItsMemory(string syntax, bool encapsulated)
    {
        DicomImageBuilder image = new(2, 2, 8);
        if (encapsulated)
        {
            image.Encapsulated([], [1, 2, 3, 4]);
        }

        PooledPixelMemorySource memory = new();
        EgamiContext context = Context with { Memory = memory };

        Exception? failure = Record.Exception(() => Raster.Load(image.File(syntax), context));

        Assert.NotNull(failure);
        Assert.Equal(0, memory.Usage.LiveBlocks);
    }

    [Fact]
    public void IndirectSegmentNamesAByteOffset()
    {
        // PS3.3 C.7.9.2.3: discrete 10, 20; discrete 30, 40; then one segment copied from byte 8, the second one.
        ushort[] segments = [0, 2, 10, 20, 0, 2, 30, 40, 2, 1, 8, 0];
        DicomImageBuilder image = new(1, 6, 8, photometric: "PALETTE COLOR");
        foreach (ushort colour in (ushort[])[1, 2, 3])
        {
            ushort descriptor = (ushort)(0x1100 + colour), data = (ushort)(0x1220 + colour);
            image.Add(0x0028, descriptor, b => b.UInt16(0x0028, descriptor, "US", 6, 0, 16))
                .Add(0x0028, data, b => b.UInt16(0x0028, data, "OW", segments));
        }

        using Raster<Rgb16> raster = Raster.Load<Rgb16>(image.Native([0, 1, 2, 3, 4, 5], "OB").File(Explicit), Context);

        Assert.Equal(new ushort[] { 10, 20, 30, 40, 30, 40 }, raster.Row(0).ToArray().Select(p => p.R));
    }

    [Fact]
    public void ImplicitVRItemsTakeThePixelRepresentationAroundThem()
    {
        byte[] file = new DicomImageBuilder(1, 1, 16, signed: true)
            .Add(0x0040, 0x9096, b => b.Sequence(0x0040, 0x9096, true, true,
                i => i.UInt16(0x0040, 0x9216, "SS", unchecked((ushort)-1024))
                    .Sequence(0x0040, 0x9220, true, true, deeper => deeper.UInt16(0x0040, 0x9216, "SS", unchecked((ushort)-7)))))
            .Native16(0)
            .File(Implicit);

        DicomElement value = DicomFile.Load(file).Dataset[new DicomTag(0x0040, 0x9096)]!.Items[0][new DicomTag(0x0040, 0x9216)]!;

        Assert.Equal(DicomVR.SS, value.VR);
        Assert.Equal([-1024L], value.GetIntegers());
        DicomElement deeper = DicomFile.Load(file).Dataset[new DicomTag(0x0040, 0x9096)]!.Items[0][new DicomTag(0x0040, 0x9220)]!;
        Assert.Equal([-7L], deeper.Items[0][new DicomTag(0x0040, 0x9216)]!.GetIntegers());
    }

    private static DicomImageBuilder Image(int rows = 2, int columns = 2, byte[]? samples = null)
    {
        return new DicomImageBuilder(rows, columns, 8).Native(samples ?? new byte[rows * columns], "OB");
    }

    /// <summary>Returns a JPEG Baseline file with a JPEG icon image in its Icon Image Sequence, and that icon's JPEG.</summary>
    private static byte[] WithIcon(out byte[] icon)
    {
        byte[] jpeg = Jpeg(200);
        icon = jpeg;
        return new DicomImageBuilder(8, 8, 8)
            .Add(0x0088, 0x0200, b => b.Sequence(0x0088, 0x0200, true, true, i => i
                .UInt16(0x0028, 0x0002, "US", 1)
                .Text(0x0028, 0x0004, "CS", "MONOCHROME2")
                .UInt16(0x0028, 0x0010, "US", 8)
                .UInt16(0x0028, 0x0011, "US", 8)
                .UInt16(0x0028, 0x0100, "US", 8)
                .UInt16(0x0028, 0x0101, "US", 8)
                .UInt16(0x0028, 0x0102, "US", 7)
                .UInt16(0x0028, 0x0103, "US", 0)
                .Encapsulated([], jpeg)))
            .Encapsulated([], Jpeg(90))
            .File(Baseline);
    }

    private static byte[] Jpeg(byte level)
    {
        using Raster<Gray8> raster = Raster.Create<Gray8>(8, 8);
        for (int y = 0; y < 8; y++)
        {
            raster.Row(y).Fill(new Gray8(level));
        }

        using MemoryStream output = new();
        raster.Save(output, JpegFormat.Info);
        byte[] bytes = output.ToArray();
        return bytes.Length % 2 == 0 ? bytes : [.. bytes, 0];
    }

    private static void AssertIcon(DicomFile file, byte[] jpeg)
    {
        DicomDataset item = file.Dataset[IconSequence]!.Items[0];
        DicomElement pixels = item[DicomTag.PixelData]!;
        Assert.Null(pixels.Fragments);
        using Raster<Gray8> expected = Raster.Load<Gray8>(jpeg);
        Assert.Equal(MemoryMarshal.AsBytes(expected.Row(0)).ToArray(), pixels.RawValue.Span[..8].ToArray());
        Assert.Equal(64, pixels.RawValue.Length);
        Assert.Equal("MONOCHROME2", item.GetString("PhotometricInterpretation"));
    }
}

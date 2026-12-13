using System.Buffers.Binary;

using Egami.Formats.Tiff;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Tests.Metadata;

// Raster.EditMetadata for TIFF, BigTIFF, PSD and PSB. DNG is in Egami.Formats.Extended.Tests.
public class MetadataEditingTiffTests
{
    private static readonly string Images = Path.Combine(AppContext.BaseDirectory, "images");

    public static TheoryData<string> Files() =>
        [.. Directory.EnumerateFiles(Path.Combine(Images, "tiff"), "*.tif").Select(p => Path.GetFileName(p)!).Order(StringComparer.Ordinal)];

    [Theory]
    [MemberData(nameof(Files))]
    public void EditingEveryTestImageMovesNothing(string name)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Images, "tiff", name));
        (byte[] same, MetadataEditResult nothing) = Edit(file, _ => { });
        Assert.Equal(MetadataBlocks.None, nothing.ChangedBlocks);
        Assert.Equal(file, same);

        RasterMetadata before = Raster.ReadMetadata(file);
        (byte[] output, MetadataEditResult result) = Edit(file, m =>
        {
            m.SetCopyright("Ada");
            m.SetDescription("A test");
            m.Resolution = new Resolution(123, 45, ResolutionUnit.PerInch);
        });
        Assert.True(result.ChangedBlocks.HasFlag(MetadataBlocks.Exif));
        Assert.Equal(file.Length, result.BytesBefore);
        Assert.Equal(output.Length, result.BytesAfter);
        AssertNothingMoved(file, output);

        RasterMetadata read = Raster.ReadMetadata(output);
        Assert.Equal("Ada", read.XmpData!.Rights);
        Assert.True(read.Exif!.TryGet(ExifKey.Copyright, out ExifEntry? copyright));
        Assert.Equal("Ada", copyright.AsString());
        Assert.Equal(new Resolution(123, 45, ResolutionUnit.PerInch), read.Resolution);
        Assert.Equal(before.IccProfile.ToArray(), read.IccProfile.ToArray());
        Assert.Equal(before.GeoReference is null, read.GeoReference is null);
        AssertSamePages(file, output);

        // Editing again and again reuses the end of the file.
        byte[] again = output;
        for (int i = 0; i < 4; i++)
        {
            (again, _) = Edit(again, m => m.SetCopyright(i % 2 == 0 ? "Eve" : "Ada"));
        }

        Assert.InRange(again.Length, output.Length - 64, output.Length + 1024);
        Assert.Equal("Ada", Raster.ReadMetadata(again).XmpData!.Rights);
        AssertSamePages(file, again);
    }

    [Theory]
    [InlineData("rgb8.tif")]
    [InlineData("rgb8-be.tif")]
    [InlineData("rgb8-bigtiff.tif")]
    [InlineData("pages3-bigtiff-be.tif")]
    public void EveryBlockIsSetAndRemoved(string name)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Images, "tiff", name));
        byte[] profile = new byte[3001];
        new Random(1).NextBytes(profile);
        (byte[] full, MetadataEditResult result) = Edit(file, m =>
        {
            m.IccProfile = profile;
            m.SetCopyright("Ada Lovelace");
            m.Exif!.Set(ExifKey.DateTimeOriginal, "2020:01:02 03:04:05");
            m.Exif.Set(ExifKey.GpsLatitudeRef, "N");
            m.Exif.Set(ExifKey.GpsLatitude, new ExifFraction(59, 1), new ExifFraction(54, 1), new ExifFraction(4321, 100));
            m.Exif.Set(ExifKey.GpsLongitudeRef, "E");
            m.Exif.Set(ExifKey.GpsLongitude, new ExifFraction(10, 1), new ExifFraction(44, 1), new ExifFraction(1, 1));
            m.Iptc = new IptcData();
            m.Iptc.Set(IptcKey.Byline, "Ada Lovelace");
        });
        Assert.DoesNotContain(result.Warnings, w => w.Id.StartsWith("Metadata.", StringComparison.Ordinal));
        RasterMetadata read = Raster.ReadMetadata(full);
        Assert.Equal(profile, read.IccProfile.ToArray());
        Assert.Equal("2020:01:02 03:04:05", Text(read, ExifKey.DateTimeOriginal));
        Assert.NotNull(read.Exif!.Location);
        Assert.Equal("Ada Lovelace", read.Iptc!.Get(IptcKey.Byline));
        AssertNothingMoved(file, full);
        AssertSamePages(file, full);

        (byte[] gone, _) = Edit(full, m =>
        {
            m.RemoveGps();
            m.Iptc = null;
            m.IccProfile = default;
        });
        read = Raster.ReadMetadata(gone);
        Assert.Null(read.Exif!.Location);
        Assert.DoesNotContain(read.Exif.Entries, e => e.Key.Ifd == ExifIfd.Gps);
        Assert.True(read.IccProfile.IsEmpty);
        Assert.Null(read.Iptc);
        Assert.Equal("2020:01:02 03:04:05", Text(read, ExifKey.DateTimeOriginal));
        Assert.Equal(-1, gone.AsSpan().IndexOf(profile.AsSpan(0, 32)));
        AssertSamePages(file, gone);

        (byte[] bare, _) = Edit(gone, m =>
        {
            m.Exif = null;
            m.Xmp = default;
            m.Resolution = null;
        });
        read = Raster.ReadMetadata(bare);
        // Orientation stays: it says how the pixels are shown.
        Assert.DoesNotContain(read.Exif?.Entries ?? [], e => e.Key.Ifd != ExifIfd.Primary || e.Key.Tag != TiffTags.Orientation);
        Assert.True(read.Xmp.IsEmpty);
        Assert.Null(read.Resolution);
        Assert.Equal(-1, bare.AsSpan().IndexOf("Ada Lovelace"u8));
        Assert.Equal(-1, bare.AsSpan().IndexOf("2020:01:02"u8));
        AssertSamePages(file, bare);
    }

    [Fact]
    public void AMakerNoteAndThePixelsStayWhereTheyWere()
    {
        byte[] note = new byte[500];
        new Random(3).NextBytes(note);
        byte[] file = Save(m =>
        {
            m.Exif = new ExifData();
            m.Exif.Set(ExifKey.MakerNote, ExifType.Undefined, note);
            m.Exif.Set(ExifKey.DateTimeOriginal, "2020:01:02 03:04:05");
            m.SetCopyright("Ada");
        });
        int at = file.AsSpan().IndexOf(note);
        Assert.True(at > 0);

        (byte[] output, _) = Edit(file, m => m.Exif!.Set(ExifKey.DateTimeOriginal, "2021:01:02 03:04:05"));
        Assert.Equal(at, output.AsSpan().IndexOf(note));
        Assert.Equal(note, Raster.ReadMetadata(output).Exif!.Entries.Single(e => e.Key == ExifKey.MakerNote).RawValue.ToArray());
        Assert.Equal(-1, output.AsSpan().IndexOf("2020:01:02"u8));

        (byte[] removed, _) = Edit(output, m => m.Exif!.Remove(ExifKey.MakerNote));
        Assert.Equal(-1, removed.AsSpan().IndexOf(note));
    }

    [Fact]
    public void AValueSharedByTwoTagsIsKeptForTheOtherOne()
    {
        byte[] file = Save(m => m.Resolution = new Resolution(300, 300, ResolutionUnit.PerInch));

        // YResolution is made to point at XResolution's value.
        (int x, int y) = (ValueField(file, 282), ValueField(file, 283));
        file.AsSpan(x, 4).CopyTo(file.AsSpan(y));
        (byte[] output, _) = Edit(file, m => m.Resolution = new Resolution(300, 72, ResolutionUnit.PerInch));
        Assert.Equal(new Resolution(300, 72, ResolutionUnit.PerInch), Raster.ReadMetadata(output).Resolution);
    }

    [Fact]
    public void IptcInThePhotoshopBlockIsKeptInStep()
    {
        IptcData iptc = new();
        iptc.Set(IptcKey.Byline, "Ada");
        byte[] block = PhotoshopResources.Create(iptc.ToBytes().Span);
        byte[] file = Save(m => m.FormatDetails = new TiffDetails { OtherTags = { new TiffTag(TiffTags.Photoshop, ExifType.Byte, block.Length, block) } });
        Assert.Equal("Ada", Raster.ReadMetadata(file).Iptc!.Get(IptcKey.Byline));

        (byte[] output, _) = Edit(file, m => m.Iptc!.Set(IptcKey.Byline, "Grace"));
        RasterMetadata read = Raster.ReadMetadata(output);
        Assert.Equal("Grace", read.Iptc!.Get(IptcKey.Byline));
        TiffDetails details = (TiffDetails)read.FormatDetails!;
        ReadOnlyMemory<byte> written = details.OtherTags.Single(t => t.Id == TiffTags.Photoshop).Value;
        ReadOnlyMemory<byte> iim = PhotoshopResources.FindIptc(written, null);
        Assert.Equal("Grace", IptcData.Parse(iim.Span).Get(IptcKey.Byline));
        List<PhotoshopResources.Resource> resources = [];
        Assert.True(PhotoshopResources.TryWalk(written.Span, resources));
        PhotoshopResources.Resource digest = resources.Single(r => r.Id == PhotoshopResources.IptcDigestId);
#pragma warning disable CA5351 // Photoshop names MD5 for the digest.
        Assert.Equal(System.Security.Cryptography.MD5.HashData(iim.Span), written.Slice(digest.DataStart, digest.DataLength).ToArray());
#pragma warning restore CA5351
    }

    [Fact]
    public void ADngKeepsItsIfd0WhereItIs()
    {
        byte[] file = Dng(out int exifValue);
        (byte[] output, MetadataEditResult result) = Edit(file, m =>
        {
            // Four more entries than IFD0 has: the EXIF IFD, its date and the SubIFD all have to move.
            m.SetCopyright("Lars");
            m.SetKeywords("one");
            m.Exif!.Set(ExifKey.Artist, "Ada Lovelace");
            m.Exif.Set(ExifKey.Software, "Egami tests");
        });

        Assert.DoesNotContain(result.Warnings, w => w.Id == "Metadata.DngIfdMoved");
        Assert.Equal(8u, BinaryPrimitives.ReadUInt32LittleEndian(output.AsSpan(4)));
        RasterMetadata read = Raster.ReadMetadata(output);
        Assert.Contains("Lars", System.Text.Encoding.UTF8.GetString(read.Xmp.Span), StringComparison.Ordinal);
        Assert.Equal("2026:12:13 12:00:00\0"u8.ToArray(), read.Exif!.Entries.Single(e => e.Key.Tag == 0x9003).RawValue.ToArray());

        // The SubIFD moved to the end, and its pointer with it; the pixels did not move.
        int sub = (int)BinaryPrimitives.ReadUInt32LittleEndian(output.AsSpan(ValueField(output, TiffTags.SubIfds)));
        Assert.True(sub >= file.Length);
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(output.AsSpan(sub)));
        Assert.Equal(file.AsSpan(exifValue + 20 + 18, 4).ToArray(), output.AsSpan(exifValue + 20 + 18, 4).ToArray());
    }

    // A 2 x 2 gray DNG: IFD0, two bytes of padding, the EXIF IFD and its date, a SubIFD, then the pixels.
    private static byte[] Dng(out int exifValue)
    {
        const int Entries = 11;
        const int ExifAt = 8 + 2 + (Entries * 12) + 4 + 2;
        exifValue = ExifAt + 2 + 12 + 4;
        int subAt = exifValue + 20;
        int pixels = subAt + 2 + 12 + 4;
        byte[] file = new byte[pixels + 4];
        "II"u8.CopyTo(file);

        // Some cameras leave junk, not zeros, between IFD0 and what follows it.
        file[ExifAt - 2] = 0xFF;
        file[ExifAt - 1] = 0xDF;
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(2), 42);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), 8);
        Table(file, 8,
        [
            (TiffTags.ImageWidth, 3, 1, 2), (TiffTags.ImageLength, 3, 1, 2), (TiffTags.BitsPerSample, 3, 1, 8),
            (TiffTags.Compression, 3, 1, 1), (TiffTags.Photometric, 3, 1, 1), (TiffTags.StripOffsets, 4, 1, pixels),
            (TiffTags.RowsPerStrip, 3, 1, 2), (TiffTags.StripByteCounts, 4, 1, 4), (TiffTags.SubIfds, 4, 1, subAt),
            (TiffTags.ExifIfd, 4, 1, ExifAt), (50706, 1, 4, 0x00000401),
        ]);
        Table(file, ExifAt, [(0x9003, 2, 20, exifValue)]);
        "2026:12:13 12:00:00"u8.CopyTo(file.AsSpan(exifValue));
        Table(file, subAt, [(TiffTags.ImageWidth, 3, 1, 1)]);
        new byte[] { 1, 2, 3, 4 }.CopyTo(file.AsSpan(pixels));
        return file;
    }

    private static void Table(byte[] file, int at, (int Tag, int Type, int Count, int Value)[] entries)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(at), (ushort)entries.Length);
        for (int i = 0; i < entries.Length; i++)
        {
            Span<byte> entry = file.AsSpan(at + 2 + (i * 12), 12);
            BinaryPrimitives.WriteUInt16LittleEndian(entry, (ushort)entries[i].Tag);
            BinaryPrimitives.WriteUInt16LittleEndian(entry[2..], (ushort)entries[i].Type);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[4..], (uint)entries[i].Count);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[8..], (uint)entries[i].Value);
        }
    }

    [Fact]
    public void AnExifIfdTheEditAddsToADngIsWritten()
    {
        // No EXIF IFD to begin with (its pointer is made another tag), IFD0 near the start and nothing in it to move: the new IFD
        // has no old bytes to move out of the way.
        byte[] dng = Dng(out _);
        BinaryPrimitives.WriteUInt16LittleEndian(dng.AsSpan(8 + 2 + (9 * 12)), 50001);
        Assert.Null(Raster.ReadMetadata(dng).Exif?.Entries.FirstOrDefault(e => e.Key == ExifKey.DateTimeOriginal));

        (byte[] output, _) = Edit(dng, m =>
        {
            m.Exif ??= new ExifData();
            m.Exif.Set(ExifKey.DateTimeOriginal, "2027:01:02 03:04:05");
        });
        Assert.Equal("2027:01:02 03:04:05", Text(Raster.ReadMetadata(output), ExifKey.DateTimeOriginal));
    }

    [Fact]
    public void ExifIfdsThatPointAtEachOtherAreDroppedOnce()
    {
        // The EXIF IFD points at an interoperability IFD, which points back: a corrupt file must not send the edit round forever.
        byte[] dng = Dng(out int exifValue);
        int exifAt = 8 + 2 + (11 * 12) + 4 + 2;
        int a = dng.Length;
        int b = a + 40;
        Array.Resize(ref dng, b + 20);
        Table(dng, a, [(0x9003, 2, 20, exifValue), (0xA005, 4, 1, b)]);
        Table(dng, b, [(0xA005, 4, 1, a)]);
        BinaryPrimitives.WriteUInt32LittleEndian(dng.AsSpan(8 + 2 + (9 * 12) + 8), (uint)a);
        Assert.Equal(TiffTags.ExifIfd, BinaryPrimitives.ReadUInt16LittleEndian(dng.AsSpan(8 + 2 + (9 * 12))));
        Assert.True(exifAt < a);
        Assert.Equal("2026:12:13 12:00:00", Text(Raster.ReadMetadata(dng), ExifKey.DateTimeOriginal));

        (byte[] output, _) = Edit(dng, m => m.Exif = null);
        Assert.Null(Raster.ReadMetadata(output).Exif);
    }

    [Fact]
    public void AFourByteExifPointerInABigEndianBigTiffStaysReadable()
    {
        // A BigTIFF may hold a 4-byte LONG pointer in its 8-byte field: the 4 bytes are the first ones, in either byte order.
        byte[] file = File.ReadAllBytes(Path.Combine(Images, "tiff", "pages3-bigtiff-be.tif"));
        (byte[] made, _) = Edit(file, m =>
        {
            m.Exif ??= new ExifData();
            m.Exif.Set(ExifKey.DateTimeOriginal, "2020:01:02 03:04:05");
        });

        int ifd = (int)BinaryPrimitives.ReadUInt64BigEndian(made.AsSpan(8));
        int count = (int)BinaryPrimitives.ReadUInt64BigEndian(made.AsSpan(ifd));
        int record = -1;
        for (int i = 0; i < count; i++)
        {
            int at = ifd + 8 + (i * 20);
            if (BinaryPrimitives.ReadUInt16BigEndian(made.AsSpan(at)) == 0x8769)
            {
                record = at;
            }
        }

        Assert.True(record > 0);
        ulong pointer = BinaryPrimitives.ReadUInt64BigEndian(made.AsSpan(record + 12));
        BinaryPrimitives.WriteUInt16BigEndian(made.AsSpan(record + 2), 4);
        BinaryPrimitives.WriteUInt32BigEndian(made.AsSpan(record + 12), (uint)pointer);
        BinaryPrimitives.WriteUInt32BigEndian(made.AsSpan(record + 16), 0);
        Assert.Equal("2020:01:02 03:04:05", Text(Raster.ReadMetadata(made), ExifKey.DateTimeOriginal));

        (byte[] output, _) = Edit(made, m => m.Exif!.Set(ExifKey.DateTimeOriginal, "2021:01:02 03:04:05"));
        Assert.Equal("2021:01:02 03:04:05", Text(Raster.ReadMetadata(output), ExifKey.DateTimeOriginal));
    }

    [Fact]
    public void IptcStoredAsLongStaysLong()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Images, "tiff", "meta-exif.tif"));
        Assert.Equal(4, file[ValueField(file, TiffTags.Iptc) - 6]);
        (byte[] output, _) = Edit(file, m => m.SetKeywords("one", "three"));
        Assert.Equal(4, output[ValueField(output, TiffTags.Iptc) - 6]);
        Assert.Equal(["one", "three"], Raster.ReadMetadata(output).Iptc!.Keywords);
    }

    [Fact]
    public void AStreamThatCannotSeekIsEditedToo()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Images, "tiff", "rgb8-lzw.tif"));
        using MemoryStream destination = new();
        Raster.EditMetadata(new ForwardOnlyStream(file), destination, m => m.SetCopyright("Ada"));
        Assert.Equal(Edit(file, m => m.SetCopyright("Ada")).Output, destination.ToArray());
    }

    [Theory]
    [InlineData("meta-exif.tif")]
    [InlineData("pages3-bigtiff-be.tif")]
    public void TruncatedFilesEditOrFailAsEgamiErrors(string name)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Images, "tiff", name));
        for (int length = 0; length < file.Length; length += Math.Max(1, file.Length / 400))
        {
            try
            {
                Edit(file[..length], m => m.SetCopyright("Ada"));
            }
            catch (EgamiException)
            {
            }
        }
    }

    [Fact]
    public void AnEditAllocatesLittleMoreThanTheMetadata()
    {
        using Raster<Rgb8> raster = Gradient(1200, 800);
        raster.Metadata.IccProfile = new byte[60_000];
        raster.Metadata.SetCopyright("Ada");
        using MemoryStream source = new();
        raster.Save(source, TiffFormat.Info);
        byte[] file = source.ToArray();
        using MemoryStream destination = new(file.Length * 2);
        long allocated = 0;
        for (int i = 0; i < 3; i++)
        {
            destination.SetLength(0);
            long before = GC.GetAllocatedBytesForCurrentThread();
            Raster.EditMetadata(new MemoryStream(file), destination, m => m.SetCopyright("c"));
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        // Twice the metadata, and the size of the copy buffer for everything else.
        const long budget = (2L * 64 * 1024) + (128 * 1024);
        Assert.True(allocated < budget, $"{allocated:N0} bytes allocated for a {file.Length:N0}-byte file; the budget is {budget:N0}");
    }

    public static TheoryData<string> PhotoshopFiles() =>
        [.. Directory.EnumerateFiles(Path.Combine(Images, "psd"), "*.ps?").Select(p => Path.GetFileName(p)!).Order(StringComparer.Ordinal)];

    [Theory]
    [MemberData(nameof(PhotoshopFiles))]
    public void EditingEveryPhotoshopImageKeepsEverythingButTheResources(string name)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Images, "psd", name));
        (byte[] same, MetadataEditResult nothing) = Edit(file, _ => { });
        Assert.Equal(MetadataBlocks.None, nothing.ChangedBlocks);
        Assert.Equal(file, same);

        (byte[] output, MetadataEditResult result) = Edit(file, m =>
        {
            m.SetCopyright("Ada");
            m.Resolution = new Resolution(123, 45, ResolutionUnit.PerInch);
            m.Iptc = new IptcData();
            m.Iptc.Set(IptcKey.Byline, "Ada");
        });
        Assert.Equal(output.Length, result.BytesAfter);
        RasterMetadata read = Raster.ReadMetadata(output);
        Assert.Equal("Ada", read.XmpData!.Rights);
        Assert.Equal("Ada", Text(read, ExifKey.Copyright));
        Assert.Equal("Ada", read.Iptc!.Get(IptcKey.Byline));
        Assert.Equal(123, read.Resolution!.Value.X, 0.001);
        Assert.Equal(Raster.ReadMetadata(file).IccProfile.ToArray(), read.IccProfile.ToArray());
        AssertSameAroundResources(file, output);

        (byte[] twice, _) = Edit(output, m => m.SetCopyright("Grace"));
        Assert.Equal("Grace", Raster.ReadMetadata(twice).XmpData!.Rights);
        AssertSameAroundResources(file, twice);
    }

    [Theory]
    [InlineData("rgb8-rle.psd")]
    [InlineData("gray16-alpha.psb")]
    public void EveryPhotoshopBlockIsSetAndRemoved(string name)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Images, "psd", name));
        byte[] profile = new byte[3001];
        new Random(1).NextBytes(profile);
        (byte[] full, _) = Edit(file, m =>
        {
            m.IccProfile = profile;
            m.SetCopyright("Ada Lovelace");
            m.Iptc = new IptcData();
            m.Iptc.Set(IptcKey.Byline, "Ada Lovelace");
        });
        Assert.Equal(profile, Raster.ReadMetadata(full).IccProfile.ToArray());

        (byte[] bare, _) = Edit(full, m =>
        {
            m.IccProfile = default;
            m.Exif = null;
            m.Xmp = default;
            m.Iptc = null;
            m.Resolution = null;
        });
        RasterMetadata read = Raster.ReadMetadata(bare);
        Assert.True(read.IccProfile.IsEmpty);
        Assert.True(read.Xmp.IsEmpty);
        Assert.Null(read.Exif);
        Assert.Null(read.Iptc);
        Assert.Null(read.Resolution);
        Assert.Equal(-1, bare.AsSpan().IndexOf("Ada Lovelace"u8));
        AssertSameAroundResources(file, bare);
    }

    [Fact]
    public void TruncatedPhotoshopFilesEditOrFailAsEgamiErrors()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Images, "psd", "rgb8-rle.psd"));
        for (int length = 0; length < file.Length; length += Math.Max(1, file.Length / 400))
        {
            try
            {
                Edit(file[..length], m => m.SetCopyright("Ada"));
            }
            catch (EgamiException)
            {
            }
        }
    }

    [Fact]
    public void APhotoshopEditAllocatesLittleMoreThanTheMetadata()
    {
        // A file with 3 MB of image data behind its resources.
        byte[] file = File.ReadAllBytes(Path.Combine(Images, "psd", "rgb8-rle.psd"));
        byte[] large = [.. file, .. new byte[3_000_000]];
        using MemoryStream destination = new(large.Length * 2);
        long allocated = 0;
        for (int i = 0; i < 3; i++)
        {
            destination.SetLength(0);
            long before = GC.GetAllocatedBytesForCurrentThread();
            Raster.EditMetadata(new MemoryStream(large), destination, m => m.SetCopyright("c"));
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.InRange(allocated, 0, 256 * 1024);
    }

    // The header and color mode data, and everything after the image resources, byte for byte.
    private static void AssertSameAroundResources(byte[] before, byte[] after)
    {
        static (int Section, int End) Resources(byte[] file)
        {
            int section = 30 + BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(26));
            return (section, section + 4 + BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(section)));
        }

        (int section, int end) = Resources(before);
        (int newSection, int newEnd) = Resources(after);
        Assert.Equal(section, newSection);
        Assert.True(before.AsSpan(0, section).SequenceEqual(after.AsSpan(0, section)));
        Assert.True(before.AsSpan(end).SequenceEqual(after.AsSpan(newEnd)));
    }

    private static string Text(RasterMetadata metadata, ExifKey key) => metadata.Exif!.TryGet(key, out ExifEntry? entry) ? entry.AsString() : "";

    private static (byte[] Output, MetadataEditResult Result) Edit(byte[] source, Action<RasterMetadata> edit, MetadataEditOptions? options = null)
    {
        using MemoryStream destination = new();
        MetadataEditResult result = Raster.EditMetadata(new MemoryStream(source), destination, edit, options);
        return (destination.ToArray(), result);
    }

    private static byte[] Save(Action<RasterMetadata> metadata)
    {
        using Raster<Rgb8> raster = Gradient(48, 32);
        metadata(raster.Metadata);
        using MemoryStream stream = new();
        raster.Save(stream, TiffFormat.Info);
        return stream.ToArray();
    }

    private static Raster<Rgb8> Gradient(int width, int height)
    {
        Raster<Rgb8> raster = Raster.Create<Rgb8>(width, height);
        for (int y = 0; y < height; y++)
        {
            Span<Rgb8> row = raster.Row(y);
            for (int x = 0; x < width; x++)
            {
                row[x] = new Rgb8((byte)x, (byte)y, (byte)(x + y));
            }
        }

        return raster;
    }

    // Where the value field of an IFD0 entry is, in a little-endian classic TIFF.
    private static int ValueField(byte[] file, int tag)
    {
        int ifd = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(4));
        for (int i = 0; i < BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(ifd)); i++)
        {
            int at = ifd + 2 + (i * 12);
            if (BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(at)) == tag)
            {
                return at + 8;
            }
        }

        throw new InvalidOperationException($"No tag {tag}.");
    }

    // The strips and tiles of every page in the main chain are at the same offsets with the same bytes.
    private static void AssertNothingMoved(byte[] before, byte[] after)
    {
        bool little = before[0] == (byte)'I';
        ulong Read(byte[] file, long at, int size)
        {
            ulong value = 0;
            for (int i = 0; i < size; i++)
            {
                value |= (ulong)file[at + i] << (8 * (little ? i : size - 1 - i));
            }

            return value;
        }

        bool big = Read(before, 2, 2) == 43;
        int word = big ? 8 : 4;
        int data = 0;
        for (long ifd = (long)Read(before, big ? 8 : 4, word); ifd != 0;)
        {
            int count = (int)Read(before, ifd, big ? 8 : 2);
            long first = ifd + (big ? 8 : 2);
            Dictionary<int, ulong[]> tags = [];
            for (int i = 0; i < count; i++)
            {
                long at = first + (i * (big ? 20 : 12));
                int tag = (int)Read(before, at, 2);
                if (tag is not (273 or 279 or 324 or 325))
                {
                    continue;
                }

                int size = Read(before, at + 2, 2) switch { 3 => 2, 16 => 8, _ => 4 };
                int n = (int)Read(before, at + 4, word);
                long from = n * size <= word ? at + 4 + word : (long)Read(before, at + 4 + word, word);
                tags[tag] = [.. Enumerable.Range(0, n).Select(j => Read(before, from + (j * size), size))];
            }

            foreach ((int offsets, int lengths) in new[] { (273, 279), (324, 325) })
            {
                for (int i = 0; tags.TryGetValue(offsets, out ulong[]? starts) && i < starts.Length; i++)
                {
                    int start = (int)starts[i], length = (int)tags[lengths][i];
                    Assert.True(after.Length >= start + length && before.AsSpan(start, length).SequenceEqual(after.AsSpan(start, length)), $"data at {start}");
                    data += length;
                }
            }

            ifd = (long)Read(before, first + (count * (big ? 20 : 12)), word);
        }

        Assert.True(data > 0);
    }

    private static void AssertSamePages(byte[] expected, byte[] actual)
    {
        TiffReaderOptions all = new() { IncludeReducedPages = true };
        using RasterList before = Raster.LoadAll(expected, options: all);
        using RasterList after = Raster.LoadAll(actual, options: all);
        Assert.Equal(before.Count, after.Count);
        for (int i = 0; i < before.Count; i++)
        {
            using Raster<Rgba16> a = before[i].As<Rgba16>();
            using Raster<Rgba16> b = after[i].As<Rgba16>();
            Assert.Equal((a.Width, a.Height), (b.Width, b.Height));
            for (int y = 0; y < a.Height; y++)
            {
                Assert.True(a.Row(y).SequenceEqual(b.Row(y)), $"page {i}, row {y}");
            }
        }
    }

    private sealed class ForwardOnlyStream(byte[] data) : MemoryStream(data)
    {
        public override bool CanSeek => false;
    }
}

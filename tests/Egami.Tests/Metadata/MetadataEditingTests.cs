using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;

using Egami.Formats;
using Egami.Formats.Jpeg;
using Egami.Formats.Png;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Tests.Metadata;

public class MetadataEditingTests
{
    private static readonly string Images = Path.Combine(AppContext.BaseDirectory, "images");

    [Fact]
    public void AnEditThatChangesNothingCopiesEveryByte()
    {
        byte[] jpeg = Jpeg();
        (byte[] output, MetadataEditResult result) = Edit(jpeg, _ => { });
        Assert.Equal(jpeg, output);
        Assert.Equal(MetadataBlocks.None, result.ChangedBlocks);
        Assert.Equal(jpeg.Length, result.BytesBefore);
        Assert.Equal(jpeg.Length, result.BytesAfter);
    }

    [Fact]
    public void HelpersWriteExifAndXmpAndLeaveTheScanAlone()
    {
        byte[] jpeg = Jpeg();
        (byte[] output, MetadataEditResult result) = Edit(jpeg, m =>
        {
            m.SetCopyright("© Ada");
            m.SetArtist("Ada", "Grace");
            m.SetDescription("A gradient");
            m.SetKeywords("one", "two");
            m.SetRating(4);
            m.SetDateTaken(new DateTime(2026, 1, 2, 3, 4, 5), TimeSpan.FromHours(2));
        });

        Assert.Equal(Scan(jpeg), Scan(output));
        Assert.Equal(Pixels(jpeg), Pixels(output));
        Assert.Equal(MetadataBlocks.Exif | MetadataBlocks.Xmp, result.ChangedBlocks);
        Assert.Equal(output.Length, result.BytesAfter);
        RasterMetadata read = Raster.ReadMetadata(output);
        Assert.Equal("© Ada", read.Exif!.TryGet(ExifKey.Copyright, out ExifEntry? copyright) ? copyright.AsString() : null);
        Assert.Equal("Ada; Grace", read.Exif.TryGet(ExifKey.Artist, out ExifEntry? artist) ? artist.AsString() : null);
        Assert.Equal(new DateTime(2026, 1, 2, 3, 4, 5), read.Exif.DateTaken);
        Assert.Equal("© Ada", read.XmpData!.Rights);
        Assert.Equal(["Ada", "Grace"], read.XmpData.Creators);
        Assert.Equal(["one", "two"], read.XmpData.Keywords);
        Assert.Equal("A gradient", read.XmpData.Description);
        Assert.Equal(4, read.XmpData.Rating);
        Assert.Equal("2026-01-02T03:04:05+02:00", read.XmpData.GetText(new XmpName(XmpNamespaces.Photoshop, "DateCreated")));
        Assert.Null(read.Iptc);
    }

    [Fact]
    public void HelpersKeepExistingIptcInStepAndItsDigestMatching()
    {
        byte[] jpeg = Jpeg(m =>
        {
            IptcData iptc = new();
            iptc.Set(IptcKey.CopyrightNotice, "old");
            iptc.Add(IptcKey.Keywords, "stale");
            m.Iptc = iptc;
        });
        (byte[] output, _) = Edit(jpeg, m =>
        {
            m.SetCopyright("new");
            m.SetKeywords("fresh", new string('é', 40));
        });

        RasterMetadata read = Raster.ReadMetadata(output);
        Assert.Equal("new", read.Iptc!.Copyright);
        Assert.Equal(["fresh", new string('é', 32)], read.Iptc.Keywords);
        ReadOnlyMemory<byte> block = ((JpegDetails)read.FormatDetails!).PhotoshopResources;
#pragma warning disable CA5351 // Photoshop names MD5 for the IPTC digest.
        Assert.True(block.Span.IndexOf(MD5.HashData(read.Iptc.ToBytes().Span)) >= 0);
#pragma warning restore CA5351
    }

    [Fact]
    public void RemoveGpsRemovesExifAndXmpPositions()
    {
        byte[] jpeg = Jpeg(m =>
        {
            m.Exif!.Set(ExifKey.GpsLatitudeRef, "N");
            m.XmpData = new XmpData();
            m.XmpData.Set(new XmpName(XmpNamespaces.Exif, "GPSLatitude"), "59,54.0N");
            m.XmpData.Title = "kept";
        });
        (byte[] output, _) = Edit(jpeg, m => m.RemoveGps());

        RasterMetadata read = Raster.ReadMetadata(output);
        Assert.DoesNotContain(read.Exif!.Entries, e => e.Key.Ifd == ExifIfd.Gps);
        Assert.Equal(-1, output.AsSpan().IndexOf("GPSLatitude"u8));
        Assert.Equal("kept", read.XmpData!.Title);
    }

    [Fact]
    public void AnIccProfileIsReplacedInChunksAndRemoved()
    {
        byte[] jpeg = Jpeg();
        byte[] profile = new byte[200_000];
        new Random(1).NextBytes(profile);
        (byte[] with, MetadataEditResult result) = Edit(jpeg, m => m.IccProfile = profile);
        Assert.Equal(MetadataBlocks.Icc, result.ChangedBlocks);
        Assert.Equal(profile, Raster.ReadMetadata(with).IccProfile.ToArray());
        Assert.Equal(Scan(jpeg), Scan(with));

        (byte[] without, _) = Edit(with, m => m.IccProfile = default);
        Assert.Equal(jpeg, without);
    }

    [Fact]
    public void CommentsAreAddedAndRemovedAndOtherTextIsReported()
    {
        byte[] jpeg = Jpeg(m => m.Text.Add(new TextEntry("Comment", "first")));
        (byte[] output, MetadataEditResult result) = Edit(jpeg, m =>
        {
            m.Text.Add(new TextEntry("Comment", "second"));
            m.Text.Add(new TextEntry("Title", "no place"));
        });
        Assert.Equal(["first", "second"], Raster.ReadMetadata(output).Text.Select(t => t.Value));
        Assert.Contains(result.Warnings, w => w.Id == "Metadata.TextNotStored");

        (byte[] cleared, _) = Edit(output, m => m.Text.Clear());
        Assert.Empty(Raster.ReadMetadata(cleared).Text);
    }

    [Fact]
    public void ResolutionIsSetInJfifAndInExifTagsThatExist()
    {
        byte[] jpeg = Jpeg(m => m.Exif!.Set(ExifKey.XResolution, new ExifFraction(72, 1)));
        (byte[] output, _) = Edit(jpeg, m => m.Resolution = new Resolution(300, 150, ResolutionUnit.PerInch));
        RasterMetadata read = Raster.ReadMetadata(output);
        Assert.Equal(new Resolution(300, 150, ResolutionUnit.PerInch), read.Resolution);
        Assert.True(read.Exif!.TryGet(ExifKey.XResolution, out ExifEntry? x));
        Assert.Equal(new ExifFraction(300, 1), x.AsFraction());
        Assert.Equal(Pixels(jpeg), Pixels(output));
    }

    [Theory]
    [InlineData("uhdr-default.jpg")]
    [InlineData("uhdr-gamma.jpg")]
    [InlineData("uhdr-mono-map.jpg")]
    [InlineData("adobe-xmp.jpg")]
    [InlineData("apple-gainmap-new.jpg")]
    [InlineData("apple-gainmap-old.jpg")]
    public void LaterImagesAreStillFoundWhenTheSegmentsBeforeThemGrowAndShrink(string name)
    {
        byte[] jpeg = File.ReadAllBytes(Path.Combine(Images, "gainmap", name));
        using Raster before = Raster.Load(jpeg);

        (byte[] grown, _) = Edit(jpeg, m =>
        {
            m.SetCopyright(new string('c', 5000));
            m.Text.Add(new TextEntry("Comment", new string('x', 9000)));
        });
        (byte[] shrunk, _) = Edit(grown, m => m.Text.Clear());

        foreach (byte[] output in new[] { grown, shrunk })
        {
            using Raster after = Raster.Load(output);
            Assert.Equal(before.Metadata.GainMap is null, after.Metadata.GainMap is null);
            Assert.Equal(SecondPixels(jpeg), SecondPixels(output));

            // The index points at each later image, and the first image's size changes with the file's. (Apple writes a first size
            // 70 bytes too big; it stays that much too big.)
            MpfData source = ((JpegDetails)Raster.ReadMetadata(jpeg).FormatDetails!).MultiPicture!;
            MpfData index = ((JpegDetails)Raster.ReadMetadata(output).FormatDetails!).MultiPicture!;
            Assert.Equal(source.Images[0].Length + output.Length - jpeg.Length, index.Images[0].Length);
            Assert.All(index.Images.Skip(1), image =>
            {
                Assert.Equal([0xFF, 0xD8], output.AsSpan((int)image.Offset, 2).ToArray());
                Assert.Equal([0xFF, 0xD9], output.AsSpan((int)(image.Offset + image.Length) - 2, 2).ToArray());
            });
        }
    }

    [Theory]
    [InlineData("uhdr-default.jpg")]
    [InlineData("adobe-xmp.jpg")]
    [InlineData("apple-gainmap-new.jpg")]
    public void WithoutOtherDataOnlyTheFirstImageAndItsMetadataRemain(string name)
    {
        byte[] jpeg = File.ReadAllBytes(Path.Combine(Images, "gainmap", name));
        MpfData source = ((JpegDetails)Raster.ReadMetadata(jpeg).FormatDetails!).MultiPicture!;

        (byte[] output, MetadataEditResult result) = Edit(jpeg, _ => { }, new MetadataEditOptions { KeepOtherData = false });

        Assert.True(result.DroppedOtherData);
        Assert.Equal(MetadataBlocks.None, result.ChangedBlocks);
        Assert.Empty(result.Warnings);
        Assert.Equal((jpeg.Length, output.Length), (result.BytesBefore, result.BytesAfter));
        Assert.True(output.Length < jpeg.Length - source.Images[1].Length);
        Assert.Equal([0xFF, 0xD9], output[^2..]);
        Assert.Null(((JpegDetails)Raster.ReadMetadata(output).FormatDetails!).MultiPicture);
        Assert.Equal(Pixels(jpeg), Pixels(output));
        Assert.False(Edit(output, _ => { }, new MetadataEditOptions { KeepOtherData = false }).Result.DroppedOtherData);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WithoutOtherDataSegmentsAreDroppedBeforeAndBetweenScansAndAfterTheImage(bool progressive)
    {
        using Raster<Rgb8> raster = Gradient(640, 480);
        Fill(raster.Metadata);
        using MemoryStream stream = new();
        raster.Save(stream, JpegFormat.Info, new JpegWriterOptions { Progressive = progressive });
        byte[] plain = stream.ToArray();
        byte[] camera = [0xFF, 0xE4, 0x00, 0x08, (byte)'M', (byte)'a', (byte)'k', (byte)'e', (byte)'r', 0];
        byte[] comment = [0xFF, 0xFE, 0x00, 0x04, (byte)'h', (byte)'i'];

        // A camera's segment after SOI; in a progressive file also a comment before the second scan; and data after the EOI.
        int second = plain.AsSpan().LastIndexOf([(byte)0xFF, (byte)0xDA]);
        byte[] jpeg = progressive
            ? [.. plain[..2], .. camera, .. plain[2..second], .. comment, .. camera, .. plain[second..], .. "trailer"u8]
            : [.. plain[..2], .. camera, .. plain[2..], .. "trailer"u8];

        (byte[] kept, MetadataEditResult unchanged) = Edit(jpeg, _ => { });
        (byte[] output, MetadataEditResult result) = Edit(jpeg, _ => { }, new MetadataEditOptions { KeepOtherData = false });

        Assert.Equal(jpeg, kept);
        Assert.False(unchanged.DroppedOtherData);
        Assert.True(result.DroppedOtherData);
        Assert.Equal(plain, output);
    }

    [Fact]
    public void ANewExifBlockSaysWhereTheChromaSits()
    {
        (byte[] output, _) = Edit(Jpeg(m => m.Exif = null), m => m.SetCopyright("Ada"));

        RasterMetadata read = Raster.ReadMetadata(output);

        Assert.True(read.Exif!.TryGet(new ExifKey(0x0213, ExifIfd.Primary), out ExifEntry? positioning));
        Assert.Equal(1, positioning.AsInteger());
    }

    [Fact]
    public void XmpPaddedWithZeroBytesKeepsItsPropertiesThroughAnEdit()
    {
        // As Fujifilm cameras write it: the packet fills the reserved size with zero bytes.
        XmpData rated = new() { Rating = 3 };
        byte[] padded = [.. rated.ToBytes().Span, 0, 0];
        byte[] jpeg = Jpeg(m => m.Xmp = padded);

        (byte[] output, MetadataEditResult result) = Edit(jpeg, m => m.SetCopyright("Ada"));

        Assert.Equal(3, Raster.ReadMetadata(jpeg).XmpData!.Rating);
        Assert.Equal(3, Raster.ReadMetadata(output).XmpData!.Rating);
        Assert.DoesNotContain(result.Warnings, w => w.Id is "Xmp.Damaged" or "Metadata.XmpReplaced");
    }

    [Fact]
    public void XmpTooBigForOneSegmentIsSplitAndReadBackWhole()
    {
        string[] keywords = [.. Enumerable.Range(0, 5000).Select(i => $"keyword number {i}")];
        (byte[] output, _) = Edit(Jpeg(), m =>
        {
            m.XmpData = new XmpData { Title = "small" };
            m.SetKeywords(keywords);
        });

        RasterMetadata read = Raster.ReadMetadata(output);
        Assert.Equal(keywords, read.XmpData!.Keywords);
        Assert.Equal("small", read.XmpData.Title);
        using (Raster loaded = Raster.Load(output))
        {
            Assert.False(((JpegDetails)loaded.Metadata.FormatDetails!).ExtendedXmp.IsEmpty);
        }

        (byte[] unchanged, _) = Edit(output, _ => { });
        Assert.Equal(output, unchanged);

        (byte[] again, _) = Edit(output, m => m.SetCopyright("c"));
        Assert.Equal(keywords, Raster.ReadMetadata(again).XmpData!.Keywords);

        // Metadata read and given back says the same, so nothing is rewritten.
        using MemoryStream destination = new();
        Raster.EditMetadata(new MemoryStream(output), destination, Raster.ReadMetadata(output));
        Assert.Equal(output, destination.ToArray());
    }

    [Fact]
    public void AHelperOnALoadedRasterDoesNotLeaveTheOldExtendedPartBehind()
    {
        (byte[] large, _) = Edit(Jpeg(), m =>
        {
            m.XmpData = new XmpData();
            m.SetKeywords([.. Enumerable.Range(0, 5000).Select(i => $"keyword number {i}")]);
        });
        using Raster raster = Raster.Load(large);
        raster.Metadata.SetKeywords("only");
        using MemoryStream saved = new();
        raster.Save(saved, JpegFormat.Info);
        Assert.Equal(-1, saved.ToArray().AsSpan().IndexOf("keyword number 1"u8));
    }

    [Fact]
    public void BlocksNotSelectedKeepTheirBytes()
    {
        byte[] jpeg = Jpeg();
        (byte[] output, MetadataEditResult result) = Edit(jpeg, m => m.SetCopyright("c"), new MetadataEditOptions { Blocks = MetadataBlocks.Xmp });
        Assert.Equal(MetadataBlocks.Xmp, result.ChangedBlocks);
        Assert.False(Raster.ReadMetadata(output).Exif!.TryGet(ExifKey.Copyright, out _));
    }

    [Fact]
    public void ResolutionAloneLeavesOtherExifEditsOut()
    {
        byte[] jpeg = Jpeg(m => m.Exif!.Set(ExifKey.XResolution, new ExifFraction(72, 1)));
        (byte[] output, _) = Edit(jpeg, m =>
        {
            m.SetCopyright("c");
            m.Resolution = new Resolution(300, 300, ResolutionUnit.PerInch);
        }, new MetadataEditOptions { Blocks = MetadataBlocks.Resolution });

        ExifData exif = Raster.ReadMetadata(output).Exif!;
        Assert.False(exif.TryGet(ExifKey.Copyright, out _));
        Assert.Equal(300, exif.TryGet(ExifKey.XResolution, out ExifEntry? x) ? x.AsDouble() : 0, 6);
    }

    [Fact]
    public void GivenMetadataReplacesTheSelectedBlocks()
    {
        byte[] source = Jpeg(m => m.Text.Add(new TextEntry("Comment", "gone")));
        RasterMetadata given = new() { XmpData = new XmpData { Title = "given" } };
        using MemoryStream destination = new();
        Raster.EditMetadata(new MemoryStream(source), destination, given, new MetadataEditOptions { Blocks = MetadataBlocks.Xmp | MetadataBlocks.Text });

        RasterMetadata read = Raster.ReadMetadata(destination.ToArray());
        Assert.Equal("given", read.XmpData!.Title);
        Assert.Empty(read.Text);
        Assert.NotNull(read.Exif);
    }

    [Fact]
    public void TheThumbnailCanBeDropped()
    {
        using Raster<Rgb8> small = Gradient(32, 24);
        byte[] jpeg = Jpeg(m => m.Exif!.SetThumbnail(small));
        (byte[] output, MetadataEditResult result) = Edit(jpeg, _ => { }, new MetadataEditOptions { KeepExifThumbnail = false });
        Assert.Equal(MetadataBlocks.Exif, result.ChangedBlocks);
        Assert.True(Raster.ReadMetadata(output).Exif!.Thumbnail.IsEmpty);
    }

    [Fact]
    public void ContentCredentialsAreKeptWithAWarning()
    {
        byte[] jpeg = Jpeg();
        byte[] box = [0xFF, 0xEB, 0, 16, (byte)'J', (byte)'P', 0, 1, 0, 0, 0, 1, (byte)'c', (byte)'2', (byte)'p', (byte)'a', 0, 0];
        byte[] signed = [.. jpeg.AsSpan(0, 2), .. box, .. jpeg.AsSpan(2)];
        (byte[] output, MetadataEditResult result) = Edit(signed, m => m.SetCopyright("c"));
        Assert.Contains(result.Warnings, w => w.Id == "Metadata.ContentCredentialsInvalid");
        Assert.True(output.AsSpan().IndexOf(box) >= 0);
    }

    [Fact]
    public void AFileIsReplacedWholeOrNotAtAll()
    {
        string folder = Directory.CreateTempSubdirectory("egami-metadata").FullName;
        try
        {
            string path = Path.Combine(folder, "photo.jpg");
            byte[] jpeg = Jpeg();
            File.WriteAllBytes(path, jpeg);

            Assert.Throws<InvalidTimeZoneException>(() => Raster.EditMetadata(path, _ => throw new InvalidTimeZoneException()));
            Assert.Equal(jpeg, File.ReadAllBytes(path));

            DateTime written = File.GetLastWriteTimeUtc(path);
            Assert.Equal(MetadataBlocks.None, Raster.EditMetadata(path, _ => { }).ChangedBlocks);
            Assert.Equal(written, File.GetLastWriteTimeUtc(path));

            Raster.EditMetadata(path, m => m.SetCopyright("c"));
            Assert.Equal("c", Raster.ReadMetadata(path).XmpData!.Rights);
            Assert.Equal([path], Directory.GetFiles(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void ARefusedChangeOfModeMattersOnlyWhereItWouldLeaveTheFileMoreOpen()
    {
        const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        const UnixFileMode Shared = Private | UnixFileMode.GroupRead;
        static void Refuse() => throw new UnauthorizedAccessException();

        ReplacementFile.ChangeMode(Private, Private, Refuse);
        ReplacementFile.ChangeMode(Private, Shared, Refuse);
        Assert.Throws<UnauthorizedAccessException>(() => ReplacementFile.ChangeMode(Shared, Private, Refuse));

        int changes = 0;
        ReplacementFile.ChangeMode(Shared, Private, () => changes++);
        Assert.Equal(1, changes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheNewFileIsKeptWhenAFailedReplaceLeavesNoTarget(bool targetGone)
    {
        string folder = Directory.CreateTempSubdirectory("egami-replace").FullName;
        try
        {
            string target = Path.Combine(folder, "picture"), temporary = target + ".tmp";
            File.WriteAllText(target, "old");
            File.WriteAllText(temporary, "new");

            Assert.Throws<IOException>(() => Raster.ReplaceWithTemporary(temporary, target, (_, to) =>
            {
                if (targetGone)
                {
                    File.Delete(to);
                }

                throw new IOException();
            }));

            Assert.Equal(targetGone, File.Exists(temporary));
            Assert.Equal(targetGone ? "new" : "old", File.ReadAllText(targetGone ? temporary : target));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void NoCopyIsLeftWhenThereWasNoTargetToLose()
    {
        string folder = Directory.CreateTempSubdirectory("egami-replace").FullName;
        try
        {
            // A folder of the target's name: no file is there, and none can be moved there.
            string target = Path.Combine(folder, "picture"), temporary = target + ".tmp";
            Directory.CreateDirectory(target);
            File.WriteAllText(temporary, "new");

            Assert.ThrowsAny<IOException>(() => Raster.ReplaceWithTemporary(temporary, target));

            Assert.False(File.Exists(temporary));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // Where files have modes, the copy written beside a private picture is as private, and so is the picture afterwards.
    [Fact]
    public void AnEditKeepsAPrivateFilePrivateThroughout()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        string folder = Directory.CreateTempSubdirectory("egami-metadata").FullName;
        try
        {
            string path = Path.Combine(folder, "photo.jpg");
            File.WriteAllBytes(path, Jpeg());
            File.SetUnixFileMode(path, Private);
            UnixFileMode copy = UnixFileMode.None;

            Raster.EditMetadata(path, m =>
            {
                copy = OperatingSystem.IsWindows() ? Private : File.GetUnixFileMode(Assert.Single(Directory.GetFiles(folder), f => f != path));
                m.SetCopyright("c");
            });

            Assert.Equal(Private, copy);
            Assert.Equal(Private, File.GetUnixFileMode(path));

            JpegTransform.Apply(path, path, new JpegTransformOptions { Operation = JpegTransformOperation.Rotate180 });
            Assert.Equal(Private, File.GetUnixFileMode(path));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // Windows does not let a file that is being read be deleted.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NoCopyIsLeftWhenThePictureGoesAwayAndNothingReplacesIt(bool fails)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = Directory.CreateTempSubdirectory("egami-metadata").FullName;
        try
        {
            string path = Path.Combine(folder, "photo.jpg");
            File.WriteAllBytes(path, Jpeg());

            Exception? failure = Record.Exception(() => Raster.EditMetadata(path, _ =>
            {
                File.Delete(path);
                if (fails)
                {
                    throw new InvalidOperationException();
                }
            }));

            Assert.Equal(fails, failure is InvalidOperationException);
            Assert.Empty(Directory.GetFiles(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // A link to nothing has no mode to keep: the result takes its place.
    [Theory]
    [InlineData("gone.jpg")]
    [InlineData("gone/gone.jpg")]
    public void ALosslessTransformReplacesALinkToNothing(string linksTo)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = Directory.CreateTempSubdirectory("egami-metadata").FullName;
        try
        {
            string source = Path.Combine(folder, "photo.jpg"), link = Path.Combine(folder, "turned.jpg");
            File.WriteAllBytes(source, Jpeg());
            File.CreateSymbolicLink(link, Path.Combine(folder, linksTo));

            JpegTransform.Apply(source, link, new JpegTransformOptions { Operation = JpegTransformOperation.Rotate180 });

            Assert.Null(File.ResolveLinkTarget(link, returnFinalTarget: false));
            Assert.True(new FileInfo(link).Length > 0);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void OtherFormatsAreRefused()
    {
        using Raster<Rgb8> raster = Gradient(4, 4);
        using MemoryStream bmp = new();
        raster.Save(bmp, Egami.Formats.Bmp.BmpFormat.Info);
        UnsupportedFormatException e = Assert.Throws<UnsupportedFormatException>(() => Edit(bmp.ToArray(), _ => { }));
        Assert.Contains("BMP", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DamagedFilesFailAsEgamiErrors()
    {
        byte[] jpeg = Jpeg(m => m.Text.Add(new TextEntry("Comment", "c")));
        int header = jpeg.Length - Scan(jpeg).Length;
        Random random = new(7);
        for (int i = 0; i < 2000; i++)
        {
            byte[] damaged = i < header ? jpeg[..i] : [.. jpeg];
            if (i >= header)
            {
                damaged[random.Next(header)] = (byte)random.Next(256);
            }

            try
            {
                Edit(damaged, m => m.SetCopyright("c"));
            }
            catch (Exception e) when (e is EgamiException or InvalidOperationException)
            {
            }
        }
    }

    [Fact]
    public void ReadMetadataMatchesLoadInEveryFormatEgamiWrites()
    {
        using Raster<Rgb8> raster = Gradient(16, 12);
        Fill(raster.Metadata);
        raster.Metadata.Resolution = new Resolution(100, 100, ResolutionUnit.PerInch);
        raster.Metadata.Text.Add(new TextEntry("Comment", "text"));
        foreach (FormatInfo format in EgamiContext.Default.Formats.Where(f => f.Writer is not null && f.Reader is not null))
        {
            using MemoryStream stream = new();
            raster.Save(stream, format);
            byte[] bytes = stream.ToArray();
            using Raster loaded = Raster.Load(bytes);

            RasterMetadata read = Assert.IsType<RasterMetadata>(Raster.ReadMetadata(bytes));

            RasterMetadata expected = loaded.Metadata;
            Assert.True(expected.FormatName == read.FormatName, format.Name);
            Assert.True(expected.Resolution == read.Resolution, format.Name);
            Assert.True(expected.Text.SequenceEqual(read.Text), format.Name);
            Assert.True(expected.IccProfile.Span.SequenceEqual(read.IccProfile.Span), format.Name);
            Assert.True(expected.Xmp.Span.SequenceEqual(read.Xmp.Span), format.Name);
            Assert.True((expected.Exif?.ToBytes() ?? default).Span.SequenceEqual((read.Exif?.ToBytes() ?? default).Span), format.Name);
            Assert.True((expected.Iptc?.ToBytes() ?? default).Span.SequenceEqual((read.Iptc?.ToBytes() ?? default).Span), format.Name);
        }
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void ReadMetadataMatchesLoadForEveryCommittedImage()
    {
        List<string> differences = [];
        foreach (string path in Directory.EnumerateFiles(Images, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            if (new FileInfo(path).Length > 4_000_000)
            {
                continue;
            }

            byte[] bytes = File.ReadAllBytes(path);
            RasterMetadata expected;
            try
            {
                using Raster loaded = Raster.Load(bytes);
                expected = loaded.Metadata;
            }
            catch (Exception e) when (e is EgamiException or NotSupportedException)
            {
                continue;
            }

            try
            {
                RasterMetadata read = Raster.ReadMetadata(bytes);
                string different = string.Join(',', new (string Name, bool Same)[]
                {
                    ("format", expected.FormatName == read.FormatName),
                    ("resolution", expected.Resolution == read.Resolution),
                    ("text", expected.Text.SequenceEqual(read.Text)),
                    ("icc", expected.IccProfile.Span.SequenceEqual(read.IccProfile.Span)),
                    ("xmp", expected.Xmp.Span.SequenceEqual(read.Xmp.Span)),
                    ("exif", (expected.Exif?.ToBytes() ?? default).Span.SequenceEqual((read.Exif?.ToBytes() ?? default).Span)),
                    ("iptc", (expected.Iptc?.ToBytes() ?? default).Span.SequenceEqual((read.Iptc?.ToBytes() ?? default).Span)),
                }.Where(c => !c.Same).Select(c => c.Name));
                if (different.Length > 0)
                {
                    differences.Add($"{Path.GetRelativePath(Images, path)} ({expected.FormatName}): {different}");
                }
            }
            catch (Exception e)
            {
                differences.Add($"{Path.GetRelativePath(Images, path)}: {e.GetType().Name} {e.Message}");
            }
        }

        Assert.True(differences.Count == 0, string.Join('\n', differences.Take(60)));
    }

    [Fact]
    public async Task ReadMetadataNeedsNoPixels()
    {
        byte[] jpeg = Jpeg();
        byte[] cut = jpeg[..(jpeg.Length - Scan(jpeg).Length + 20)];
        Assert.NotNull((await Raster.ReadMetadataAsync(new MemoryStream(cut), cancellationToken: TestContext.Current.CancellationToken)).Exif);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void EditingAPhotoInMemoryTakesMilliseconds()
    {
        using Raster<Rgb8> raster = Gradient(4000, 3000);
        Fill(raster.Metadata);
        using MemoryStream stream = new();
        raster.Save(stream, JpegFormat.Info);
        byte[] jpeg = stream.ToArray();
        using MemoryStream destination = new(jpeg.Length * 2);
        TimeSpan best = TimeSpan.MaxValue;
        for (int i = 0; i < 20; i++)
        {
            destination.SetLength(0);
            Stopwatch watch = Stopwatch.StartNew();
            Raster.EditMetadata(new MemoryStream(jpeg), destination, m => m.SetCopyright("c"));
            best = watch.Elapsed < best ? watch.Elapsed : best;
        }

        Assert.True(best < TimeSpan.FromMilliseconds(2), $"{best.TotalMilliseconds:F2} ms for {jpeg.Length:N0} bytes");
    }

    [Fact]
    public void AnEditAllocatesLittleMoreThanTheMetadata()
    {
        byte[] jpeg = Jpeg(metadata =>
        {
            byte[] thumbnail = new byte[40_000];
            thumbnail[0] = 0xFF;
            thumbnail[1] = 0xD8;
            metadata.Exif!.SetThumbnail(thumbnail);
            metadata.IccProfile = new byte[60_000];
        });
        int header = jpeg.AsSpan().IndexOf([(byte)0xFF, (byte)0xDA]);
        using MemoryStream destination = new(jpeg.Length * 2);
        long allocated = 0;
        for (int i = 0; i < 3; i++)
        {
            destination.SetLength(0);
            long before = GC.GetAllocatedBytesForCurrentThread();
            Raster.EditMetadata(new MemoryStream(jpeg), destination, m => m.SetCopyright("c"));
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        // Twice the metadata, and the size of the copy buffer for everything else.
        long budget = (2L * header) + (128 * 1024);
        Assert.True(allocated < budget, $"{allocated:N0} bytes allocated for {header:N0} bytes of header; the budget is {budget:N0}");
    }

    private static (byte[] Output, MetadataEditResult Result) Edit(byte[] source, Action<RasterMetadata> edit, MetadataEditOptions? options = null)
    {
        using MemoryStream destination = new();
        MetadataEditResult result = Raster.EditMetadata(new MemoryStream(source), destination, edit, options);
        return (destination.ToArray(), result);
    }

    private static byte[] Jpeg(Action<RasterMetadata>? metadata = null)
    {
        using Raster<Rgb8> raster = Gradient(48, 32);
        Fill(raster.Metadata);
        metadata?.Invoke(raster.Metadata);
        using MemoryStream stream = new();
        raster.Save(stream, JpegFormat.Info);
        return stream.ToArray();
    }

    private static void Fill(RasterMetadata metadata)
    {
        ExifData exif = new();
        exif.Set(ExifKey.Make, "Egami");
        exif.Set(ExifKey.DateTimeOriginal, "2020:01:01 10:00:00");
        metadata.Exif = exif;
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

    // Everything from the first start-of-scan marker after the header's segments to the end.
    private static byte[] Scan(byte[] jpeg)
    {
        int at = 2;
        while (jpeg[at + 1] != 0xDA)
        {
            at += 2 + BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(at + 2));
        }

        return jpeg[at..];
    }

    private static byte[] Pixels(byte[] jpeg, ReaderOptions? options = null)
    {
        using Raster<Rgb8> raster = Raster.Load<Rgb8>(jpeg, options: options);
        byte[] bytes = new byte[raster.Width * raster.Height * 3];
        for (int y = 0; y < raster.Height; y++)
        {
            System.Runtime.InteropServices.MemoryMarshal.AsBytes(raster.Row(y)).CopyTo(bytes.AsSpan(y * raster.Width * 3));
        }

        return bytes;
    }

    private static byte[] SecondPixels(byte[] jpeg) => Pixels(jpeg, new JpegReaderOptions { MultiPictureIndex = 1 });
}

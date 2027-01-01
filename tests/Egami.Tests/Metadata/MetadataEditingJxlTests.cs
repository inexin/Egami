using System.Buffers.Binary;

using Egami.Formats;
using Egami.Formats.Jxl;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Tests.Metadata;

// Raster.EditMetadata for JPEG XL: bare codestreams and the container.
public class MetadataEditingJxlTests
{
    private static readonly string Images = Path.Combine(AppContext.BaseDirectory, "images", "jxl");

    public static TheoryData<string> Files() =>
        [.. Directory.EnumerateFiles(Images, "*.jxl").Select(p => Path.GetFileName(p)).Order(StringComparer.Ordinal)];

    [Theory]
    [MemberData(nameof(Files))]
    public void EditingEveryTestImageKeepsItsCodestream(string name)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Images, name));
        RasterMetadata original = Raster.ReadMetadata(file);
        (byte[] same, MetadataEditResult nothing) = Edit(file, _ => { });
        Assert.Equal(MetadataBlocks.None, nothing.ChangedBlocks);
        Assert.Equal(file, same);

        (byte[] output, MetadataEditResult result) = Edit(file, m =>
        {
            m.SetCopyright("Ada");
            m.SetDescription("A test");
        });
        Assert.Equal(file.Length, result.BytesBefore);
        Assert.Equal(output.Length, result.BytesAfter);
        RasterMetadata read = Raster.ReadMetadata(output);
        Assert.Equal("Ada", read.XmpData!.Rights);
        Assert.Equal("Ada", read.Exif!.TryGet(ExifKey.Copyright, out ExifEntry? copyright) ? copyright.AsString() : null);
        Assert.Equal(original.Exif?.Orientation ?? ImageOrientation.Normal, read.Exif.Orientation);
        Assert.Equal(original.IccProfile.ToArray(), read.IccProfile.ToArray());
        Assert.Equal(Codestream(file), Codestream(output));

        (byte[] twice, _) = Edit(output, m => m.SetCopyright("Eve"));
        (byte[] thrice, _) = Edit(twice, m => m.SetCopyright("Ida"));
        Assert.Equal("Ida", Raster.ReadMetadata(thrice).XmpData!.Rights);
        Assert.Equal(twice.Length, thrice.Length);
        Assert.Single(Boxes(thrice), b => b.Type == "Exif");
        Assert.Single(Boxes(thrice), b => b.Type == "xml ");

        (byte[] removed, _) = Edit(thrice, m =>
        {
            m.Exif = null;
            m.Xmp = default;
        });
        Assert.DoesNotContain(Boxes(removed), b => b.Type is "Exif" or "xml " or "brob");
        Assert.Equal(Codestream(file), Codestream(removed));
    }

    // A JPEG XL file may hold several xml boxes: the first is the XMP, the rest are other documents.
    [Fact]
    public void ChangingTheXmpKeepsTheOtherXmlBoxes()
    {
        byte[] bare = File.ReadAllBytes(Path.Combine(Images, "duck-d1.jxl"));
        (byte[] wrapped, _) = Edit(bare, m => m.XmpData = new XmpData { Rights = "Ada" });
        byte[] other = [0, 0, 0, 12, .. "xml <a/>"u8];
        int at = wrapped.AsSpan().IndexOf("jxlc"u8) - 4;

        (byte[] edited, _) = Edit([.. wrapped[..at], .. other, .. wrapped[at..]], m => m.SetCopyright("Eve"));
        Assert.Equal("Eve", Raster.ReadMetadata(edited).XmpData!.Rights);
        Assert.Equal("<a/>"u8.ToArray(), Boxes(edited).Where(b => b.Type == "xml ").Last().Content);
        Assert.Equal(2, Boxes(edited).Count(b => b.Type == "xml "));

        (byte[] removed, _) = Edit(edited, m => m.Xmp = default);
        Assert.DoesNotContain(Boxes(removed), b => b.Type == "xml ");
    }

    [Theory]
    [InlineData("duck-d1.jxl")]
    [InlineData("duck-small-lossless-e9.jxl")]
    public void ABareCodestreamIsWrappedUnchanged(string name)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Images, name));
        Assert.Equal(0xFF, file[0]);
        (byte[] output, _) = Edit(file, m => m.SetCopyright("Ada"));
        Assert.Equal(["JXL ", "ftyp", "Exif", "xml ", "jxlc"], Boxes(output).Select(b => b.Type));
        Assert.Equal(file, Boxes(output)[^1].Content);
        using Raster<Rgba8> before = Raster.Load<Rgba8>(file);
        using Raster<Rgba8> after = Raster.Load<Rgba8>(output);
        for (int y = 0; y < before.Height; y++)
        {
            Assert.True(before.Frames[0].Plane.Row(y).SequenceEqual(after.Frames[0].Plane.Row(y)), $"row {y}");
        }
    }

    [Fact]
    public void JpegReconstructionIsDroppedWhenItsExifChanges()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Images, "jpeg-exif-tags.jxl"));
        Assert.Contains(Boxes(file), b => b.Type == "jbrd");
        (byte[] output, MetadataEditResult result) = Edit(file, m => m.SetCopyright("Ada"));
        Assert.Contains(result.Warnings, w => w.Id == "Metadata.JpegReconstructionDropped");
        Assert.DoesNotContain(Boxes(output), b => b.Type == "jbrd");
    }

    [Fact]
    public void JpegReconstructionIsKeptWhenTheJpegHadNoMetadata()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Images, "jpeg-duck-420.jxl"));
        Assert.DoesNotContain(Boxes(file), b => b.Type is "Exif" or "xml " or "brob");
        (byte[] output, _) = Edit(file, m => m.SetCopyright("Ada"));
        (byte[] twice, MetadataEditResult result) = Edit(output, m => m.SetCopyright("Eve"));
        Assert.DoesNotContain(result.Warnings, w => w.Id == "Metadata.JpegReconstructionDropped");
        Assert.Equal(Jpeg(file), Jpeg(twice));
    }

    [Fact]
    public void TheOrientationAndProfileStayInTheCodestream()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Images, "jpeg-exif-orientation-6.jxl"));
        (byte[] output, MetadataEditResult result) = Edit(file, m =>
        {
            m.SetOrientation(ImageOrientation.Rotate180);
            m.IccProfile = new byte[128];
        });
        Assert.False(result.ChangedBlocks.HasFlag(MetadataBlocks.Icc));
        Assert.Contains(result.Warnings, w => w.Id == "Metadata.OrientationNotStored");
        Assert.Contains(result.Warnings, w => w.Id == "Metadata.IccNotStored" && w.Message.Contains("codestream", StringComparison.Ordinal));
        Assert.Equal(Raster.Probe(file).Orientation, Raster.ReadMetadata(output).Exif!.Orientation);
        Assert.Equal(Codestream(file), Codestream(output));
    }

    [Fact]
    public void BlocksFiltersWhatChanges()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Images, "jpeg-exif-tags-brob.jxl"));
        (byte[] output, MetadataEditResult result) = Edit(file, m => m.SetCopyright("Ada"), new MetadataEditOptions { Blocks = MetadataBlocks.Xmp });
        Assert.Equal(MetadataBlocks.Xmp, result.ChangedBlocks);
        Assert.Equal("Ada", Raster.ReadMetadata(output).XmpData!.Rights);
        Assert.Equal(Raster.ReadMetadata(file).Exif!.ToBytes().ToArray(), Raster.ReadMetadata(output).Exif!.ToBytes().ToArray());
    }

    [Theory]
    [InlineData("jpeg-exif-tags.jxl")]
    [InlineData("jpeg-exif-tags-brob.jxl")]
    [InlineData("duck-d1.jxl")]
    public void DamagedFilesFailWithEgamiExceptions(string name)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Images, name));
        Random random = new(7);
        int header = Math.Min(file.Length, 600);
        for (int i = 0; i < 2000; i++)
        {
            byte[] damaged = [.. file];
            int at = random.Next(header);
            if (i % 3 == 0)
            {
                damaged[at] = (byte)random.Next(256);
            }
            else if (i % 3 == 1)
            {
                BinaryPrimitives.WriteUInt32BigEndian(damaged.AsSpan(Math.Min(at, damaged.Length - 4)), i % 2 == 0 ? uint.MaxValue : (uint)random.Next(32));
            }
            else
            {
                damaged = damaged[..at];
            }

            try
            {
                Edit(damaged, m => m.SetCopyright("Ada"));
            }
            catch (EgamiException)
            {
            }
        }
    }

    [Theory]
    [InlineData("jpeg-exif-tags.jxl")]
    [InlineData("camera-pixel2xl-acescg-lossless.jxl")]
    public void AnEditAllocatesLittleMoreThanReadingTheMetadata(string name)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Images, name));
        long reading = Allocated(() => Raster.ReadMetadata(file));
        long editing = Allocated(() => Raster.EditMetadata(new MemoryStream(file), Stream.Null, m => m.SetCopyright("Ada")));
        Assert.InRange(editing - reading, long.MinValue, 100_000);

        static long Allocated(Action action)
        {
            action();
            action();
            long before = GC.GetAllocatedBytesForCurrentThread();
            action();
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }

    // New boxes go before the codestream box, so one the walk cannot take in must fail the edit, not lose them.
    [Fact]
    public void ACodestreamBoxThatClaimsMoreThanThereIsFailsTheEdit()
    {
        byte[] bare = Directory.EnumerateFiles(Images, "*.jxl").Order(StringComparer.Ordinal).Select(File.ReadAllBytes).First(f => f[0] == 0xFF);
        (byte[] wrapped, _) = Edit(bare, m => m.XmpData = new XmpData { Rights = "Ada" });
        wrapped[wrapped.AsSpan().IndexOf("jxlc"u8) - 1] += 10;
        Assert.Throws<CorruptDataException>(() => Edit(wrapped, m => m.SetCopyright("Eve")));
    }

    private static byte[] Jpeg(byte[] file)
    {
        using MemoryStream jpeg = new();
        JxlImage.ReconstructJpeg(new MemoryStream(file), jpeg);
        return jpeg.ToArray();
    }

    private static (byte[] Output, MetadataEditResult Result) Edit(byte[] source, Action<RasterMetadata> edit, MetadataEditOptions? options = null)
    {
        using MemoryStream destination = new();
        MetadataEditResult result = Raster.EditMetadata(new MemoryStream(source), destination, edit, options);
        return (destination.ToArray(), result);
    }

    private static List<(string Type, byte[] Content)> Boxes(byte[] file)
    {
        List<(string, byte[])> boxes = [];
        for (int at = 0; at + 8 <= file.Length && file[0] == 0;)
        {
            int size = (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at));
            size = size == 0 ? file.Length - at : size;
            boxes.Add((System.Text.Encoding.Latin1.GetString(file, at + 4, 4), file[(at + 8)..(at + size)]));
            at += size;
        }

        return boxes;
    }

    private static byte[] Codestream(byte[] file) => file[0] == 0xFF ? file
        : [.. Boxes(file).Where(b => b.Type is "jxlc" or "jxlp").SelectMany(b => b.Type == "jxlp" ? b.Content[4..] : b.Content)];
}

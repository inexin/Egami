using System.Buffers.Binary;

using Egami.Formats;
using Egami.Formats.Gif;
using Egami.Formats.Png;
using Egami.Formats.Webp;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Tests.Metadata;

// Raster.EditMetadata for PNG, APNG, WebP and GIF; JPEG is in MetadataEditingTests.
public class MetadataEditingFormatTests
{
    private static readonly string Images = Path.Combine(AppContext.BaseDirectory, "images");

    public static TheoryData<string> Files()
    {
        TheoryData<string> files = [];
        foreach ((string folder, string pattern) in new[] { ("pngsuite", "*.png"), ("apng", "*.png"), ("webp", "*.webp"), ("gif", "*.gif") })
        {
            foreach (string path in Directory.EnumerateFiles(Path.Combine(Images, folder), pattern).Order(StringComparer.Ordinal))
            {
                // PngSuite's x files are corrupt on purpose.
                if (folder != "pngsuite" || !Path.GetFileName(path).StartsWith('x'))
                {
                    files.Add(folder + "/" + Path.GetFileName(path));
                }
            }
        }

        return files;
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void EditingEveryTestImageKeepsItsImageData(string name)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Images, name));
        (byte[] same, MetadataEditResult nothing) = Edit(file, _ => { });
        Assert.Equal(MetadataBlocks.None, nothing.ChangedBlocks);
        Assert.Equal(file, same);

        bool gif = name.EndsWith(".gif", StringComparison.Ordinal);
        (byte[] output, MetadataEditResult result) = Edit(file, m =>
        {
            m.SetCopyright("Ada");
            m.SetDescription("A test");
        });
        Assert.True(result.ChangedBlocks.HasFlag(MetadataBlocks.Xmp));
        Assert.Equal(file.Length, result.BytesBefore);
        Assert.Equal(output.Length, result.BytesAfter);
        RasterMetadata read = Raster.ReadMetadata(output);
        Assert.Equal("Ada", read.XmpData!.Rights);
        Assert.Equal(gif ? null : "Ada", read.Exif is { } e && e.TryGet(ExifKey.Copyright, out ExifEntry? c) ? c.AsString() : null);
        Assert.Equal(ImageData(file), ImageData(output));
        AssertSamePixels(file, output);

        // A second edit finds what the first wrote and leaves one of each.
        (byte[] twice, _) = Edit(output, m => m.SetCopyright("Grace"));
        Assert.Equal("Grace", Raster.ReadMetadata(twice).XmpData!.Rights);
        Assert.Equal(Count(output), Count(twice));
    }

    [Fact]
    public void PngChunksGoWhereTheSpecificationWantsThem()
    {
        byte[] png = Save(PngFormat.Info, _ => { });
        byte[] profile = new byte[3000];
        new Random(1).NextBytes(profile);
        (byte[] output, _) = Edit(png, m =>
        {
            m.IccProfile = profile;
            m.Resolution = new Resolution(300, 300, ResolutionUnit.PerInch);
            m.SetCopyright("Ada");
            m.Text.Add(new TextEntry("Title", "Duck"));
        });

        List<string> types = [.. PngChunks(output).Select(c => c.Type)];
        Assert.Equal("IHDR", types[0]);
        Assert.Equal("iCCP", types[1]);
        int data = types.IndexOf("IDAT");
        Assert.All(["eXIf", "pHYs", "iTXt", "tEXt"], t => Assert.InRange(types.IndexOf(t), 1, data - 1));
        Assert.DoesNotContain("sRGB", types);
        RasterMetadata read = Raster.ReadMetadata(output);
        Assert.Equal(profile, read.IccProfile.ToArray());
        Assert.Equal(11811, read.Resolution!.Value.X, 1.0);
        Assert.Equal("Duck", read.Text.Single(t => t.Key == "Title").Value);
        AssertSamePixels(png, output);
    }

    [Fact]
    public void PngTextEntriesKeepTheirChunksUnlessChanged()
    {
        byte[] png = Save(PngFormat.Info, m =>
        {
            m.Text.Add(new TextEntry("Title", "one"));
            m.Text.Add(new TextEntry("Author", "two"));
            m.Text.Add(new TextEntry("Comment", "three"));
        });
        (byte[] output, MetadataEditResult result) = Edit(png, m =>
        {
            m.Text[1] = new TextEntry("Author", "changed ✓");
            m.Text.RemoveAt(2);
            m.Text.Add(new TextEntry("Source", "new"));
        });
        Assert.Equal(MetadataBlocks.Text, result.ChangedBlocks);
        Assert.Equal(["Title", "Author", "Source"], Raster.ReadMetadata(output).Text.Select(t => t.Key));
        Assert.Equal(["one", "changed ✓", "new"], Raster.ReadMetadata(output).Text.Select(t => t.Value));

        (byte[] cleared, _) = Edit(output, m => m.Text.Clear());
        Assert.Empty(Raster.ReadMetadata(cleared).Text);
    }

    [Fact]
    public void PngTextAfterTheImageDataIsFoundAndEdited()
    {
        byte[] png = Save(PngFormat.Info, m => m.Text.Add(new TextEntry("Title", "one")));

        // The tEXt chunk, moved to just before IEND.
        int at = png.AsSpan().IndexOf("tEXt"u8) - 4;
        int length = 12 + BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(at));
        byte[] late = [.. png[..at], .. png[(at + length)..^12], .. png[at..(at + length)], .. png[^12..]];
        Assert.Equal("one", Raster.ReadMetadata(late).Text.Single().Value);

        (byte[] output, _) = Edit(late, m => m.Text[0] = new TextEntry("Title", "two"));
        Assert.Equal("two", Raster.ReadMetadata(output).Text.Single().Value);
        Assert.Equal(["IDAT", "tEXt", "IEND"], PngChunks(output).Select(c => c.Type).TakeLast(3));
    }

    [Fact]
    public void RemovingWhatWasAddedGivesTheFileBack()
    {
        foreach (FormatInfo format in (FormatInfo[])[PngFormat.Info, WebpFormat.Info, GifFormat.Info])
        {
            byte[] file = Save(format, _ => { });
            (byte[] with, _) = Edit(file, m => m.Xmp = "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"/>"u8.ToArray());
            Assert.NotEmpty(Raster.ReadMetadata(with).Xmp.ToArray());
            (byte[] without, _) = Edit(with, m => m.Xmp = default);
            Assert.True(Raster.ReadMetadata(without).Xmp.IsEmpty, format.Name);
            if (format != WebpFormat.Info)
            {
                Assert.Equal(file, without);
            }
        }
    }

    [Fact]
    public void BlocksLeftOutKeepTheirBytes()
    {
        foreach (FormatInfo format in (FormatInfo[])[PngFormat.Info, WebpFormat.Info, GifFormat.Info])
        {
            byte[] file = Save(format, _ => { });
            (byte[] output, MetadataEditResult result) = Edit(file, m => m.SetCopyright("Ada"), new() { Blocks = MetadataBlocks.Xmp });
            Assert.Equal(MetadataBlocks.Xmp, result.ChangedBlocks);
            Assert.False(Raster.ReadMetadata(output).Exif?.TryGet(ExifKey.Copyright, out _) ?? false);
            Assert.Equal("Ada", Raster.ReadMetadata(output).XmpData!.Rights);
        }
    }

    [Fact]
    public void ASimpleWebpGainsAHeaderForItsMetadata()
    {
        using Raster<Rgb8> raster = Gradient(13, 7);
        using MemoryStream stream = new();
        raster.Save(stream, WebpFormat.Info);
        byte[] file = stream.ToArray();
        Assert.DoesNotContain("VP8X", WebpChunks(file).Select(c => c.Type));

        (byte[] output, MetadataEditResult result) = Edit(file, m =>
        {
            m.IccProfile = new byte[101];
            m.SetCopyright("Ada");
            m.Resolution = new Resolution(300, 300, ResolutionUnit.PerInch);
            m.Text.Add(new TextEntry("Title", "no place"));
        });

        Assert.False(result.ChangedBlocks.HasFlag(MetadataBlocks.Text));
        Assert.Contains(result.Warnings, w => w.Id == "Metadata.TextNotStored");
        List<(string Type, byte[] Data)> chunks = WebpChunks(output);
        Assert.Equal(["VP8X", "ICCP", chunks[2].Type, "EXIF", "XMP "], chunks.Select(c => c.Type));
        byte[] header = chunks[0].Data;
        Assert.Equal(0x2C, header[0] & 0x2C);
        Assert.Equal((12, 6), (header[4], header[7]));
        Assert.Equal(output.Length - 8, BinaryPrimitives.ReadInt32LittleEndian(output.AsSpan(4)));
        RasterMetadata read = Raster.ReadMetadata(output);
        Assert.Equal(101, read.IccProfile.Length);
        Assert.Equal(new Resolution(300, 300, ResolutionUnit.PerInch), read.Resolution);
        AssertSamePixels(file, output);
    }

    [Fact]
    public void GifKeepsCommentsXmpAndProfileAndReportsTheRest()
    {
        byte[] gif = Save(GifFormat.Info, m => m.Text.Add(new TextEntry("Comment", "first")));
        byte[] profile = new byte[700];
        new Random(2).NextBytes(profile);
        (byte[] output, MetadataEditResult result) = Edit(gif, m =>
        {
            m.Text.Add(new TextEntry("Comment", new string('a', 600)));
            m.IccProfile = profile;
            m.SetCopyright("Ada");
            m.Resolution = new Resolution(300, 300, ResolutionUnit.PerInch);
        });

        Assert.Equal(MetadataBlocks.Text | MetadataBlocks.Icc | MetadataBlocks.Xmp, result.ChangedBlocks);
        Assert.Contains(result.Warnings, w => w.Id == "Metadata.ExifNotStored");
        Assert.Contains(result.Warnings, w => w.Id == "Metadata.ResolutionNotStored");
        RasterMetadata read = Raster.ReadMetadata(output);
        Assert.Equal(["first", new string('a', 600)], read.Text.Select(t => t.Value));
        Assert.Equal(profile, read.IccProfile.ToArray());
        Assert.Equal("Ada", read.XmpData!.Rights);
        AssertSamePixels(gif, output);

        (byte[] cleared, _) = Edit(output, m =>
        {
            m.Text.Clear();
            m.IccProfile = default;
            m.Xmp = default;
        });
        RasterMetadata none = Raster.ReadMetadata(cleared);
        Assert.Empty(none.Text);
        Assert.True(none.IccProfile.IsEmpty && none.Xmp.IsEmpty);
    }

    [Fact]
    public void Gif87aBecomes89aWhenItGainsAnExtension()
    {
        byte[] gif = File.ReadAllBytes(Path.Combine(Images, "gif", "gif87a.gif"));
        (byte[] output, _) = Edit(gif, m => m.Text.Add(new TextEntry("Comment", "Ada")));
        Assert.Equal("GIF89a"u8.ToArray(), output[..6]);
    }

    [Theory]
    [InlineData("apng/pan-rgb.png")]
    [InlineData("webp/anim-lossy.webp")]
    [InlineData("gif/comment.gif")]
    public void AStreamThatCannotSeekIsEditedToo(string name)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Images, name));
        (byte[] expected, _) = Edit(file, m => m.SetCopyright("Ada"));
        using MemoryStream destination = new();
        Raster.EditMetadata(new NonSeekableStream(file), destination, m => m.SetCopyright("Ada"));
        Assert.Equal(expected, destination.ToArray());
    }

    [Theory]
    [InlineData("apng/sprite-over-none.png")]
    [InlineData("webp/anim-mixed.webp")]
    [InlineData("gif/comment.gif")]
    public void TruncatedFilesEditOrFailAsEgamiErrors(string name)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Images, name));
        (byte[] full, _) = Edit(file, m => m.SetCopyright("Ada"));
        for (int length = 0; length < full.Length; length += Math.Max(1, full.Length / 200))
        {
            try
            {
                Edit(full[..length], m => m.SetCopyright("Grace"));
            }
            catch (EgamiException)
            {
            }
        }
    }

    [Theory]
    [InlineData("PNG")]
    [InlineData("WebP")]
    [InlineData("GIF")]
    public void AnEditAllocatesLittleMoreThanTheMetadata(string name)
    {
        FormatInfo format = name switch { "PNG" => PngFormat.Info, "WebP" => WebpFormat.Info, _ => GifFormat.Info };
        byte[] profile = new byte[60_000];
        new Random(3).NextBytes(profile);
        using Raster<Rgb8> raster = Gradient(48, 32);
        raster.Metadata.IccProfile = profile;
        using MemoryStream stream = new();
        raster.Save(stream, format);
        byte[] file = stream.ToArray();
        using MemoryStream destination = new(file.Length * 2);
        long allocated = 0;
        for (int i = 0; i < 3; i++)
        {
            destination.SetLength(0);
            long before = GC.GetAllocatedBytesForCurrentThread();
            Raster.EditMetadata(new MemoryStream(file), destination, m => m.SetCopyright("c"));
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        // Twice the metadata (here nearly all of it the profile), and the size of the copy buffer for everything else.
        long budget = (2L * profile.Length) + (128 * 1024);
        Assert.True(allocated < budget, $"{allocated:N0} bytes allocated; the budget is {budget:N0}");
    }

    private static (byte[] Output, MetadataEditResult Result) Edit(byte[] source, Action<RasterMetadata> edit, MetadataEditOptions? options = null)
    {
        using MemoryStream destination = new();
        MetadataEditResult result = Raster.EditMetadata(new MemoryStream(source), destination, edit, options);
        return (destination.ToArray(), result);
    }

    private static byte[] Save(FormatInfo format, Action<RasterMetadata> metadata)
    {
        using Raster<Rgb8> raster = Gradient(48, 32);
        metadata(raster.Metadata);
        using MemoryStream stream = new();
        raster.Save(stream, format);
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

    private static void AssertSamePixels(byte[] expected, byte[] actual)
    {
        using Raster<Rgba8> before = Raster.Load<Rgba8>(expected);
        using Raster<Rgba8> after = Raster.Load<Rgba8>(actual);
        Assert.Equal((before.Width, before.Height, before.Frames.Count), (after.Width, after.Height, after.Frames.Count));
        for (int f = 0; f < before.Frames.Count; f++)
        {
            for (int y = 0; y < before.Height; y++)
            {
                Assert.True(before.Frames[f].Plane.Row(y).SequenceEqual(after.Frames[f].Plane.Row(y)), $"frame {f}, row {y}");
            }
        }
    }

    // The bytes that hold pixels: they must come through an edit unchanged.
    private static byte[] ImageData(byte[] file)
    {
        if (file[0] == 0x89)
        {
            return [.. PngChunks(file).Where(c => c.Type is "IDAT" or "fdAT" or "fcTL" or "PLTE" or "tRNS").SelectMany(c => c.Data)];
        }

        if (file[0] == 'R')
        {
            return [.. WebpChunks(file).Where(c => c.Type is "VP8 " or "VP8L" or "ALPH" or "ANIM" or "ANMF").SelectMany(c => c.Data)];
        }

        // A GIF's frames run to its trailer; the edit only puts blocks before the first one.
        using Raster<Rgba8> raster = Raster.Load<Rgba8>(file);
        int table = (file[10] & 0x80) != 0 ? 3 * (2 << (file[10] & 7)) : 0;
        int at = 13 + table;
        while (file[at] != 0x2C && !(file[at] == 0x21 && file[at + 1] == 0xF9))
        {
            at += 2;
            if (file[at - 1] == 0xFF)
            {
                at += 1 + file[at];
            }

            while (file[at] != 0)
            {
                at += 1 + file[at];
            }

            at++;
        }

        List<byte> frames = [.. file[at..]];
        return [.. frames];
    }

    // How many metadata blocks of each kind the file holds, to see that a second edit replaces and does not add.
    private static string Count(byte[] file)
    {
        if (file[0] == 0x89)
        {
            return string.Join(',', PngChunks(file).Select(c => c.Type).Order(StringComparer.Ordinal));
        }

        if (file[0] == 'R')
        {
            return string.Join(',', WebpChunks(file).Select(c => c.Type).Order(StringComparer.Ordinal));
        }

        return file.AsSpan().Count("XMP DataXMP"u8).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private static List<(string Type, byte[] Data)> PngChunks(byte[] file)
    {
        List<(string, byte[])> chunks = [];
        for (int at = 8; at + 12 <= file.Length;)
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(at));
            chunks.Add((System.Text.Encoding.ASCII.GetString(file, at + 4, 4), file[(at + 8)..(at + 8 + length)]));
            at += 12 + length;
        }

        return chunks;
    }

    private static List<(string Type, byte[] Data)> WebpChunks(byte[] file)
    {
        List<(string, byte[])> chunks = [];
        for (int at = 12; at + 8 <= file.Length;)
        {
            int length = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(at + 4));
            chunks.Add((System.Text.Encoding.ASCII.GetString(file, at, 4), file[(at + 8)..(at + 8 + length)]));
            at += 8 + length + (length & 1);
        }

        return chunks;
    }

    private sealed class NonSeekableStream(byte[] data) : MemoryStream(data, writable: false)
    {
        public override bool CanSeek => false;
    }
}

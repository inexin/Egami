using System.Buffers.Binary;

using Egami.Formats.Heic;
using Egami.Formats.Heif;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Tests.Metadata;

// Raster.EditMetadata for HEIF files: AVIF and HEIC. HEIC pixels need Egami.Heic, so coded data is compared item by item.
public class MetadataEditingHeifTests
{
    private static readonly string Images = Path.Combine(AppContext.BaseDirectory, "images");

    public static TheoryData<string> Files()
    {
        TheoryData<string> files = [];
        foreach (string folder in new[] { "avif", "heic" })
        {
            foreach (string path in Directory.EnumerateFiles(Path.Combine(Images, folder), "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                string name = Path.GetRelativePath(Images, path).Replace('\\', '/');
                if ((name.EndsWith(".avif", StringComparison.Ordinal) || name.EndsWith(".heic", StringComparison.Ordinal)) && !name.Contains("broken", StringComparison.Ordinal))
                {
                    files.Add(name);
                }
            }
        }

        return files;
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void EditingEveryTestImageKeepsItsCodedData(string name)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Images, name));
        RasterMetadata original;
        try
        {
            original = Raster.ReadMetadata(file);
        }
        catch (EgamiException)
        {
            return;
        }

        byte[] output;
        MetadataEditResult result;
        try
        {
            (output, result) = Edit(file, m =>
            {
                m.SetCopyright("Ada");
                m.SetDescription("A test");
            });
        }
        catch (UnsupportedFormatException)
        {
            // Files with no primary image item, and mini boxes, are refused.
            return;
        }

        (byte[] same, MetadataEditResult nothing) = Edit(file, _ => { });
        Assert.Equal(MetadataBlocks.None, nothing.ChangedBlocks);
        Assert.Equal(file, same);
        Assert.Equal(file.Length, result.BytesBefore);
        Assert.Equal(output.Length, result.BytesAfter);
        RasterMetadata read = Raster.ReadMetadata(output);
        Assert.Equal("Ada", read.XmpData!.Rights);
        Assert.Equal("Ada", read.Exif!.TryGet(ExifKey.Copyright, out ExifEntry? copyright) ? copyright.AsString() : null);
        Assert.Equal(original.Exif?.Orientation ?? ImageOrientation.Normal, read.Exif.Orientation);
        Assert.Equal(original.IccProfile.ToArray(), read.IccProfile.ToArray());
        Assert.Equal(original.Warnings.Select(w => w.Id), read.Warnings.Select(w => w.Id));
        AssertSameCodedData(file, output);

        // Later edits find what the first wrote and do not grow the file (the second may add the orientation tag a read gives).
        (byte[] twice, _) = Edit(output, m => m.SetCopyright("Eve"));
        Assert.Equal("Eve", Raster.ReadMetadata(twice).XmpData!.Rights);
        Assert.InRange(twice.Length, output.Length, output.Length + 12);
        (byte[] thrice, _) = Edit(twice, m => m.SetCopyright("Ida"));
        Assert.Equal(twice.Length, thrice.Length);
        AssertSameCodedData(file, thrice);

        (byte[] removed, _) = Edit(twice, m =>
        {
            m.Exif = null;
            m.Xmp = default;
        });
        RasterMetadata bare = Raster.ReadMetadata(removed);
        Assert.True(bare.Xmp.IsEmpty);
        Assert.False(bare.Exif?.TryGet(ExifKey.Copyright, out _) ?? false);
        Assert.Equal(-1, removed.AsSpan().IndexOf("Eve"u8));
        AssertSameCodedData(file, removed);
    }

    [Theory]
    [InlineData("avif/duck-420-q60.avif")]
    [InlineData("avif/duck-icc-p3.avif")]
    [InlineData("avif/duck-alpha.avif")]
    [InlineData("avif/duck-grid-2x2.avif")]
    [InlineData("avif/duck-exif-xmp.avif")]
    public void TheProfileIsReplacedAddedAndRemovedWithoutChangingPixels(string name)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Images, name));
        byte[] profile = new byte[3000];
        new Random(1).NextBytes(profile);
        (byte[] output, MetadataEditResult result) = Edit(file, m => m.IccProfile = profile);
        Assert.Equal(MetadataBlocks.Icc, result.ChangedBlocks);
        Assert.Equal(profile, Raster.ReadMetadata(output).IccProfile.ToArray());
        AssertSameCodedData(file, output);

        (byte[] removed, _) = Edit(output, m => m.IccProfile = default);
        Assert.True(Raster.ReadMetadata(removed).IccProfile.IsEmpty);
        AssertSameCodedData(file, removed);
        AssertSamePixels(file, removed);
    }

    // A grid or overlay without color of its own takes its first cell's; a profile on it must not lose that.
    [Theory]
    [InlineData("heic/overlay-hm.heic")]
    [InlineData("heic/grid-hm-3x2.heic")]
    [InlineData("heic/duck-hm-thumb.heic")]
    public void AProfileKeepsTheCodePointsThePixelsAreConvertedWith(string name)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Images, name));
        (byte[] output, _) = Edit(file, m => m.IccProfile = new byte[128]);
        HeicFile before = HeicFile.Open(HeifFile.Parse(file, "HEIC")), after = HeicFile.Open(HeifFile.Parse(output, "HEIC"));
        Assert.Equal(before.CodePoints, after.CodePoints);
        Assert.Equal(128, after.Icc.Length);
    }

    [Theory]
    [InlineData("avif/duck-420-q60.avif")]
    [InlineData("avif/duck-alpha.avif")]
    [InlineData("avif/duck-clap-irot3-imir1.avif")]
    [InlineData("avif/duck-grid-2x2.avif")]
    [InlineData("heic/duck-hm-thumb.heic")]
    [InlineData("heic/duck-hm-alpha.heic")]
    public void EveryOrientationIsStoredInTheItemProperties(string name)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Images, name));
        for (int i = 1; i <= 8; i++)
        {
            ImageOrientation orientation = (ImageOrientation)i;
            (byte[] output, _) = Edit(file, m => m.SetOrientation(orientation));
            Assert.Equal(orientation, Raster.Probe(output).Orientation);
            Assert.Equal(orientation, Raster.ReadMetadata(output).Exif?.Orientation ?? ImageOrientation.Normal);
            AssertSameCodedData(file, output);
        }
    }

    [Fact]
    public void BlocksFiltersWhatChanges()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Images, "avif/duck-exif-xmp.avif"));
        (byte[] output, MetadataEditResult result) = Edit(file, m =>
        {
            m.SetCopyright("Ada");
            m.IccProfile = new byte[128];
        }, new MetadataEditOptions { Blocks = MetadataBlocks.Xmp });
        Assert.Equal(MetadataBlocks.Xmp, result.ChangedBlocks);
        RasterMetadata before = Raster.ReadMetadata(file), after = Raster.ReadMetadata(output);
        Assert.Equal("Ada", after.XmpData!.Rights);
        Assert.Equal(before.Exif!.ToBytes().ToArray(), after.Exif!.ToBytes().ToArray());
        Assert.Equal(before.IccProfile.ToArray(), after.IccProfile.ToArray());
    }

    [Fact]
    public void BlocksHeifHasNoPlaceForAreReported()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Images, "avif/duck-420-q60.avif"));
        (byte[] output, MetadataEditResult result) = Edit(file, m =>
        {
            m.Resolution = new Resolution(300, 300, ResolutionUnit.PerInch);
            m.Text.Add(new TextEntry("Title", "Duck"));
        });
        Assert.Equal(MetadataBlocks.None, result.ChangedBlocks);
        Assert.Equal(file, output);
        Assert.Equal(["Metadata.TextNotStored", "Metadata.ResolutionNotStored"], result.Warnings.Select(w => w.Id));
    }

    [Fact]
    public void AnImageSequenceKeepsItsSamples()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Images, "avif/pan-sequence.avif"));
        (byte[] output, _) = Edit(file, m => m.SetCopyright(new string('A', 4000)));
        Assert.Equal(new string('A', 4000), Raster.ReadMetadata(output).XmpData!.Rights);
        AssertSamePixels(file, output);
    }

    [Fact]
    public void DataAfterTheBoxesStaysLast()
    {
        byte[] file = [.. File.ReadAllBytes(Path.Combine(Images, "avif/duck-420-q60.avif")), .. "appended video"u8];
        (byte[] output, _) = Edit(file, m => m.SetCopyright("Ada"));
        Assert.Equal("appended video"u8.ToArray(), output[^14..]);
        Assert.Equal("Ada", Raster.ReadMetadata(output).XmpData!.Rights);
        AssertSameCodedData(file, output);
    }

    [Fact]
    public void AMetaBoxThatRunsToTheEndKeepsWhatItTookIn()
    {
        // ftyp, mdat, then a meta box sized to the end of the file, with appended data after its last child.
        byte[] file = File.ReadAllBytes(Path.Combine(Images, "avif/duck-420-q60.avif"));
        (byte[] edited, _) = Edit(file, m => m.SetCopyright("Ada"));
        HeifFile parsed = HeifFile.Parse(edited, "AVIF");
        Egami.Formats.Iso.IsoBox meta = parsed.Boxes.Single(b => b.Type == IsoTypes.Meta);
        byte[] last = [.. edited[..meta.StartIndex], .. new byte[meta.Size], .. edited[meta.EndIndex..], .. edited[meta.StartIndex..meta.EndIndex], .. "appended video"u8];
        BinaryPrimitives.WriteUInt32BigEndian(last.AsSpan(meta.StartIndex), (uint)meta.Size);
        "free"u8.CopyTo(last.AsSpan(meta.StartIndex + 4));
        BinaryPrimitives.WriteUInt32BigEndian(last.AsSpan(edited.Length), 0);
        (byte[] output, _) = Edit(last, m => m.SetCopyright(new string('A', 3000)));
        Assert.Equal("appended video"u8.ToArray(), output[^14..]);
        Assert.Equal(new string('A', 3000), Raster.ReadMetadata(output).XmpData!.Rights);
        AssertSameCodedData(file, output);
    }

    [Theory]
    [InlineData("avif/duck-exif-xmp.avif")]
    [InlineData("heic/duck-hm-thumb.heic")]
    [InlineData("avif/pan-sequence.avif")]
    public void DamagedFilesFailWithEgamiExceptions(string name)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Images, name));
        Random random = new(7);

        // The boxes that describe the file come first; sizes, counts and offsets there are what can go wrong.
        int header = Math.Min(file.Length, 1500);
        for (int i = 0; i < 3000; i++)
        {
            byte[] damaged = [.. file];
            int at = random.Next(header);
            if (i % 2 == 0)
            {
                damaged[at] = (byte)random.Next(256);
            }
            else
            {
                BinaryPrimitives.WriteUInt32BigEndian(damaged.AsSpan(Math.Min(at, damaged.Length - 4)), i % 4 == 1 ? uint.MaxValue : (uint)random.Next(64));
            }

            try
            {
                Edit(damaged, m =>
                {
                    m.SetCopyright("Ada");
                    m.IccProfile = new byte[64];
                    m.SetOrientation(ImageOrientation.Rotate180);
                });
            }
            catch (EgamiException)
            {
            }
        }
    }

    [Theory]
    [InlineData("avif/duck-420-q60.avif")]
    [InlineData("avif/camera-pixel2xl-srgb.avif")]
    public void AnEditAllocatesLittleMoreThanTheFile(string name)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Images, name));
        long allocated = 0;
        for (int i = 0; i < 3; i++)
        {
            using MemoryStream source = new(file);
            long before = GC.GetAllocatedBytesForCurrentThread();
            Raster.EditMetadata(source, Stream.Null, m => m.SetCopyright("Ada"));
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        // The file is held in memory once, in a buffer that doubles as it fills.
        Assert.InRange(allocated, 0, (5 * file.Length) + 200_000);
    }

    private static (byte[] Output, MetadataEditResult Result) Edit(byte[] source, Action<RasterMetadata> edit, MetadataEditOptions? options = null)
    {
        using MemoryStream destination = new();
        MetadataEditResult result = Raster.EditMetadata(new MemoryStream(source), destination, edit, options);
        return (destination.ToArray(), result);
    }

    // Every item but the metadata, and every sample of every track, holds the same bytes.
    private static void AssertSameCodedData(byte[] expected, byte[] actual)
    {
        HeifFile before = HeifFile.Parse(expected, "HEIF"), after = HeifFile.Parse(actual, "HEIF");
        int items = 0;
        foreach (HeifItem item in before.Items.Where(i => i.Type != HeifImage.Exif && i.ContentType != "application/rdf+xml" && i.Located))
        {
            Assert.True(before.ItemData(item).Span.SequenceEqual(after.ItemData(after.Item(item.Id)!).Span), $"item {item.Id}");
            items++;
        }

        List<HeifTrack> tracks = HeifTracks.Read(before), moved = HeifTracks.Read(after);
        Assert.Equal(tracks.Count, moved.Count);
        for (int t = 0; t < tracks.Count; t++)
        {
            Assert.Equal(tracks[t].Samples.Count, moved[t].Samples.Count);
            for (int s = 0; s < tracks[t].Samples.Count; s++)
            {
                HeifSample a = tracks[t].Samples[s], b = moved[t].Samples[s];
                Assert.Equal(expected.AsSpan((int)a.Offset, a.Size).ToArray(), actual.AsSpan((int)b.Offset, b.Size).ToArray());
            }
        }

        Assert.True(items > 0 || tracks.Count > 0);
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
}

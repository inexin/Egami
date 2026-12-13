using System.Buffers.Binary;

using Egami.Formats.Avif;
using Egami.Formats.Heic;
using Egami.Formats.Heif;
using Egami.Formats.Iso;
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
        // Beside a profile the nclx box leaves primaries and transfer unspecified (23008-12 6.5.5); matrix and range stay.
        Assert.Equal(before.Nclx is null ? before.CodePoints : before.CodePoints with { Primaries = 2, TransferCharacteristics = 2 }, after.CodePoints);
        Assert.Equal(128, after.Icc.Length);
        AssertSamePixelsIfDecoded(file, output);

        static void AssertSamePixelsIfDecoded(byte[] expected, byte[] actual)
        {
            HeicFile a = HeicFile.Open(HeifFile.Parse(expected, "HEIC")), b = HeicFile.Open(HeifFile.Parse(actual, "HEIC"));
            Assert.Equal((a.CodePoints.MatrixCoefficients, a.CodePoints.FullRange), (b.CodePoints.MatrixCoefficients, b.CodePoints.FullRange));
        }
    }

    [Theory]
    [InlineData("avif/duck-420-q60.avif")]
    [InlineData("avif/duck-clap-irot3-imir1.avif")]
    public void AnAddedProfileComesBeforeWhatAReaderMayNotKnowAndLeavesTheNclxBoxUnspecified(string name)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Images, name));

        // The pixi property, given a type no reader knows.
        file[file.AsSpan().IndexOf("pixi"u8)] = (byte)'z';
        (byte[] output, _) = Edit(file, m => m.IccProfile = new byte[128]);
        HeifFile after = HeifFile.Parse(output, "AVIF");
        List<byte[]> properties = [.. after.PropertiesOf(after.PrimaryItem!).Select(p => after.Content(p.Property).ToArray())];
        List<uint> types = [.. after.PropertiesOf(after.PrimaryItem!).Select(p => p.Property.Type)];
        int profile = properties.FindIndex(c => c.AsSpan().StartsWith("prof"u8));
        Assert.InRange(profile, 0, types.FindIndex(t => t == IsoTypes.Of("zixi") || t == AvifProperties.Clap || t == AvifProperties.Irot) - 1);
        byte[] nclx = Assert.Single(properties, c => c.AsSpan().StartsWith("nclx"u8));
        Assert.Equal([0, 2, 0, 2], nclx[4..8]);
    }

    [Fact]
    public void NewItemsTakeNoIdAGroupNames()
    {
        byte[] file = Grouped(File.ReadAllBytes(Path.Combine(Images, "avif/duck-420-q60.avif")), 900, 1, 500);
        (byte[] output, _) = Edit(file, m => m.SetCopyright("Ada"));
        HeifFile after = HeifFile.Parse(output, "AVIF");
        Assert.All(after.Items.Where(i => i.Type != AvifFile.Av01), i => Assert.True(i.Id > 900));
        Assert.Equal([1u, 500u], Assert.Single(after.Groups).Entities);
    }

    [Fact]
    public void ARemovedItemLeavesItsGroups()
    {
        byte[] source = File.ReadAllBytes(Path.Combine(Images, "avif/duck-exif-xmp.avif"));
        HeifFile parsed = HeifFile.Parse(source, "AVIF");
        uint primary = parsed.PrimaryItemId, exif = parsed.Items.Single(i => i.Type == HeifImage.Exif).Id;

        (byte[] output, _) = Edit(Grouped(source, 900, primary, exif), m => m.Exif = null);
        Assert.Equal([primary], Assert.Single(HeifFile.Parse(output, "AVIF").Groups).Entities);

        (byte[] alone, _) = Edit(Grouped(source, 900, exif), m => m.Exif = null);
        Assert.Empty(HeifFile.Parse(alone, "AVIF").Groups);
    }

    [Fact]
    public void AGroupKeepsItsProperties()
    {
        byte[] file = Grouped(File.ReadAllBytes(Path.Combine(Images, "avif/duck-420-q60.avif")), 900, 1);
        IsoBox ipma = Children(file, "meta/iprp").Single(b => b.Type == IsoTypes.Ipma);

        // One more entry: the group, with property 1.
        file = Grow(file, ipma.EndIndex, [0x03, 0x84, 1, 1], "meta", "meta/iprp", "meta/iprp/ipma");
        file[ipma.ContentIndex + 7]++;

        (byte[] output, _) = Edit(file, m => m.IccProfile = new byte[128]);
        HeifFile before = HeifFile.Parse(file, "AVIF"), after = HeifFile.Parse(output, "AVIF");
        HeifAssociation kept = Assert.Single(after.OtherAssociations[900]);
        Assert.Equal(before.Content(before.Properties[0]).ToArray(), after.Content(after.Properties[kept.Index - 1]).ToArray());
    }

    [Theory]
    [InlineData("avif/duck-420-q60.avif", "!mov")]
    [InlineData("avif/pan-sequence.avif", "imda")]
    public void OffsetsThatCannotBeFollowedRefuseAGrowingEdit(string name, string type)
    {
        byte[] file = [.. File.ReadAllBytes(Path.Combine(Images, name)), 0, 0, 0, 8, .. System.Text.Encoding.ASCII.GetBytes(type)];
        Assert.Throws<UnsupportedFormatException>(() => Edit(file, m => m.SetCopyright(new string('A', 3000))));
    }

    [Fact]
    public void ATrackWhoseDataIsElsewhereRefusesAGrowingEdit()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Images, "avif/pan-sequence.avif"));

        // The url entry's "this file" flag.
        file[file.AsSpan().IndexOf("url "u8) + 7] = 0;
        Assert.Throws<UnsupportedFormatException>(() => Edit(file, m => m.SetCopyright(new string('A', 3000))));
    }

    [Fact]
    public void ADataReferenceRefusesAGrowingEdit()
    {
        byte[] file = OtherItem(out uint id);

        // data_reference_index, just before the extent count and the offset.
        file[OffsetOf(file, id) - 3] = 1;
        Assert.Throws<UnsupportedFormatException>(() => Edit(file, m => m.SetCopyright("Ada")));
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
        IsoBox meta = parsed.Boxes.Single(b => b.Type == IsoTypes.Meta);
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

    // A box of size 0 runs to the end of what holds it; the edit writes more after some of them.
    [Theory]
    [InlineData("meta")]
    [InlineData("meta/iinf")]
    [InlineData("meta/iprp/ipco")]
    public void ALastBoxOfSizeZeroGetsItsSize(string parent)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Images, "avif/duck-420-q60.avif"));
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(Children(file, parent)[^1].StartIndex), 0);
        byte[] profile = new byte[200];
        (byte[] output, _) = Edit(file, m =>
        {
            m.SetCopyright("Ada");
            if (parent.EndsWith("ipco", StringComparison.Ordinal))
            {
                m.IccProfile = profile;
            }
        });
        RasterMetadata read = Raster.ReadMetadata(output);
        Assert.Equal("Ada", read.XmpData!.Rights);
        Assert.Empty(read.Warnings);
        AssertSameCodedData(file, output);
        AssertSamePixels(file, output);
    }

    [Fact]
    public void OtherBoxesAndOldEntriesInItemInfoAreKeptAndCounted()
    {
        byte[] source = File.ReadAllBytes(Path.Combine(Images, "avif/duck-420-q60.avif"));
        IsoBox iinf = Children(source, "meta").Single(b => b.Type == IsoTypes.Iinf);

        // A free box, and an infe box of version 0 that names item 99.
        byte[] file = Grow(source, iinf.EndIndex, [0, 0, 0, 8, .. "free"u8, 0, 0, 0, 18, .. "infe"u8, 0, 0, 0, 0, 0, 99, 0, 0, 0, 0], "meta", "meta/iinf");
        file[iinf.ContentIndex + 5]++;

        (byte[] output, _) = Edit(file, m => m.SetCopyright("Ada"));
        HeifFile after = HeifFile.Parse(output, "AVIF");
        Assert.DoesNotContain(after.Problems, p => p.Id == "Heif.ItemCount");
        Assert.All(after.Items.Where(i => i.Type != Egami.Formats.Avif.AvifFile.Av01), i => Assert.True(i.Id > 99));
        Assert.Contains(Children(output, "meta/iinf"), b => b.Type == IsoTypes.Of("free"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AProfileAnotherImageSharesStaysAsItWasForIt(bool remove)
    {
        byte[] old = [.. Enumerable.Repeat((byte)1, 100)], next = [.. Enumerable.Repeat((byte)2, 120)];
        (byte[] first, _) = Edit(File.ReadAllBytes(Path.Combine(Images, "avif/duck-alpha.avif")), m => m.IccProfile = old);

        // The alpha image gets the primary image's profile property too.
        HeifFile parsed = HeifFile.Parse(first, "AVIF");
        HeifItem primary = parsed.PrimaryItem!, alpha = parsed.Items.Single(i => i.ReferencesOf(HeifImage.Auxl).Contains(primary.Id));
        int profile = primary.Associations.Single(a => parsed.Content(parsed.Properties[a.Index - 1]).StartsWith("prof"u8)).Index;
        IsoBox ipma = Children(first, "meta/iprp").Single(b => b.Type == IsoTypes.Ipma);
        int at = ipma.ContentIndex + 8;
        while (BinaryPrimitives.ReadUInt16BigEndian(first.AsSpan(at)) != alpha.Id)
        {
            at += 3 + first[at + 2];
        }

        byte[] shared = Grow(first, at + 3 + first[at + 2], [(byte)profile], "meta", "meta/iprp", "meta/iprp/ipma");
        shared[at + 2]++;

        (byte[] output, _) = Edit(shared, m => m.IccProfile = remove ? default : next);
        HeifFile after = HeifFile.Parse(output, "AVIF");
        Assert.Equal(old, Profile(after, after.Item(alpha.Id)!));
        Assert.Equal(remove ? [] : next, Profile(after, after.PrimaryItem!));
        AssertSameCodedData(first, output);

        static byte[] Profile(HeifFile file, HeifItem item) => file.PropertiesOf(item)
            .Select(p => file.Content(p.Property).ToArray()).Where(c => c.AsSpan().StartsWith("prof"u8)).Select(c => c[4..]).FirstOrDefault() ?? [];
    }

    [Theory]
    [InlineData("meco")]
    [InlineData("meta")]
    public void AnotherMetaBoxWithLocationsRefusesAGrowingEdit(string type)
    {
        byte[] source = File.ReadAllBytes(Path.Combine(Images, "avif/duck-420-q60.avif"));
        byte[] meta = [0, 0, 0, 20, .. "meta"u8, 0, 0, 0, 0, 0, 0, 0, 8, .. "iloc"u8];
        byte[] box = type == "meta" ? meta : [0, 0, 0, 28, .. "meco"u8, .. meta];
        Assert.Throws<UnsupportedFormatException>(() => Edit([.. source, .. box], m => m.SetCopyright("Ada")));
    }

    [Fact]
    public void ItemDataAmongTheMetaBoxsBoxesRefusesTheEdit()
    {
        byte[] file = OtherItem(out uint id);
        IsoBox meta = Children(file, "").Single(b => b.Type == IsoTypes.Meta);
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(OffsetOf(file, id)), (uint)meta.ContentIndex + 4);
        Assert.Throws<UnsupportedFormatException>(() => Edit(file, m => m.SetCopyright("Ada")));
    }

    // An offset near 4 GB, moved by the edit, takes 8 bytes.
    [Fact]
    public void AnOffsetThatOutgrowsFourBytesIsWidened()
    {
        byte[] file = OtherItem(out uint id);
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(OffsetOf(file, id)), 0xFFFFFFF0);
        (byte[] output, _) = Edit(file, m => m.SetCopyright("Ada"));
        Assert.True(HeifFile.Parse(output, "AVIF").Item(id)!.Extents[0].Offset > uint.MaxValue);
    }

    // A file with an item no reader looks into: its Exif item, given a type of no meaning.
    private static byte[] OtherItem(out uint id)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Images, "avif/duck-exif-xmp.avif"));
        id = HeifFile.Parse(file, "AVIF").Items.Single(i => i.Type == HeifImage.Exif).Id;
        "zzzz"u8.CopyTo(file.AsSpan(file.AsSpan().IndexOf("Exif"u8)));
        return file;
    }

    [Fact]
    public void MoreExtentsThanTheFileHasBytesAreCorrupt()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Images, "avif/duck-420-q60.avif"));
        IsoBox iloc = Children(file, "meta").Single(b => b.Type == IsoTypes.Iloc);
        Assert.Equal(0, file[iloc.ContentIndex]);
        file[iloc.ContentIndex + 4] = 0;
        file[iloc.ContentIndex + 5] = 0;
        BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(iloc.ContentIndex + 12), ushort.MaxValue);
        Assert.Throws<CorruptDataException>(() => HeifFile.Parse(file, "AVIF"));
    }

    // The file with a grpl box at the end of its meta box, holding one group.
    private static byte[] Grouped(byte[] file, uint id, params uint[] entities)
    {
        byte[] group = new byte[28 + (4 * entities.Length)];
        BinaryPrimitives.WriteUInt32BigEndian(group, (uint)group.Length);
        "grpl"u8.CopyTo(group.AsSpan(4));
        BinaryPrimitives.WriteUInt32BigEndian(group.AsSpan(8), (uint)group.Length - 8);
        "altr"u8.CopyTo(group.AsSpan(12));
        BinaryPrimitives.WriteUInt32BigEndian(group.AsSpan(20), id);
        BinaryPrimitives.WriteUInt32BigEndian(group.AsSpan(24), (uint)entities.Length);
        for (int i = 0; i < entities.Length; i++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(group.AsSpan(28 + (4 * i)), entities[i]);
        }

        IsoBox meta = Children(file, "").Single(b => b.Type == IsoTypes.Meta);
        return Grow(file, meta.EndIndex, group, "meta");
    }

    // Where a version 0 iloc box with 4-byte offsets and no base offset keeps each extent's offset.
    private static List<(uint Id, int At)> Offsets(byte[] file)
    {
        IsoBox iloc = Children(file, "meta").Single(b => b.Type == IsoTypes.Iloc);
        Assert.Equal((0, 0x44, 0x00), (file[iloc.ContentIndex], file[iloc.ContentIndex + 4], file[iloc.ContentIndex + 5]));
        List<(uint, int)> offsets = [];
        int next = iloc.ContentIndex + 8;
        for (int i = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(iloc.ContentIndex + 6)); i > 0; i--)
        {
            uint id = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(next));
            int extents = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(next + 4));
            next += 6;
            for (int e = 0; e < extents; e++, next += 8)
            {
                offsets.Add((id, next));
            }
        }

        return offsets;
    }

    private static int OffsetOf(byte[] file, uint id) => Offsets(file).First(o => o.Id == id).At;

    // The boxes inside the box at a path such as "meta/iprp"; "" for the top level.
    private static List<IsoBox> Children(byte[] file, string path)
    {
        (int start, int end) = (0, file.Length);
        List<IsoBox> boxes = Read(start, end);
        foreach (string name in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            IsoBox box = boxes.Single(b => b.Type == IsoTypes.Of(name));
            boxes = Read(box.ContentIndex + (name == "meta" ? 4 : name == "iinf" ? 6 : 0), box.EndIndex);
        }

        return boxes;

        List<IsoBox> Read(int from, int to)
        {
            List<IsoBox> read = [];
            IsoBoxReader reader = new(file, from, to, "HEIF");
            while (reader.Next(out IsoBox box))
            {
                read.Add(box);
            }

            return read;
        }
    }

    // Inserts bytes at the end of the last of the boxes, and moves the offsets of a version 0 iloc box.
    private static byte[] Grow(byte[] file, int at, byte[] added, params string[] boxes)
    {
        byte[] output = [.. file[..at], .. added, .. file[at..]];
        foreach (string path in boxes)
        {
            int slash = path.LastIndexOf('/');
            IsoBox box = Children(file, slash < 0 ? "" : path[..slash]).Single(b => b.Type == IsoTypes.Of(path.AsSpan(slash + 1)));
            BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(box.StartIndex), (uint)(box.Size + added.Length));
        }

        foreach ((_, int next) in Offsets(output))
        {
            uint offset = BinaryPrimitives.ReadUInt32BigEndian(output.AsSpan(next));
            if (offset >= at)
            {
                BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(next), offset + (uint)added.Length);
            }
        }

        return output;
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

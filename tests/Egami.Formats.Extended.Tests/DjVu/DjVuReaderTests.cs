using System.Buffers.Binary;
using System.Text;

using Egami.Formats.Extended.DjVu;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.DjVu;

/// <summary>The DjVu reader's codecs on their own, its options, and what it does with damaged, crafted and unsupported files.</summary>
public sealed class DjVuReaderTests
{
    private static readonly string Images = Path.Combine(AppContext.BaseDirectory, "images", "djvu");

    private static byte[] File(string name) => System.IO.File.ReadAllBytes(Path.Combine(Images, name));

    private static EgamiInput Input(byte[] data) => new(new MemoryStream(data), TestImages.Context, default);

    /// <summary>Finds the first chunk with the id in a file: where its data starts and its length.</summary>
    private static (int Offset, int Length) Chunk(byte[] file, string id)
    {
        int at = file.AsSpan().IndexOf(Encoding.ASCII.GetBytes(id));
        Assert.True(at > 0, id);
        return (at + 8, BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(at + 4)));
    }

    [Fact]
    public void ZpPassThroughReadsTheBzzBlockSize()
    {
        // The DIRM of a bundled document: flags, a count of 3, three offsets, then BZZ data whose first 24 pass-through bits are
        // the block size: 9 bytes of sizes, 3 flags, the three names and the end-of-block marker.
        byte[] file = File("bundled.djvu");
        (int offset, int length) = Chunk(file, "DIRM");
        ZpDecoder zp = new(file, offset + 15, length - 15);
        int size = 0;
        for (int i = 0; i < 24; i++)
        {
            size = (size << 1) | zp.DecodePassThrough();
        }

        Assert.Equal(9 + 3 + "text1.djvu\0duck.djvu\0text2.djvu\0".Length + 1, size);
        Assert.Equal(0, zp.Overrun);
    }

    [Fact]
    public void ZpReadsOnesPastTheEndAndCountsThem()
    {
        ZpDecoder zp = new([], 0, 0);
        byte state = 0;
        for (int i = 0; i < 200; i++)
        {
            zp.Decode(ref state);
        }

        Assert.True(zp.Overrun > 0);
    }

    [Fact]
    public void BzzDecodesTheDirectory()
    {
        byte[] file = File("bundled.djvu");
        (int offset, int length) = Chunk(file, "DIRM");
        byte[]? table = Bzz.Decode(file, offset + 15, length - 15, 1 << 20, null, out _, out string? problem);
        Assert.Null(problem);
        Assert.NotNull(table);
        Assert.Equal("text1.djvu\0duck.djvu\0text2.djvu\0", Encoding.ASCII.GetString(table.AsSpan(12)));
    }

    [Fact]
    public void BzzKeepsWhatDecodedWhenCutShort()
    {
        byte[] file = File("bundled.djvu");
        (int offset, int length) = Chunk(file, "DIRM");
        byte[]? table = Bzz.Decode(file, offset + 15, (length - 15) / 3, 1 << 20, null, out _, out string? problem);
        Assert.Null(table);
        Assert.NotNull(problem);
    }

    [Fact]
    public void BzzStopsAtTheLengthLimit()
    {
        byte[] file = File("bundled.djvu");
        (int offset, int length) = Chunk(file, "DIRM");
        byte[]? table = Bzz.Decode(file, offset + 15, length - 15, 10, null, out _, out string? problem);
        Assert.Null(table);
        Assert.NotNull(problem);
    }

    [Fact]
    public void Jb2DecodesAPageAndItsLibrary()
    {
        byte[] file = File("text1.djvu");
        (int offset, int length) = Chunk(file, "Sjbz");
        using EgamiInput input = Input(file);
        Jb2Decoder jb2 = Jb2Decoder.Decode(file, offset, length, false, _ => null, input);
        Assert.Null(jb2.Problem);
        Assert.Equal((640, 420), (jb2.Width, jb2.Height));
        Assert.NotNull(jb2.Page);
        Assert.NotEmpty(jb2.Library);
        Assert.All(jb2.Library, shape => Assert.True(shape.Width == 0 || shape.Cropped() == shape, "library shapes are kept cropped"));
    }

    [Fact]
    public void Jb2NotesWhereACutStreamStops()
    {
        byte[] file = File("text1.djvu");
        (int offset, int length) = Chunk(file, "Sjbz");
        using EgamiInput input = Input(file);
        Jb2Decoder jb2 = Jb2Decoder.Decode(file, offset, length / 2, false, _ => null, input);
        Assert.NotNull(jb2.Problem);
        Assert.Equal((640, 420), (jb2.Width, jb2.Height));
    }

    [Fact]
    public void TheShapeLibraryCountsAgainstTheMemoryBudget()
    {
        // A shared dictionary's shapes are each small, but the library holds them all: with a budget of half what it holds,
        // the decode stops with LimitExceededException, though every shape alone fits.
        byte[] file = File("shared.djvu");
        (int offset, int length) = Chunk(file, "Djbz");
        using EgamiInput input = Input(file);
        DjVuBudget budget = new(input);
        Jb2Decoder dictionary = Jb2Decoder.Decode(file, offset, length, true, _ => null, budget);
        Assert.Null(dictionary.Problem);
        long shapes = dictionary.Library.Sum(shape => (long)shape.Pixels.Length);
        Assert.InRange(budget.Held, shapes, shapes + (1 << 20));
        long half = budget.Held / 2;
        Assert.True(dictionary.Library.Max(shape => shape.Pixels.Length) * 2L < half, "every shape alone fits the smaller budget");

        EgamiContext tight = TestImages.Context with { Limits = new SafetyLimits { MaxTotalBytes = half } };
        using EgamiInput small = new(new MemoryStream(file), tight, default);
        Assert.Throws<LimitExceededException>(() => Jb2Decoder.Decode(file, offset, length, true, _ => null, new DjVuBudget(small)));
    }

    [Fact]
    public void APageCountsItsMaskWithTheRasterItBecomes()
    {
        // text1's page is 640 by 420: a budget a little over one page's bytes fits the raster or the mask, not both.
        EgamiContext tight = TestImages.Context with { Limits = new SafetyLimits { MaxTotalBytes = (640 * 420) + (16 << 10) } };
        Assert.Throws<LimitExceededException>(() => Raster.Load(Path.Combine(Images, "text1.djvu"), tight));
    }

    [Fact]
    public void AnIndexNamingOneFileManyTimesHoldsNoCopies()
    {
        // 4000 directory entries, every one naming text1.djvu: the document opens the file once and reads it when a page is
        // asked for, so a budget far below 4000 copies probes the document and loads its last page.
        string index = Path.Combine(Images, "many-names", "index.djvu");
        EgamiContext tight = TestImages.Context with { Limits = new SafetyLimits { MaxTotalBytes = 1 << 20 } };
        Assert.Equal(4000, Raster.Probe(index, tight).ImageCount);
        using (Raster page = Raster.Load(index, tight, new DjVuReaderOptions { Page = 3999 }))
        {
            Assert.Equal((640, 420), (page.Width, page.Height));
        }

        using FileStream file = System.IO.File.OpenRead(index);
        using EgamiInput input = new(file, tight, default);
        DjVuDocument document = DjVuDocument.Open(input);
        Assert.Equal(4000, document.Pages.Count);
        Assert.IsType<DjVuBytes.File>(document.Pages[0].Bytes);
        Assert.All(document.Pages, page => Assert.Same(document.Pages[0].Bytes, page.Bytes));
    }

    [Fact]
    public void Jb2NeedsItsSharedDictionary()
    {
        byte[] file = File("shared.djvu");
        (int offset, int length) = Chunk(file, "Sjbz");
        using EgamiInput input = Input(file);
        Jb2Decoder jb2 = Jb2Decoder.Decode(file, offset, length, false, _ => null, input);
        Assert.True(jb2.Required > 0);
        Assert.Contains("shared dictionary", jb2.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void PageOptionPicksAPage()
    {
        string path = Path.Combine(Images, "bundled.djvu");
        using Raster page = Raster.Load(path, TestImages.Context, new DjVuReaderOptions { Page = 1 });
        DjVuDetails details = Assert.IsType<DjVuDetails>(page.Metadata.FormatDetails);
        Assert.Equal((1, "duck.djvu", "JB2"), (details.Page, details.PageId, details.Mask));
        Assert.Equal(PixelChannelOrder.Gray, page.Layout.ChannelOrder);
        Assert.Equal(300, page.Metadata.Resolution?.X);
        Assert.Throws<ArgumentOutOfRangeException>(() => Raster.Load(path, TestImages.Context, new DjVuReaderOptions { Page = 3 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DjVuReaderOptions { Page = -1 });
    }

    [Fact]
    public void IndirectDocumentFromAStreamNamesTheMissingFiles()
    {
        byte[] index = System.IO.File.ReadAllBytes(Path.Combine(Images, "indirect", "index.djvu"));
        UnsupportedFormatException e = Assert.Throws<UnsupportedFormatException>(() => Raster.Load(new MemoryStream(index), TestImages.Context));
        Assert.Contains("text1.djvu, duck.djvu, text2.djvu", e.Message, StringComparison.Ordinal);
        Assert.Throws<UnsupportedFormatException>(() => Raster.Probe(new MemoryStream(index), TestImages.Context));

        // From a path whose page files are gone: the error names them.
        string folder = Directory.CreateTempSubdirectory("egami-djvu-").FullName;
        try
        {
            string path = Path.Combine(folder, "index.djvu");
            System.IO.File.WriteAllBytes(path, index);
            System.IO.File.Copy(Path.Combine(Images, "indirect", "text1.djvu"), Path.Combine(folder, "text1.djvu"));
            Assert.Throws<FileNotFoundException>(() => Raster.Load(path, TestImages.Context, new DjVuReaderOptions { Page = 1 }));
            using Raster page = Raster.Load(path, TestImages.Context);
            Assert.Equal((640, 420), (page.Width, page.Height));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void ColourLayersAreNotReadYet()
    {
        string photo = Path.Combine(Images, "photo-iw44.djvu");
        Assert.Throws<UnsupportedFormatException>(() => Raster.Load(photo, TestImages.Context));
        Assert.Throws<UnsupportedFormatException>(() => Raster.Load(photo, TestImages.Context, new ReaderOptions { Recovery = RecoveryMode.Lenient }));

        // A compound page: strict refuses it; a lenient read gives the mask, which matches ddjvu's -mode=mask.
        string compound = Path.Combine(Images, "compound.djvu");
        Assert.Throws<UnsupportedFormatException>(() => Raster.Load(compound, TestImages.Context, new ReaderOptions { Recovery = RecoveryMode.Strict }));
        using Raster page = Raster.Load(compound, TestImages.Context, new ReaderOptions { Recovery = RecoveryMode.Lenient });
        Assert.Contains(page.Metadata.Warnings, w => w.Id == "DjVu.ColorLayersSkipped");
        using Raster<Gray8> gray = page.As<Gray8>();
        using Raster<Gray8> expected = DjVuCorpusTests.Pbm(Path.Combine(AppContext.BaseDirectory, "reference", "djvu", "compound-p1.pbm.gz"));
        for (int y = 0; y < expected.Height; y++)
        {
            Assert.True(expected.Row(y).SequenceEqual(gray.Row(y)), $"row {y}");
        }
    }

    [Fact]
    public void ACutPageKeepsWhatDecodedWhenLenient()
    {
        byte[] file = File("text1.djvu");
        (int offset, int length) = Chunk(file, "Sjbz");
        byte[] cut = file[..(offset + (length / 2))];
        Assert.ThrowsAny<EgamiException>(() => Raster.Load(new MemoryStream(cut), TestImages.Context, new ReaderOptions { Recovery = RecoveryMode.Strict }));
        using Raster page = Raster.Load(new MemoryStream(cut), TestImages.Context, new ReaderOptions { Recovery = RecoveryMode.Lenient });
        Assert.Equal((640, 420), (page.Width, page.Height));
        Assert.Contains(page.Metadata.Warnings, w => w.Id == "DjVu.MaskDamaged");
    }

    [Fact]
    public void PageSizeIsCheckedBeforeDecoding()
    {
        // INFO says 65535 by 65535: refused by the limits before anything is allocated.
        byte[] file = File("noise.djvu");
        (int offset, _) = Chunk(file, "INFO");
        BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(offset), 65535);
        BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(offset + 2), 65535);
        EgamiContext tight = TestImages.Context with { Limits = new SafetyLimits { MaxPixels = 1 << 20 } };
        Assert.Throws<LimitExceededException>(() => Raster.Load(new MemoryStream(file), tight));
    }

    [Fact]
    public void ShapeSizesAreCheckedAgainstTheLimits()
    {
        // The text page decoded with a memory budget smaller than its page: refused, not allocated.
        EgamiContext tight = TestImages.Context with { Limits = new SafetyLimits { MaxTotalBytes = 64 << 10 } };
        Assert.Throws<LimitExceededException>(() => Raster.Load(Path.Combine(Images, "text1.djvu"), tight));
    }

    [Fact]
    public void DirectoryOffsetsOutsideTheFileAreRefused()
    {
        byte[] file = File("bundled.djvu");
        (int offset, _) = Chunk(file, "DIRM");
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(offset + 3), 0x7FFFFFF0);
        Assert.ThrowsAny<EgamiException>(() => Raster.LoadAll(new MemoryStream(file), TestImages.Context, new ReaderOptions { Recovery = RecoveryMode.Strict }).Dispose());

        // Lenient: the first page is gone, the others still load.
        using RasterList pages = Raster.LoadAll(new MemoryStream(file), TestImages.Context, new ReaderOptions { Recovery = RecoveryMode.Lenient });
        Assert.Equal(2, pages.Count);
    }

    [Fact]
    public void ADirectoryCountLargerThanItsDataIsRefused()
    {
        byte[] file = File("bundled.djvu");
        (int offset, _) = Chunk(file, "DIRM");
        BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(offset + 1), 60000);
        Assert.ThrowsAny<EgamiException>(() => Raster.Probe(new MemoryStream(file), TestImages.Context));
    }

    [Fact]
    public void AnIncludeCycleIsRefused()
    {
        // The shared file's FORM:DJVI gets an INCL of itself in place of its dictionary's id: the reader stops, not loops.
        byte[] file = File("shared.djvu");
        int djvi = file.AsSpan().IndexOf("DJVIDjbz"u8);
        Assert.True(djvi > 0);
        "INCL"u8.CopyTo(file.AsSpan(djvi + 4));
        (int incl, _) = Chunk(file, "INCL");
        int length = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(incl - 4));
        string id = Encoding.ASCII.GetString(file, incl, length);
        BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(djvi + 8), length);
        Encoding.ASCII.GetBytes(id).CopyTo(file, djvi + 12);
        Assert.ThrowsAny<EgamiException>(() => Raster.Load(new MemoryStream(file), TestImages.Context, new ReaderOptions { Recovery = RecoveryMode.Strict }));
        using Raster page = Raster.Load(new MemoryStream(file), TestImages.Context, new ReaderOptions { Recovery = RecoveryMode.Lenient });
        Assert.Contains(page.Metadata.Warnings, w => w.Id == "DjVu.MaskDamaged");
    }

    [Theory]
    [InlineData("text1.djvu")]
    [InlineData("bundled.djvu")]
    [InlineData("shared.djvu")]
    [InlineData("text3-mmr.djvu")]
    public void SurvivesDamage(string name)
    {
        byte[] original = File(name);
        Random random = new(name.Length * 7919);
        EgamiContext context = TestImages.Context with { Limits = new SafetyLimits { MaxPixels = 1 << 22, MaxTotalBytes = 64 << 20 } };
        for (int i = 0; i < 150; i++)
        {
            byte[] damaged = (byte[])original.Clone();
            int edits = 1 + random.Next(6);
            for (int e = 0; e < edits; e++)
            {
                damaged[random.Next(damaged.Length)] = (byte)random.Next(256);
            }

            foreach (RecoveryMode mode in new[] { RecoveryMode.Strict, RecoveryMode.Lenient })
            {
                try
                {
                    using RasterList pages = Raster.LoadAll(new MemoryStream(damaged), context, new ReaderOptions { Recovery = mode });
                }
                catch (EgamiException)
                {
                }
            }
        }
    }
}

using System.Buffers.Binary;
using System.Security.Cryptography;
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
            size = (size << 1) | zp.DecodeBlockHeaderBit();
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
    public void BzzDecodesDataOfMoreThanOneBlock()
    {
        // 25000 bytes of made-up words, packed in blocks of 10 KB by DjVuLibre 3.5.28: bzz -e10 words.txt bzz-blocks.bzz
        byte[] packed = File("bzz-blocks.bzz");
        byte[]? bytes = Bzz.Decode(packed, 0, packed.Length, 1 << 20, null, out _, out string? problem);
        Assert.Null(problem);
        Assert.NotNull(bytes);
        Assert.Equal("a8bcaaa8c6d774e3bad85fa46c7e6c0c1b6caf116978114361009dd8d02d9924", Convert.ToHexStringLower(SHA256.HashData(bytes)));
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
    public void ColourPagesLoadAsRgbAndGrayPagesAsGray()
    {
        using Raster photo = Raster.Load(Path.Combine(Images, "photo-iw44.djvu"), TestImages.Context);
        Assert.IsType<Raster<Rgb8>>(photo);
        DjVuDetails details = Assert.IsType<DjVuDetails>(photo.Metadata.FormatDetails);
        Assert.Equal(("IW44", null, null), (details.Background, details.Foreground, details.Mask));

        using Raster gray = Raster.Load(Path.Combine(Images, "photo-gray.djvu"), TestImages.Context);
        Assert.IsType<Raster<Gray8>>(gray);

        using Raster compound = Raster.Load(Path.Combine(Images, "compound.djvu"), TestImages.Context, new ReaderOptions { Recovery = RecoveryMode.Strict });
        details = Assert.IsType<DjVuDetails>(compound.Metadata.FormatDetails);
        Assert.Equal(("IW44", "Palette", "JB2"), (details.Background, details.Foreground, details.Mask));

        using Raster jpeg = Raster.Load(Path.Combine(Images, "compound-jpeg.djvu"), TestImages.Context);
        details = Assert.IsType<DjVuDetails>(jpeg.Metadata.FormatDetails);
        Assert.Equal(("JPEG", "JPEG"), (details.Background, details.Foreground));
    }

    [Fact]
    public void MinimumSizePaintsThePageReduced()
    {
        // 320 x 240 with a minimum of 70 x 50: painted at a quarter (80 x 60) by the reader, then reduced no further.
        string path = Path.Combine(Images, "compound-iw44.djvu");
        using Raster full = Raster.Load(path, TestImages.Context);
        using Raster small = Raster.Load(path, TestImages.Context, new ReaderOptions { MinimumSize = new Size(70, 50) });
        Assert.Equal((80, 60), (small.Width, small.Height));

        // Close to the full page reduced by averaging: the layers are rebuilt short of full size and the mask is averaged.
        using Raster<Rgb8> reduced = full.As<Rgb8>().Derive(ops => ops.Resize(80, 60, Operations.ResampleFilter.Box), TestContext.Current.CancellationToken);
        using Raster<Rgb8> got = small.As<Rgb8>();
        double error = 0;
        for (int y = 0; y < 60; y++)
        {
            ReadOnlySpan<byte> a = System.Runtime.InteropServices.MemoryMarshal.AsBytes(reduced.Row(y));
            ReadOnlySpan<byte> b = System.Runtime.InteropServices.MemoryMarshal.AsBytes(got.Row(y));
            for (int x = 0; x < a.Length; x++)
            {
                error += (a[x] - b[x]) * (a[x] - b[x]);
            }
        }

        double psnr = 10 * Math.Log10(255.0 * 255 / (error / (80 * 60 * 3)));
        Assert.True(psnr > 25, $"{psnr:F1} dB");
    }

    [Fact]
    public void ADamagedLayerIsLeftOutWhenLenient()
    {
        // The background's first chunk with a bad serial number: strict refuses the page, lenient paints it without the layer.
        byte[] file = File("compound-iw44.djvu");
        (int offset, _) = Chunk(file, "BG44");
        file[offset] = 5;
        Assert.ThrowsAny<EgamiException>(() => Raster.Load(new MemoryStream(file), TestImages.Context, new ReaderOptions { Recovery = RecoveryMode.Strict }));
        using Raster page = Raster.Load(new MemoryStream(file), TestImages.Context, new ReaderOptions { Recovery = RecoveryMode.Lenient });
        Assert.Contains(page.Metadata.Warnings, w => w.Id == "DjVu.LayerDamaged");
        Assert.Equal((320, 240), (page.Width, page.Height));
    }

    [Fact]
    public void ALayerOfTheWrongSizeIsStretchedWhenLenient()
    {
        // INFO says 330 wide: no subsampling of it gives the 320-wide background.
        byte[] file = File("photo-iw44.djvu");
        (int offset, _) = Chunk(file, "INFO");
        BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(offset), 330);
        Assert.ThrowsAny<EgamiException>(() => Raster.Load(new MemoryStream(file), TestImages.Context, new ReaderOptions { Recovery = RecoveryMode.Strict }));
        using Raster page = Raster.Load(new MemoryStream(file), TestImages.Context, new ReaderOptions { Recovery = RecoveryMode.Lenient });
        Assert.Contains(page.Metadata.Warnings, w => w.Id == "DjVu.LayerSize");
        Assert.Equal(330, page.Width);
    }

    [Fact]
    public void IwLayersCountAgainstTheMemoryBudget()
    {
        EgamiContext tight = TestImages.Context with { Limits = TestImages.Context.Limits with { MaxTotalBytes = 400_000 } };
        Assert.Throws<LimitExceededException>(() => Raster.Load(Path.Combine(Images, "photo-iw44.djvu"), tight));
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
    [InlineData(true)]
    [InlineData(false)]
    public void ASharedFileNamedTwiceIsNotACycle(bool nested)
    {
        // The shared file with the dictionary comes after one with none that the lookup reaches twice: through another shared
        // file that includes it, or from two INCL chunks of the page itself.
        byte[] dictionary = new DjVuWriter.Jb2(0, 0).KeptShape(2, 2).End();
        byte[] mask = new DjVuWriter.Jb2(8, 8, 2).Repeat(2).End();
        byte[][] page = [DjVuWriter.Include("first"), DjVuWriter.Include("notes"), DjVuWriter.Include("shapes"), DjVuWriter.Chunk("Sjbz", mask)];
        byte[] first = nested ? DjVuWriter.SharedForm(DjVuWriter.Include("notes")) : DjVuWriter.SharedForm();
        byte[] notes = DjVuWriter.SharedForm();
        byte[][] forms =
        [
            DjVuWriter.PageForm(8, 8, nested ? page : [page[0], page[1], page[1], page[2], page[3]]),
            first,
            notes,
            DjVuWriter.SharedForm(DjVuWriter.Chunk("Djbz", dictionary)),
        ];
        string[] ids = ["page", "first", "notes", "shapes"];
        byte[] file = DjVuWriter.Bundle(forms, forms.Length, i => i, i => ids[i]);

        using Raster loaded = Raster.Load(new MemoryStream(file), TestImages.Context, new ReaderOptions { Recovery = RecoveryMode.Strict });

        using Raster<Gray8> gray = loaded.As<Gray8>();
        Assert.Contains(Enumerable.Range(0, 8), y => gray.Row(y).ToArray().Any(p => p.L == 0));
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

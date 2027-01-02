using Egami.Formats;
using Egami.Formats.Jbig2;
using Egami.Pixels;

namespace Egami.Tests.Formats.Jbig2;

/// <summary>The JBIG2 encoder: everything it writes decodes in Egami's decoder to the pixels it was given.</summary>
public class Jbig2EncoderTests
{
    [Fact]
    public void EncodesTheT88TestSequence()
    {
        // T.88 H.2: these 32 bytes of decisions, most significant bit first, in one context, code to these 30 bytes.
        byte[] decisions =
        [
            0x00, 0x02, 0x00, 0x51, 0x00, 0x00, 0x00, 0xC0, 0x03, 0x52, 0x87, 0x2A, 0xAA, 0xAA, 0xAA, 0xAA,
            0x82, 0xC0, 0x20, 0x00, 0xFC, 0xD7, 0x9E, 0xF6, 0xBF, 0x7F, 0xED, 0x90, 0x4F, 0x46, 0xA3, 0xBF,
        ];
        byte[] expected =
        [
            0x84, 0xC7, 0x3B, 0xFC, 0xE1, 0xA1, 0x43, 0x04, 0x02, 0x20, 0x00, 0x00, 0x41, 0x0D, 0xBB, 0x86,
            0xF4, 0x31, 0x7F, 0xFF, 0x88, 0xFF, 0x37, 0x47, 0x1A, 0xDB, 0x6A, 0xDF, 0xFF, 0xAC,
        ];
        using MemoryStream output = new();
        MqEncoder mq = new(output);
        byte context = 0;
        for (int i = 0; i < 256; i++)
        {
            mq.Encode((decisions[i >> 3] >> (7 - (i & 7))) & 1, ref context);
        }

        mq.Flush();
        Assert.Equal(expected, output.ToArray());
    }

    [Fact]
    public void IntegersRoundTripThroughTheDecoder()
    {
        long[] values = [0, 1, -1, 3, 4, -4, 19, 20, 83, 84, 339, 340, 4435, 4436, -4436, int.MaxValue, int.MinValue + 1, 123456789, -987654];
        using MemoryStream output = new();
        MqEncoder mq = new(output);
        Jbig2IntegerEncoder encoder = new();
        foreach (long value in values)
        {
            encoder.Encode(mq, value);
        }

        encoder.EncodeOob(mq);
        Jbig2SymbolIdEncoder ids = new(5);
        for (int id = 0; id < 32; id++)
        {
            ids.Encode(mq, id ^ 0x15);
        }

        mq.Flush();
        byte[] coded = output.ToArray();
        MqDecoder decoder = new();
        decoder.Start(coded, 0, coded.Length);
        Jbig2IntegerDecoder integers = new();
        foreach (long value in values)
        {
            Assert.Equal(value, integers.Decode(decoder));
        }

        Assert.Equal(Jbig2IntegerDecoder.Oob, integers.Decode(decoder));
        Jbig2SymbolIdDecoder idDecoder = new(5);
        for (int id = 0; id < 32; id++)
        {
            Assert.Equal(id ^ 0x15, idDecoder.Decode(decoder));
        }
    }

    [Theory]
    [InlineData(1, 1, 0.5)]
    [InlineData(67, 1, 0.5)]
    [InlineData(1, 53, 0.5)]
    [InlineData(129, 65, 0.5)]
    [InlineData(64, 64, 0.05)]
    [InlineData(300, 200, 0.01)]
    [InlineData(301, 77, 0.97)]
    public void GenericRegionsDecodeToTheirPixels(int width, int height, double black)
    {
        byte[] rows = Noise(width, height, black, seed: width * 31 + height);

        // Rows repeated and white rows exercise typical prediction.
        int stride = (width + 7) / 8;
        if (height > 4)
        {
            rows.AsSpan(0, stride).CopyTo(rows.AsSpan(stride));
            rows.AsSpan(3 * stride, stride).Clear();
        }

        byte[] coded = Jbig2Encoder.Encode(rows, width, height);
        AssertDecodes(coded, null, width, height, rows);
    }

    [Fact]
    public void PaddingBitsAreIgnored()
    {
        byte[] rows = Noise(13, 9, 0.5, seed: 4);
        byte[] padded = (byte[])rows.Clone();
        for (int y = 0; y < 9; y++)
        {
            padded[(y * 2) + 1] |= 0x07;
        }

        Assert.Equal(Jbig2Encoder.Encode(rows, 13, 9), Jbig2Encoder.Encode(padded, 13, 9));
    }

    [Fact]
    public void EveryCorpusPageRoundTrips()
    {
        foreach (string name in Directory.EnumerateFiles(Jbig2Corpus.Main.Images, "*.jb2"))
        {
            using RasterList pages = Raster.LoadAll(name);
            foreach (Raster raster in pages)
            {
                Raster<Gray8> page = Assert.IsType<Raster<Gray8>>(raster);
                byte[] rows = Pack(page);
                AssertDecodes(Jbig2Encoder.Encode(rows, page.Width, page.Height), null, page.Width, page.Height, rows);
            }
        }
    }

    [Fact]
    public void SymbolsDrawnAtTheirPlacesDecodeToTheirPixels()
    {
        Random random = new(7);
        List<Jbig2Symbol> symbols = [];
        for (int i = 0; i < 40; i++)
        {
            int w = random.Next(1, 30);
            int h = random.Next(1, 25);
            symbols.Add(new Jbig2Symbol(w, h, Noise(w, h, 0.4, seed: i)));
        }

        Jbig2Page page = new(400, 300) { Resolution = 300 };
        foreach (Jbig2Symbol symbol in symbols)
        {
            page.Symbols.Add(symbol);
        }

        for (int i = 0; i < 500; i++)
        {
            // Some off the page on every side, some overlapping.
            page.Placements.Add(new Jbig2Placement(random.Next(symbols.Count), random.Next(-30, 420), random.Next(-30, 320)));
        }

        byte[] coded = Jbig2Encoder.Encode(page);
        using Raster decoded = AssertDecodes(coded, null, 400, 300, Compose(page, []));
        Assert.Equal(300, decoded.Metadata.Resolution!.Value.ToPerInch().X, 0.01);
    }

    [Fact]
    public void SharedSymbolsGoInTheGlobalsAndABitmapUnderTheSymbols()
    {
        List<Jbig2Symbol> shared = [new(5, 7, Noise(5, 7, 0.5, 1)), new(9, 7, Noise(9, 7, 0.5, 2)), new(3, 12, Noise(3, 12, 0.5, 3))];
        Jbig2Page page = new(120, 80) { Bitmap = Noise(120, 80, 0.02, 9) };
        page.Symbols.Add(new Jbig2Symbol(11, 4, Noise(11, 4, 0.5, 4)));
        page.Placements.Add(new Jbig2Placement(0, 3, 4));
        page.Placements.Add(new Jbig2Placement(1, 10, 4));
        page.Placements.Add(new Jbig2Placement(2, 50, 60));
        page.Placements.Add(new Jbig2Placement(3, 100, 70));
        page.Placements.Add(new Jbig2Placement(1, -4, -2));

        byte[] globals = Jbig2Encoder.EncodeGlobals(shared);
        byte[] coded = Jbig2Encoder.Encode(page, shared);
        using Raster decoded = AssertDecodes(coded, Jbig2Globals.Parse(globals), 120, 80, Compose(page, shared));
        Assert.True(((Jbig2Details)decoded.Metadata.FormatDetails!).UsesGlobals);
    }

    [Fact]
    public void OneSymbolIsEnough()
    {
        Jbig2Page page = new(20, 20);
        page.Symbols.Add(new Jbig2Symbol(4, 4, new byte[] { 0xF0, 0x90, 0x90, 0xF0 }));
        page.Placements.Add(new Jbig2Placement(0, 2, 3));
        page.Placements.Add(new Jbig2Placement(0, 12, 13));
        AssertDecodes(Jbig2Encoder.Encode(page), null, 20, 20, Compose(page, []));
    }

    [Fact]
    public void AFileHoldsEveryPageAndTheSharedSymbols()
    {
        List<Jbig2Symbol> shared = [new(6, 6, Noise(6, 6, 0.5, 1))];
        Jbig2Page[] pages = [new(50, 40) { Bitmap = Noise(50, 40, 0.1, 2) }, new(33, 70), new(10, 10)];
        pages[1].Placements.Add(new Jbig2Placement(0, 5, 5));
        pages[1].Symbols.Add(new Jbig2Symbol(2, 2, new byte[] { 0xC0, 0x40 }));
        pages[1].Placements.Add(new Jbig2Placement(1, 20, 60));
        pages[2].Placements.Add(new Jbig2Placement(0, 1, 1));

        byte[] file = Jbig2Encoder.EncodeFile(pages, shared);
        Assert.Equal(Jbig2Format.Info, Raster.Probe(file).Format);
        using RasterList loaded = Raster.LoadAll(file, options: new ReaderOptions { Recovery = RecoveryMode.Strict });
        Assert.Equal(3, loaded.Count);
        for (int i = 0; i < pages.Length; i++)
        {
            Raster<Gray8> page = Assert.IsType<Raster<Gray8>>(loaded[i]);
            Assert.Equal(Compose(pages[i], shared), Pack(page));
        }
    }

    [Fact]
    public void RefusesWhatItCannotCode()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Jbig2Symbol(0, 1, new byte[1]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Jbig2Symbol(9, 2, new byte[3]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Jbig2Page(1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Jbig2Encoder.Encode(new byte[1], 0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => Jbig2Encoder.Encode(new byte[3], 9, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => Jbig2Encoder.Encode(ReadOnlySpan<byte>.Empty, 100, 100));
        Assert.Throws<ArgumentException>(() => Jbig2Encoder.EncodeGlobals([]));
        Assert.Throws<ArgumentException>(() => Jbig2Encoder.EncodeFile([]));
        Jbig2Page missing = new(10, 10);
        missing.Symbols.Add(null!);
        missing.Placements.Add(new Jbig2Placement(0, 0, 0));
        Assert.Throws<ArgumentNullException>(() => Jbig2Encoder.Encode(missing));
        Jbig2Page placed = new(10, 10);
        placed.Placements.Add(new Jbig2Placement(0, 0, 0));
        Assert.Throws<ArgumentNullException>(() => Jbig2Encoder.Encode(placed, [null!]));
        Jbig2Page page = new(10, 10);
        page.Placements.Add(new Jbig2Placement(0, 0, 0));
        Assert.Throws<ArgumentException>(() => Jbig2Encoder.Encode(page));
    }

    [Fact]
    public void PlacementsFarOffThePageLeaveTheOthersAsDrawn()
    {
        List<Jbig2Symbol> shared = [new(8, 8, Noise(8, 8, 0.5, 3))];
        Jbig2Page page = new(100, 100);
        page.Placements.Add(new Jbig2Placement(0, 10, 10));
        page.Placements.Add(new Jbig2Placement(0, int.MaxValue, 10));
        page.Placements.Add(new Jbig2Placement(0, int.MinValue, int.MinValue));
        Jbig2Page onPage = new(100, 100);
        onPage.Placements.Add(page.Placements[0]);

        using Raster decoded = AssertDecodes(
            Jbig2Encoder.Encode(page, shared), Jbig2Globals.Parse(Jbig2Encoder.EncodeGlobals(shared)), 100, 100, Compose(onPage, shared));
    }

    [Fact]
    public void SegmentsReferredToAgainAreMarkedRetained()
    {
        List<Jbig2Symbol> shared = [new(4, 4, new byte[] { 0xF0, 0x90, 0x90, 0xF0 })];
        Jbig2Page page = new(20, 20);
        page.Symbols.Add(new Jbig2Symbol(2, 2, new byte[] { 0xC0, 0x40 }));
        page.Placements.Add(new Jbig2Placement(0, 1, 1));
        page.Placements.Add(new Jbig2Placement(1, 9, 9));

        // The count byte of each header: how many segments are referred to, then their retain bits and the segment's own.
        Assert.Equal(1, Jbig2Encoder.EncodeGlobals(shared)[5]);
        byte[] coded = Jbig2Encoder.Encode(page, shared);
        List<byte> counts = [];
        for (int at = 0; at < coded.Length;)
        {
            byte count = coded[at + 5];
            counts.Add(count);
            int length = at + 7 + (count >> 5);
            at = length + 4 + System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(coded.AsSpan(length));
        }

        // Page information, the page's dictionary, and the text region, which keeps only the shared dictionary.
        Assert.Equal([0x00, 0x01, 0x42], counts);
    }

    /// <summary>Asserts that embedded segments decode, strictly and without warnings, to the given packed rows.</summary>
    private static Raster AssertDecodes(byte[] coded, Jbig2Globals? globals, int width, int height, byte[] expected)
    {
        Raster raster = Raster.Load(coded, Jbig2Format.Info, options: new Jbig2ReaderOptions { Globals = globals, Recovery = RecoveryMode.Strict });
        Raster<Gray8> page = Assert.IsType<Raster<Gray8>>(raster);
        Assert.Equal((width, height), (page.Width, page.Height));
        Assert.Empty(page.Metadata.Warnings);
        Assert.Equal(Clean(expected, width, height), Pack(page));
        return raster;
    }

    /// <summary>The page the symbols and bitmap make, OR-ed, as packed rows.</summary>
    private static byte[] Compose(Jbig2Page page, List<Jbig2Symbol> shared)
    {
        int stride = (page.Width + 7) / 8;
        byte[] rows = page.Bitmap.IsEmpty ? new byte[stride * page.Height] : Clean(page.Bitmap.ToArray(), page.Width, page.Height);
        foreach (Jbig2Placement p in page.Placements)
        {
            Jbig2Symbol s = p.Symbol < shared.Count ? shared[p.Symbol] : page.Symbols[p.Symbol - shared.Count];
            int ss = (s.Width + 7) / 8;
            for (int y = 0; y < s.Height; y++)
            {
                for (int x = 0; x < s.Width; x++)
                {
                    int px = p.X + x;
                    int py = p.Y + y;
                    if ((uint)px < (uint)page.Width && (uint)py < (uint)page.Height && ((s.Rows.Span[(y * ss) + (x >> 3)] >> (7 - (x & 7))) & 1) != 0)
                    {
                        rows[(py * stride) + (px >> 3)] |= (byte)(0x80 >> (px & 7));
                    }
                }
            }
        }

        return rows;
    }

    private static byte[] Clean(byte[] rows, int width, int height)
    {
        int stride = (width + 7) / 8;
        byte[] clean = rows[..(stride * height)];
        if ((width & 7) != 0)
        {
            for (int y = 0; y < height; y++)
            {
                clean[(y * stride) + stride - 1] &= (byte)(0xFF00 >> (width & 7));
            }
        }

        return clean;
    }

    private static byte[] Pack(Raster<Gray8> page)
    {
        int stride = (page.Width + 7) / 8;
        byte[] rows = new byte[stride * page.Height];
        for (int y = 0; y < page.Height; y++)
        {
            Span<Gray8> row = page.Row(y);
            for (int x = 0; x < page.Width; x++)
            {
                if (row[x].L < 128)
                {
                    rows[(y * stride) + (x >> 3)] |= (byte)(0x80 >> (x & 7));
                }
            }
        }

        return rows;
    }

    private static byte[] Noise(int width, int height, double black, int seed)
    {
        Random random = new(seed);
        int stride = (width + 7) / 8;
        byte[] rows = new byte[stride * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                if (random.NextDouble() < black)
                {
                    rows[(y * stride) + (x >> 3)] |= (byte)(0x80 >> (x & 7));
                }
            }
        }

        return rows;
    }
}

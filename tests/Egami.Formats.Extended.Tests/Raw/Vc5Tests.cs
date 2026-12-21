using System.Security.Cryptography;

using Egami.Formats.Extended.Raw;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.Raw;

/// <summary>
/// GoPro's GPR files (a DNG whose raw data is VC-5, compression 9), built in code: a stream with chosen wavelet bands is read
/// back through the RAW reader, and its mosaic equals what GoPro's own decoder (gpr, Apache-2.0 or MIT) writes for the same
/// bytes. The hashes below were measured that way: Dump writes the streams, and gpr's vc5_decoder_process turned them into the
/// mosaics (red-green-green-blue at 14 bits for a pattern of 0 1 1 2, green-blue over red-green at 12 bits for the others).
/// </summary>
public class Vc5Tests
{
    private static readonly RawReaderOptions Mosaic = new() { Output = RawOutput.Mosaic };

    private static EgamiContext Context => TestImages.Context;

    private static readonly (int Width, int Height, int Seed, int Quantizer, int Prescale, bool Sections, string Pattern, string Hash)[] CaseList =
    [
        (64, 48, 1, 24, 0x2800, false, "RGGB", "9A57896E3641D202AB34C58A4C84D08ED947830F3CF2713E656058F8D92874BD"),
        (66, 50, 2, 40, 0x2800, true, "RGGB", "4719FBA1DC23EF4CD18A72FA08372F656F6A13B30217D0D4154FBEC0872849A9"),
        (96, 80, 3, 96, 0x0000, false, "RGGB", "D0B964C1FCE9A694CC490D31277E0D99DE9E730B90554DD08EDF3BB77131B546"),
        (128, 96, 4, 60, 0x2800, true, "GBRG", "466DA38642E26C775616FC559286340D192920FF202A01405B9059EADD8F8C41"),
        (52, 40, 5, 8, 0x2000, false, "GBRG", "4F6854DBC2F40AC82C985E1FCE79E6AFE6972A2A53BE7ACFFB74930F7B8837F2"),
    ];

    /// <summary>The cases: size, seed, quantiser, prescale tag, sections, the colour pattern, and the hash of GoPro's decoder's mosaic.</summary>
    public static TheoryData<int, int, int, int, int, bool, string, string> Cases
    {
        get
        {
            TheoryData<int, int, int, int, int, bool, string, string> data = [];
            foreach ((int w, int h, int seed, int q, int prescale, bool sections, string pattern, string hash) in CaseList)
            {
                data.Add(w, h, seed, q, prescale, sections, pattern, hash);
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void AStreamDecodesAsGoProsDecoderDoes(int width, int height, int seed, int quantizer, int prescale, bool sections, string pattern, string expected)
    {
        using Raster<Gray16> mosaic = Raster.Load<Gray16>(Gpr(width, height, seed, quantizer, prescale, sections, pattern), Context, Mosaic);
        Assert.Equal((width, height), (mosaic.Width, mosaic.Height));
        Assert.Empty(mosaic.Metadata.Warnings);
        Assert.Equal(expected, Hash(mosaic));
    }

    [Fact]
    public void OneThreadMatchesMany()
    {
        byte[] file = Gpr(96, 80, 3, 60, 0x2800, true, "RGGB");
        using Raster<Gray16> serial = Raster.Load<Gray16>(file, Context with { MaxParallelism = 1 }, Mosaic);
        using Raster<Gray16> parallel = Raster.Load<Gray16>(file, Context with { MaxParallelism = 8 }, Mosaic);
        Assert.Equal(Hash(serial), Hash(parallel));
    }

    [Fact]
    public void ATableCameraTakesItsMatricesFromTheTable()
    {
        // GoPro writes the HERO8's matrices into the GPR of every camera; Adobe measured the HERO7 Black's and HERO10 Black's.
        double[] hero8 = [1.8331, -0.8166, -0.2478, 0.1391, 0.8961, -0.0367, 0.0822, 0.0662, 0.2597];
        static IReadOnlyList<double> Xyz(string model, double[]? matrix)
        {
            DngFile dng = Dng(64, 48, 1, 24, 0x2800, false, "RGGB");
            dng.Model = model;
            dng.ColorMatrix = matrix;
            using Raster<Rgb8> developed = Raster.Load<Rgb8>(dng.Build(), Context, new RawReaderOptions { Demosaic = RawDemosaicMethod.Bilinear });
            return [.. Enumerable.Range(0, 3).Select(c => c switch { 0 => (double)developed.Row(20)[20].R, 1 => developed.Row(20)[20].G, _ => developed.Row(20)[20].B })];
        }

        IReadOnlyList<double> fromTable = Xyz("HERO7 Black", null);
        Assert.Equal(fromTable, Xyz("HERO7 Black", hero8));
        Assert.NotEqual(fromTable, Xyz("HERO8 Black", hero8));
        Assert.Equal(Xyz("HERO8 Black", null), Xyz("HERO8 Black", hero8));
    }

    [Fact]
    public void AnAsShotNeutralOfZerosNamesNoWhite()
    {
        // The HERO10's GPR carries 0 0 0; the reader falls back as for a file with none.
        DngFile dng = Dng(64, 48, 1, 24, 0x2800, false, "RGGB");
        dng.Neutral = [0, 0, 0];
        using Raster<Gray16> mosaic = Raster.Load<Gray16>(dng.Build(), Context, Mosaic);
        Assert.Empty(((RawDetails)mosaic.Metadata.FormatDetails!).AsShotNeutral);
    }

    [Theory]
    [InlineData("marker")]
    [InlineData("cut")]
    [InlineData("band")]
    [InlineData("size")]
    public void ADamagedStreamLeavesBlackAndWarns(string damage)
    {
        byte[] stream = Vc5Files.Stream(64, 48, 1);
        switch (damage)
        {
            case "marker":
                stream[0] = 0;
                break;
            case "cut":
                stream = stream[..(stream.Length / 2)];
                break;
            case "band":
                // The first high-pass band's run codes become ones, which no code of the codebook matches to its end.
                for (int i = 200; i < 260; i++)
                {
                    stream[i] = 0xFF;
                }

                break;
            case "size":
                // ImageWidth 20 becomes 4 × the size: the stream's bands no longer fit.
                stream[10] = 0x01;
                break;
        }

        DngFile dng = Dng(64, 48, 1, 24, 0x2800, false, "RGGB");
        dng.Vc5 = stream;
        using Raster<Gray16> mosaic = Raster.Load<Gray16>(dng.Build(), Context, Mosaic);
        Assert.Contains(mosaic.Metadata.Warnings, w => w.Id.EndsWith("DataDamaged", StringComparison.Ordinal));
        Assert.Equal(0, mosaic.Row(10)[10].L);
    }

    [Fact]
    public void AnImageFormatOtherThanBayerIsNotSupported()
    {
        byte[] stream = Vc5Files.Stream(64, 48, 1);
        stream[22] = 0x00;
        stream[23] = 0x07;
        DngFile dng = Dng(64, 48, 1, 24, 0x2800, false, "RGGB");
        dng.Vc5 = stream;
        Assert.Throws<NotSupportedException>(() => Raster.Load<Gray16>(dng.Build(), Context, Mosaic).Dispose());
    }

    [Fact]
    public void ACorruptStreamIsOnlyEverReportedAsDamage()
    {
        // Review of the decoder's bounds: flipped bytes and cuts anywhere end as damage, never as another exception or a hang.
        byte[] stream = Vc5Files.Stream(64, 48, 7, sections: true);
        Random random = new(11);
        for (int round = 0; round < 300; round++)
        {
            byte[] bad = [.. stream];
            int flips = random.Next(1, 6);
            for (int i = 0; i < flips; i++)
            {
                bad[random.Next(bad.Length)] ^= (byte)(1 << random.Next(8));
            }

            if (round % 5 == 0)
            {
                bad = bad[..random.Next(8, bad.Length)];
            }

            DngFile dng = Dng(64, 48, 1, 24, 0x2800, false, "RGGB");
            dng.Vc5 = bad;
            try
            {
                using Raster<Gray16> mosaic = Raster.Load<Gray16>(dng.Build(), Context, Mosaic);
                Assert.Equal((64, 48), (mosaic.Width, mosaic.Height));
            }
            catch (NotSupportedException)
            {
                // A flipped header tag can name a layout the decoder does not read; anything else is a failure.
            }
        }
    }

    [Fact]
    [Trait("Category", "Allocation")]
    public void ALoadAllocatesLessThanTwiceItsMosaic()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("EGAMI_ALLOCATION_TESTS") == "1", "Allocation budgets run on demand: set EGAMI_ALLOCATION_TESTS=1.");
        byte[] file = Gpr(1024, 768, 3, 60, 0x2800, true, "RGGB");
        EgamiContext one = Context with { MaxParallelism = 1 };
        long fewest = long.MaxValue;
        for (int i = 0; i < 4; i++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            Raster.Load<Gray16>(file, one, Mosaic).Dispose();
            fewest = Math.Min(fewest, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        long mosaic = 1024L * 768 * 2;
        Assert.True(fewest < 2 * mosaic, $"{fewest} B for a {mosaic} B mosaic");
    }

    /// <summary>Writes the streams of <see cref="Cases"/> to the folder EGAMI_VC5_DUMP names, to run gpr's decoder on and hash.</summary>
    [Fact]
    public void Dump()
    {
        string? folder = Environment.GetEnvironmentVariable("EGAMI_VC5_DUMP");
        Assert.SkipWhen(folder is null, "Set EGAMI_VC5_DUMP to a folder to write the reference streams to.");
        int n = 1;
        foreach ((int w, int h, int seed, int q, int prescale, bool sections, string pattern, _) in CaseList)
        {
            File.WriteAllBytes(Path.Combine(folder!, $"case{n}-{pattern}.vc5"), Vc5Files.Stream(w, h, seed, q, prescale, sections));
            n++;
        }
    }

    /// <summary>Writes the raw fuzz target's GPR seeds (tests/images/fuzz/raw-seeds) when EGAMI_WRITE_SEEDS names a folder.</summary>
    [Fact]
    public void WritesTheFuzzSeedsOnRequest()
    {
        string? folder = Environment.GetEnvironmentVariable("EGAMI_WRITE_SEEDS");
        Assert.SkipUnless(folder is { Length: > 0 }, "Set EGAMI_WRITE_SEEDS to a folder to write the GPR fuzz seeds.");
        File.WriteAllBytes(Path.Combine(folder!, "gpr-rggb14.gpr"), Gpr(64, 48, 1, 24, 0x2800, false, "RGGB"));
        File.WriteAllBytes(Path.Combine(folder!, "gpr-gbrg12-sections.gpr"), Gpr(66, 50, 2, 40, 0x2800, true, "GBRG"));
    }

    private static byte[] Gpr(int width, int height, int seed, int quantizer, int prescale, bool sections, string pattern)
        => Dng(width, height, seed, quantizer, prescale, sections, pattern).Build();

    private static DngFile Dng(int width, int height, int seed, int quantizer, int prescale, bool sections, string pattern) => new()
    {
        Make = "GoPro",
        Model = "HERO5 Black",
        Width = width,
        Height = height,
        Compression = 9,
        Vc5 = Vc5Files.Stream(width, height, seed, quantizer, prescale, sections),
        Cfa = pattern == "RGGB" ? [0, 1, 1, 2] : [1, 2, 0, 1],
        White = pattern == "RGGB" ? 16383 : 4095,
        Samples = new ushort[width * height],
    };

    private static string Hash(Raster<Gray16> mosaic)
    {
        byte[] bytes = new byte[mosaic.Width * mosaic.Height * 2];
        for (int y = 0; y < mosaic.Height; y++)
        {
            for (int x = 0; x < mosaic.Width; x++)
            {
                BitConverter.TryWriteBytes(bytes.AsSpan(((y * mosaic.Width) + x) * 2), mosaic.Row(y)[x].L);
            }
        }

        return Convert.ToHexString(SHA256.HashData(bytes));
    }
}

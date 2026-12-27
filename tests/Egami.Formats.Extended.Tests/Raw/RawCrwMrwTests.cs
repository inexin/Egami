using System.Buffers.Binary;
using System.Text;

using Egami.Formats.Extended.Raw;
using Egami.Formats.Jpeg;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.Raw;

/// <summary>
/// "Nikon Z fixes, GoPro GPR and older raws", stage D: Canon CRW (a CIFF heap whose raw record Egami decodes with craft-raw's frozen
/// code tables) and Minolta MRW (a block container in front of a 12-bit mosaic), built in code. The CRW files come from a test-only
/// encoder that is the decoder's model run backwards; the real files' codes are pinned by the gate in egami-compare.
/// </summary>
public class RawCrwMrwTests
{
    private static readonly RawReaderOptions Mosaic = new() { Output = RawOutput.Mosaic };

    private static EgamiContext Context => TestImages.Context;

    // ----- CRW -----

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    public void CrwRoundTripsEveryTableSelector(int selector, bool bigEndian)
    {
        const int Width = 16, Height = 8;
        ushort[] hi = HighPlane(Width * Height);
        byte[] file = Crw(Width, Height, "Canon EOS Test", selector, bigEndian, null, hi);
        AssertEqual(hi, Width, Height, file);
    }

    [Fact]
    public void CrwWithALowBitsPlaneIsTwelveBit()
    {
        const int Width = 16, Height = 8;
        ushort[] hi = HighPlane(Width * Height);
        byte[] low = LowPlane(Width * Height, out ushort[] twoBits);
        ushort[] expected = [.. hi.Select((h, i) => (ushort)((h << 2) | twoBits[i]))];
        byte[] file = Crw(Width, Height, "Canon EOS Test", 0, false, low, hi);
        AssertEqual(expected, Width, Height, file);
        using Raster<Gray16> raster = Raster.Load<Gray16>(file, Context, Mosaic);
        RawDetails details = (RawDetails)raster.Metadata.FormatDetails!;
        Assert.Equal(12, details.BitsPerSample);
    }

    [Fact]
    public void CrwWithoutALowBitsPlaneIsTenBit()
    {
        const int Width = 16, Height = 8;
        byte[] file = Crw(Width, Height, "Canon EOS Test", 0, false, null, HighPlane(Width * Height));
        using Raster<Gray16> raster = Raster.Load<Gray16>(file, Context, Mosaic);
        Assert.Equal(10, ((RawDetails)raster.Metadata.FormatDetails!).BitsPerSample);
    }

    [Fact]
    public void CrwEndOfBlockCodesLeaveTheBlockAtItsChainValues()
    {
        // An end-of-block pair per block: the first sample takes the carry (zero), the rest keep their chain values, all 512 here.
        const int Width = 16, Height = 8;
        byte[] file = CrwWithPayload(Width, Height, "Canon EOS Test", 0, false, EndOfBlocks(Width * Height, 0));
        AssertEqual([.. Enumerable.Repeat((ushort)512, Width * Height)], Width, Height, file);
    }

    [Fact]
    public void CrwRowsStartTheirChainsAgain()
    {
        // Each row starts from 512 again, not from the row above: a frame whose rows all begin 3 above the start.
        const int Width = 16, Height = 8;
        ushort[] hi = new ushort[Width * Height];
        for (int i = 0; i < hi.Length; i++)
        {
            hi[i] = (ushort)(515 + (i % Width % 2 == 0 ? (i / 2 % 3) : 1 + (i / 2 % 3)));
        }

        AssertEqual(hi, Width, Height, Crw(Width, Height, "Canon EOS Test", 0, false, null, hi));
    }

    [Fact]
    public void CrwCutShortIsDamaged()
    {
        const int Width = 64, Height = 32;
        byte[] entropy = Entropy(HighPlane(Width * Height), Width, 0);
        AssertDamaged(CrwWithPayload(Width, Height, "Canon EOS Test", 0, false, entropy[..(entropy.Length / 2)]));
    }

    [Fact]
    public void CrwWithABitPatternThatIsNoCodeIsDamaged()
    {
        // Ones all the way: no code of the tables is that long, so the stream is damaged, not a reason to read on.
        const int Width = 16, Height = 8;
        byte[] payload = new byte[2000];
        Array.Fill(payload, (byte)0xFF);
        for (int i = 1; i < payload.Length; i += 2)
        {
            payload[i] = 0;
        }

        AssertDamaged(CrwWithPayload(Width, Height, "Canon EOS Test", 0, false, payload));
    }

    [Fact]
    public void CrwOfThePowerShotG5IsNotSupported()
    {
        const int Width = 16, Height = 8;
        byte[] file = Crw(Width, Height, "Canon PowerShot G5", 0, false, null, HighPlane(Width * Height));
        Assert.Throws<NotSupportedException>(() => Raster.Load<Gray16>(file, Context, Mosaic).Dispose());
    }

    [Fact]
    public void CrwOfThePowerShotG5LoadsItsEmbeddedPicture()
    {
        using Raster<Rgb8> picture = Raster.Create<Rgb8>(32, 24, Context);
        using MemoryStream jpeg = new();
        picture.Save(jpeg, JpegFormat.Info);
        byte[] file = Crw(16, 8, "Canon PowerShot G5", 0, false, null, HighPlane(128), extra: [(0x2007, jpeg.ToArray())]);
        Assert.Equal(16, Raster.Probe(file, Context).Width);
        using Raster<Rgb8> preview = Raster.Load<Rgb8>(file, Context, new RawReaderOptions { Output = RawOutput.Preview });
        Assert.Equal((32, 24), (preview.Width, preview.Height));
    }

    [Fact]
    public void CrwWithAnUnknownTableSelectorIsNotSupported()
    {
        const int Width = 16, Height = 8;
        byte[] file = Crw(Width, Height, "Canon EOS Test", 7, false, null, HighPlane(Width * Height), selectorOverride: 7);
        Assert.Throws<NotSupportedException>(() => Raster.Load<Gray16>(file, Context, Mosaic).Dispose());
    }

    [Fact]
    public void CrwHeapsThatPointAtThemselvesTerminate()
    {
        // A sub-heap whose record table lists the sub-heap again: the depth and record budgets stop the walk.
        byte[] loop = SelfReferringHeap();
        Assert.ThrowsAny<CorruptDataException>(() => Raster.Load<Gray16>(loop, Context, Mosaic).Dispose());
    }

    [Fact]
    public void CrwWithRecordsPastTheEndOfTheFileIsCorrupt()
    {
        byte[] file = Crw(16, 8, "Canon EOS Test", 0, false, null, HighPlane(128));
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(2), 0xFFFFFFF0);
        Assert.ThrowsAny<CorruptDataException>(() => Raster.Load<Gray16>(file, Context, Mosaic).Dispose());
    }

    [Theory]
    [InlineData(90, 6)]
    [InlineData(180, 3)]
    [InlineData(270, 8)]
    [InlineData(0, 1)]
    public void CrwRotationBecomesAnOrientation(int degrees, int orientation)
    {
        byte[] info = new byte[40];
        BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(12), (uint)degrees);
        byte[] file = Crw(16, 8, "Canon EOS Test", 0, false, null, HighPlane(128), extra: [(0x1810, info)]);
        Assert.Equal(orientation, (int)Raster.Probe(file, Context).Orientation);
    }

    [Fact]
    public void CrwTakesItsWhiteBalanceFromTheColourBalanceRecord()
    {
        // Slot 0 (as shot, no setting record): red 2000, greens 1000, blue 1500 → multipliers 2.0, 1, 1.5.
        ushort[] words = [0, 2000, 1000, 1000, 1500, 0, 0, 0, 0, 0, 0, 0, 0];
        byte[] balance = new byte[words.Length * 2];
        for (int i = 0; i < words.Length; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(balance.AsSpan(i * 2), words[i]);
        }

        byte[] file = Crw(16, 8, "Canon EOS Test", 0, false, null, HighPlane(128), extra: [(0x10A9, balance)]);
        using Raster<Gray16> raster = Raster.Load<Gray16>(file, Context, Mosaic);
        RawDetails details = (RawDetails)raster.Metadata.FormatDetails!;
        AssertGains(details, 2.0, 1.5);
    }

    [Fact]
    public void CrwTakesItsSensorBordersFromSensorInfo()
    {
        const int Width = 16, Height = 8;
        byte[] file = Crw(Width, Height, "Canon EOS Test", 0, false, null, HighPlane(Width * Height), crop: (2, 1, 13, 6));
        using Raster<Gray16> raster = Raster.Load<Gray16>(file, Context, Mosaic);
        RawDetails details = (RawDetails)raster.Metadata.FormatDetails!;
        Assert.Equal((2, 1, 12, 6), (details.ActiveArea.X, details.ActiveArea.Y, details.ActiveArea.Width, details.ActiveArea.Height));
    }

    [Fact]
    public void CrwOfThePowerShotG1IsAComplementarySensor()
    {
        // The G1's filter is green, magenta, yellow and cyan: the mosaic reads, but Egami develops three colours only.
        const int Width = 16, Height = 8;
        ushort[] hi = HighPlane(Width * Height);
        byte[] file = Crw(Width, Height, "Canon PowerShot G1", 0, false, null, hi);
        AssertEqual(hi, Width, Height, file);
        Assert.Throws<NotSupportedException>(() => Raster.Load(file, Context).Dispose());
    }

    // ----- MRW -----

    [Fact]
    public void MrwPackedTwelveBitRoundTrips()
    {
        const int Width = 16, Height = 8;
        ushort[] image = Image(Width, Height, 12, 1);
        AssertEqual(image, Width, Height, Mrw(Width, Height, 12, 0x59, 1, Pack12(image), "DiMAGE Test", wbg: [1000, 520, 530, 1500]));
    }

    [Fact]
    public void MrwSixteenBitWordsAreHeldToTwelveBits()
    {
        const int Width = 8, Height = 4;
        ushort[] words = [.. Enumerable.Range(0, Width * Height).Select(i => (ushort)(i * 300))];
        byte[] data = new byte[words.Length * 2];
        for (int i = 0; i < words.Length; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(i * 2), words[i]);
        }

        AssertEqual([.. words.Select(w => (ushort)Math.Min(w, (ushort)4095))], Width, Height, Mrw(Width, Height, 16, 0x52, 1, data, "DiMAGE Test", wbg: [1000, 520, 530, 1500]));
    }

    [Fact]
    public void MrwWhiteBalanceIsRedAndBlueOverGreen()
    {
        // Cells in Bayer order RGGB: 2000, 1000, 1000, 1500 → 2.0, 1, 1.5.
        const int Width = 16, Height = 8;
        byte[] file = Mrw(Width, Height, 12, 0x59, 1, Pack12(Image(Width, Height, 12, 1)), "DiMAGE Test", wbg: [2000, 1000, 1000, 1500]);
        using Raster<Gray16> raster = Raster.Load<Gray16>(file, Context, Mosaic);
        RawDetails details = (RawDetails)raster.Metadata.FormatDetails!;
        AssertGains(details, 2.0, 1.5);
        Assert.Equal("RGGB", PatternOf(details));
    }

    [Fact]
    public void MrwBayerLayoutFourIsGreenBlueFirst()
    {
        const int Width = 16, Height = 8;
        byte[] file = Mrw(Width, Height, 12, 0x59, 4, Pack12(Image(Width, Height, 12, 2)), "DiMAGE Test", wbg: [1000, 1500, 2000, 1000]);
        using Raster<Gray16> raster = Raster.Load<Gray16>(file, Context, Mosaic);
        RawDetails details = (RawDetails)raster.Metadata.FormatDetails!;
        Assert.Equal("GBRG", PatternOf(details));
        // Cells G, B, R, G: red is the third cell, blue the second.
        AssertGains(details, 2.0, 1.5);
    }

    [Fact]
    public void MrwTakesItsCameraNameFromTheTiffBlock()
    {
        const int Width = 16, Height = 8;
        byte[] file = Mrw(Width, Height, 12, 0x59, 1, Pack12(Image(Width, Height, 12, 3)), "DiMAGE Test", wbg: [1000, 520, 530, 1500]);
        using Raster<Gray16> raster = Raster.Load<Gray16>(file, Context, Mosaic);
        RawDetails details = (RawDetails)raster.Metadata.FormatDetails!;
        Assert.Equal("DiMAGE Test", details.Model);
        Assert.Equal("MINOLTA", details.Make);
        Assert.Equal(ImageOrientation.Rotate90, Raster.Probe(file, Context).Orientation);
    }

    [Fact]
    public void MrwWithAnUnknownStorageIsNotSupported()
    {
        byte[] file = Mrw(16, 8, 12, 0x11, 1, new byte[200], "DiMAGE Test", wbg: [1000, 520, 530, 1500]);
        Assert.Throws<NotSupportedException>(() => Raster.Load<Gray16>(file, Context, Mosaic).Dispose());
    }

    [Fact]
    public void MrwWithAnUnknownBayerLayoutIsNotSupported()
    {
        byte[] file = Mrw(16, 8, 12, 0x59, 9, Pack12(Image(16, 8, 12, 4)), "DiMAGE Test", wbg: [1000, 520, 530, 1500]);
        Assert.Throws<NotSupportedException>(() => Raster.Load<Gray16>(file, Context, Mosaic).Dispose());
    }

    [Fact]
    public void MrwCutShortIsDamaged()
    {
        const int Width = 64, Height = 32;
        byte[] file = Mrw(Width, Height, 12, 0x59, 1, Pack12(Image(Width, Height, 12, 5)), "DiMAGE Test", wbg: [1000, 520, 530, 1500]);
        AssertDamaged(file[..(file.Length - 800)]);
    }

    [Fact]
    public void MrwWithAHeaderLengthPastTheFileIsCorrupt()
    {
        byte[] file = Mrw(16, 8, 12, 0x59, 1, Pack12(Image(16, 8, 12, 6)), "DiMAGE Test", wbg: [1000, 520, 530, 1500]);
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(4), 0x7FFFFFF0);
        Assert.ThrowsAny<CorruptDataException>(() => Raster.Load<Gray16>(file, Context, Mosaic).Dispose());
    }

    [Fact]
    public void MrwWithoutAnImageSizeIsCorrupt()
    {
        byte[] file = Mrw(0, 0, 12, 0x59, 1, [], "DiMAGE Test", wbg: [1000, 520, 530, 1500]);
        Assert.ThrowsAny<CorruptDataException>(() => Raster.Load<Gray16>(file, Context, Mosaic).Dispose());
    }

    [Fact]
    public void FilesThatClaimAHugeSensorAreRefusedBeforeAnythingBigIsAllocated()
    {
        // 60000 x 60000 samples from a payload of a few bytes: the size check, not an allocation, answers.
        byte[] crw = CrwWithPayload(60000, 60000, "Canon EOS Test", 0, false, new byte[16]);
        Assert.ThrowsAny<Exception>(() => Raster.Load<Gray16>(crw, Context, Mosaic).Dispose());
        byte[] mrw = Mrw(60000, 60000, 12, 0x59, 1, new byte[32], "DiMAGE Test", wbg: [1000, 520, 530, 1500]);
        Assert.ThrowsAny<Exception>(() => Raster.Load<Gray16>(mrw, Context, Mosaic).Dispose());
    }

    [Fact]
    public void WritesTheFuzzSeedsOnRequest()
    {
        if (Environment.GetEnvironmentVariable("EGAMI_WRITE_SEEDS") is not { Length: > 0 } folder)
        {
            return;
        }

        const int Width = 64, Height = 32;
        File.WriteAllBytes(Path.Combine(folder, "canon-10bit.crw"), Crw(Width, Height, "Canon EOS Test", 0, false, null, HighPlane(Width * Height)));
        File.WriteAllBytes(Path.Combine(folder, "canon-12bit-selector1.crw"), Crw(Width, Height, "Canon EOS Test", 1, true, LowPlane(Width * Height, out _), HighPlane(Width * Height)));
        File.WriteAllBytes(Path.Combine(folder, "minolta-packed.mrw"), Mrw(Width, Height, 12, 0x59, 1, Pack12(Image(Width, Height, 12, 7)), "DiMAGE Test", wbg: [1000, 520, 530, 1500]));
    }

    // ----- assertions -----

    private static string PatternOf(RawDetails details) => details.CfaPattern ?? "";

    /// <summary>The as-shot neutral is the inverse of the gains: red, green and blue levels of a neutral surface.</summary>
    private static void AssertGains(RawDetails details, double red, double blue)
    {
        Assert.Equal(3, details.AsShotNeutral.Count);
        Assert.Equal(red, details.AsShotNeutral[1] / details.AsShotNeutral[0], 3);
        Assert.Equal(blue, details.AsShotNeutral[1] / details.AsShotNeutral[2], 3);
    }

    private static void AssertDamaged(byte[] file)
    {
        Assert.Throws<CorruptDataException>(() => Raster.Load<Gray16>(file, Context, new RawReaderOptions { Output = RawOutput.Mosaic, Recovery = RecoveryMode.Strict }).Dispose());
        using Raster<Gray16> lenient = Raster.Load<Gray16>(file, Context, new RawReaderOptions { Output = RawOutput.Mosaic, Recovery = RecoveryMode.Lenient });
        Assert.Contains(lenient.Metadata.Warnings, w => w.Id.EndsWith("DataDamaged", StringComparison.Ordinal));
    }

    private static void AssertEqual(ushort[] expected, int width, int height, byte[] file)
    {
        using Raster<Gray16> mosaic = Raster.Load<Gray16>(file, Context, Mosaic);
        Assert.Equal((width, height), (mosaic.Width, mosaic.Height));
        for (int y = 0; y < height; y++)
        {
            Span<Gray16> row = mosaic.Row(y);
            for (int x = 0; x < width; x++)
            {
                ushort want = expected[(y * width) + x];
                Assert.True(want == row[x].L, $"({x}, {y}): {want} coded, {row[x].L} decoded");
            }
        }
    }

    // ----- builders: CRW -----

    /// <summary>A 10-bit high plane whose differences along each parity chain are never zero inside a block and row starts sit just above 512.</summary>
    private static ushort[] HighPlane(int count) => [.. Enumerable.Range(0, count).Select(i => (ushort)(512 + (i * 3 % 5) + 1))];

    private static byte[] LowPlane(int count, out ushort[] twoBits)
    {
        twoBits = [.. Enumerable.Range(0, count).Select(i => (ushort)((i * 7 + (i >> 3)) & 3))];
        byte[] plane = new byte[(count + 3) / 4];
        for (int i = 0; i < count; i++)
        {
            plane[i >> 2] |= (byte)(twoBits[i] << ((i & 3) * 2));
        }

        return plane;
    }

    /// <summary>The entropy stream of a high plane: the model run backwards. Only (run 0, size s) tokens, so the caller keeps mid-block differences non-zero.</summary>
    private static byte[] Entropy(ushort[] hi, int width, int selector)
    {
        List<bool> bits = [];
        void Push(uint[] table, int size)
        {
            uint entry = table.First(e => ((e >> 5) & 31) == 0 && (e & 31) == size);
            int length = (int)(entry >> 10) & 63, code = (int)(entry >> 16);
            for (int i = length - 1; i >= 0; i--)
            {
                bits.Add(((code >> i) & 1) == 1);
            }
        }

        int even = 512, odd = 512, carry = 0;
        for (int i = 0; i < hi.Length; i++)
        {
            if (i % width == 0)
            {
                even = odd = 512;
            }

            ref int chain = ref (i % 2 == 0 ? ref even : ref odd);
            int step = hi[i] - chain;
            chain = hi[i];
            int diff;
            uint[] table;
            if (i % 64 == 0)
            {
                diff = step - carry;
                carry = step;
                table = CanonCrwDecoder.Codes(selector, true);
            }
            else
            {
                Assert.NotEqual(0, step);
                diff = step;
                table = CanonCrwDecoder.Codes(selector, false);
            }

            int size = diff == 0 ? 0 : 32 - System.Numerics.BitOperations.LeadingZeroCount((uint)Math.Abs(diff));
            Push(table, size);
            if (size > 0)
            {
                int m = diff > 0 ? diff : diff + (1 << size) - 1;
                for (int b = size - 1; b >= 0; b--)
                {
                    bits.Add(((m >> b) & 1) == 1);
                }
            }
        }

        return Pack(bits);
    }

    /// <summary>One end-of-block pair per 64-sample block (first-table code, then main-table code).</summary>
    private static byte[] EndOfBlocks(int count, int selector)
    {
        List<bool> bits = [];
        for (int block = 0; block < (count + 63) / 64; block++)
        {
            foreach (bool first in new[] { true, false })
            {
                uint entry = CanonCrwDecoder.Codes(selector, first).First(e => ((e >> 5) & 31) == 0 && (e & 31) == 0);
                int length = (int)(entry >> 10) & 63, code = (int)(entry >> 16);
                for (int i = length - 1; i >= 0; i--)
                {
                    bits.Add(((code >> i) & 1) == 1);
                }
            }
        }

        return Pack(bits);
    }

    private static byte[] Pack(List<bool> bits)
    {
        List<byte> bytes = [];
        for (int i = 0; i < bits.Count; i += 8)
        {
            int b = 0;
            for (int k = 0; k < 8; k++)
            {
                b = (b << 1) | (i + k < bits.Count && bits[i + k] ? 1 : 0);
            }

            bytes.Add((byte)b);
            if (b == 0xFF)
            {
                bytes.Add(0);
            }
        }

        return [.. bytes];
    }

    private static byte[] Crw(int width, int height, string model, int selector, bool bigEndian, byte[]? low, ushort[] hi, int selectorOverride = -1, (int, byte[])[]? extra = null, (int, int, int, int)? crop = null)
    {
        byte[] entropy = selectorOverride >= 0 ? new byte[16] : Entropy(hi, width, selector);
        List<byte> payload = [];
        if (low is not null)
        {
            payload.AddRange(low);
        }

        payload.AddRange(new byte[514]);
        payload.AddRange(entropy);
        payload.AddRange(new byte[] { 0, 0 });
        return CrwFile(width, height, model, selectorOverride >= 0 ? selectorOverride : selector, bigEndian, [.. payload], extra, crop);
    }

    private static byte[] CrwWithPayload(int width, int height, string model, int selector, bool bigEndian, byte[] entropy)
    {
        byte[] payload = [.. new byte[514], .. entropy, 0, 0];
        return CrwFile(width, height, model, selector, bigEndian, payload, null, null);
    }

    private static byte[] CrwFile(int width, int height, string model, int selector, bool big, byte[] payload, (int, byte[])[]? extra, (int, int, int, int)? crop)
    {
        byte[] Put16(int v) => big ? [(byte)(v >> 8), (byte)v] : [(byte)v, (byte)(v >> 8)];
        byte[] Put32(long v) => big ? [(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v] : [(byte)v, (byte)(v >> 8), (byte)(v >> 16), (byte)(v >> 24)];

        (int l, int t, int r, int b) = crop ?? (0, 0, 0, 0);
        byte[] sensorInfo = [.. new[] { 34, width, height, 0, 0, l, t, r, b, 0, 0, 0, 0, 0, 0, 0, 0 }.SelectMany(Put16)];
        byte[] decoderTable = [.. new long[] { selector, 0, 514, 0 }.SelectMany(Put32)];
        byte[] makeModel = Encoding.Latin1.GetBytes("Canon\0" + model + "\0");
        List<(int, byte[])> props = [(0x1031, sensorInfo), (0x1835, decoderTable), (0x080A, makeModel)];
        if (extra is not null)
        {
            props.AddRange(extra);
        }

        return Ciff([(0x2005, payload), (0x300A, Heap(props.Select(p => (p.Item1, p.Item2)).ToList(), big))], big);

        static byte[] Heap(List<(int Code, byte[] Value)> records, bool big) => HeapBytes(records, big);
    }

    private static byte[] HeapBytes(List<(int Code, byte[] Value)> records, bool big)
    {
        byte[] Put16(int v) => big ? [(byte)(v >> 8), (byte)v] : [(byte)v, (byte)(v >> 8)];
        byte[] Put32(long v) => big ? [(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v] : [(byte)v, (byte)(v >> 8), (byte)(v >> 16), (byte)(v >> 24)];
        List<byte> block = [];
        List<(int Code, int Length, int Offset)> entries = [];
        foreach ((int code, byte[] value) in records)
        {
            entries.Add((code, value.Length, block.Count));
            block.AddRange(value);
            if (block.Count % 2 == 1)
            {
                block.Add(0);
            }
        }

        int table = block.Count;
        block.AddRange(Put16(entries.Count));
        foreach ((int code, int length, int offset) in entries)
        {
            block.AddRange(Put16(code));
            block.AddRange(Put32(length));
            block.AddRange(Put32(offset));
        }

        block.AddRange(Put32(table));
        return [.. block];
    }

    /// <summary>A CIFF file: the 26-byte header and the root heap. A record's type code takes its value from <paramref name="records"/>; a sub-heap's is the heap's bytes.</summary>
    private static byte[] Ciff((int Code, byte[] Value)[] records, bool big)
    {
        byte[] Put32(long v) => big ? [(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v] : [(byte)v, (byte)(v >> 8), (byte)(v >> 16), (byte)(v >> 24)];
        List<byte> file = [(byte)(big ? 'M' : 'I'), (byte)(big ? 'M' : 'I')];
        file.AddRange(Put32(26));
        file.AddRange("HEAPCCDR"u8.ToArray());
        file.AddRange(Put32(0x00010002));
        file.AddRange(new byte[8]);
        file.AddRange(HeapBytes([.. records.Select(r => (r.Code, r.Value))], big));
        return [.. file];
    }

    /// <summary>A heap whose only record is a sub-heap that is the same block: the walk must stop at its depth limit.</summary>
    private static byte[] SelfReferringHeap()
    {
        // Root heap: one record (type code 0x2800|0x300A → storage type 5, a sub-heap) of size = the whole root block and offset 0.
        byte[] header = [(byte)'I', (byte)'I', 26, 0, 0, 0, .. "HEAPCCDR"u8.ToArray(), 2, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        // Block (after the header): table at 0: count 1, one record, then the 4-byte table offset.
        byte[] block = [1, 0, 0x0A, 0x28, 16, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        // Record at +2: code 0x280A, length 16, offset 0 → the same block; table offset (last 4 bytes) = 0.
        return [.. header, .. block];
    }

    // ----- builders: MRW -----

    private static byte[] Pack12(ushort[] image)
    {
        byte[] data = new byte[image.Length / 2 * 3];
        for (int i = 0, o = 0; i + 1 < image.Length; i += 2, o += 3)
        {
            data[o] = (byte)(image[i] >> 4);
            data[o + 1] = (byte)(((image[i] & 15) << 4) | (image[i + 1] >> 8));
            data[o + 2] = (byte)image[i + 1];
        }

        return data;
    }

    private static byte[] Mrw(int width, int height, int bits, int storage, int bayer, byte[] data, string model, int[] wbg)
    {
        static byte[] Block(string name, byte[] body)
        {
            byte[] block = new byte[8 + body.Length];
            block[0] = 0;
            Encoding.ASCII.GetBytes(name).CopyTo(block, 1);
            BinaryPrimitives.WriteUInt32BigEndian(block.AsSpan(4), (uint)body.Length);
            body.CopyTo(block, 8);
            return block;
        }

        byte[] prd = new byte[24];
        "27730001"u8.CopyTo(prd);
        BinaryPrimitives.WriteUInt16BigEndian(prd.AsSpan(8), (ushort)height);
        BinaryPrimitives.WriteUInt16BigEndian(prd.AsSpan(10), (ushort)width);
        BinaryPrimitives.WriteUInt16BigEndian(prd.AsSpan(12), (ushort)height);
        BinaryPrimitives.WriteUInt16BigEndian(prd.AsSpan(14), (ushort)width);
        prd[16] = (byte)bits;
        prd[17] = (byte)bits;
        prd[18] = (byte)storage;
        BinaryPrimitives.WriteUInt16BigEndian(prd.AsSpan(22), (ushort)bayer);

        byte[] wb = new byte[12];
        for (int i = 0; i < 4; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(wb.AsSpan(4 + (2 * i)), (ushort)wbg[i]);
        }

        byte[] ttw = Ttw(model);
        byte[] blocks = [.. Block("PRD", prd), .. Block("TTW", ttw), .. Block("WBG", wb)];
        byte[] file = new byte[8 + blocks.Length + data.Length];
        "\0MRM"u8.CopyTo(file);
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(4), (uint)blocks.Length);
        blocks.CopyTo(file, 8);
        data.CopyTo(file, 8 + blocks.Length);
        return file;
    }

    /// <summary>A big-endian TIFF with IFD0 holding Make "MINOLTA", Model and Orientation 6.</summary>
    private static byte[] Ttw(string model)
    {
        byte[] make = Encoding.ASCII.GetBytes("MINOLTA\0"), name = Encoding.ASCII.GetBytes(model + "\0");
        // header 8, IFD at 8: count(2) + 3 entries(36) + next(4) = 42 → data from 50.
        int makeAt = 50, nameAt = makeAt + make.Length;
        byte[] t = new byte[nameAt + name.Length];
        "MM"u8.CopyTo(t);
        BinaryPrimitives.WriteUInt16BigEndian(t.AsSpan(2), 42);
        BinaryPrimitives.WriteUInt32BigEndian(t.AsSpan(4), 8);
        BinaryPrimitives.WriteUInt16BigEndian(t.AsSpan(8), 3);
        void Entry(int at, int tag, int type, int count, uint value)
        {
            BinaryPrimitives.WriteUInt16BigEndian(t.AsSpan(at), (ushort)tag);
            BinaryPrimitives.WriteUInt16BigEndian(t.AsSpan(at + 2), (ushort)type);
            BinaryPrimitives.WriteUInt32BigEndian(t.AsSpan(at + 4), (uint)count);
            BinaryPrimitives.WriteUInt32BigEndian(t.AsSpan(at + 8), value);
        }

        Entry(10, 0x010F, 2, make.Length, (uint)makeAt);
        Entry(22, 0x0110, 2, name.Length, (uint)nameAt);
        Entry(34, 0x0112, 3, 1, 6u << 16);
        make.CopyTo(t, makeAt);
        name.CopyTo(t, nameAt);
        return t;
    }

    private static ushort[] Image(int width, int height, int bits, int seed)
    {
        int max = (1 << bits) - 1;
        ushort[] image = new ushort[width * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                uint hash = (uint)((x * 73856093) ^ (y * 19349663) ^ (seed * 83492791)) * 2654435761u;
                int v = (x * 5) + (y * 3) + (int)(hash >> 26) + (((x / 9) & 1) * (max / 3));
                image[(y * width) + x] = (ushort)(v % (max + 1));
            }
        }

        return image;
    }
}

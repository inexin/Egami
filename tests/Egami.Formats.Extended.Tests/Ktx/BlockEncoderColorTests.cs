using System.Runtime.InteropServices;

using Egami.Formats.Extended.Textures.Blocks;

namespace Egami.Formats.Extended.Tests.Ktx;

/// <summary>Blocks of two very different colours keep both, and the Basis bit reader stays in step.</summary>
public class BlockEncoderColorTests
{
    private static readonly byte[] Red = [255, 0, 0, 255];
    private static readonly byte[] Green = [0, 255, 0, 255];
    private static readonly byte[] Blue = [0, 0, 255, 255];

    public static TheoryData<int, bool> Bc1Cases => new() { { 0, false }, { 4, false }, { 0, true }, { 4, true } };

    [Theory]
    [MemberData(nameof(Bc1Cases))]
    public void Bc1KeepsTwoOpposedColors(int effort, bool greenAndBlue)
    {
        byte[] pixels = Checkerboard(greenAndBlue ? Green : Red, greenAndBlue ? Blue : Green);
        byte[] block = new byte[8], decoded = new byte[64];
        Bc1To5Encoder.EncodeBc1(pixels, block, false, effort);
        Bc1To5.DecodeBc1(block, decoded, false);
        AssertNear(pixels, decoded, 8);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public void Bc7KeepsTwoOpposedColors(int effort)
    {
        byte[] ramp = new byte[64];
        for (int i = 0; i < 16; i++)
        {
            new byte[] { (byte)(255 - (i * 17)), (byte)(i * 17), 0, 255 }.CopyTo(ramp, i * 4);
        }

        foreach (byte[] pixels in new[] { Checkerboard(Red, Green), ramp })
        {
            byte[] block = new byte[16], decoded = new byte[64];
            Bc7Encoder.Encode(pixels, block, effort);
            Bc7.Decode(block, decoded);
            AssertNear(pixels, decoded, 12);
        }
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(4, false)]
    [InlineData(0, true)]
    [InlineData(4, true)]
    public void Bc6hKeepsTwoOpposedColors(int effort, bool isSigned)
    {
        ushort one = BitConverter.HalfToUInt16Bits(Half.One);
        ushort[] pixels = new ushort[64], decoded = new ushort[64];
        for (int i = 0; i < 16; i++)
        {
            pixels[(i * 4) + (((i % 4) + (i / 4)) % 2)] = one;
            pixels[(i * 4) + 3] = one;
        }

        byte[] block = new byte[16];
        Bc6hEncoder.Encode(pixels, block, isSigned, effort);
        Bc6h.Decode(block, decoded, isSigned);
        for (int i = 0; i < 64; i++)
        {
            float expected = (float)BitConverter.UInt16BitsToHalf(pixels[i]), actual = (float)BitConverter.UInt16BitsToHalf(decoded[i]);
            Assert.True(Math.Abs(expected - actual) < 0.1f, $"Value {i}: {expected} became {actual}.");
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(4)]
    public void Etc2PunchThroughKeepsTheColorOfAnOpaqueCorner(int effort)
    {
        foreach (int[] opaque in new int[][] { [10, 11, 14, 15], [15], [0] })
        {
            byte[] pixels = new byte[64], block = new byte[8], decoded = new byte[64];
            foreach (int i in opaque)
            {
                Red.CopyTo(pixels, i * 4);
            }

            EtcEncoder.EncodeRgb(pixels, block, effort, etc2: true, punchThrough: true);
            Etc.DecodeRgb(block, decoded, 4, punchThrough: true);
            foreach (int i in opaque)
            {
                Assert.InRange(decoded[i * 4], 240, 255);
                Assert.InRange(decoded[(i * 4) + 1], 0, 16);
                Assert.InRange(decoded[(i * 4) + 2], 0, 16);
            }
        }
    }

    [Fact]
    public void ARunOfOneSymbolCodesKeepsTheBitsAfterIt()
    {
        List<byte> data = [];
        int count = 0;

        void Write(uint value, int bits)
        {
            for (int i = 0; i < bits; i++, count++)
            {
                if ((count & 7) == 0)
                {
                    data.Add(0);
                }

                data[^1] |= (byte)(((value >> i) & 1) << (count & 7));
            }
        }

        // A table of two symbols of which only symbol 0 is used, with a code of one bit: 19 code length codes, of which
        // those for sizes 0 and 1 (the 5th and 19th in the table's order) have one bit each.
        Write(2, 14);
        Write(19, 5);
        for (int i = 0; i < 19; i++)
        {
            Write(i is 4 or 18 ? 1u : 0u, 3);
        }

        Write(1, 1);
        Write(0, 1);

        const int symbols = 203;
        for (int i = 0; i < symbols; i++)
        {
            Write(0, 1);
        }

        Write(0x9E3779B9, 32);

        BasisBits reader = new(CollectionsMarshal.AsSpan(data));
        BasisHuffman table = BasisHuffman.Read(ref reader);
        for (int i = 0; i < symbols; i++)
        {
            Assert.Equal(0, table.Decode(ref reader));
        }

        Assert.Equal(0x9E3779B9u, reader.Read(32));
    }

    private static byte[] Checkerboard(byte[] a, byte[] b)
    {
        byte[] pixels = new byte[64];
        for (int i = 0; i < 16; i++)
        {
            (((i % 4) + (i / 4)) % 2 == 0 ? a : b).CopyTo(pixels, i * 4);
        }

        return pixels;
    }

    private static void AssertNear(byte[] expected, byte[] actual, int tolerance)
    {
        for (int i = 0; i < 64; i++)
        {
            Assert.True(Math.Abs(expected[i] - actual[i]) <= tolerance, $"Byte {i}: {expected[i]} became {actual[i]}.");
        }
    }
}

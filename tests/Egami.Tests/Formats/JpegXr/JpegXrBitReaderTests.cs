using Egami.Formats.JpegXr;

namespace Egami.Tests.Formats.JpegXr;

/// <summary>The faster paths of the decoder against the plain ones: the bit reader, which refills eight bytes at a time, and the vectors.</summary>
public class JpegXrBitReaderTests
{
    [Fact]
    public void ReadsTheBitsOfTheDataAndThenZeros()
    {
        Random random = new(5);
        for (int i = 0; i < 2000; i++)
        {
            byte[] data = new byte[random.Next(1, 48)];
            random.NextBytes(data);
            int start = random.Next(data.Length);
            int end = random.Next(start, data.Length + 1);
            JpegXrBitReader reader = new(data, start, end);
            long at = start * 8L;

            while (at < (end * 8L) + 80)
            {
                int count = random.Next(33);
                switch (random.Next(6))
                {
                    case 0:
                        Assert.Equal(Bits(data, end, at, count), reader.Peek(count));
                        continue;
                    case 1:
                        reader.Skip(count);
                        break;
                    case 2:
                        uint signed = Bits(data, end, at, count + 1 > 32 ? 0 : count + 1);
                        if (count < 31)
                        {
                            int value = (int)(signed >> 1) * ((signed & 1) != 0 ? -1 : 1);
                            Assert.Equal(value, reader.ReadSigned(count));
                            count += value != 0 ? 1 : 0;
                        }
                        else
                        {
                            count = 0;
                        }

                        break;
                    case 3:
                        // A hot loop's copy of the state.
                        JpegXrBits bits = reader.State;
                        if (bits.Count < count)
                        {
                            reader.Refill(ref bits);
                        }

                        Assert.Equal(Bits(data, end, at, count), bits.Top(count));
                        bits.Skip(count);
                        reader.State = bits;
                        break;
                    case 4:
                        reader.AlignToByte();
                        count = (int)(-at & 7);
                        break;
                    default:
                        Assert.Equal(Bits(data, end, at, count), reader.Read(count));
                        break;
                }

                at += count;
                Assert.Equal(at > end * 8L, reader.Overrun);
                if ((at & 7) == 0)
                {
                    Assert.Equal((int)(at / 8), reader.Position);
                }
            }
        }
    }

    [Fact]
    public void FloatsAreTheSameOnVectorsAsOneAtATime()
    {
        Random random = new(7);
        int[] values = new int[1024];
        foreach (int length in new[] { 1, 10, 13, 23 })
        {
            foreach (int shift in new[] { 0, 3 })
            {
                for (int i = 0; i < values.Length; i++)
                {
                    // Zeros, values below the smallest normal mantissa and ordinary ones, in runs and mixed.
                    values[i] = (i >> 6 & 3) switch
                    {
                        0 => 0,
                        1 => random.Next(-(1 << length), 1 << length) << shift,
                        2 => random.Next(int.MinValue, int.MaxValue),
                        _ => random.Next(3) == 0 ? 0 : random.Next(-(1 << 30), 1 << 30) >> random.Next(30),
                    };
                }

                int[] expected = [.. values.Select(v => JpegXrDecoder.FloatBits(v >> shift, 4, length))];
                int[] actual = [.. values];
                int taken = JpegXrDecoder.FloatBitsVectors(actual, shift, 4, length);
                Assert.Equal(expected.AsSpan(0, taken), actual.AsSpan(0, taken));
                Assert.InRange(taken, values.Length - 64, values.Length);
            }
        }
    }

    [Fact]
    public void EveryHalfBecomesTheSameFloatOnVectors()
    {
        // Every bit pattern in order, so that each vector holds neighbours, and again with zeros and ordinary values between.
        int[] halves = [.. Enumerable.Range(0, 1 << 16), .. Enumerable.Range(0, 1 << 16).Select(i => (i & 3) == 0 ? i : i % 3 == 0 ? 0 : 0x3C00)];
        int[] expected = [.. halves.Select(h => BitConverter.SingleToInt32Bits((float)BitConverter.UInt16BitsToHalf((ushort)h)))];

        JpegXrDecoder.HalfToFloatBits(halves);

        Assert.Equal(expected, halves);
    }

    private static uint Bits(byte[] data, int end, long at, int count)
    {
        uint value = 0;
        for (long bit = at; bit < at + count; bit++)
        {
            value = (value << 1) | (uint)(bit < end * 8L ? (data[bit >> 3] >> (7 - (int)(bit & 7))) & 1 : 0);
        }

        return value;
    }
}

using Egami.Formats.Extended.Raw;

namespace Egami.Formats.Extended.Tests.Raw;

public class SonyLlvcTests
{
    // RDD 34, Figure 6.9: one line of eight coefficient sets.
    private const string Example =
        "100001 0110000010000100" +
        "11000 010" +
        "100001 01001101000000000000" +
        "110000 10" +
        "010" +
        "001 001010011100" +
        "1100 0000" +
        "0";

    private static readonly int[] ExampleLine =
    [
        6, 0, -8, 4, 0, 0, 0, 0, -9, 20, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 1, 2, 3, 4, 0, 0, 0, 0, 0, 0, 0, 0,
    ];

    [Fact]
    public void DecodesTheExampleOfFigure69()
    {
        LlvcEncoder encoder = new();
        int count = 0;
        foreach (char c in Example.Where(c => c != ' '))
        {
            encoder.Put((uint)(c - '0'), 1);
            count++;
        }

        SonyLlvc.Bits bits = new(encoder.ToArray());
        int[] line = new int[32];

        Assert.True(SonyLlvc.DecodeLine(ref bits, line, 0));
        Assert.Equal(ExampleLine, line);
        Assert.Equal(count, bits.Used);
    }

    [Fact]
    public void TheTestEncoderWritesTheExample()
    {
        LlvcEncoder encoder = new();
        encoder.Line(ExampleLine);
        LlvcEncoder expected = new();
        foreach (char c in Example.Where(c => c != ' '))
        {
            expected.Put((uint)(c - '0'), 1);
        }

        Assert.Equal(expected.ToArray(), encoder.ToArray());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void RandomLinesRoundTrip(int seed)
    {
        Random random = new(seed);
        for (int trial = 0; trial < 500; trial++)
        {
            int[][] lines = new int[3][];
            LlvcEncoder encoder = new();
            for (int k = 0; k < lines.Length; k++)
            {
                // Mostly zeros in some trials, so runs of every length come up.
                int density = random.Next(1, 100);
                int magnitude = 1 << random.Next(1, SonyLlvc.MaxDepth);
                lines[k] = [.. Enumerable.Range(0, random.Next(1, 300)).Select(_ => random.Next(100) < density / seed ? random.Next(-magnitude + 1, magnitude) : 0)];
                encoder.Line(lines[k]);
            }

            SonyLlvc.Bits bits = new(encoder.ToArray());
            int qi = random.Next(16);
            foreach (int[] expected in lines)
            {
                int[] line = new int[expected.Length];
                Assert.True(SonyLlvc.DecodeLine(ref bits, line, qi));
                Assert.Equal(expected.Select(v => SonyLlvc.Dequantise(v, qi)), line);
            }
        }
    }

    [Fact]
    public void ARunCanEndAtEveryPosition()
    {
        for (int sets = 2; sets <= 40; sets++)
        {
            for (int end = 1; end < sets; end++)
            {
                int[] expected = new int[sets * 4];
                expected[0] = 1;
                expected[end * 4] = -3;
                LlvcEncoder encoder = new();
                encoder.Line(expected);
                SonyLlvc.Bits bits = new(encoder.ToArray());
                int[] line = new int[expected.Length];

                Assert.True(SonyLlvc.DecodeLine(ref bits, line, 0));
                Assert.Equal(expected, line);
            }
        }
    }

    [Fact]
    public void RandomBytesNeverThrow()
    {
        Random random = new(34);
        int[] line = new int[97];
        for (int trial = 0; trial < 5000; trial++)
        {
            byte[] data = new byte[random.Next(64)];
            random.NextBytes(data);
            SonyLlvc.Bits bits = new(data);
            bool decoded = SonyLlvc.DecodeLine(ref bits, line, random.Next(16));

            Assert.True(!decoded || !bits.Overrun);
        }
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(5, 0, 5)]
    [InlineData(5, 1, 10)]
    [InlineData(-5, 1, -10)]
    [InlineData(1, 1, 2)]
    [InlineData(2, 3, 20)]
    public void DequantisesAsSonyDoes(int q, int qi, int expected) => Assert.Equal(expected, SonyLlvc.Dequantise(q, qi));

    [Fact]
    public void LiftingInPlaceUndoesTheForwardTransform()
    {
        Random random = new(53);
        for (int length = 1; length <= 64; length++)
        {
            foreach (int step in new[] { 1, 2, 4 })
            {
                int[] samples = [.. Enumerable.Range(0, length).Select(_ => random.Next(-4000, 4000))];
                (int[] low, int[] high) = LlvcEncoder.Forward(samples);
                short[] line = new short[length * step];
                for (int i = 0; i < length; i++)
                {
                    line[i * step] = (short)(i % 2 == 0 ? low[i / 2] : high[i / 2]);
                }

                SonyLlvc.LiftAlong(line, step);

                Assert.Equal(samples, Enumerable.Range(0, length).Select(i => (int)line[i * step]));
            }
        }
    }
}

using System.Numerics;

namespace Egami.Formats.Extended.Tests.Raw;

/// <summary>
/// An encoder for the coefficient lines and the 5/3 transform of SMPTE RDD 34, with Sony's rule that a zero set at bit depth 0
/// starts a run, to make test data for the decoder.
/// </summary>
internal sealed class LlvcEncoder
{
    private readonly List<byte> _bytes = [];
    private int _free;

    public byte[] ToArray() => [.. _bytes];

    public void Put(uint value, int count)
    {
        for (int i = count - 1; i >= 0; i--)
        {
            if (_free == 0)
            {
                _bytes.Add(0);
                _free = 8;
            }

            _free--;
            _bytes[^1] |= (byte)(((value >> i) & 1) << _free);
        }
    }

    /// <summary>Writes one line of a sub-band in the order RDD 34's Figure 6.9 reads it.</summary>
    public void Line(ReadOnlySpan<int> line)
    {
        int sets = (line.Length + 3) / 4;
        int[][] values = new int[sets][];
        int[] depths = new int[sets];
        for (int s = 0; s < sets; s++)
        {
            values[s] = new int[4];
            for (int i = 0; i < 4 && (s * 4) + i < line.Length; i++)
            {
                values[s][i] = line[(s * 4) + i];
            }

            depths[s] = 32 - BitOperations.LeadingZeroCount((uint)values[s].Max(Math.Abs));
        }

        int depth = 0, state = 0, run = 0;
        for (int s = 0; s < sets; s++)
        {
            int after = sets - 1 - s;
            if (run != 0)
            {
                run--;
            }

            int next = depths[s];
            if (state == 0)
            {
                if (next == depth)
                {
                    Put(0, 1);
                    if (depth == 0)
                    {
                        state = 1;
                    }
                }
                else if (next > depth)
                {
                    Put(0b10, 2);
                    Put(1, next - depth);
                }
                else if (next > 0)
                {
                    Put(0b11, 2);
                    Put(1, depth - next);
                }
                else
                {
                    Put(0b11, 2);
                    Put(0, depth - 1);
                    state = 1;
                }
            }
            else if (state == 1)
            {
                if (next != 0)
                {
                    Put(1, 1);
                    Put(1, next);
                    state = 0;
                }
                else
                {
                    // The zero sets from here on: this one and those that follow it.
                    int zeros = 1;
                    while (s + zeros < sets && depths[s + zeros] == 0)
                    {
                        zeros++;
                    }

                    if (s + zeros == sets)
                    {
                        Put(0, BitOperations.Log2((uint)after + 1) + 1);
                        run = after + 2;
                    }
                    else
                    {
                        // The set that ends the run is read when the counter reaches 1; a run of 1 has no code.
                        run = zeros + 1;
                        int m = BitOperations.Log2((uint)run);
                        Put(0, m);
                        Put(1, 1);
                        Put((uint)(run - (1 << m)), m);
                    }

                    state = 2;
                }
            }
            else if (run == 1)
            {
                Put(1, next);
                state = 0;
            }

            depth = next;
            if (s > 0)
            {
                Signs(values[s - 1]);
            }

            foreach (int value in values[s])
            {
                Put((uint)Math.Abs(value), depth);
            }
        }

        if (sets > 0)
        {
            Signs(values[sets - 1]);
        }
    }

    private void Signs(int[] set)
    {
        foreach (int value in set)
        {
            if (value != 0)
            {
                Put(value < 0 ? 1u : 0u, 1);
            }
        }
    }

    /// <summary>
    /// The forward 5/3 lifting the decoder's two steps undo. The low samples are those whose position has the parity
    /// <paramref name="phase"/>; values past either end mirror about the end sample.
    /// </summary>
    public static (int[] Low, int[] High) Forward(int[] samples, int phase = 0)
    {
        int n = samples.Length;
        if (n == 1)
        {
            return phase == 0 ? ([samples[0]], []) : ([], [samples[0]]);
        }

        int At(int i) => samples[i < 0 ? -i : i >= n ? (2 * (n - 1)) - i : i];
        int[] low = new int[(n + 1 - phase) / 2], high = new int[n - low.Length];
        for (int k = 0; k < high.Length; k++)
        {
            int at = (2 * k) + 1 - phase;
            high[k] = samples[at] - ((At(at - 1) + At(at + 1)) >> 1);
        }

        for (int j = 0; j < low.Length; j++)
        {
            int before = high[Math.Clamp(j - 1 + phase, 0, high.Length - 1)], after = high[Math.Clamp(j + phase, 0, high.Length - 1)];
            low[j] = samples[(2 * j) + phase] + ((before + after + 2) >> 2);
        }

        return (low, high);
    }
}

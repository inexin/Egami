namespace Egami.Formats.Extended.DjVu;

/// <summary>
/// BZZ, DjVu's general-purpose compressor (DjVu v3 specification, appendix 4): blocks of a Burrows-Wheeler transform whose
/// move-to-front ranks are coded with the ZP-coder and a frequency estimate that keeps common bytes near the front.
/// </summary>
internal static class Bzz
{
    /// <summary>The largest block the specification allows: 4 MiB.</summary>
    private const int MaxBlock = 4 << 20;

    /// <summary>
    /// Decodes a BZZ stream, at most <paramref name="maxLength"/> bytes of output. Returns <see langword="null"/> and sets
    /// <paramref name="problem"/> when the stream is damaged; <paramref name="partial"/> then holds the blocks decoded before.
    /// </summary>
    public static byte[]? Decode(byte[] data, int offset, int length, long maxLength, EgamiInput? input, out byte[] partial, out string? problem)
        => Decode(data, offset, length, maxLength, input, out partial, out problem, out _);

    /// <summary>
    /// Decodes a BZZ stream as the other overload does; <paramref name="past"/> is the length the output would have reached when
    /// it stopped at a block that passed <paramref name="maxLength"/>, and 0 otherwise.
    /// </summary>
    public static byte[]? Decode(byte[] data, int offset, int length, long maxLength, EgamiInput? input, out byte[] partial, out string? problem, out long past)
    {
        past = 0;
        ZpDecoder zp = new(data, offset, length);
        byte[] contexts = new byte[262];
        using MemoryStream output = new();
        problem = null;
        while (true)
        {
            int size = 0;
            for (int i = 0; i < 24; i++)
            {
                size = (size << 1) | zp.DecodeBlockHeaderBit();
            }

            if (size == 0)
            {
                break;
            }

            if (size > MaxBlock || output.Length + size - 1 > maxLength || zp.Overrun > 8)
            {
                problem = size > MaxBlock ? $"A BZZ block of {size} bytes is larger than the 4 MiB the format allows."
                    : zp.Overrun > 8 ? "The BZZ data ends before its last block." : "The BZZ data decodes to more bytes than the chunk can hold.";
                past = size <= MaxBlock && zp.Overrun <= 8 ? output.Length + size - 1 : 0;
                break;
            }

            input?.CancellationToken.ThrowIfCancellationRequested();

            // The block's buffers (the ranks, the sort's links and the output, about 6 bytes a byte) with what decoded before.
            input?.CheckMemory(output.Length + ((long)size * 6));
            byte[] block = new byte[size];
            int marker = DecodeBlock(zp, contexts, block);
            if (marker <= 0 || zp.Overrun > 8 || !Unsort(block, marker, out byte[] bytes))
            {
                problem = zp.Overrun > 8 ? "The BZZ data ends inside a block." : "A BZZ block is damaged: its end marker is missing or misplaced.";
                break;
            }

            output.Write(bytes);
        }

        partial = output.ToArray();
        return problem is null ? partial : null;
    }

    /// <summary>Decodes the move-to-front ranks of one block into <paramref name="block"/>; returns the end marker's place, or -1.</summary>
    private static int DecodeBlock(ZpDecoder zp, byte[] contexts, byte[] block)
    {
        int shift = 0;
        if (zp.DecodeBlockHeaderBit() != 0)
        {
            shift = zp.DecodeBlockHeaderBit() != 0 ? 2 : 1;
        }

        Span<byte> mtf = stackalloc byte[256];
        for (int i = 0; i < 256; i++)
        {
            mtf[i] = (byte)i;
        }

        Span<int> freq = stackalloc int[4];
        freq.Clear();
        int add = 4;
        int rank = 3;
        int marker = -1;
        for (int i = 0; i < block.Length; i++)
        {
            int context = rank < 2 ? rank : 2;
            if (zp.Decode(ref contexts[context]) != 0)
            {
                rank = 0;
            }
            else if (zp.Decode(ref contexts[context + 3]) != 0)
            {
                rank = 1;
            }
            else if (zp.Decode(ref contexts[6]) != 0)
            {
                rank = 2 + Bits(zp, contexts, 7, 1);
            }
            else if (zp.Decode(ref contexts[8]) != 0)
            {
                rank = 4 + Bits(zp, contexts, 9, 2);
            }
            else if (zp.Decode(ref contexts[12]) != 0)
            {
                rank = 8 + Bits(zp, contexts, 13, 3);
            }
            else if (zp.Decode(ref contexts[20]) != 0)
            {
                rank = 16 + Bits(zp, contexts, 21, 4);
            }
            else if (zp.Decode(ref contexts[36]) != 0)
            {
                rank = 32 + Bits(zp, contexts, 37, 5);
            }
            else if (zp.Decode(ref contexts[68]) != 0)
            {
                rank = 64 + Bits(zp, contexts, 69, 6);
            }
            else if (zp.Decode(ref contexts[132]) != 0)
            {
                rank = 128 + Bits(zp, contexts, 133, 7);
            }
            else
            {
                // The end-of-block symbol, of which there is exactly one.
                rank = 256;
                block[i] = 0;
                if (marker >= 0)
                {
                    return -1;
                }

                marker = i;
                continue;
            }

            byte symbol = mtf[rank];
            block[i] = symbol;
            add += add >> shift;
            if (add > 0x10000000)
            {
                add >>= 24;
                for (int j = 0; j < 4; j++)
                {
                    freq[j] >>= 24;
                }
            }

            int estimate = add + (rank < 4 ? freq[rank] : 0);
            int k = rank;
            for (; k > 3; k--)
            {
                mtf[k] = mtf[k - 1];
            }

            for (; k > 0 && estimate >= freq[k - 1]; k--)
            {
                mtf[k] = mtf[k - 1];
                freq[k] = freq[k - 1];
            }

            mtf[k] = symbol;
            freq[k] = estimate;
        }

        return marker;
    }

    /// <summary>Decodes a <paramref name="bits"/>-bit number with the binary tree of contexts from <paramref name="first"/>.</summary>
    private static int Bits(ZpDecoder zp, byte[] contexts, int first, int bits)
    {
        int n = 1;
        int limit = 1 << bits;
        while (n < limit)
        {
            n = (n << 1) | zp.Decode(ref contexts[first + n - 1]);
        }

        return n - limit;
    }

    /// <summary>Undoes the Burrows-Wheeler transform: the block's bytes, the end marker dropped.</summary>
    private static bool Unsort(byte[] block, int marker, out byte[] bytes)
    {
        int size = block.Length;
        int[] rank = new int[size];
        Span<int> count = stackalloc int[256];
        count.Clear();
        for (int i = 0; i < size; i++)
        {
            if (i != marker)
            {
                rank[i] = count[block[i]]++;
            }
        }

        // Where each byte's run starts once the block is sorted; the end marker sorts first.
        int last = 1;
        for (int i = 0; i < 256; i++)
        {
            int n = count[i];
            count[i] = last;
            last += n;
        }

        bytes = new byte[size - 1];
        int k = 0;
        for (int at = size - 2; at >= 0; at--)
        {
            if (k == marker)
            {
                return false;
            }

            byte b = block[k];
            bytes[at] = b;
            k = count[b] + rank[k];
            if ((uint)k >= (uint)size)
            {
                return false;
            }
        }

        return k == marker;
    }
}

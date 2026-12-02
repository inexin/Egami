using System.Numerics;

using Egami.Barcodes.ErrorCorrection;
using Egami.Barcodes.Matrix;

namespace Egami.Barcodes.Reading;

/// <summary>
/// Reads a sampled Rectangular Micro QR Code grid (ISO/IEC 23941): the level from either format word (the nearest valid one
/// for the grid's size), the unmasked data modules in placement order, QR's interleaved Reed-Solomon blocks, and the segments
/// with rMQR's 3-bit mode indicators.
/// </summary>
internal static class RmqrDecoder
{
    private static readonly int[]?[] s_placements = new int[]?[33];

    /// <summary>Decodes an upright grid; <see langword="null"/> when its size is not an rMQR size or it does not decode.</summary>
    public static DecodedData? Decode(BarcodeModules grid)
    {
        int version = RmqrEncoder.VersionOf(grid.Width, grid.Height);
        if (version == 0 || Level(grid, version) is not int level)
        {
            return null;
        }

        // The data modules in placement order, unmasked.
        int total = RmqrEncoder.Total(version);
        byte[] codewords = new byte[total];
        int[] placement = Placement(version);
        for (int bit = 0; bit < placement.Length; bit++)
        {
            int x = placement[bit] & 0xFF, y = placement[bit] >> 8;
            if (grid[x, y] != RmqrEncoder.Masked(x, y))
            {
                codewords[bit >> 3] |= (byte)(0x80 >> (bit & 7));
            }
        }

        // Undo the interleaving, the longer blocks last; correct each block.
        int dataCount = RmqrEncoder.DataCodewords(version, level), blocks = RmqrEncoder.Blocks(version, level);
        int checkCount = (total - dataCount) / blocks, shortData = dataCount / blocks, shortBlocks = blocks - (dataCount % blocks);
        int[][] block = new int[blocks][];
        for (int b = 0; b < blocks; b++)
        {
            block[b] = new int[shortData + (b < shortBlocks ? 0 : 1) + checkCount];
        }

        int k = 0;
        for (int i = 0; i <= shortData; i++)
        {
            for (int b = 0; b < blocks; b++)
            {
                if (i < shortData + (b < shortBlocks ? 0 : 1))
                {
                    block[b][i] = codewords[k++];
                }
            }
        }

        for (int i = 0; i < checkCount; i++)
        {
            for (int b = 0; b < blocks; b++)
            {
                block[b][block[b].Length - checkCount + i] = codewords[k++];
            }
        }

        byte[] data = new byte[dataCount];
        int corrected = 0, d = 0;
        foreach (int[] b in block)
        {
            int fixedCount = ReedSolomon.Decode(GaloisField.Qr, b, checkCount);
            if (fixedCount < 0)
            {
                return null;
            }

            corrected += fixedCount;
            for (int i = 0; i < b.Length - checkCount; i++)
            {
                data[d++] = (byte)b[i];
            }
        }

        return QrDecoder.Parse(data, version, micro: RmqrEncoder.Variant + version) is DecodedData parsed
            ? parsed with
            {
                ErrorsCorrected = corrected,
                Version = version,
                ErrorLevel = QrDecoder.LevelNames[level],
                SymbolSize = new Size(grid.Width, grid.Height),
            }
            : null;
    }

    /// <summary>Reads a format word, beside the finder or the sub-finder, as 18 bits.</summary>
    internal static int FormatWord(BarcodeModules grid, int version, bool finderSide)
    {
        int word = 0;
        foreach ((int x, int y, int bit) in RmqrEncoder.FormatPositions(version, finderSide))
        {
            word |= (grid[x, y] ? 1 : 0) << bit;
        }

        return word;
    }

    /// <summary>
    /// Returns the version (1 to 32) and level (1 M, 3 H) of the format word nearest either word read, at most 3 bits off, or
    /// <see langword="null"/>; <paramref name="version"/> limits it to that version when not 0.
    /// </summary>
    internal static (int Version, int Level)? Format(int finderWord, int subFinderWord, int version = 0)
    {
        int best = -1, bestDistance = 4;
        for (int data = 0; data < 64; data++)
        {
            if (version != 0 && (data & 31) != version - 1)
            {
                continue;
            }

            int distance = Math.Min(
                BitOperations.PopCount((uint)(RmqrEncoder.FormatBits(data, finderSide: true) ^ finderWord)),
                BitOperations.PopCount((uint)(RmqrEncoder.FormatBits(data, finderSide: false) ^ subFinderWord)));
            if (distance < bestDistance)
            {
                (best, bestDistance) = (data, distance);
            }
        }

        return best < 0 ? null : ((best & 31) + 1, best >= 32 ? 3 : 1);
    }

    private static int? Level(BarcodeModules grid, int version) =>
        Format(FormatWord(grid, version, finderSide: true), FormatWord(grid, version, finderSide: false), version) is (_, int level) ? level : null;

    /// <summary>The data modules of a version (y · 256 + x) in placement order, as many as the codewords fill.</summary>
    private static int[] Placement(int version)
    {
        int[]? placement = Volatile.Read(ref s_placements[version]);
        if (placement is not null)
        {
            return placement;
        }

        placement = [.. RmqrEncoder.Order(version, RmqrEncoder.FunctionMask(version)).Take(RmqrEncoder.Total(version) * 8)
            .Select(i => ((i / RmqrEncoder.Width(version)) << 8) | (i % RmqrEncoder.Width(version)))];
        Interlocked.CompareExchange(ref s_placements[version], placement, null);
        return s_placements[version]!;
    }
}

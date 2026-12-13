using static Egami.Formats.JpegXr.JpegXrTransform;

namespace Egami.Formats.JpegXr;

/// <summary>
/// The inverse transform of an image plane, one macroblock position at a time: the position covers the corner shared by the
/// macroblocks at (column - 1, row - 1) and (column, row), so it runs to one past the last column and row (T.832 clause 9.9).
/// </summary>
internal sealed partial class JpegXrPlane
{
    // Where the position is relative to the image's and, with hard tiles, the tiles' edges.
    private bool _left;
    private bool _right;
    private bool _top;
    private bool _bottom;
    private bool _leftAdjacent;
    private bool _rightAdjacent;
    private bool _columnBoundary;
    private bool _rowBoundary;
    private bool _oneLeftOfBoundary;
    private bool _oneRightOfBoundary;

    // The corner lowpass values of the two subsampled chroma channels, held across positions for the corner prediction.
    private readonly int[] _cornerBefore = new int[4];
    private readonly int[] _cornerAfter = new int[4];

    /// <summary>Finishes what can be finished at position (<paramref name="column"/>, <paramref name="row"/>).</summary>
    public void InverseTransform(int column, int row)
    {
        _left = column == 0;
        _right = column == _header.MbWidth;
        _top = row == 0;
        _bottom = row == _header.MbHeight;
        _leftAdjacent = column == 1;
        _rightAdjacent = column == _header.MbWidth - 1;
        _columnBoundary = false;
        _rowBoundary = false;
        _oneLeftOfBoundary = false;
        _oneRightOfBoundary = false;
        if (_scale >= 16)
        {
            // The DC values are the samples of a sixteenth size decode.
            return;
        }

        if (_header.SubVersion == 0)
        {
            InverseTransformLegacy(column, row);
            return;
        }

        if (_header.SubVersion == 9)
        {
            // Hard tiles: the overlap filters stop at tile edges as at the image's edges.
            int[] columns = _header.TileColumns;
            for (int i = 1; i < columns.Length; i++)
            {
                _columnBoundary |= column == columns[i];
                _oneRightOfBoundary |= column - 1 == columns[i];
                _oneLeftOfBoundary |= column + 1 == columns[i];
            }

            int[] rows = _header.TileRows;
            for (int i = 1; i < rows.Length; i++)
            {
                _rowBoundary |= row == rows[i];
            }
        }

        bool subsampled = Color is JpegXrInternalColor.Yuv420 or JpegXrInternalColor.Yuv422;
        int full = subsampled ? 1 : Channels;
        for (int c = 0; c < full; c++)
        {
            TransformFull(Previous[c], Current[c], (column + 1) * 256, c);
        }

        if (Color == JpegXrInternalColor.Yuv420)
        {
            for (int i = 0; i < 2; i++)
            {
                Transform420(Previous[i + 1], Current[i + 1], (column + 1) * 64, i);
            }
        }
        else if (Color == JpegXrInternalColor.Yuv422)
        {
            for (int i = 0; i < 2; i++)
            {
                Transform422(Previous[i + 1], Current[i + 1], (column + 1) * 128, i);
            }
        }
    }

    private static void Filter(int[] p, int a, int b, int c, int d) => Post4(ref p[a], ref p[b], ref p[c], ref p[d]);

    /// <summary>A channel with 16x16 samples to a macroblock.</summary>
    private void TransformFull(int[] p0, int[] p1, int at, int channel)
    {
        bool left = _left;
        bool right = _right;
        bool top = _top;
        bool bottom = _bottom;
        bool vertical = _columnBoundary;
        bool horizontal = _rowBoundary;
        bool leftOrRight = left || right;
        bool topOrBottom = top || bottom;
        int overlap = _header.Overlap;

        // Second level inverse transform.
        if (!(bottom || right))
        {
            SecondStage(p1, at);
            if (Scaled && channel != 0)
            {
                for (int i = 0; i < 256; i += 16)
                {
                    p1[at + i] *= 2;
                }
            }
        }

        // Second level inverse overlap.
        if (overlap == 2)
        {
            if ((top || horizontal) && (left || vertical))
            {
                Filter(p1, at, at + 64, at + 16, at + 80);
            }

            if ((top || horizontal) && (right || vertical))
            {
                Filter(p1, at - 128, at - 64, at - 112, at - 48);
            }

            if ((bottom || horizontal) && (left || vertical))
            {
                Filter(p0, at + 32, at + 96, at + 48, at + 112);
            }

            if ((bottom || horizontal) && (right || vertical))
            {
                Filter(p0, at - 96, at - 32, at - 80, at - 16);
            }

            if ((leftOrRight || vertical) && !topOrBottom && !horizontal)
            {
                if (left || vertical)
                {
                    Post4(ref p0[at + 32], ref p0[at + 48], ref p1[at], ref p1[at + 16]);
                    Post4(ref p0[at + 96], ref p0[at + 112], ref p1[at + 64], ref p1[at + 80]);
                }

                if (right || vertical)
                {
                    int j = at - 128;
                    Post4(ref p0[j + 32], ref p0[j + 48], ref p1[j], ref p1[j + 16]);
                    Post4(ref p0[j + 96], ref p0[j + 112], ref p1[j + 64], ref p1[j + 80]);
                }
            }

            if (!leftOrRight)
            {
                if ((topOrBottom || horizontal) && !vertical)
                {
                    if (top || horizontal)
                    {
                        Filter(p1, at - 128, at - 64, at, at + 64);
                        Filter(p1, at - 112, at - 48, at + 16, at + 80);
                    }

                    if (bottom || horizontal)
                    {
                        int q = at + 32;
                        Filter(p0, q - 128, q - 64, q, q + 64);
                        Filter(p0, q - 112, q - 48, q + 16, q + 80);
                    }
                }

                if (!topOrBottom && !horizontal && !vertical)
                {
                    Post4x4SecondStage(p0, at, p1, at);
                }
            }
        }

        if (_scale >= 4)
        {
            // A quarter size decode stops after the second level (T.832's lowpass bands).
            return;
        }

        // First level inverse transform.
        if (!top)
        {
            FirstStagePairs(p0, at, left ? 32 : -96, right ? 32 : 160);
        }

        if (!bottom)
        {
            FirstStagePairs(p1, at, left ? 0 : -128, right ? 0 : 128);
        }

        if (overlap == 0)
        {
            return;
        }

        // First level inverse overlap.
        if (leftOrRight || vertical)
        {
            if ((top || horizontal) && (left || vertical))
            {
                Filter(p1, at, at + 1, at + 2, at + 3);
            }

            if ((top || horizontal) && (right || vertical))
            {
                Filter(p1, at - 59, at - 60, at - 57, at - 58);
            }

            if ((bottom || horizontal) && (left || vertical))
            {
                Filter(p0, at + 58, at + 59, at + 56, at + 57);
            }

            if ((bottom || horizontal) && (right || vertical))
            {
                Filter(p0, at - 1, at - 2, at - 3, at - 4);
            }

            if (left || vertical)
            {
                FirstLevelSide(p0, p1, at, 10);
            }

            if (right || vertical)
            {
                FirstLevelSide(p0, p1, at, -64 + 14);
            }
        }

        if (top || horizontal)
        {
            for (int j = left ? 0 : -192; j < (right ? -64 : 64); j += 64)
            {
                if (!vertical || j != -64)
                {
                    int q = at + j;
                    Filter(p1, q + 5, q + 4, q + 64, q + 65);
                    Filter(p1, q + 7, q + 6, q + 66, q + 67);
                    Post4x4FirstStage(p1, q, p1, q + 16, 0);
                }
            }
        }

        if (bottom || horizontal)
        {
            for (int j = left ? 0 : -192; j < (right ? -64 : 64); j += 64)
            {
                if (!vertical || j != -64)
                {
                    Post4x4FirstStage(p0, at + 16 + j, p0, at + 32 + j, 0);
                    Post4x4FirstStage(p0, at + 32 + j, p0, at + 48 + j, 0);
                    int q = at + 48 + j;
                    Filter(p0, q + 15, q + 14, q + 74, q + 75);
                    Filter(p0, q + 13, q + 12, q + 72, q + 73);
                }
            }
        }

        if (!top && !bottom && !horizontal)
        {
            for (int j = left ? 0 : -192; j < (right ? -64 : 64); j += 64)
            {
                if (!vertical || j != -64)
                {
                    Post4x4FirstStage(p0, at + 16 + j, p0, at + 32 + j, 0);
                    Post4x4FirstStage(p0, at + 32 + j, p0, at + 48 + j, 0);
                    Post4x4FirstStage(p0, at + 48 + j, p1, at + j, 0);
                    Post4x4FirstStage(p1, at + j, p1, at + j + 16, 0);
                }
            }
        }
    }

    // Two neighboring blocks at every 64th coefficient from "from" up to "to": four at a time where the edges allow.
    private static void FirstStagePairs(int[] p, int at, int from, int to)
    {
        int j = from;
        for (; j + 64 < to; j += 128)
        {
            FirstStages(p, at + j, at + j + 16, at + j + 64, at + j + 80);
        }

        if (j < to)
        {
            FirstStage(p, at + j);
            FirstStage(p, at + j + 16);
        }
    }

    private void FirstLevelSide(int[] p0, int[] p1, int at, int j)
    {
        if (!_top)
        {
            int q = at + 16 + j;
            Filter(p0, q, q - 2, q + 6, q + 8);
            Filter(p0, q + 1, q - 1, q + 7, q + 9);
            Filter(p0, q + 16, q + 14, q + 22, q + 24);
            Filter(p0, q + 17, q + 15, q + 23, q + 25);
        }

        if (!_bottom)
        {
            int q = at + j;
            Filter(p1, q, q - 2, q + 6, q + 8);
            Filter(p1, q + 1, q - 1, q + 7, q + 9);
        }

        if (!(_top || _bottom) && !_rowBoundary)
        {
            int a = at + 48 + j;
            int b = at + j;
            Post4(ref p0[a], ref p0[a - 2], ref p1[b - 10], ref p1[b - 8]);
            Post4(ref p0[a + 1], ref p0[a - 1], ref p1[b - 9], ref p1[b - 7]);
        }
    }

    private void Transform420(int[] p0, int[] p1, int at, int index)
    {
        bool left = _left;
        bool right = _right;
        bool top = _top;
        bool bottom = _bottom;
        bool vertical = _columnBoundary;
        bool horizontal = _rowBoundary;
        bool leftOrRight = left || right;
        bool topOrBottom = top || bottom;
        bool nearLeft = _leftAdjacent || _oneRightOfBoundary;
        bool nearRight = _rightAdjacent || _oneLeftOfBoundary;
        int overlap = _header.Overlap;
        int[] before = _cornerBefore;
        int[] after = _cornerAfter;
        int k = index * 2;

        // Second level inverse transform.
        if (!(bottom || right))
        {
            SecondStageChroma(p1, at, at + 32, at + 16, at + 48, Scaled);
        }

        // Second level inverse overlap.
        if (overlap == 2)
        {
            if (nearLeft && (top || horizontal))
            {
                p1[at - 64] -= p1[at - 32];
            }

            if (nearRight && (top || horizontal))
            {
                before[k] = p1[at];
            }

            if ((right || vertical) && (top || horizontal))
            {
                p1[at - 32] -= before[k];
            }

            if (nearLeft && (bottom || horizontal))
            {
                p0[at - 48] -= p0[at - 16];
            }

            if (nearRight && (bottom || horizontal))
            {
                before[k + 1] = p0[at + 16];
            }

            if ((right || vertical) && (bottom || horizontal))
            {
                p0[at - 16] -= before[k + 1];
            }

            if ((leftOrRight || vertical) && !topOrBottom && !horizontal)
            {
                if (left || vertical)
                {
                    Post2(ref p0[at + 16], ref p1[at]);
                }

                if (right || vertical)
                {
                    Post2(ref p0[at - 16], ref p1[at - 32]);
                }
            }

            if (!leftOrRight)
            {
                if ((topOrBottom || horizontal) && !vertical)
                {
                    if (top || horizontal)
                    {
                        Post2(ref p1[at - 32], ref p1[at]);
                    }

                    if (bottom || horizontal)
                    {
                        Post2(ref p0[at - 16], ref p0[at + 16]);
                    }
                }
                else if (!topOrBottom && !horizontal && !vertical)
                {
                    Post2x2(ref p0[at - 16], ref p0[at + 16], ref p1[at - 32], ref p1[at]);
                }
            }

            if (nearLeft && (top || horizontal))
            {
                p1[at - 64] += p1[at - 32];
            }

            if (nearRight && (top || horizontal))
            {
                after[k] = p1[at];
            }

            if ((right || vertical) && (top || horizontal))
            {
                p1[at - 32] += after[k];
            }

            if (nearLeft && (bottom || horizontal))
            {
                p0[at - 48] += p0[at - 16];
            }

            if (nearRight && (bottom || horizontal))
            {
                after[k + 1] = p0[at + 16];
            }

            if ((right || vertical) && (bottom || horizontal))
            {
                p0[at - 16] += after[k + 1];
            }
        }

        if (_scale >= 4)
        {
            // A quarter size decode stops after the second level (T.832's lowpass bands).
            return;
        }

        // First level inverse transform. The left column waits one macroblock, for the corner filters.
        if (!top)
        {
            for (int j = left ? 48 : nearLeft ? -48 : -16; j < (right || vertical ? 16 : 48); j += 32)
            {
                FirstStage(p0, at + j);
            }
        }

        if (!bottom)
        {
            for (int j = left ? 32 : nearLeft ? -64 : -32; j < (right || vertical ? 0 : 32); j += 32)
            {
                FirstStage(p1, at + j);
            }
        }

        if (overlap == 0)
        {
            return;
        }

        // First level inverse overlap.
        if ((top || horizontal) && nearLeft)
        {
            Filter(p1, at - 64, at - 63, at - 62, at - 61);
        }

        if ((top || horizontal) && (right || vertical))
        {
            Filter(p1, at - 27, at - 28, at - 25, at - 26);
        }

        if ((bottom || horizontal) && nearLeft)
        {
            Filter(p0, at - 38, at - 37, at - 40, at - 39);
        }

        if ((bottom || horizontal) && (right || vertical))
        {
            Filter(p0, at - 1, at - 2, at - 3, at - 4);
        }

        if (!left && !top)
        {
            if (nearLeft)
            {
                if (!bottom && !horizontal)
                {
                    Post4(ref p0[at - 38], ref p0[at - 40], ref p1[at - 64], ref p1[at - 62]);
                    Post4(ref p0[at - 37], ref p0[at - 39], ref p1[at - 63], ref p1[at - 61]);
                }

                Filter(p0, at - 54, at - 56, at - 48, at - 46);
                Filter(p0, at - 53, at - 55, at - 47, at - 45);
            }

            if (bottom || horizontal)
            {
                int q = at - 48;
                Filter(p0, q + 15, q + 14, q + 42, q + 43);
                Filter(p0, q + 13, q + 12, q + 40, q + 41);
                if (!right && !vertical)
                {
                    q = at - 16;
                    Filter(p0, q + 15, q + 14, q + 42, q + 43);
                    Filter(p0, q + 13, q + 12, q + 40, q + 41);
                }
            }
            else
            {
                Post4x4FirstStage(p0, at - 48, p1, at - 64, 32);
                if (!right && !vertical)
                {
                    Post4x4FirstStage(p0, at - 16, p1, at - 32, 32);
                }
            }

            if (right || vertical)
            {
                if (!bottom && !horizontal)
                {
                    Post4(ref p0[at - 2], ref p0[at - 4], ref p1[at - 28], ref p1[at - 26]);
                    Post4(ref p0[at - 1], ref p0[at - 3], ref p1[at - 27], ref p1[at - 25]);
                }

                Filter(p0, at - 18, at - 20, at - 12, at - 10);
                Filter(p0, at - 17, at - 19, at - 11, at - 9);
            }
            else
            {
                Post4x4FirstStage(p0, at - 32, p0, at - 16, 32);
            }

            Post4x4FirstStage(p0, at - 64, p0, at - 48, 32);
        }

        if (top || horizontal)
        {
            if (!left)
            {
                int q = at - 60;
                Filter(p1, q + 1, q, q + 28, q + 29);
                Filter(p1, q + 3, q + 2, q + 30, q + 31);
            }

            if (!left && !right && !vertical)
            {
                int q = at - 28;
                Filter(p1, q + 1, q, q + 28, q + 29);
                Filter(p1, q + 3, q + 2, q + 30, q + 31);
            }
        }
    }

    private void Transform422(int[] p0, int[] p1, int at, int index)
    {
        bool left = _left;
        bool right = _right;
        bool top = _top;
        bool bottom = _bottom;
        bool vertical = _columnBoundary;
        bool horizontal = _rowBoundary;
        bool leftOrRight = left || right;
        bool topOrBottom = top || bottom;
        bool nearLeft = _leftAdjacent || _oneRightOfBoundary;
        bool nearRight = _rightAdjacent || _oneLeftOfBoundary;
        int overlap = _header.Overlap;
        int[] before = _cornerBefore;
        int[] after = _cornerAfter;
        int k = index * 2;

        // Second level inverse transform: a vertical Haar step over the two halves, then each half's 2x2.
        if (!(bottom || right))
        {
            p1[at] -= (p1[at + 32] + 1) >> 1;
            p1[at + 32] += p1[at];
            SecondStageChroma(p1, at, at + 64, at + 16, at + 80, Scaled);
            SecondStageChroma(p1, at + 32, at + 96, at + 48, at + 112, Scaled);
        }

        // Second level inverse overlap.
        if (overlap == 2)
        {
            if (nearLeft && (top || horizontal))
            {
                p1[at - 128] -= p1[at - 64];
            }

            if (nearRight && (top || horizontal))
            {
                before[k] = p1[at];
            }

            if ((right || vertical) && (top || horizontal))
            {
                p1[at - 64] -= before[k];
            }

            if (nearLeft && (bottom || horizontal))
            {
                p0[at - 80] -= p0[at - 16];
            }

            if (nearRight && (bottom || horizontal))
            {
                before[k + 1] = p0[at + 48];
            }

            if ((right || vertical) && (bottom || horizontal))
            {
                p0[at - 16] -= before[k + 1];
            }

            if (!bottom)
            {
                if (leftOrRight || vertical)
                {
                    if (!top && !horizontal)
                    {
                        if (left || vertical)
                        {
                            Post2(ref p0[at + 48], ref p1[at]);
                        }

                        if (right || vertical)
                        {
                            Post2(ref p0[at - 16], ref p1[at - 64]);
                        }
                    }

                    if (left || vertical)
                    {
                        Post2(ref p1[at + 16], ref p1[at + 32]);
                    }

                    if (right || vertical)
                    {
                        Post2(ref p1[at - 48], ref p1[at - 32]);
                    }
                }

                if (!leftOrRight && !vertical)
                {
                    if (top || horizontal)
                    {
                        Post2(ref p1[at - 64], ref p1[at]);
                    }
                    else
                    {
                        Post2x2(ref p0[at - 16], ref p0[at + 48], ref p1[at - 64], ref p1[at]);
                    }

                    Post2x2(ref p1[at - 48], ref p1[at + 16], ref p1[at - 32], ref p1[at + 32]);
                }
            }

            if ((bottom || horizontal) && !leftOrRight && !vertical)
            {
                Post2(ref p0[at - 16], ref p0[at + 48]);
            }

            if (nearLeft && (top || horizontal))
            {
                p1[at - 128] += p1[at - 64];
            }

            if (nearRight && (top || horizontal))
            {
                after[k] = p1[at];
            }

            if ((right || vertical) && (top || horizontal))
            {
                p1[at - 64] += after[k];
            }

            if (nearLeft && (bottom || horizontal))
            {
                p0[at - 80] += p0[at - 16];
            }

            if (nearRight && (bottom || horizontal))
            {
                after[k + 1] = p0[at + 48];
            }

            if ((right || vertical) && (bottom || horizontal))
            {
                p0[at - 16] += after[k + 1];
            }
        }

        if (_scale >= 4)
        {
            // A quarter size decode stops after the second level (T.832's lowpass bands).
            return;
        }

        // First level inverse transform. The left column waits one macroblock, for the corner filters.
        if (!top)
        {
            for (int j = left ? 112 : nearLeft ? -80 : -16; j < (right || vertical ? 48 : 112); j += 64)
            {
                FirstStage(p0, at + j);
            }
        }

        if (!bottom)
        {
            for (int j = left ? 64 : nearLeft ? -128 : -64; j < (right || vertical ? 0 : 64); j += 64)
            {
                FirstStage(p1, at + j);
                FirstStage(p1, at + j + 16);
                FirstStage(p1, at + j + 32);
            }
        }

        if (overlap == 0)
        {
            return;
        }

        // First level inverse overlap.
        if ((top || horizontal) && nearLeft)
        {
            Filter(p1, at - 128, at - 127, at - 126, at - 125);
        }

        if ((top || horizontal) && (right || vertical))
        {
            Filter(p1, at - 59, at - 60, at - 57, at - 58);
        }

        if ((bottom || horizontal) && nearLeft)
        {
            Filter(p0, at - 70, at - 69, at - 72, at - 71);
        }

        if ((bottom || horizontal) && (right || vertical))
        {
            Filter(p0, at - 1, at - 2, at - 3, at - 4);
        }

        int limit = right || vertical ? -64 : 0;
        int first = left ? 0 : -128;
        if (!top)
        {
            if (nearLeft)
            {
                int q = at - 86;
                Filter(p0, q, q - 2, q + 6, q + 8);
                Filter(p0, q + 1, q - 1, q + 7, q + 9);
            }

            if (right || vertical)
            {
                int q = at - 18;
                Filter(p0, q, q - 2, q + 6, q + 8);
                Filter(p0, q + 1, q - 1, q + 7, q + 9);
            }

            for (int j = first; j < limit; j += 64)
            {
                Post4x4FirstStage(p0, at + j + 32, p0, at + j + 48, 0);
            }
        }

        if (!bottom)
        {
            if (nearLeft)
            {
                int q = at - 118;
                Filter(p1, q, q - 2, q + 6, q + 8);
                Filter(p1, q + 1, q - 1, q + 7, q + 9);
                q += 16;
                Filter(p1, q, q - 2, q + 6, q + 8);
                Filter(p1, q + 1, q - 1, q + 7, q + 9);
            }

            if (right || vertical)
            {
                int q = at - 50;
                Filter(p1, q, q - 2, q + 6, q + 8);
                Filter(p1, q + 1, q - 1, q + 7, q + 9);
                q += 16;
                Filter(p1, q, q - 2, q + 6, q + 8);
                Filter(p1, q + 1, q - 1, q + 7, q + 9);
            }

            for (int j = first; j < limit; j += 64)
            {
                Post4x4FirstStage(p1, at + j, p1, at + j + 16, 0);
                Post4x4FirstStage(p1, at + j + 16, p1, at + j + 32, 0);
            }
        }

        if (topOrBottom || horizontal)
        {
            if (top || horizontal)
            {
                for (int j = first; j < limit; j += 64)
                {
                    int q = at + 5 + j;
                    Filter(p1, q, q - 1, q + 59, q + 60);
                    Filter(p1, q + 2, q + 1, q + 61, q + 62);
                }
            }

            if (bottom || horizontal)
            {
                for (int j = first; j < limit; j += 64)
                {
                    int q = at + 61 + j;
                    Filter(p0, q, q - 1, q + 59, q + 60);
                    Filter(p0, q + 2, q + 1, q + 61, q + 62);
                }
            }
        }
        else
        {
            if (nearLeft)
            {
                int j = at - 128;
                Post4(ref p0[j + 58], ref p0[j + 56], ref p1[j], ref p1[j + 2]);
                Post4(ref p0[j + 59], ref p0[j + 57], ref p1[j + 1], ref p1[j + 3]);
            }

            if (right || vertical)
            {
                int j = at - 60;
                Post4(ref p0[j + 58], ref p0[j + 56], ref p1[j], ref p1[j + 2]);
                Post4(ref p0[j + 59], ref p0[j + 57], ref p1[j + 1], ref p1[j + 3]);
            }

            for (int j = first; j < limit; j += 64)
            {
                Post4x4FirstStage(p0, at + j + 48, p1, at + j, 0);
            }
        }
    }
}

using static Egami.Formats.JpegXr.JpegXrTransform;

namespace Egami.Formats.JpegXr;

/// <summary>
/// The inverse transform of HD Photo 1.0 streams (codec subversion 0), position by position as in
/// <see cref="InverseTransform"/>. It has no corner filters and no hard tiles.
/// </summary>
internal sealed partial class JpegXrPlane
{
    private void InverseTransformLegacy(int column, int row)
    {
        // The last macroblock decoded before this position, whose highpass step the first level filter looks at.
        int last = row < _header.MbHeight ? Math.Min(column, _header.MbWidth - 1) : _header.MbWidth - 1;
        bool subsampled = Color is JpegXrInternalColor.Yuv420 or JpegXrInternalColor.Yuv422;
        int full = subsampled ? 1 : Channels;
        for (int c = 0; c < full; c++)
        {
            FullLegacy(Previous[c], Current[c], (column + 1) * 256, c, LegacyStep(c, last));
        }

        for (int i = 0; i < (subsampled ? 2 : 0); i++)
        {
            // jxrlib takes the steps of the first two channels for the two chroma channels.
            int step = LegacyStep(i, last);
            if (Color == JpegXrInternalColor.Yuv420)
            {
                Legacy420(Previous[i + 1], Current[i + 1], (column + 1) * 64, step);
            }
            else
            {
                Legacy422(Previous[i + 1], Current[i + 1], (column + 1) * 128, step);
            }
        }
    }

    private int LegacyStep(int channel, int mbX) => _legacySteps is null ? 255 : _legacySteps[channel][mbX];

    private static void Side(int[] p, int a, int b, int c, int d) => LegacyPost4(ref p[a], ref p[b], ref p[c], ref p[d]);

    private void FirstOverlap(int[] p0, int at0, int[] p1, int at1, int offset, int step) =>
        LegacyPost4x4FirstStage(p0, at0, p1, at1, offset, step, _keep >= 2);

    private void FullLegacy(int[] p0, int[] p1, int at, int channel, int step)
    {
        bool left = _left;
        bool right = _right;
        bool top = _top;
        bool bottom = _bottom;
        bool leftOrRight = left || right;
        bool topOrBottom = top || bottom;
        int overlap = _header.Overlap;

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

        if (overlap == 2)
        {
            if (leftOrRight && !topOrBottom)
            {
                int j = left ? at : at - 128;
                LegacyPost4(ref p0[j + 32], ref p0[j + 48], ref p1[j], ref p1[j + 16]);
                LegacyPost4(ref p0[j + 96], ref p0[j + 112], ref p1[j + 64], ref p1[j + 80]);
            }

            if (!leftOrRight)
            {
                if (topOrBottom)
                {
                    int[] p = top ? p1 : p0;
                    int q = top ? at : at + 32;
                    Side(p, q - 128, q - 64, q, q + 64);
                    Side(p, q - 112, q - 48, q + 16, q + 80);
                }
                else
                {
                    LegacyPost4x4SecondStage(p0, at, p1, at);
                }
            }
        }

        if (_scale >= 4)
        {
            // A quarter size decode stops after the second level (T.832's lowpass bands).
            return;
        }

        if (!top)
        {
            for (int j = left ? 32 : -96; j < (right ? 32 : 160); j += 64)
            {
                FirstStage(p0, at + j);
                FirstStage(p0, at + j + 16);
            }
        }

        if (!bottom)
        {
            for (int j = left ? 0 : -128; j < (right ? 0 : 128); j += 64)
            {
                FirstStage(p1, at + j);
                FirstStage(p1, at + j + 16);
            }
        }

        if (overlap == 0)
        {
            return;
        }

        if (leftOrRight)
        {
            int j = left ? 10 : -64 + 14;
            if (!top)
            {
                int q = at + 16 + j;
                Side(p0, q, q - 2, q + 6, q + 8);
                Side(p0, q + 1, q - 1, q + 7, q + 9);
                Side(p0, q + 16, q + 14, q + 22, q + 24);
                Side(p0, q + 17, q + 15, q + 23, q + 25);
            }

            if (!bottom)
            {
                int q = at + j;
                Side(p1, q, q - 2, q + 6, q + 8);
                Side(p1, q + 1, q - 1, q + 7, q + 9);
            }

            if (!topOrBottom)
            {
                int a = at + 48 + j;
                int b = at + j;
                LegacyPost4(ref p0[a], ref p0[a - 2], ref p1[b - 10], ref p1[b - 8]);
                LegacyPost4(ref p0[a + 1], ref p0[a - 1], ref p1[b - 9], ref p1[b - 7]);
            }
        }

        for (int j = left ? 0 : -192; j < (right ? -64 : 64); j += 64)
        {
            if (top)
            {
                int q = at + j;
                Side(p1, q + 5, q + 4, q + 64, q + 65);
                Side(p1, q + 7, q + 6, q + 66, q + 67);
                FirstOverlap(p1, q, p1, q + 16, 0, step);
            }
            else
            {
                FirstOverlap(p0, at + 16 + j, p0, at + 32 + j, 0, step);
                FirstOverlap(p0, at + 32 + j, p0, at + 48 + j, 0, step);
                if (bottom)
                {
                    int q = at + 48 + j;
                    Side(p0, q + 15, q + 14, q + 74, q + 75);
                    Side(p0, q + 13, q + 12, q + 72, q + 73);
                }
                else
                {
                    FirstOverlap(p0, at + 48 + j, p1, at + j, 0, step);
                    FirstOverlap(p1, at + j, p1, at + j + 16, 0, step);
                }
            }
        }
    }

    private void Legacy420(int[] p0, int[] p1, int at, int step)
    {
        bool left = _left;
        bool right = _right;
        bool top = _top;
        bool bottom = _bottom;
        bool leftOrRight = left || right;
        bool topOrBottom = top || bottom;
        int overlap = _header.Overlap;

        if (!(bottom || right))
        {
            SecondStageChroma(p1, at, at + 32, at + 16, at + 48, Scaled);
        }

        if (overlap == 2)
        {
            if (leftOrRight && !topOrBottom)
            {
                int j = left ? 0 : -32;
                LegacyPost2(ref p0[at + j + 16], ref p1[at + j]);
            }

            if (!leftOrRight)
            {
                if (top)
                {
                    LegacyPost2(ref p1[at - 32], ref p1[at]);
                }
                else if (bottom)
                {
                    LegacyPost2(ref p0[at - 16], ref p0[at + 16]);
                }
                else
                {
                    LegacyPost2x2(ref p0[at - 16], ref p0[at + 16], ref p1[at - 32], ref p1[at]);
                }
            }
        }

        if (_scale >= 4)
        {
            // A quarter size decode stops after the second level (T.832's lowpass bands).
            return;
        }

        if (!top)
        {
            for (int j = left ? 16 : -16; j < (right ? 16 : 48); j += 32)
            {
                FirstStage(p0, at + j);
            }
        }

        if (!bottom)
        {
            for (int j = left ? 0 : -32; j < (right ? 0 : 32); j += 32)
            {
                FirstStage(p1, at + j);
            }
        }

        if (overlap == 0)
        {
            return;
        }

        if (!left && !top)
        {
            for (int j = -48; j < (right ? -16 : 16); j += 32)
            {
                if (bottom)
                {
                    int q = at + j;
                    Side(p0, q + 15, q + 14, q + 42, q + 43);
                    Side(p0, q + 13, q + 12, q + 40, q + 41);
                }
                else
                {
                    FirstOverlap(p0, at + j, p1, at + j - 16, 32, step);
                }
            }

            if (right)
            {
                if (!bottom)
                {
                    LegacyPost4(ref p0[at - 2], ref p0[at - 4], ref p1[at - 28], ref p1[at - 26]);
                    LegacyPost4(ref p0[at - 1], ref p0[at - 3], ref p1[at - 27], ref p1[at - 25]);
                }

                Side(p0, at - 18, at - 20, at - 12, at - 10);
                Side(p0, at - 17, at - 19, at - 11, at - 9);
            }
            else
            {
                FirstOverlap(p0, at - 32, p0, at - 16, 32, step);
            }

            FirstOverlap(p0, at - 64, p0, at - 48, 32, step);
        }
        else if (top)
        {
            for (int j = left ? 0 : -64; j < (right ? -32 : 0); j += 32)
            {
                int q = at + j + 4;
                Side(p1, q + 1, q, q + 28, q + 29);
                Side(p1, q + 3, q + 2, q + 30, q + 31);
            }
        }
        else
        {
            if (!bottom)
            {
                LegacyPost4(ref p0[at + 26], ref p0[at + 24], ref p1[at], ref p1[at + 2]);
                LegacyPost4(ref p0[at + 27], ref p0[at + 25], ref p1[at + 1], ref p1[at + 3]);
            }

            Side(p0, at + 10, at + 8, at + 16, at + 18);
            Side(p0, at + 11, at + 9, at + 17, at + 19);
        }
    }

    private void Legacy422(int[] p0, int[] p1, int at, int step)
    {
        bool left = _left;
        bool right = _right;
        bool top = _top;
        bool bottom = _bottom;
        bool leftOrRight = left || right;
        int overlap = _header.Overlap;

        if (!(bottom || right))
        {
            p1[at] -= (p1[at + 32] + 1) >> 1;
            p1[at + 32] += p1[at];
            SecondStageChroma(p1, at, at + 64, at + 16, at + 80, Scaled);
            SecondStageChroma(p1, at + 32, at + 96, at + 48, at + 112, Scaled);
        }

        if (overlap == 2)
        {
            if (!bottom)
            {
                if (leftOrRight)
                {
                    if (!top)
                    {
                        int k = left ? 0 : -64;
                        LegacyPost2(ref p0[at + 48 + k], ref p1[at + k]);
                    }

                    int j = left ? 16 : -48;
                    LegacyPost2(ref p1[at + j], ref p1[at + j + 16]);
                }
                else
                {
                    if (top)
                    {
                        LegacyPost2(ref p1[at - 64], ref p1[at]);
                    }
                    else
                    {
                        LegacyPost2x2(ref p0[at - 16], ref p0[at + 48], ref p1[at - 64], ref p1[at]);
                    }

                    LegacyPost2x2(ref p1[at - 48], ref p1[at + 16], ref p1[at - 32], ref p1[at + 32]);
                }
            }
            else if (!leftOrRight)
            {
                LegacyPost2(ref p0[at - 16], ref p0[at + 48]);
            }
        }

        if (_scale >= 4)
        {
            // A quarter size decode stops after the second level (T.832's lowpass bands).
            return;
        }

        if (!top)
        {
            for (int j = left ? 48 : -16; j < (right ? 48 : 112); j += 64)
            {
                FirstStage(p0, at + j);
            }
        }

        if (!bottom)
        {
            for (int j = left ? 0 : -64; j < (right ? 0 : 64); j += 64)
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

        int first = left ? 0 : -128;
        int limit = right ? -64 : 0;
        if (!top)
        {
            if (leftOrRight)
            {
                int q = at + (left ? 32 + 10 : -32 + 14);
                Side(p0, q, q - 2, q + 6, q + 8);
                Side(p0, q + 1, q - 1, q + 7, q + 9);
            }

            for (int j = first; j < limit; j += 64)
            {
                FirstOverlap(p0, at + j + 32, p0, at + j + 48, 0, step);
            }
        }

        if (!bottom)
        {
            if (leftOrRight)
            {
                int q = at + (left ? 10 : -64 + 14);
                Side(p1, q, q - 2, q + 6, q + 8);
                Side(p1, q + 1, q - 1, q + 7, q + 9);
                q += 16;
                Side(p1, q, q - 2, q + 6, q + 8);
                Side(p1, q + 1, q - 1, q + 7, q + 9);
            }

            for (int j = first; j < limit; j += 64)
            {
                FirstOverlap(p1, at + j, p1, at + j + 16, 0, step);
                FirstOverlap(p1, at + j + 16, p1, at + j + 32, 0, step);
            }
        }

        if (top || bottom)
        {
            int[] p = top ? p1 : p0;
            int q = at + (top ? 5 : 48 + 13);
            for (int j = first; j < limit; j += 64)
            {
                Side(p, q + j, q + j - 1, q + j + 59, q + j + 60);
                Side(p, q + j + 2, q + j + 1, q + j + 61, q + j + 62);
            }
        }
        else
        {
            if (leftOrRight)
            {
                int j = at + (left ? 0 : -64 + 4);
                LegacyPost4(ref p0[j + 58], ref p0[j + 56], ref p1[j], ref p1[j + 2]);
                LegacyPost4(ref p0[j + 59], ref p0[j + 57], ref p1[j + 1], ref p1[j + 3]);
            }

            for (int j = first; j < limit; j += 64)
            {
                FirstOverlap(p0, at + j + 48, p1, at + j, 0, step);
            }
        }
    }
}

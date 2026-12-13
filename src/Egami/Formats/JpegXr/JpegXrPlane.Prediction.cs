using System.Numerics;

namespace Egami.Formats.JpegXr;

/// <summary>Coefficient and coded block pattern prediction (T.832 clause 9.6 to 9.9).</summary>
internal sealed partial class JpegXrPlane
{
    private const int OrientWeight = 4;

    private void PredictDcAndLowpass(int mbX, bool left, bool top)
    {
        // DC: 0 from the left, 1 from above, 2 their mean, 3 none.
        int dcMode;
        if (left)
        {
            dcMode = top ? 3 : 1;
        }
        else if (top)
        {
            dcMode = 0;
        }
        else
        {
            int l = _prediction[0][mbX - 1].Dc;
            int t = _predictionAbove[0][mbX].Dc;
            int tl = _predictionAbove[0][mbX - 1].Dc;
            long horizontal = Math.Abs((long)tl - l);
            long vertical = Math.Abs((long)tl - t);
            if (Color is not (JpegXrInternalColor.YOnly or JpegXrInternalColor.NComponent))
            {
                int scale = Color == JpegXrInternalColor.Yuv420 ? 8 : Color == JpegXrInternalColor.Yuv422 ? 4 : 2;
                horizontal *= scale;
                vertical *= scale;
                for (int c = 1; c < 3; c++)
                {
                    long cornerChroma = _predictionAbove[c][mbX - 1].Dc;
                    horizontal += Math.Abs(cornerChroma - _prediction[c][mbX - 1].Dc);
                    vertical += Math.Abs(cornerChroma - _predictionAbove[c][mbX].Dc);
                }
            }

            dcMode = horizontal * OrientWeight < vertical ? 1 : vertical * OrientWeight < horizontal ? 0 : 2;
        }

        // Lowpass: 0 from the left, 1 from above, 2 none; only from a neighbour quantized alike.
        int lowpassMode = 2;
        if (dcMode == 1 && _qpLowpass == _predictionAbove[0][mbX].QpIndex)
        {
            lowpassMode = 1;
        }
        else if (dcMode == 0 && _qpLowpass == _prediction[0][mbX - 1].QpIndex)
        {
            lowpassMode = 0;
        }

        bool subsampled = Color is JpegXrInternalColor.Yuv420 or JpegXrInternalColor.Yuv422;
        for (int c = 0; c < Channels; c++)
        {
            bool chroma = subsampled && c > 0;
            int[] dc = _dc[c];
            if (dcMode == 1)
            {
                dc[0] += _predictionAbove[c][mbX].Dc;
            }
            else if (dcMode == 0)
            {
                dc[0] += _prediction[c][mbX - 1].Dc;
            }
            else if (dcMode == 2)
            {
                dc[0] += (_prediction[c][mbX - 1].Dc + _predictionAbove[c][mbX].Dc + (chroma ? 1 : 0)) >> 1;
            }

            if (!chroma)
            {
                if (lowpassMode == 1)
                {
                    ref JpegXrPrediction above = ref _predictionAbove[c][mbX];
                    dc[4] += above.A3;
                    dc[8] += above.A4;
                    dc[12] += above.A5;
                }
                else if (lowpassMode == 0)
                {
                    ref JpegXrPrediction before = ref _prediction[c][mbX - 1];
                    dc[1] += before.A0;
                    dc[2] += before.A1;
                    dc[3] += before.A2;
                }
            }
            else if (Color == JpegXrInternalColor.Yuv420)
            {
                if (lowpassMode == 1)
                {
                    dc[2] += _predictionAbove[c][mbX].A1;
                }
                else if (lowpassMode == 0)
                {
                    dc[1] += _prediction[c][mbX - 1].A0;
                }
            }
            else if (lowpassMode == 1)
            {
                dc[4] += _predictionAbove[c][mbX].A4;
                dc[2] += _predictionAbove[c][mbX].A3;
                dc[6] += dc[2];
            }
            else if (lowpassMode == 0)
            {
                ref JpegXrPrediction before = ref _prediction[c][mbX - 1];
                dc[4] += before.A4;
                dc[1] += before.A0;
                dc[5] += before.A2;
            }
            else if (dcMode == 1)
            {
                dc[6] += dc[2];
            }
        }

        _orientation = 2 - HighpassMode();
    }

    /// <summary>Picks highpass prediction from the lowpass coefficients: 0 from the left, 1 from above, 2 none.</summary>
    private int HighpassMode()
    {
        int[] y = _dc[0];
        long horizontal = Math.Abs((long)y[1]) + Math.Abs((long)y[2]) + Math.Abs((long)y[3]);
        long vertical = Math.Abs((long)y[4]) + Math.Abs((long)y[8]) + Math.Abs((long)y[12]);
        if (Color is not (JpegXrInternalColor.YOnly or JpegXrInternalColor.NComponent))
        {
            for (int c = 1; c < 3; c++)
            {
                int[] u = _dc[c];
                horizontal += Math.Abs((long)u[1]);
                if (Color == JpegXrInternalColor.Yuv420)
                {
                    vertical += Math.Abs((long)u[2]);
                }
                else if (Color == JpegXrInternalColor.Yuv422)
                {
                    vertical += Math.Abs((long)u[2]) + Math.Abs((long)u[6]);
                    horizontal += Math.Abs((long)u[5]);
                }
                else
                {
                    vertical += Math.Abs((long)u[4]);
                }
            }
        }

        return horizontal * OrientWeight < vertical ? 1 : vertical * OrientWeight < horizontal ? 0 : 2;
    }

    private void StorePrediction(int mbX)
    {
        for (int c = 0; c < Channels; c++)
        {
            int[] dc = _dc[c];
            ref JpegXrPrediction p = ref _prediction[c][mbX];
            p.Dc = dc[0];
            p.QpIndex = _qpLowpass;
            if (c == 0 || Color is not (JpegXrInternalColor.Yuv420 or JpegXrInternalColor.Yuv422))
            {
                p.A0 = dc[1];
                p.A1 = dc[2];
                p.A2 = dc[3];
                p.A3 = dc[4];
                p.A4 = dc[8];
                p.A5 = dc[12];
            }
            else if (Color == JpegXrInternalColor.Yuv420)
            {
                p.A0 = dc[1];
                p.A1 = dc[2];
            }
            else
            {
                p.A0 = dc[1];
                p.A1 = dc[2];
                p.A2 = dc[5];
                p.A3 = dc[6];
                p.A4 = dc[4];
            }
        }
    }

    /// <summary>Adds the highpass prediction between the blocks inside the macroblock.</summary>
    private void PredictHighpass(int mbX)
    {
        if (!_plane.HasHighpass)
        {
            return;
        }

        int mode = 2 - _orientation;
        if (mode == 2)
        {
            return;
        }

        bool subsampled = Color is JpegXrInternalColor.Yuv420 or JpegXrInternalColor.Yuv422;
        for (int c = 0; c < Channels; c++)
        {
            int[] row = Current[c];
            int origin = (mbX + 1) * BlockSize(c);
            if (!subsampled || c == 0)
            {
                if (mode == 1)
                {
                    for (int block = 1; block < 16; block++)
                    {
                        if ((block & 3) != 0)
                        {
                            AddFromAbove(row, origin + (16 * block), 16);
                        }
                    }
                }
                else
                {
                    for (int at = 64; at < 256; at += 16)
                    {
                        AddFromLeft(row, origin + at, 64);
                    }
                }
            }
            else if (Color == JpegXrInternalColor.Yuv420)
            {
                if (mode == 1)
                {
                    AddFromAbove(row, origin + 16, 16);
                    AddFromAbove(row, origin + 48, 16);
                }
                else
                {
                    AddFromLeft(row, origin + 32, 32);
                    AddFromLeft(row, origin + 48, 32);
                }
            }
            else if (mode == 1)
            {
                for (int block = 2; block < 8; block++)
                {
                    AddFromAbove(row, origin + BlockOffset422[block], 16);
                }
            }
            else
            {
                for (int block = 1; block < 8; block += 2)
                {
                    AddFromLeft(row, origin + BlockOffset422[block], 64);
                }
            }
        }
    }

    private static void AddFromAbove(int[] row, int at, int distance)
    {
        row[at + 2] += row[at - distance + 2];
        row[at + 10] += row[at - distance + 10];
        row[at + 9] += row[at - distance + 9];
    }

    private static void AddFromLeft(int[] row, int at, int distance)
    {
        row[at + 1] += row[at - distance + 1];
        row[at + 5] += row[at - distance + 5];
        row[at + 6] += row[at - distance + 6];
    }

    private void PredictBlockPatterns(JpegXrContext context, int mbX, bool left, bool top)
    {
        bool subsampled = Color is JpegXrInternalColor.Yuv420 or JpegXrInternalColor.Yuv422;
        ref JpegXrCbpModel model = ref context.CbpModel;
        for (int c = 0; c < Channels; c++)
        {
            int cbp = _cbpDifference[c];
            if (!subsampled || c == 0)
            {
                bool chroma = c > 0;
                int state = chroma ? model.StateChroma : model.StateLuma;
                if (state == 0)
                {
                    if (!left)
                    {
                        cbp ^= (_prediction[c][mbX - 1].Cbp >> 5) & 1;
                    }
                    else
                    {
                        cbp ^= top ? 1 : (_predictionAbove[c][mbX].Cbp >> 10) & 1;
                    }

                    cbp ^= 0x02 & (cbp << 1);
                    cbp ^= 0x10 & (cbp << 3);
                    cbp ^= 0x20 & (cbp << 1);
                    cbp ^= (cbp & 0x33) << 2;
                    cbp ^= (cbp & 0xcc) << 6;
                    cbp ^= (cbp & 0x3300) << 2;
                }
                else if (state == 2)
                {
                    cbp ^= 0xffff;
                }

                int ones = BitOperations.PopCount((uint)(cbp & 0xffff));
                if (chroma)
                {
                    model.StateChroma = UpdateState(ones, ref model.Count0Chroma, ref model.Count1Chroma);
                }
                else
                {
                    model.StateLuma = UpdateState(ones, ref model.Count0Luma, ref model.Count1Luma);
                }
            }
            else
            {
                bool half = Color == JpegXrInternalColor.Yuv420;
                if (model.StateChroma == 0)
                {
                    if (!left)
                    {
                        cbp ^= (_prediction[c][mbX - 1].Cbp >> 1) & 1;
                    }
                    else
                    {
                        cbp ^= top ? 1 : (_predictionAbove[c][mbX].Cbp >> (half ? 2 : 6)) & 1;
                    }

                    if (half)
                    {
                        cbp ^= 0x02 & (cbp << 1);
                        cbp ^= (cbp & 0x3) << 2;
                    }
                    else
                    {
                        cbp ^= (cbp & 0x1) << 1;
                        cbp ^= (cbp & 0x3) << 2;
                        cbp ^= (cbp & 0xc) << 2;
                        cbp ^= (cbp & 0x30) << 2;
                    }
                }
                else if (model.StateChroma == 2)
                {
                    cbp ^= half ? 0xf : 0xff;
                }

                int ones = BitOperations.PopCount((uint)(cbp & 0xffff)) * (half ? 4 : 2);
                model.StateChroma = UpdateState(ones, ref model.Count0Chroma, ref model.Count1Chroma);
            }

            _cbp[c] = cbp;
            _prediction[c][mbX].Cbp = cbp;
        }
    }

    private static int UpdateState(int ones, ref int count0, ref int count1)
    {
        const int average = 3;
        count0 = Saturate(count0 + ones - average);
        count1 = Saturate(count1 + 16 - ones - average);
        if (count0 < 0)
        {
            return count0 < count1 ? 1 : 2;
        }

        return count1 < 0 ? 2 : 0;
    }

    private static int Saturate(int value) => Math.Clamp(value, -16, 15);
}

using Egami.Colors;
using Egami.Pixels;

namespace Egami.Video.Containers.MpegTs;

/// <summary>
/// What the transport stream reader needs from H.264 and HEVC streams without their codec packages: the picture size, bit
/// depth, chroma format, colour and frame rate from the first sequence parameter set (H.264 7.3.2.1.1 and E.1.1, H.265 7.3.2.2
/// and E.2.1), and whether an access unit is a keyframe (H.264 IDR or a recovery point SEI, HEVC IRAP). Egami.Video does not
/// depend on Egami.Video.H264 or Egami.Video.Hevc, so this reads only the fields up to the VUI's timing.
/// </summary>
internal static class TsVideoHeaders
{
    /// <summary>What a sequence parameter set says about the pictures.</summary>
    public readonly record struct Sequence(int Width, int Height, int BitDepth, int ChromaFormatIdc, ColorCodePoints? Color, ChromaSiting? Siting, Rational? FrameRate, Rational AspectRatio, int LumaBits = 8, int ChromaBits = 8);

    // The sample aspect ratios of aspect_ratio_idc 1 to 16 (H.264 Table E-1, H.265 Table E.1).
    private static ReadOnlySpan<byte> AspectRatios =>
    [
        1, 1, 12, 11, 10, 11, 16, 11, 40, 33, 24, 11, 20, 11, 32, 11, 80, 33, 18, 11, 15, 11, 64, 33, 160, 99, 4, 3, 3, 2, 2, 1,
    ];

    /// <summary>Gets whether the codec is HEVC rather than H.264.</summary>
    public static int NalType(byte first, bool hevc) => hevc ? (first >> 1) & 63 : first & 31;

    /// <summary>
    /// Looks through an Annex B access unit up to its first slice: whether it is a keyframe, and the first sequence parameter
    /// set in it, if any, read.
    /// </summary>
    public static bool Scan(ReadOnlySpan<byte> data, bool hevc, bool wantSequence, out Sequence? sequence)
    {
        sequence = null;
        bool key = false;
        int start = UnitStart(data, 0);
        while (start >= 0 && start + (hevc ? 2 : 1) <= data.Length)
        {
            // Slices end the search, so the slice data itself is never scanned for the next start code.
            int type = NalType(data[start], hevc);
            if (hevc ? type < 32 : type is >= 1 and <= 5)
            {
                // The first slice: H.264 IDR pictures and HEVC IRAP pictures (16 to 23) are keyframes.
                return hevc ? type is >= 16 and <= 23 : key || type == 5;
            }

            int next = UnitStart(data, start);
            ReadOnlySpan<byte> unit = data[start..(next < 0 ? data.Length : next - 3)];
            if (wantSequence && sequence is null && type == (hevc ? 33 : 7))
            {
                sequence = hevc ? TryReadHevc(unit) : TryReadH264(unit);
            }
            else if (!hevc && type == 6)
            {
                key |= HasRecoveryPoint(unit);
            }

            start = next;
        }

        return key;
    }

    /// <summary>Finds the first byte of the next NAL unit after a start code at or after <paramref name="from"/>, or -1.</summary>
    private static int UnitStart(ReadOnlySpan<byte> data, int from)
    {
        ReadOnlySpan<byte> startCode = [0, 0, 1];
        int found = from < data.Length ? data[from..].IndexOf(startCode) : -1;
        return found < 0 ? -1 : from + found + 3;
    }

    /// <summary>Tells whether an H.264 SEI NAL unit holds a recovery point message (payload type 6).</summary>
    private static bool HasRecoveryPoint(ReadOnlySpan<byte> unit)
    {
        Span<byte> buffer = unit.Length <= 1024 ? stackalloc byte[unit.Length] : new byte[unit.Length];
        ReadOnlySpan<byte> rbsp = buffer[..Unescape(unit[1..], buffer)];
        int at = 0;
        while (at < rbsp.Length && rbsp[at] != 0x80)
        {
            int type = 0, size = 0;
            while (at < rbsp.Length && rbsp[at] == 0xFF)
            {
                type += 255;
                at++;
            }

            if (at >= rbsp.Length)
            {
                break;
            }

            type += rbsp[at++];
            while (at < rbsp.Length && rbsp[at] == 0xFF)
            {
                size += 255;
                at++;
            }

            if (at >= rbsp.Length)
            {
                break;
            }

            size += rbsp[at++];
            if (type == 6)
            {
                return true;
            }

            at += size;
        }

        return false;
    }

    /// <summary>Removes emulation prevention bytes: 0x03 after two zero bytes (H.264 7.4.1, H.265 7.4.2).</summary>
    private static byte[] Unescape(ReadOnlySpan<byte> nal)
    {
        byte[] rbsp = new byte[nal.Length];
        return rbsp.AsSpan(0, Unescape(nal, rbsp)).ToArray();
    }

    /// <summary>Removes emulation prevention bytes into <paramref name="rbsp"/>; returns its length.</summary>
    private static int Unescape(ReadOnlySpan<byte> nal, Span<byte> rbsp)
    {
        int length = 0, zeros = 0;
        foreach (byte b in nal)
        {
            if (zeros >= 2 && b == 3)
            {
                zeros = 0;
                continue;
            }

            zeros = b == 0 ? zeros + 1 : 0;
            rbsp[length++] = b;
        }

        return length;
    }

    /// <summary>Reads a sequence parameter set NAL unit (with its header), or returns <see langword="null"/> when it does not parse.</summary>
    public static Sequence? ReadSequence(ReadOnlySpan<byte> unit, bool hevc) => unit.Length > (hevc ? 2 : 1) ? hevc ? TryReadHevc(unit) : TryReadH264(unit) : null;

    /// <summary>Removes the emulation prevention bytes of the first <paramref name="rbsp"/>.Length bytes' worth of a NAL unit's payload; returns how many were filled.</summary>
    public static int UnescapePrefix(ReadOnlySpan<byte> nal, Span<byte> rbsp)
    {
        int length = 0, zeros = 0;
        foreach (byte b in nal)
        {
            if (length == rbsp.Length)
            {
                break;
            }

            if (zeros >= 2 && b == 3)
            {
                zeros = 0;
                continue;
            }

            zeros = b == 0 ? zeros + 1 : 0;
            rbsp[length++] = b;
        }

        return length;
    }

    private static Sequence? TryReadH264(ReadOnlySpan<byte> unit)
    {
        try
        {
            return ReadH264(new BitReader(Unescape(unit[1..])));
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    private static Sequence? TryReadHevc(ReadOnlySpan<byte> unit)
    {
        try
        {
            return ReadHevc(new BitReader(Unescape(unit[2..])));
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>Reads an H.264 seq_parameter_set_data (7.3.2.1.1) up to the VUI.</summary>
    private static Sequence ReadH264(BitReader r)
    {
        int profile = (int)r.U(8);
        r.Skip(16); // constraint flags, level_idc
        r.Ue(31); // seq_parameter_set_id
        int chroma = 1, depthLuma = 8, depthChroma = 8;
        bool separate = false;
        if (profile is 100 or 110 or 122 or 244 or 44 or 83 or 86 or 118 or 128 or 138 or 139 or 134 or 135)
        {
            chroma = (int)r.Ue(3);
            if (chroma == 3)
            {
                separate = r.Flag();
            }

            depthLuma = 8 + (int)r.Ue(6);
            depthChroma = 8 + (int)r.Ue(6);
            r.Skip(1); // qpprime_y_zero_transform_bypass_flag
            if (r.Flag())
            {
                for (int i = 0; i < (chroma != 3 ? 8 : 12); i++)
                {
                    if (r.Flag())
                    {
                        SkipScalingList(r, i < 6 ? 16 : 64);
                    }
                }
            }
        }

        r.Ue(12); // log2_max_frame_num_minus4
        uint pocType = r.Ue(2);
        if (pocType == 0)
        {
            r.Ue(12); // log2_max_pic_order_cnt_lsb_minus4
        }
        else if (pocType == 1)
        {
            r.Skip(1);
            r.Se();
            r.Se();
            uint cycle = r.Ue(255);
            for (int i = 0; i < cycle; i++)
            {
                r.Se();
            }
        }

        r.Ue(32); // max_num_ref_frames
        r.Skip(1); // gaps_in_frame_num_value_allowed_flag
        int widthMbs = (int)r.Ue(1 << 16) + 1;
        int heightUnits = (int)r.Ue(1 << 16) + 1;
        bool frameMbsOnly = r.Flag();
        if (!frameMbsOnly)
        {
            r.Skip(1); // mb_adaptive_frame_field_flag
        }

        r.Skip(1); // direct_8x8_inference_flag
        int width = widthMbs * 16, height = heightUnits * 16 * (frameMbsOnly ? 1 : 2);
        if (r.Flag())
        {
            int format = separate ? 0 : chroma;
            int cropX = format is 1 or 2 ? 2 : 1;
            int cropY = (format == 1 ? 2 : 1) * (frameMbsOnly ? 1 : 2);
            int left = (int)r.Ue(1 << 20), right = (int)r.Ue(1 << 20), top = (int)r.Ue(1 << 20), bottom = (int)r.Ue(1 << 20);
            width -= cropX * (left + right);
            height -= cropY * (top + bottom);
        }

        Vui vui = r.Flag() ? ReadVui(r, hevc: false) : default;
        if (width <= 0 || height <= 0)
        {
            throw new InvalidDataException("The cropping leaves no picture.");
        }

        return vui.ToSequence(width, height, depthLuma, depthChroma, separate ? 3 : chroma);
    }

    /// <summary>Skips an H.264 scaling_list (7.3.2.1.1.1).</summary>
    private static void SkipScalingList(BitReader r, int size)
    {
        int last = 8, next = 8;
        for (int j = 0; j < size && next != 0; j++)
        {
            next = (last + r.Se() + 256) % 256;
            last = next == 0 ? last : next;
        }
    }

    /// <summary>Reads an HEVC seq_parameter_set_rbsp (7.3.2.2.1) up to the VUI's timing.</summary>
    private static Sequence ReadHevc(BitReader r)
    {
        r.Skip(4); // sps_video_parameter_set_id
        int subLayers = (int)r.U(3);
        r.Skip(1); // sps_temporal_id_nesting_flag

        // profile_tier_level(1, sps_max_sub_layers_minus1) (7.3.3).
        r.Skip(2 + 1 + 5 + 32 + 48 + 8);
        Span<bool> profilePresent = stackalloc bool[8];
        Span<bool> levelPresent = stackalloc bool[8];
        for (int i = 0; i < subLayers; i++)
        {
            profilePresent[i] = r.Flag();
            levelPresent[i] = r.Flag();
        }

        if (subLayers > 0)
        {
            r.Skip(2 * (8 - subLayers));
        }

        for (int i = 0; i < subLayers; i++)
        {
            r.Skip((profilePresent[i] ? 88 : 0) + (levelPresent[i] ? 8 : 0));
        }

        r.Ue(15); // sps_seq_parameter_set_id
        int chroma = (int)r.Ue(3);
        bool separate = chroma == 3 && r.Flag();
        int width = (int)r.Ue(1 << 16), height = (int)r.Ue(1 << 16);
        if (r.Flag())
        {
            int subX = chroma is 1 or 2 && !separate ? 2 : 1, subY = chroma == 1 && !separate ? 2 : 1;
            int left = (int)r.Ue(1 << 16), right = (int)r.Ue(1 << 16), top = (int)r.Ue(1 << 16), bottom = (int)r.Ue(1 << 16);
            width -= subX * (left + right);
            height -= subY * (top + bottom);
        }

        int depthLuma = 8 + (int)r.Ue(8), depthChroma = 8 + (int)r.Ue(8);
        int pocLsbBits = 4 + (int)r.Ue(12);
        bool orderingAll = r.Flag();
        for (int i = orderingAll ? 0 : subLayers; i <= subLayers; i++)
        {
            r.Ue(16);
            r.Ue(16);
            r.Ue(uint.MaxValue - 1);
        }

        for (int i = 0; i < 6; i++)
        {
            r.Ue(31); // log2 block sizes and transform hierarchy depths
        }

        if (r.Flag() && r.Flag())
        {
            SkipHevcScalingLists(r);
        }

        r.Skip(2); // amp_enabled_flag, sample_adaptive_offset_enabled_flag
        if (r.Flag())
        {
            r.Skip(8);
            r.Ue(16);
            r.Ue(16);
            r.Skip(1);
        }

        int sets = (int)r.Ue(64);
        Span<int> deltaPocs = stackalloc int[64];
        for (int i = 0; i < sets; i++)
        {
            if (i != 0 && r.Flag())
            {
                // Predicted from the set before (7.3.7): a used or kept flag for each of its pictures and the one it adds.
                r.Skip(1);
                r.Ue(1 << 15);
                int count = 0;
                for (int j = 0; j <= deltaPocs[i - 1]; j++)
                {
                    bool used = r.Flag();
                    if (used || r.Flag())
                    {
                        count++;
                    }
                }

                deltaPocs[i] = Math.Min(count, 32);
            }
            else
            {
                int negative = (int)r.Ue(16), positive = (int)r.Ue(16);
                for (int j = 0; j < negative + positive; j++)
                {
                    r.Ue(1 << 15);
                    r.Skip(1);
                }

                deltaPocs[i] = negative + positive;
            }
        }

        if (r.Flag())
        {
            int longTerm = (int)r.Ue(32);
            r.Skip(longTerm * (pocLsbBits + 1));
        }

        r.Skip(2); // sps_temporal_mvp_enabled_flag, strong_intra_smoothing_enabled_flag
        Vui vui = r.Flag() ? ReadVui(r, hevc: true) : default;
        if (width <= 0 || height <= 0)
        {
            throw new InvalidDataException("The conformance window leaves no picture.");
        }

        return vui.ToSequence(width, height, depthLuma, depthChroma, chroma);
    }

    /// <summary>Skips an HEVC scaling_list_data (7.3.4).</summary>
    private static void SkipHevcScalingLists(BitReader r)
    {
        for (int size = 0; size < 4; size++)
        {
            for (int matrix = 0; matrix < 6; matrix += size == 3 ? 3 : 1)
            {
                if (!r.Flag())
                {
                    r.Ue(5);
                    continue;
                }

                int coefficients = Math.Min(64, 1 << (4 + (size << 1)));
                if (size > 1)
                {
                    r.Se();
                }

                for (int i = 0; i < coefficients; i++)
                {
                    r.Se();
                }
            }
        }
    }

    /// <summary>Reads the VUI fields both standards share and the timing (H.264 E.1.1, H.265 E.2.1).</summary>
    private static Vui ReadVui(BitReader r, bool hevc)
    {
        Vui vui = default;
        vui.Sar = new Rational(1, 1);
        if (r.Flag())
        {
            int idc = (int)r.U(8);
            if (idc == 255)
            {
                int w = (int)r.U(16), h = (int)r.U(16);
                if (w > 0 && h > 0)
                {
                    vui.Sar = new Rational(w, h);
                }
            }
            else if (idc is >= 1 and <= 16)
            {
                vui.Sar = new Rational(AspectRatios[(idc - 1) * 2], AspectRatios[((idc - 1) * 2) + 1]);
            }
        }

        if (r.Flag())
        {
            r.Skip(1); // overscan_appropriate_flag
        }

        if (r.Flag())
        {
            r.Skip(3); // video_format
            bool fullRange = r.Flag();
            if (r.Flag())
            {
                byte primaries = (byte)r.U(8), transfer = (byte)r.U(8), matrix = (byte)r.U(8);
                if (primaries != 2 || transfer != 2 || matrix != 2)
                {
                    vui.Color = new ColorCodePoints(primaries, transfer, matrix, fullRange);
                }
            }
            else if (fullRange)
            {
                vui.Color = new ColorCodePoints(2, 2, 2, true);
            }
        }

        if (r.Flag())
        {
            vui.Siting = (int)r.Ue(5) switch { 0 => ChromaSiting.Left, 1 => ChromaSiting.Center, 2 => ChromaSiting.TopLeft, _ => null };
            r.Ue(5);
        }

        if (hevc)
        {
            r.Skip(3); // neutral_chroma_indication_flag, field_seq_flag, frame_field_info_present_flag
            if (r.Flag())
            {
                for (int i = 0; i < 4; i++)
                {
                    r.Ue(1 << 16);
                }
            }
        }

        if (r.Flag())
        {
            long units = r.U(32), scale = r.U(32);

            // H.264 counts field ticks: a frame lasts two (E.2.1); HEVC counts pictures.
            long denominator = hevc ? units : units * 2;
            if (units > 0 && scale > 0)
            {
                vui.FrameRate = new Rational(scale, denominator);
            }
        }

        return vui;
    }

    /// <summary>The VUI fields kept.</summary>
    private struct Vui
    {
        public Rational Sar;
        public ColorCodePoints? Color;
        public ChromaSiting? Siting;
        public Rational? FrameRate;

        public readonly Sequence ToSequence(int width, int height, int lumaBits, int chromaBits, int chroma) =>
            new(width, height, Math.Max(lumaBits, chromaBits), chroma, Color, Siting, FrameRate, Sar.IsZero ? new Rational(1, 1) : Sar, lumaBits, chromaBits);
    }

    /// <summary>u(n), ue(v) and se(v) over an RBSP (H.264 7.2, 9.1); reading past the end throws <see cref="InvalidDataException"/>.</summary>
    private sealed class BitReader(byte[] data)
    {
        private long _bit;

        public uint U(int n)
        {
            if (_bit + n > (long)data.Length * 8)
            {
                throw new InvalidDataException("The parameter set ends early.");
            }

            uint value = 0;
            for (int i = 0; i < n; i++)
            {
                value = (value << 1) | (uint)((data[(int)(_bit >> 3)] >> (7 - (int)(_bit & 7))) & 1);
                _bit++;
            }

            return value;
        }

        public bool Flag() => U(1) != 0;

        public void Skip(int n)
        {
            _bit += n;
            if (_bit > (long)data.Length * 8)
            {
                throw new InvalidDataException("The parameter set ends early.");
            }
        }

        public uint Ue(uint max = uint.MaxValue - 1)
        {
            int zeros = 0;
            while (U(1) == 0)
            {
                if (++zeros > 31)
                {
                    throw new InvalidDataException("An Exp-Golomb code is too long.");
                }
            }

            uint value = (uint)((1L << zeros) - 1 + U(zeros));
            return value <= max ? value : throw new InvalidDataException("A value is out of range.");
        }

        public int Se()
        {
            uint k = Ue();
            return (k & 1) != 0 ? (int)((k + 1) / 2) : -(int)(k / 2);
        }
    }
}

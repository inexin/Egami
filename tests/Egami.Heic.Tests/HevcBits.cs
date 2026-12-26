using Egami.Heic.Hevc;
using Egami.Nal;

namespace Egami.Heic.Tests;

/// <summary>Rewrites the encoder's parameter sets bit by bit, for syntax the encoder does not write.</summary>
internal static class HevcBits
{
    /// <summary>Gets the units as an Annex B byte stream.</summary>
    internal static byte[] AnnexB(params byte[][] units) => [.. units.SelectMany(u => (byte[])[0, 0, 0, 1, .. u])];

    /// <summary>Gets an encoder's SPS with other bit depths.</summary>
    internal static byte[] WithBitDepths(byte[] sps, int luma, int chroma)
    {
        HevcNal nal = HevcNal.Parse(sps);
        NalBitReader r = new(nal.Rbsp, 2);
        NalBitWriter w = new();
        CopyHeader(w, nal);
        Copy(r, w, 8); // VPS id, sub-layers, nesting
        Copy(r, w, 96); // profile_tier_level of one sub-layer
        w.Ue(r.Ue("sps_id"));
        uint chromaFormat = r.Ue("chroma_format_idc");
        Assert.NotEqual(3u, chromaFormat);
        w.Ue(chromaFormat);
        w.Ue(r.Ue("width"));
        w.Ue(r.Ue("height"));
        bool window = r.Flag("conformance_window_flag");
        w.Flag(window);
        for (int i = 0; window && i < 4; i++)
        {
            w.Ue(r.Ue("offset"));
        }

        r.Ue("bit_depth_luma_minus8");
        r.Ue("bit_depth_chroma_minus8");
        w.Ue((uint)(luma - 8));
        w.Ue((uint)(chroma - 8));
        long stop = StopBit(nal);
        while (r.BitPosition < stop)
        {
            w.Flag(r.Flag("bit"));
        }

        return Finish(w);
    }

    /// <summary>
    /// Gets an encoder's SPS or PPS, whose last syntax element says it has no extension, with the screen content coding extension
    /// holding <paramref name="fields"/>.
    /// </summary>
    internal static byte[] WithScreenContentExtension(byte[] set, params bool[] fields)
    {
        HevcNal nal = HevcNal.Parse(set);
        NalBitReader r = new(nal.Rbsp, 2);
        NalBitWriter w = new();
        CopyHeader(w, nal);
        long flag = StopBit(nal) - 1;
        while (r.BitPosition < flag)
        {
            w.Flag(r.Flag("bit"));
        }

        w.Flag(true); // extension_present_flag
        foreach (bool bit in (bool[])[false, false, false, true, false, false, false, false])
        {
            w.Flag(bit);
        }

        foreach (bool bit in fields)
        {
            w.Flag(bit);
        }

        return Finish(w);
    }

    private static void CopyHeader(NalBitWriter w, HevcNal nal) => w.U(16, (uint)((nal.Rbsp[0] << 8) | nal.Rbsp[1]));

    private static void Copy(NalBitReader r, NalBitWriter w, int bits)
    {
        for (int i = 0; i < bits; i++)
        {
            w.Flag(r.Flag("bit"));
        }
    }

    // Where rbsp_stop_one_bit lies.
    private static long StopBit(HevcNal nal)
    {
        int last = nal.Rbsp.Length - 1;
        while (nal.Rbsp[last] == 0)
        {
            last--;
        }

        return (last * 8L) + 7 - System.Numerics.BitOperations.TrailingZeroCount(nal.Rbsp[last]);
    }

    private static byte[] Finish(NalBitWriter w)
    {
        w.TrailingBits();
        return NalFraming.Escape(w.ToArray());
    }
}

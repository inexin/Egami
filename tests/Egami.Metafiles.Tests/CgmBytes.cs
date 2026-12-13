using System.Buffers.Binary;
using System.Text;

namespace Egami.Metafiles.Tests;

/// <summary>
/// Builds binary CGM files by hand (ISO/IEC 8632-3): command headers in short and long form, partitions, and parameters at the
/// precisions the builder is set to.
/// </summary>
internal sealed class CgmBytes
{
    private readonly List<byte> _file = [];
    private readonly List<byte> _parameters = [];

    public int IntBits { get; init; } = 16;

    public int IndexBits { get; init; } = 16;

    public int ColourBits { get; init; } = 8;

    public int ColourIndexBits { get; init; } = 8;

    /// <summary>Gets the real form: 0 fixed 32, 1 fixed 64, 2 float 32, 3 float 64.</summary>
    public int RealForm { get; init; }

    public bool RealVdc { get; init; }

    public int VdcBits { get; init; } = 16;

    public int VdcRealForm { get; init; }

    /// <summary>Gets the most bytes of a partition; 0 for one part, short where it fits.</summary>
    public int Partition { get; init; }

    // ---- Parameters ----

    public CgmBytes Signed(long value, int bits)
    {
        for (int shift = bits - 8; shift >= 0; shift -= 8)
        {
            _parameters.Add((byte)(value >> shift));
        }

        return this;
    }

    public CgmBytes I(int value) => Signed(value, IntBits);

    public CgmBytes Ix(int value) => Signed(value, IndexBits);

    public CgmBytes E(int value) => Signed(value, 16);

    public CgmBytes Ci(int value) => Signed(value, ColourIndexBits);

    public CgmBytes Rgb(int r, int g, int b)
    {
        // The default colour value extent is 0 to 255 at every precision.
        return Signed(r, ColourBits).Signed(g, ColourBits).Signed(b, ColourBits);
    }

    public CgmBytes R(double value) => Real(value, RealForm);

    public CgmBytes V(double value) => RealVdc ? Real(value, VdcRealForm) : Signed((long)value, VdcBits);

    public CgmBytes P(double x, double y) => V(x).V(y);

    public CgmBytes Float(float value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteSingleBigEndian(bytes, value);
        _parameters.AddRange(bytes);
        return this;
    }

    public CgmBytes S(string text) => S(Encoding.Latin1.GetBytes(text));

    public CgmBytes S(byte[] text)
    {
        if (text.Length < 255)
        {
            _parameters.Add((byte)text.Length);
        }
        else
        {
            _parameters.Add(255);
            Signed(text.Length, 16);
        }

        _parameters.AddRange(text);
        return this;
    }

    private CgmBytes Real(double value, int form)
    {
        Span<byte> bytes = stackalloc byte[8];
        switch (form)
        {
            case 0:
                return Signed((long)Math.Round(value * 65536), 32);
            case 1:
                double whole = Math.Floor(value);
                Signed((long)whole, 32);
                return Signed((uint)((value - whole) * 4294967296.0), 32);
            case 2:
                return Float((float)value);
            default:
                BinaryPrimitives.WriteDoubleBigEndian(bytes, value);
                _parameters.AddRange(bytes);
                return this;
        }
    }

    // ---- Commands ----

    /// <summary>Writes a command of the parameters given since the last one.</summary>
    public CgmBytes Command(int cls, int id)
    {
        byte[] data = [.. _parameters];
        _parameters.Clear();
        int header = (cls << 12) | (id << 5);
        if (data.Length <= 30 && Partition == 0)
        {
            Word(header | data.Length);
            _file.AddRange(data);
        }
        else
        {
            Word(header | 31);
            int size = Partition > 0 ? Partition : 0x7FFE;
            int at = 0;
            do
            {
                int length = Math.Min(size, data.Length - at);
                bool more = at + length < data.Length;
                Word((more ? 0x8000 : 0) | length);
                _file.AddRange(data.AsSpan(at, length));
                if ((length & 1) != 0)
                {
                    _file.Add(0);
                }

                at += length;
            }
            while (at < data.Length);
        }

        if ((_file.Count & 1) != 0)
        {
            _file.Add(0);
        }

        return this;

        void Word(int word)
        {
            _file.Add((byte)(word >> 8));
            _file.Add((byte)word);
        }
    }

    public byte[] ToArray() => [.. _file];

    // ---- The frame of a file ----

    /// <summary>BEGIN METAFILE, the version and the precision elements the builder's settings ask for.</summary>
    public CgmBytes Begin()
    {
        S("test").Command(0, 1);
        int intBits = IntBits;
        Signed(3, 16).Command(1, 1);
        if (intBits != 16)
        {
            Signed(intBits, 16).Command(1, 4);
        }

        if (IndexBits != 16)
        {
            I(IndexBits).Command(1, 6);
        }

        if (ColourBits != 8)
        {
            I(ColourBits).Command(1, 7);
        }

        if (ColourIndexBits != 8)
        {
            I(ColourIndexBits).Command(1, 8);
        }

        if (RealForm != 0)
        {
            Form(RealForm).Command(1, 5);
        }

        if (RealVdc)
        {
            E(1).Command(1, 3);
        }

        return this;
    }

    /// <summary>BEGIN PICTURE with direct colour, a VDC extent from 0 to <paramref name="side"/>, and the body's start.</summary>
    public CgmBytes BeginPicture(double side = 200, Action<CgmBytes>? descriptor = null)
    {
        S("picture").Command(0, 3);
        E(1).Command(2, 2);
        // The VDC precisions are control elements of the body: the extent is at the default ones.
        foreach (double v in (ReadOnlySpan<double>)[0, 0, side, side])
        {
            _ = RealVdc ? Real(v, 0) : Signed((long)v, 16);
        }

        Command(2, 6);
        descriptor?.Invoke(this);
        Command(0, 4);
        if (RealVdc && VdcRealForm != 0)
        {
            Form(VdcRealForm).Command(3, 2);
        }

        if (!RealVdc && VdcBits != 16)
        {
            I(VdcBits).Command(3, 1);
        }

        return this;
    }

    public CgmBytes EndPicture() => Command(0, 5);

    public byte[] End() => Command(0, 2).ToArray();

    private CgmBytes Form(int form)
    {
        (int kind, int first, int second) = form switch { 0 => (1, 16, 16), 1 => (1, 32, 32), 2 => (0, 9, 23), _ => (0, 12, 52) };
        return E(kind).I(first).I(second);
    }
}

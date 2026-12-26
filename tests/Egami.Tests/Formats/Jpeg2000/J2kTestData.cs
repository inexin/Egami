using System.Buffers.Binary;
using System.Text;

using Egami.Formats;
using Egami.Formats.Jpeg2000;

namespace Egami.Tests.Formats.Jpeg2000;

/// <summary>Small codestreams and files written marker by marker (T.800 Annexes A and I), for the decoder's edges.</summary>
internal static class J2kTestData
{
    internal static byte[] Box(string type, byte[] body) => [.. BigEndian(body.Length + 8), .. Encoding.ASCII.GetBytes(type), .. body];

    internal static byte[] Marker(int marker, byte[] body) => [0xFF, (byte)marker, (byte)((body.Length + 2) >> 8), (byte)(body.Length + 2), .. body];

    internal static byte[] BigEndian(int value)
    {
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        return bytes;
    }

    /// <summary>A JP2 file: the codestream behind the header boxes, with any further boxes before it.</summary>
    internal static byte[] Jp2(byte[] codestream, byte[] header, byte[]? extra = null) =>
    [
        .. Box("jP  ", [0x0D, 0x0A, 0x87, 0x0A]),
        .. Box("ftyp", [.. "jp2 "u8, 0, 0, 0, 0, .. "jp2 "u8]),
        .. Box("jp2h", header),
        .. extra ?? [],
        .. Box("jp2c", codestream),
    ];

    /// <summary>An enumerated colour specification box: 17 gray, 18 sYCC.</summary>
    internal static byte[] Color(int space) => Box("colr", [1, 0, 0, .. BigEndian(space)]);

    /// <summary>A tile-part: SOT, the header's markers, SOD and the data.</summary>
    internal static byte[] TilePart(int tile, byte[]? header = null, byte[]? data = null)
    {
        header ??= [];
        data ??= [];
        return [0xFF, 0x90, 0, 10, (byte)(tile >> 8), (byte)tile, .. BigEndian(14 + header.Length + data.Length), 0, 1, .. header, 0xFF, 0x93, .. data];
    }

    internal static byte[] Cod(int levels, int blockStyle = 0) => Marker(0x52, [0, 0, 0, 1, 0, (byte)levels, 4, 4, (byte)blockStyle, 1]);

    /// <summary>QCD without quantization: the guard bits and an exponent for each subband.</summary>
    internal static byte[] Qcd(int guard, params int[] exponents) => Marker(0x5C, [(byte)(guard << 5), .. exponents.Select(e => (byte)(e << 3))]);

    /// <summary>A lossless codestream; with no tile-parts given, one empty one for every tile.</summary>
    internal static byte[] Codestream(
        int width,
        int height,
        (int Dx, int Dy)[]? components = null,
        int precision = 8,
        int tileWidth = 0,
        int tileHeight = 0,
        int levels = 0,
        int blockStyle = 0,
        byte[]? qcd = null,
        byte[]? main = null,
        byte[][]? tileParts = null)
    {
        components ??= [(1, 1)];
        tileWidth = tileWidth == 0 ? width : tileWidth;
        tileHeight = tileHeight == 0 ? height : tileHeight;
        int tiles = ((width + tileWidth - 1) / tileWidth) * ((height + tileHeight - 1) / tileHeight);
        tileParts ??= [.. Enumerable.Range(0, tiles).Select(t => TilePart(t))];
        qcd ??= Qcd(2, [.. Enumerable.Repeat(Math.Min(precision, 30), 1 + (3 * levels))]);
        return
        [
            0xFF, 0x4F,
            .. Marker(0x51,
            [
                0, 0, .. BigEndian(width), .. BigEndian(height), .. BigEndian(0), .. BigEndian(0),
                .. BigEndian(tileWidth), .. BigEndian(tileHeight), .. BigEndian(0), .. BigEndian(0),
                (byte)(components.Length >> 8), (byte)components.Length,
                .. components.SelectMany(c => new byte[] { (byte)(precision - 1), (byte)c.Dx, (byte)c.Dy }),
            ]),
            .. Cod(levels, blockStyle),
            .. qcd,
            .. main ?? [],
            .. tileParts.SelectMany(p => p),
            0xFF, 0xD9,
        ];
    }

    /// <summary>
    /// A packet of one quality layer: for each band of the resolution, its one code-block, or <see langword="null"/> when the
    /// packet leaves it out.
    /// </summary>
    internal static byte[] Packet(params (int ZeroPlanes, int Passes, byte[] Data)?[] blocks)
    {
        HeaderBits bits = new();
        bits.Put(1, 1);
        foreach ((int ZeroPlanes, int Passes, byte[] Data)? block in blocks)
        {
            if (block is not { } included)
            {
                bits.Put(0, 1);
                continue;
            }

            // Inclusion, the zero bit-planes of the one-leaf tag tree, the number of passes (Table B.4) and the length.
            bits.Put(1, 1);
            for (int i = 0; i < included.ZeroPlanes; i++)
            {
                bits.Put(0, 1);
            }

            bits.Put(1, 1);
            int passes = included.Passes;
            if (passes == 1)
            {
                bits.Put(0, 1);
            }
            else if (passes == 2)
            {
                bits.Put(2, 2);
            }
            else if (passes <= 5)
            {
                bits.Put(3, 2);
                bits.Put(passes - 3, 2);
            }
            else if (passes <= 36)
            {
                bits.Put(15, 4);
                bits.Put(passes - 6, 5);
            }
            else
            {
                bits.Put(511, 9);
                bits.Put(passes - 37, 7);
            }

            int length = 3 + int.Log2(passes);
            while (included.Data.Length >= 1 << length)
            {
                bits.Put(1, 1);
                length++;
            }

            bits.Put(0, 1);
            bits.Put(included.Data.Length, length);
        }

        return [.. bits.End(), .. blocks.SelectMany(b => b?.Data ?? [])];
    }

    /// <summary>
    /// The MQ-coded data of a code-block of one coefficient, all <paramref name="planes"/> bit-planes of it: a cleanup pass that
    /// makes it significant with its sign, then a refinement decision for each lower plane (T.800 D.3).
    /// </summary>
    internal static (int Passes, byte[] Data) OneSample(long magnitude, bool negative, int planes)
    {
        Assert.Equal(1, magnitude >> (planes - 1));
        MemoryStream data = new();
        MqEncoder mq = new(data);
        byte zero = 4 << 1;
        byte sign = 0;
        byte first = 0;
        byte later = 0;
        mq.Encode(1, ref zero);
        mq.Encode(negative ? 1 : 0, ref sign);
        for (int plane = planes - 2; plane >= 0; plane--)
        {
            int bit = (int)((magnitude >> plane) & 1);
            mq.Encode(bit, ref plane == planes - 2 ? ref first : ref later);
        }

        mq.Flush();
        return ((3 * planes) - 2, data.ToArray());
    }

    /// <summary>
    /// The HT cleanup segment of a code-block of one sample of 32 MagSgn bits (T.814 clause 7): the MagSgn bytes, one MEL byte,
    /// then the VLC bytes, read backwards, with the quad's codeword and an unsigned residual of 31.
    /// </summary>
    internal static byte[] OneHtSample(long magnitude, bool negative)
    {
        // The MagSgn value, least significant bit first, a byte after 0xFF holding seven.
        ulong value = (2 * (ulong)(magnitude - 1)) + (negative ? 1UL : 0);
        List<byte> segment = [];
        for (int taken = 0, last = 0; taken < 32;)
        {
            int count = last == 0xFF ? 7 : 8;
            last = (int)(value >> taken) & ((1 << count) - 1);
            segment.Add((byte)last);
            taken += count;
        }

        // The initial context 0 codeword of one significant sample, at the top left, with a residual. A sample whose top
        // magnitude bit is known to be 1 reads one bit fewer of the same value.
        int index = Enumerable.Range(0, 128).First(i => (J2kHtTables.Vlc[i] & 0xF8) == 0x18
            && ((J2kHtTables.Vlc[i] >> 8) & 1) == ((J2kHtTables.Vlc[i] >> 12) & 1));
        int used = J2kHtTables.Vlc[index] & 7;
        // Then the residual's prefix 5 (three zero bits) and suffix 26 (five bits).
        ulong vlc = (ulong)(uint)(index & ((1 << used) - 1)) | (26UL << (used + 3));
        // The stream starts in the upper half of a byte: three bits of it when those are all 1s.
        int first = (vlc & 7) == 7 ? 3 : 4;
        int head = (int)(vlc & ((1UL << first) - 1));
        byte near = (byte)(vlc >> first);
        byte far = (byte)(vlc >> (first + 8));
        Assert.NotEqual(0x7F, near & 0x7F);
        Assert.NotEqual(0x7F, far & 0x7F);

        // The MEL byte says the quad's symbol is a 1; the last two bytes hold the suffix length, 5.
        segment.AddRange([0, far, near, (byte)((head << 4) | 5), 0]);
        return [.. segment];
    }

    /// <summary>Packet header bits (B.10.1): most significant first, a 0 bit stuffed after every 0xFF byte.</summary>
    private sealed class HeaderBits
    {
        private readonly List<byte> _bytes = [];
        private int _byte;
        private int _count;
        private int _room = 8;

        internal void Put(int value, int count)
        {
            for (int i = count - 1; i >= 0; i--)
            {
                _byte = (_byte << 1) | (int)(((uint)value >> i) & 1);
                if (++_count == _room)
                {
                    Emit();
                }
            }
        }

        internal byte[] End()
        {
            if (_count > 0)
            {
                _byte <<= _room - _count;
                Emit();
            }

            if (_bytes[^1] == 0xFF)
            {
                _bytes.Add(0);
            }

            return [.. _bytes];
        }

        private void Emit()
        {
            _bytes.Add((byte)_byte);
            _room = _byte == 0xFF ? 7 : 8;
            _byte = 0;
            _count = 0;
        }
    }
}

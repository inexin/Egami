using Egami.Formats;

namespace Egami.Tests.Compression;

/// <summary>
/// A strict DEFLATE (RFC 1951), zlib (RFC 1950) and gzip (RFC 1952) checker, written from the RFCs for the encoder tests: it
/// decodes a stream and throws on anything a conforming decoder might reject or a careful encoder should never write, even
/// where common decoders are lenient.
/// </summary>
internal static class DeflateStreamChecker
{
    // RFC 1951 3.2.5: the base lengths and extra bits of length codes 257-285, and of distance codes 0-29.
    private static readonly int[] LengthBase =
        [3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258];

    private static readonly int[] LengthExtra =
        [0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0];

    private static readonly int[] DistanceBase =
    [
        1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769, 1025, 1537, 2049, 3073, 4097, 6145,
        8193, 12289, 16385, 24577,
    ];

    private static readonly int[] DistanceExtra =
        [0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13];

    // RFC 1951 3.2.7: the order the code length code lengths are sent in.
    private static readonly int[] CodeLengthOrder = [16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15];

    /// <summary>What a checked stream held.</summary>
    public sealed record Result(byte[] Data, int Blocks, int StoredBlocks, int StaticBlocks, int DynamicBlocks, int BytesRead);

    /// <summary>Checks and decodes a zlib stream (RFC 1950) that must fill <paramref name="stream"/> exactly.</summary>
    public static Result CheckZLib(ReadOnlySpan<byte> stream)
    {
        Require(stream.Length >= 6, "zlib stream shorter than header and trailer");
        int cmf = stream[0];
        int flg = stream[1];
        Require((cmf & 0x0F) == 8, "zlib CM is not 8");
        Require((cmf >> 4) <= 7, "zlib CINFO above 7");
        Require(((cmf << 8) | flg) % 31 == 0, "zlib FCHECK wrong");
        Require((flg & 0x20) == 0, "zlib FDICT set");
        Result r = CheckRaw(stream[2..^4]);
        Require(r.BytesRead == stream.Length - 6, "bytes between the DEFLATE data and the Adler-32");
        uint adler = (uint)((stream[^4] << 24) | (stream[^3] << 16) | (stream[^2] << 8) | stream[^1]);
        Require(adler == Adler32.Update(1, r.Data), "zlib Adler-32 wrong");
        return r;
    }

    /// <summary>Checks and decodes a gzip member (RFC 1952) that must fill <paramref name="stream"/> exactly.</summary>
    public static Result CheckGzip(ReadOnlySpan<byte> stream)
    {
        Require(stream.Length >= 18, "gzip member shorter than header and trailer");
        Require(stream[0] == 0x1F && stream[1] == 0x8B, "gzip ID wrong");
        Require(stream[2] == 8, "gzip CM is not 8");
        Require((stream[3] & 0xE0) == 0, "gzip reserved FLG bits set");
        Require(stream[3] == 0, "gzip optional fields (the encoder writes none)");
        Require(stream[8] is 0 or 2 or 4, "gzip XFL not 0, 2 or 4");
        Result r = CheckRaw(stream[10..^8]);
        Require(r.BytesRead == stream.Length - 18, "bytes between the DEFLATE data and the CRC-32");
        uint crc = BitConverter.ToUInt32(stream[^8..^4]);
        uint size = BitConverter.ToUInt32(stream[^4..]);
        Require(crc == Crc32.Compute(r.Data), "gzip CRC-32 wrong");
        Require(size == (uint)r.Data.Length, "gzip ISIZE wrong");
        return r;
    }

    /// <summary>
    /// Checks and decodes raw DEFLATE data (RFC 1951). The data must end in the byte holding the final block's last bit, and
    /// the bits after it must be zeros.
    /// </summary>
    public static Result CheckRaw(ReadOnlySpan<byte> stream)
    {
        var bits = new BitReader(stream);
        var output = new List<byte>();
        int blocks = 0, stored = 0, statics = 0, dynamics = 0;
        bool final;

        do
        {
            final = bits.Read(1) == 1;
            int type = bits.Read(2);
            blocks++;
            switch (type)
            {
                case 0:
                    stored++;
                    bits.AlignToByte();
                    int len = bits.Read(16);
                    int nlen = bits.Read(16);
                    Require(len == (~nlen & 0xFFFF), "stored block NLEN is not LEN's complement");
                    for (int i = 0; i < len; i++)
                    {
                        output.Add((byte)bits.Read(8));
                    }

                    break;
                case 1:
                    statics++;
                    var litlen = new byte[288];
                    Array.Fill(litlen, (byte)8, 0, 144);
                    Array.Fill(litlen, (byte)9, 144, 112);
                    Array.Fill(litlen, (byte)7, 256, 24);
                    Array.Fill(litlen, (byte)8, 280, 8);
                    var dist = new byte[32];
                    Array.Fill(dist, (byte)5);
                    DecodeHuffmanBlock(ref bits, output, new Huffman(litlen, 15, "static lit/len"), new Huffman(dist, 15, "static distance"));
                    break;
                case 2:
                    dynamics++;
                    ReadDynamicHeader(ref bits, out Huffman lit, out Huffman d);
                    DecodeHuffmanBlock(ref bits, output, lit, d);
                    break;
                default:
                    throw new InvalidDataException("BTYPE 11");
            }
        }
        while (!final);

        int used = bits.FinishFinal();
        return new Result([.. output], blocks, stored, statics, dynamics, used);
    }

    private static void ReadDynamicHeader(ref BitReader bits, out Huffman litlen, out Huffman dist)
    {
        int hlit = bits.Read(5) + 257;
        int hdist = bits.Read(5) + 1;
        int hclen = bits.Read(4) + 4;
        Require(hlit <= 286, "HLIT above 286");

        var clLens = new byte[19];
        for (int i = 0; i < hclen; i++)
        {
            clLens[CodeLengthOrder[i]] = (byte)bits.Read(3);
        }

        var cl = new Huffman(clLens, 7, "code length");
        var lens = new byte[hlit + hdist];
        int n = 0;
        while (n < lens.Length)
        {
            int sym = cl.Decode(ref bits);
            if (sym < 16)
            {
                lens[n++] = (byte)sym;
                continue;
            }

            int repeat;
            byte value = 0;
            if (sym == 16)
            {
                Require(n > 0, "code length repeat 16 first");
                value = lens[n - 1];
                repeat = 3 + bits.Read(2);
            }
            else if (sym == 17)
            {
                repeat = 3 + bits.Read(3);
            }
            else
            {
                repeat = 11 + bits.Read(7);
            }

            Require(n + repeat <= lens.Length, "code length repeat past HLIT + HDIST");
            for (int i = 0; i < repeat; i++)
            {
                lens[n++] = value;
            }
        }

        Require(lens[256] != 0, "no end-of-block code");
        litlen = new Huffman(lens.AsSpan(0, hlit).ToArray(), 15, "lit/len");
        dist = new Huffman(lens.AsSpan(hlit).ToArray(), 15, "distance", allowOneCode: true);
    }

    private static void DecodeHuffmanBlock(ref BitReader bits, List<byte> output, Huffman litlen, Huffman dist)
    {
        while (true)
        {
            int sym = litlen.Decode(ref bits);
            if (sym < 256)
            {
                output.Add((byte)sym);
                continue;
            }

            if (sym == 256)
            {
                return;
            }

            Require(sym <= 285, "lit/len symbol 286 or 287");
            int length = LengthBase[sym - 257] + bits.Read(LengthExtra[sym - 257]);
            Require(length is >= 3 and <= 258, "match length outside 3-258");
            int dsym = dist.Decode(ref bits);
            Require(dsym <= 29, "distance symbol 30 or 31");
            int distance = DistanceBase[dsym] + bits.Read(DistanceExtra[dsym]);
            Require(distance <= 32768, "distance above 32768");
            Require(distance <= output.Count, "distance before the start of the data");
            int from = output.Count - distance;
            for (int i = 0; i < length; i++)
            {
                output.Add(output[from + i]);
            }
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidDataException(message);
        }
    }

    /// <summary>A canonical Huffman code (RFC 1951 3.2.2), required to be complete.</summary>
    private sealed class Huffman
    {
        private readonly Dictionary<(int Len, int Code), int> _symbols = [];
        private readonly int _maxLen;
        private readonly string _name;

        public Huffman(byte[] lens, int maxLen, string name, bool allowOneCode = false)
        {
            _name = name;
            var count = new int[16];
            foreach (byte l in lens)
            {
                Require(l <= maxLen, $"{name} code length above {maxLen}");
                count[l]++;
            }

            count[0] = 0;
            int used = lens.Count(l => l != 0);
            if (used == 0)
            {
                // Only distance codes may be empty: a block of literals only.
                Require(allowOneCode, $"{name} code empty");
                _maxLen = 0;
                return;
            }

            // Kraft sum: a complete code fills the code space exactly. RFC 1951 3.2.7 allows one distance code of one bit.
            long kraft = 0;
            for (int l = 1; l <= maxLen; l++)
            {
                kraft += (long)count[l] << (maxLen - l);
            }

            bool oneCode = allowOneCode && used == 1 && count[1] == 1;
            Require(oneCode || kraft == 1L << maxLen, $"{name} code {(kraft > 1L << maxLen ? "oversubscribed" : "incomplete")}");

            var next = new int[16];
            int code = 0;
            for (int l = 1; l <= 15; l++)
            {
                code = (code + count[l - 1]) << 1;
                next[l] = code;
            }

            for (int sym = 0; sym < lens.Length; sym++)
            {
                if (lens[sym] != 0)
                {
                    _symbols[(lens[sym], next[lens[sym]]++)] = sym;
                    _maxLen = Math.Max(_maxLen, lens[sym]);
                }
            }
        }

        public int Decode(ref BitReader bits)
        {
            int code = 0;
            for (int len = 1; len <= _maxLen; len++)
            {
                code = (code << 1) | bits.Read(1);
                if (_symbols.TryGetValue((len, code), out int sym))
                {
                    return sym;
                }
            }

            throw new InvalidDataException($"{_name} codeword not in the code");
        }
    }

    private ref struct BitReader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _bitPos;

        public int Read(int count)
        {
            int value = 0;
            for (int i = 0; i < count; i++)
            {
                int byteIndex = _bitPos >> 3;
                Require(byteIndex < _data.Length, "DEFLATE data ends early");
                value |= ((_data[byteIndex] >> (_bitPos & 7)) & 1) << i;
                _bitPos++;
            }

            return value;
        }

        public void AlignToByte()
        {
            int pad = (8 - (_bitPos & 7)) & 7;
            Require(Read(pad) == 0, "nonzero padding before a stored block");
        }

        public int FinishFinal()
        {
            int pad = (8 - (_bitPos & 7)) & 7;
            Require(Read(pad) == 0, "nonzero bits after the final block");
            return _bitPos >> 3;
        }
    }
}

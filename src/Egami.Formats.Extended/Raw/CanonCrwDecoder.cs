using System.Buffers.Binary;

namespace Egami.Formats.Extended.Raw;

/// <summary>What a CRW's records say about its sensor data: the DecoderTable selector, the zero header between the low-bits plane and the entropy data, and whether a low-bits plane is there.</summary>
internal sealed record CrwLayout(int Selector, int EntropyOffset, bool LowPlane, string? Unsupported = null);

/// <summary>
/// Decodes the sensor data of Canon's CRW (CIFF) files, the bodies from before the CR2 era (EOS D30, D60, 10D and 300D, the
/// PowerShot G1 and G6). The coding was derived by craft-raw's authors from sample files and frozen (craft-libs
/// <c>crates/crw</c>, commit f3256fd, MIT OR Apache-2.0; see THIRD-PARTY-NOTICES.md): 64-sample blocks of (run, size) codes from
/// one of three frozen pairs of canonical Huffman tables, JPEG-rule magnitudes, a block-end code, a block-to-block carry for each
/// block's first sample, and two DPCM chains by sample parity that start at 512 on every row. Twelve-bit files keep each
/// sample's two low bits in a plane that comes first.
/// </summary>
internal static class CanonCrwDecoder
{
    /// <summary>Gets the frozen codes of a selector's first-token table or main table, packed <c>code &lt;&lt; 16 | length &lt;&lt; 10 | run &lt;&lt; 5 | size</c> (the tests' encoder reads them).</summary>
    internal static uint[] Codes(int selector, bool first) => (selector, first) switch
    {
        (0, true) => First0,
        (0, false) => Main0,
        (1, true) => First1,
        (1, false) => Main1,
        (2, true) => First2,
        (2, false) => Main2,
        _ => throw new ArgumentOutOfRangeException(nameof(selector)),
    };

    /// <summary>Gets whether a selector names one of the frozen table pairs.</summary>
    public static bool Knows(int selector) => selector is >= 0 and <= 2;

    /// <summary>
    /// Decodes <paramref name="payload"/> (the raw data record) into <paramref name="pixels"/>; what the stream does not reach
    /// keeps its chain values and is reported through <paramref name="damaged"/>.
    /// </summary>
    public static void Decode(ReadOnlySpan<byte> payload, RawPixels pixels, CrwLayout layout, Action<int, string> damaged)
    {
        if (layout.Unsupported is string unsupported)
        {
            throw new NotSupportedException(unsupported);
        }

        int width = pixels.Width, height = pixels.Height;
        long count = (long)width * height;
        int plane = layout.LowPlane ? (int)((count + 3) / 4) : 0;
        if (layout.EntropyOffset < 0 || (long)plane + layout.EntropyOffset > payload.Length)
        {
            throw new InvalidDataException("The CRW's raw data is shorter than its header.");
        }

        Span<ushort> output = pixels.U16;
        if (!Entropy(payload[(plane + layout.EntropyOffset)..], output, width, Luts[layout.Selector * 2].Value, Luts[(layout.Selector * 2) + 1].Value, out int filled))
        {
            damaged(filled / width, "The CRW's raw data holds a code that is no code of its table; what follows reads as the last values.");
        }
        else if (filled < output.Length)
        {
            damaged(filled / width, "The CRW's raw data ends early; what is missing keeps its last values.");
        }

        // The samples are the high plane, the low two bits added, held to the depth the file has.
        int top = layout.LowPlane ? 4095 : 1023;
        if (layout.LowPlane)
        {
            ReadOnlySpan<byte> low = payload[..plane];
            for (int i = 0; i < output.Length; i++)
            {
                int bits = (low[i >> 2] >> ((i & 3) * 2)) & 3;
                output[i] = (ushort)Math.Min(((output[i] << 2) | bits) & 0xFFFF, top);
            }
        }
        else
        {
            for (int i = 0; i < output.Length; i++)
            {
                output[i] = Math.Min(output[i], (ushort)top);
            }
        }
    }

    /// <summary>Decodes the byte-stuffed entropy stream into the high plane; returns false at a code that is no code, with the number of samples written in <paramref name="filled"/>.</summary>
    private static bool Entropy(ReadOnlySpan<byte> data, Span<ushort> output, int width, uint[] first, uint[] main, out int filled)
    {
        // The stream is read with its 0x00 after 0xFF taken out; its length in bits is the length less those bytes.
        long stuffed = 0;
        for (int i = 0; i + 1 < data.Length; i++)
        {
            if (data[i] == 0xFF && data[i + 1] == 0)
            {
                stuffed++;
                i++;
            }
        }

        long total = (data.Length - stuffed) * 8;
        Bits bits = new(data);
        Chains chains = new(output, width);
        int carry = 0;
        long pos = 0;
        int n = output.Length;
        while (chains.Index < n)
        {
            int blockEnd = Math.Min(n, ((chains.Index / 64) + 1) * 64);
            int token = 0;
            while (chains.Index < blockEnd)
            {
                // Stream used up: every remaining sample keeps its chain value.
                if (pos >= total - 1)
                {
                    filled = chains.Index;
                    chains.Fill(n);
                    return true;
                }

                bits.Refill();
                uint entry = (token > 0 ? main : first)[bits.Peek16()];
                if (entry == 0)
                {
                    filled = chains.Index;
                    chains.Fill(n);
                    return false;
                }

                int length = (int)(entry >> 10) & 31, run = (int)(entry >> 5) & 31, size = (int)(entry & 31);
                if (pos + length + size > total)
                {
                    filled = chains.Index;
                    chains.Fill(n);
                    return true;
                }

                bits.Skip(length);
                pos += length;
                token++;
                if (size == 0 && run == 0 && token > 1)
                {
                    chains.Fill(blockEnd);
                    continue;
                }

                int diff = 0;
                if (size > 0)
                {
                    bits.Refill();
                    int m = bits.Peek16() >> (16 - size);
                    bits.Skip(size);
                    pos += size;
                    diff = m >= 1 << (size - 1) ? m : m - (1 << size) + 1;
                }

                bool start = chains.Index % 64 == 0;
                if (start && run > 0)
                {
                    // The block's first sample is covered by the skip: its difference is exactly the carry.
                    chains.Emit(carry);
                    run--;
                    start = false;
                }

                chains.Fill(Math.Min(blockEnd, chains.Index + run));
                if (chains.Index >= blockEnd)
                {
                    continue;
                }

                if (start)
                {
                    carry = unchecked(carry + diff);
                    chains.Emit(carry);
                }
                else
                {
                    chains.Emit(diff);
                }
            }
        }

        filled = n;
        return true;
    }

    /// <summary>A lookup of 16-bit peeks: <c>length &lt;&lt; 10 | run &lt;&lt; 5 | size</c>, zero where no code matches.</summary>
    private static uint[] Build(uint[] codes)
    {
        uint[] lut = new uint[1 << 16];
        foreach (uint packed in codes)
        {
            int code = (int)(packed >> 16), length = (int)(packed >> 10) & 63, rest = (int)(packed & 0x3FF);
            if (length is 0 or > 16)
            {
                continue;
            }

            int span = 1 << (16 - length), start = code << (16 - length);
            for (int i = start; i < start + span && i < lut.Length; i++)
            {
                lut[i] = ((uint)length << 10) | (uint)rest;
            }
        }

        return lut;
    }

    /// <summary>The decoded samples and the two parity chains that produce them.</summary>
    private ref struct Chains(Span<ushort> output, int width)
    {
        private readonly Span<ushort> _output = output;
        private readonly int _width = width;
        private int _even = 512, _odd = 512;

        public int Index { get; private set; }

        /// <summary>Takes one difference: a row start resets both chains, and the parity chain moves and stores 16 bits of itself.</summary>
        public void Emit(int difference)
        {
            if (Index % _width == 0)
            {
                _even = _odd = 512;
            }

            if ((Index & 1) == 0)
            {
                _even = unchecked(_even + difference);
                _output[Index] = (ushort)(_even & 0xFFFF);
            }
            else
            {
                _odd = unchecked(_odd + difference);
                _output[Index] = (ushort)(_odd & 0xFFFF);
            }

            Index++;
        }

        /// <summary>Takes zero differences up to sample <paramref name="end"/>.</summary>
        public void Fill(int end)
        {
            while (Index < end)
            {
                Emit(0);
            }
        }
    }

    /// <summary>A most-significant-bit-first reader that takes the 0x00 stuffed after each 0xFF out of the stream.</summary>
    private ref struct Bits(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private ulong _buffer;
        private int _held, _next;

        public void Refill()
        {
            while (_held <= 56 && _next < _data.Length)
            {
                byte b = _data[_next++];
                if (b == 0xFF && _next < _data.Length && _data[_next] == 0)
                {
                    _next++;
                }

                _buffer |= (ulong)b << (56 - _held);
                _held += 8;
            }
        }

        public readonly int Peek16() => (int)(_buffer >> 48);

        public void Skip(int count)
        {
            _buffer <<= count;
            _held -= count;
        }
    }

    private static readonly uint[] First0 =
    [
        0x00000804, 0x00020C03, 0x00030C05, 0x00040C06, 0x00050C02, 0x000C1007, 0x000D1001, 0x001C1408,
        0x001D1409, 0x001E1400, 0x003E180A, 0x007E1C0B,
    ];

    private static readonly uint[] Main0 =
    [
        0x00000803, 0x00010804, 0x00040C02, 0x00050C05, 0x000C1001, 0x000D1006, 0x001C1407, 0x003A1808,
        0x003B1822, 0x003C1823, 0x003D1821, 0x007C1C24, 0x007D1C09, 0x00FC2025, 0x01FA2442, 0x01FB2400,
        0x03F82841, 0x03F92826, 0x03FA280A, 0x03FB29E0, 0x03FC2843, 0x07FA2C27, 0x0FF63044, 0xFF704061,
        0xFF714062, 0xFF724028, 0xFF734029, 0xFF744063, 0xFF754045, 0xFF764081, 0xFF774064, 0xFF784082,
        0xFF794065, 0xFF7A40A1, 0xFF7B4066, 0xFF7C4067, 0xFF7D4068, 0xFF7E4049, 0xFF7F40E9, 0xFF804046,
        0xFF81402A, 0xFF824069, 0xFF8340A6, 0xFF8440A7, 0xFF854048, 0xFF864047, 0xFF8740A2, 0xFF8840A5,
        0xFF8940A8, 0xFF8A4083, 0xFF8B40E6, 0xFF8C40A9, 0xFF8D40E7, 0xFF8E40A4, 0xFF8F40C1, 0xFF9041E9,
        0xFF9140E1, 0xFF9240E8, 0xFF9340E5, 0xFF944126, 0xFF954127, 0xFF964089, 0xFF974167, 0xFF9840A3,
        0xFF9941A7, 0xFF9A40E4, 0xFF9B4166, 0xFF9C4128, 0xFF9D4087, 0xFF9E4088, 0xFF9F4125, 0xFFA040C9,
        0xFFA14129, 0xFFA24121, 0xFFA341EA, 0xFFA44168, 0xFFA540C8, 0xFFA64165, 0xFFA74169, 0xFFA841A6,
        0xFFA941E7, 0xFFAA41A8, 0xFFAB40C7, 0xFFAC4086, 0xFFAD4085, 0xFFAE4124, 0xFFAF4109, 0xFFB041E8,
        0xFFB14101, 0xFFB241A5, 0xFFB341E6, 0xFFB44164, 0xFFB54108, 0xFFB64161, 0xFFB7404A, 0xFFB84084,
        0xFFB940E2, 0xFFBA41A9, 0xFFBB4107, 0xFFBC40C6, 0xFFBD41A4, 0xFFBE41E5, 0xFFBF406A, 0xFFC04147,
        0xFFC140E3, 0xFFC24149, 0xFFC34148, 0xFFC44106, 0xFFC540C2, 0xFFC64187, 0xFFC740C5, 0xFFC84188,
        0xFFC94189, 0xFFCA4141, 0xFFCB41E4, 0xFFCC41A1, 0xFFCD41C9, 0xFFCE40AA, 0xFFCF4122, 0xFFD04105,
        0xFFD14146, 0xFFD241C7, 0xFFD34123, 0xFFD441C8, 0xFFD54181, 0xFFD64186, 0xFFD740EA, 0xFFD840C4,
        0xFFD941C1, 0xFFDA408A, 0xFFDB40CA, 0xFFDC41C6, 0xFFDD4163, 0xFFDE41E1, 0xFFDF41A3, 0xFFE04145,
        0xFFE1410A, 0xFFE24162, 0xFFE3412A, 0xFFE4416A, 0xFFE54104, 0xFFE64144, 0xFFE740C3, 0xFFE841C5,
        0xFFE94185, 0xFFEA41E3, 0xFFEB41A2, 0xFFEC4184, 0xFFED4102, 0xFFEE414A, 0xFFEF41AA, 0xFFF041C4,
        0xFFF141E2, 0xFFF2418A, 0xFFF34103, 0xFFF44143, 0xFFF54142, 0xFFF64183, 0xFFF741CA, 0xFFF84182,
        0xFFF941C2, 0xFFFA41C3,
    ];

    private static readonly uint[] First1 =
    [
        0x00000803, 0x00010802, 0x00040C04, 0x00050C01, 0x000C1005, 0x000D1000, 0x000E1006, 0x001E1407,
        0x003E1809, 0x007E1C08, 0x00FE200A, 0x01FE240B,
    ];

    private static readonly uint[] Main1 =
    [
        0x00000802, 0x00010803, 0x00040C01, 0x00050C04, 0x000C1005, 0x001A1422, 0x001B1421, 0x001C1406,
        0x001D1423, 0x003C1807, 0x007A1C08, 0x007B1C24, 0x007C1C42, 0x007D1C09, 0x00FC2041, 0x01FA2400,
        0x01FB2443, 0x01FC2425, 0x03FA2861, 0x03FB2862, 0x03FC280A, 0x07FA2C26, 0xFF6041E0, 0xFF614044,
        0xFF624063, 0xFF634081, 0xFF644082, 0xFF654029, 0xFF664027, 0xFF674045, 0xFF684028, 0xFF6940A1,
        0xFF6A4064, 0xFF6B4083, 0xFF6C40A2, 0xFF6D4049, 0xFF6E4065, 0xFF6F40C1, 0xFF704069, 0xFF7140E1,
        0xFF7240C2, 0xFF734066, 0xFF7440A3, 0xFF754046, 0xFF764068, 0xFF77402A, 0xFF784067, 0xFF794101,
        0xFF7A4047, 0xFF7B4121, 0xFF7C40E9, 0xFF7D40A5, 0xFF7E4085, 0xFF7F4048, 0xFF8040E2, 0xFF8140A9,
        0xFF824141, 0xFF834161, 0xFF844084, 0xFF8540C9, 0xFF8640A4, 0xFF8740A8, 0xFF8841A1, 0xFF8941EA,
        0xFF8A40A7, 0xFF8B41C1, 0xFF8C41E1, 0xFF8D4169, 0xFF8E4089, 0xFF8F4087, 0xFF9040C3, 0xFF9140CA,
        0xFF9241E9, 0xFF9340A6, 0xFF944086, 0xFF954148, 0xFF96404A, 0xFF97408A, 0xFF9840E8, 0xFF994129,
        0xFF9A406A, 0xFF9B40E5, 0xFF9C40E4, 0xFF9D4106, 0xFF9E40C5, 0xFF9F4181, 0xFFA040E6, 0xFFA14166,
        0xFFA24126, 0xFFA341A6, 0xFFA44109, 0xFFA54105, 0xFFA64189, 0xFFA741E5, 0xFFA84125, 0xFFA94164,
        0xFFAA4187, 0xFFAB41E7, 0xFFAC410A, 0xFFAD4127, 0xFFAE4168, 0xFFAF40E3, 0xFFB04167, 0xFFB141A8,
        0xFFB241A9, 0xFFB34107, 0xFFB44147, 0xFFB540EA, 0xFFB64088, 0xFFB74102, 0xFFB84104, 0xFFB941CA,
        0xFFBA41E4, 0xFFBB4146, 0xFFBC4185, 0xFFBD40AA, 0xFFBE4124, 0xFFBF4144, 0xFFC04186, 0xFFC14122,
        0xFFC24183, 0xFFC340C8, 0xFFC44165, 0xFFC54188, 0xFFC641C4, 0xFFC741C5, 0xFFC841C6, 0xFFC941C9,
        0xFFCA4142, 0xFFCB4143, 0xFFCC41C3, 0xFFCD4182, 0xFFCE40C6, 0xFFCF40C7, 0xFFD04123, 0xFFD1414A,
        0xFFD241A4, 0xFFD341A5, 0xFFD441C7, 0xFFD541E8, 0xFFD64108, 0xFFD7412A, 0xFFD841A7, 0xFFD940E7,
        0xFFDA4184, 0xFFDB40C4, 0xFFDC41C2, 0xFFDD4128, 0xFFDE4145, 0xFFDF418A, 0xFFE041AA, 0xFFE141C8,
        0xFFE241E3, 0xFFE341E6, 0xFFE44149, 0xFFE54162, 0xFFE64163, 0xFFE741E2, 0xFFE841A2, 0xFFE94103,
        0xFFEA416A, 0xFFEB41A3,
    ];

    private static readonly uint[] First2 =
    [
        0x00000C06, 0x00010C05, 0x00020C07, 0x00030C04, 0x00040C08, 0x00050C03, 0x000C1009, 0x000D1002,
        0x000E1000, 0x001E140A, 0x003E1801, 0x007E1C0B,
    ];

    private static readonly uint[] Main2 =
    [
        0x00000C04, 0x00010C05, 0x00020C03, 0x00030C06, 0x00040C02, 0x00050C07, 0x000C1001, 0x000D1008,
        0x001C1409, 0x003A1822, 0x003B1823, 0x003C1824, 0x007A1C21, 0x007B1C25, 0x007C1C0A, 0x00FA2026,
        0x00FB2027, 0x01F825E0, 0x01F92400, 0x01FA2442, 0x01FB2441, 0x01FC2428, 0x03FA2843, 0x07F62C29,
        0x07F72C44, 0x0FF03062, 0x0FF13061, 0x1FE43445, 0x1FE53463, 0x1FE63468, 0x1FE73467, 0x1FE83464,
        0x1FE93465, 0x1FEA3466, 0x1FEB3469, 0x3FD838E9, 0x3FD938A7, 0x3FDA38A8, 0x3FDB38A9, 0x3FDC3848,
        0x3FDD38A6, 0x3FDE38E8, 0x3FDF3847, 0x3FE03881, 0x3FE13849, 0xFF8840E7, 0xFF894046, 0xFF8A4082,
        0xFF8B40E6, 0xFF8C4129, 0xFF8D402A, 0xFF8E40A5, 0xFF8F4128, 0xFF904127, 0xFF9141E9, 0xFF924088,
        0xFF9340A4, 0xFF944126, 0xFF954109, 0xFF964087, 0xFF974167, 0xFF984089, 0xFF9941EA, 0xFF9A40E5,
        0xFF9B40C8, 0xFF9C4166, 0xFF9D40C7, 0xFF9E40C9, 0xFF9F4169, 0xFFA04168, 0xFFA141A8, 0xFFA240A2,
        0xFFA341A7, 0xFFA44108, 0xFFA54165, 0xFFA640E4, 0xFFA740A1, 0xFFA84086, 0xFFA941A9, 0xFFAA41E8,
        0xFFAB406A, 0xFFAC41A6, 0xFFAD4107, 0xFFAE4085, 0xFFAF40EA, 0xFFB04125, 0xFFB141A5, 0xFFB241E6,
        0xFFB34106, 0xFFB44164, 0xFFB54149, 0xFFB64124, 0xFFB740A3, 0xFFB8404A, 0xFFB94148, 0xFFBA4083,
        0xFFBB41E5, 0xFFBC41E7, 0xFFBD41A4, 0xFFBE40C6, 0xFFBF4147, 0xFFC040AA, 0xFFC14084, 0xFFC2410A,
        0xFFC34189, 0xFFC441C8, 0xFFC54188, 0xFFC641C7, 0xFFC7412A, 0xFFC840CA, 0xFFC940E3, 0xFFCA408A,
        0xFFCB40C1, 0xFFCC4187, 0xFFCD41E4, 0xFFCE4186, 0xFFCF40C5, 0xFFD041C9, 0xFFD140E2, 0xFFD241C6,
        0xFFD340E1, 0xFFD44121, 0xFFD54123, 0xFFD64146, 0xFFD741AA, 0xFFD84122, 0xFFD94105, 0xFFDA40C2,
        0xFFDB41E3, 0xFFDC4185, 0xFFDD4162, 0xFFDE4144, 0xFFDF4104, 0xFFE0416A, 0xFFE140C4, 0xFFE24145,
        0xFFE34163, 0xFFE441A2, 0xFFE54101, 0xFFE641C5, 0xFFE741A3, 0xFFE8414A, 0xFFE94184, 0xFFEA418A,
        0xFFEB41E2, 0xFFEC4161, 0xFFED41C4, 0xFFEE41A1, 0xFFEF4103, 0xFFF040C3, 0xFFF141CA, 0xFFF24183,
        0xFFF341C2, 0xFFF44102, 0xFFF541E1, 0xFFF64143, 0xFFF74182, 0xFFF84141, 0xFFF94181, 0xFFFA41C3,
        0xFFFB4142, 0xFFFC41C1,
    ];

    private static readonly Lazy<uint[]>[] Luts =
    [
        new(() => Build(First0)), new(() => Build(Main0)), new(() => Build(First1)), new(() => Build(Main1)), new(() => Build(First2)), new(() => Build(Main2)),
    ];
}

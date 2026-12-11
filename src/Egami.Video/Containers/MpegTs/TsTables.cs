using System.Buffers.Binary;

namespace Egami.Video.Containers.MpegTs;

/// <summary>
/// Gathers the program-specific information sections of one PID from its packets (H.222.0 2.4.4): pointer_field, sections that
/// span packets and several sections in one packet. Each whole section whose CRC_32 checks is handed on.
/// </summary>
internal sealed class TsSectionReader
{
    /// <summary>The largest section: a private section's 4096 bytes (2.4.4.10); PAT and PMT stay within 1024.</summary>
    private const int MaxSection = 4096;

    private byte[] _section = new byte[MaxSection];
    private int _length = -1;
    private int _lastLength;
    private uint _lastCrc;

    /// <summary>Copies the reader with the section it has gathered, for a seek that may have to put it back.</summary>
    public TsSectionReader Clone()
    {
        TsSectionReader copy = (TsSectionReader)MemberwiseClone();
        copy._section = (byte[])_section.Clone();
        return copy;
    }

    /// <summary>Adds a packet's payload; returns the sections it completes.</summary>
    public void Add(ReadOnlySpan<byte> payload, bool unitStart, List<byte[]> completed)
    {
        if (unitStart)
        {
            if (payload.Length == 0)
            {
                return;
            }

            int pointer = payload[0];
            if (1 + pointer > payload.Length)
            {
                _length = -1;
                return;
            }

            if (_length >= 0)
            {
                Append(payload.Slice(1, pointer), completed);
            }

            payload = payload[(1 + pointer)..];
            while (payload.Length > 0 && payload[0] != 0xFF)
            {
                _length = 0;
                payload = payload[Append(payload, completed)..];
            }

            _length = payload.Length == 0 ? _length : -1;
        }
        else if (_length >= 0)
        {
            Append(payload, completed);
        }
    }

    /// <summary>Forgets a section being gathered, after a lost packet.</summary>
    public void Reset() => _length = -1;

    /// <summary>Appends to the section being gathered until it is whole; returns how many bytes were used.</summary>
    private int Append(ReadOnlySpan<byte> data, List<byte[]> completed)
    {
        int used = 0;
        while (used < data.Length)
        {
            int total = _length >= 3 ? 3 + (((_section[1] & 0x0F) << 8) | _section[2]) : MaxSection;
            int take = Math.Min(data.Length - used, (_length < 3 ? 3 : total) - _length);
            data.Slice(used, take).CopyTo(_section.AsSpan(_length));
            _length += take;
            used += take;
            if (_length < 3)
            {
                continue;
            }

            total = 3 + (((_section[1] & 0x0F) << 8) | _section[2]);
            if (total > MaxSection)
            {
                _length = -1;
                return data.Length;
            }

            if (_length == total)
            {
                // Tables repeat every few hundred milliseconds: a section the same as the last one (by its CRC) is not handed on again.
                uint crc = total >= 8 ? BinaryPrimitives.ReadUInt32BigEndian(_section.AsSpan(total - 4)) : 0;
                if (total >= 8 && (total != _lastLength || crc != _lastCrc) && TsCrc.Check(_section.AsSpan(0, total)))
                {
                    _lastLength = total;
                    _lastCrc = crc;
                    completed.Add(_section.AsSpan(0, total).ToArray());
                }

                _length = -1;
                return used;
            }
        }

        return used;
    }
}

/// <summary>The MPEG-2 CRC_32 of PSI sections (H.222.0 Annex A): polynomial 0x04C11DB7, most significant bit first, starting from all ones.</summary>
internal static class TsCrc
{
    private static readonly uint[] Table = MakeTable();

    /// <summary>Tells whether a section, its CRC_32 included, checks: the CRC over all of it is zero.</summary>
    public static bool Check(ReadOnlySpan<byte> section)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte b in section)
        {
            crc = (crc << 8) ^ Table[(int)((crc >> 24) ^ b)];
        }

        return crc == 0;
    }

    private static uint[] MakeTable()
    {
        uint[] table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i << 24;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 0x80000000) != 0 ? (c << 1) ^ 0x04C11DB7 : c << 1;
            }

            table[i] = c;
        }

        return table;
    }
}

/// <summary>
/// An elementary stream in a program map table: its type, PID and what its descriptors say. <paramref name="Subtitling"/> is the
/// first entry of a subtitling_descriptor (ETSI EN 300 468 6.2.41) as Matroska's S_DVBSUB codec private holds it: composition
/// and ancillary page ids, then the subtitling type.
/// </summary>
internal sealed record TsStreamEntry(
    int StreamType,
    int Pid,
    string? Language,
    bool Ac3Descriptor,
    bool Eac3Descriptor,
    uint Registration,
    bool DtsDescriptor = false,
    byte[]? Subtitling = null,
    bool Teletext = false);

/// <summary>A program map table: its version, the program's registration and its streams.</summary>
internal sealed record TsProgramMap(int Version, uint Registration, List<TsStreamEntry> Streams);

/// <summary>Reads the program association and program map sections (H.222.0 2.4.4.3 and 2.4.4.8).</summary>
internal static class TsTables
{
    /// <summary>The registration descriptor's format_identifier for AC-3 (ATSC A/52 Annex A), "AC-3".</summary>
    public const uint Ac3Registration = 0x41432D33;

    /// <summary>"EAC3", E-AC-3's format_identifier.</summary>
    public const uint Eac3Registration = 0x45414333;

    /// <summary>"HDMV", the format_identifier of Blu-ray's transport streams, whose stream types 0x80 to 0x90 differ from ATSC's.</summary>
    public const uint HdmvRegistration = 0x48444D56;

    /// <summary>Tells whether a format_identifier is DTS's: "DTS1", "DTS2" or "DTS3" (by frame length).</summary>
    public static bool IsDtsRegistration(uint id) => id is 0x44545331 or 0x44545332 or 0x44545333;

    /// <summary>Reads a program association section: the program numbers and their PMT PIDs, without the network PID (program 0).</summary>
    public static bool TryReadPat(byte[] section, out int sectionNumber, out int lastSection, List<(int Program, int Pid)> programs)
    {
        sectionNumber = lastSection = 0;
        if (section[0] != 0x00 || (section[1] & 0x80) == 0 || (section[5] & 1) == 0)
        {
            return false; // not a PAT, or one that is not current yet
        }

        sectionNumber = section[6];
        lastSection = section[7];
        for (int at = 8; at + 4 <= section.Length - 4; at += 4)
        {
            int program = BinaryPrimitives.ReadUInt16BigEndian(section.AsSpan(at));
            int pid = BinaryPrimitives.ReadUInt16BigEndian(section.AsSpan(at + 2)) & 0x1FFF;
            if (program != 0)
            {
                programs.Add((program, pid));
            }
        }

        return true;
    }

    /// <summary>Reads a program map section: the program number and its elementary streams.</summary>
    public static bool TryReadPmt(byte[] section, int maxStreams, out int program, out TsProgramMap? map)
    {
        program = 0;
        map = null;
        if (section[0] != 0x02 || (section[1] & 0x80) == 0 || (section[5] & 1) == 0 || section.Length < 16)
        {
            return false;
        }

        program = BinaryPrimitives.ReadUInt16BigEndian(section.AsSpan(3));
        int end = section.Length - 4;
        int infoLength = BinaryPrimitives.ReadUInt16BigEndian(section.AsSpan(10)) & 0x0FFF;
        uint programRegistration = 0;
        for (int d = 12; d + 2 <= Math.Min(12 + infoLength, end);)
        {
            if (section[d] == 0x05 && section[d + 1] >= 4 && d + 6 <= end)
            {
                programRegistration = BinaryPrimitives.ReadUInt32BigEndian(section.AsSpan(d + 2));
            }

            d += 2 + section[d + 1];
        }

        List<TsStreamEntry> streams = [];
        map = new TsProgramMap((section[5] >> 1) & 0x1F, programRegistration, streams);
        int at = 12 + infoLength;
        while (at + 5 <= end && streams.Count < maxStreams)
        {
            int type = section[at];
            int pid = BinaryPrimitives.ReadUInt16BigEndian(section.AsSpan(at + 1)) & 0x1FFF;
            int length = BinaryPrimitives.ReadUInt16BigEndian(section.AsSpan(at + 3)) & 0x0FFF;
            int descriptors = at + 5;
            int next = Math.Min(descriptors + length, end);
            string? language = null;
            bool ac3 = false, eac3 = false, dts = false, teletext = false;
            byte[]? subtitling = null;
            uint registration = 0;
            for (int d = descriptors; d + 2 <= next;)
            {
                int tag = section[d], size = section[d + 1];
                ReadOnlySpan<byte> body = section.AsSpan(d + 2, Math.Min(size, next - d - 2));
                switch (tag)
                {
                    case 0x05 when body.Length >= 4: // registration_descriptor (2.6.8)
                        registration = BinaryPrimitives.ReadUInt32BigEndian(body);
                        break;
                    case 0x0A when body.Length >= 3: // ISO_639_language_descriptor (2.6.18)
                        language ??= LanguageOf(body[..3]);
                        break;
                    case 0x6A: // AC-3_descriptor (ETSI EN 300 468 D.3)
                        ac3 = true;
                        break;
                    case 0x7A: // enhanced_AC-3_descriptor (ETSI EN 300 468 D.5)
                        eac3 = true;
                        break;
                    case 0x7B: // DTS_descriptor (ETSI EN 300 468 G.2)
                        dts = true;
                        break;
                    case 0x56: // teletext_descriptor (ETSI EN 300 468 6.2.43)
                        teletext = true;
                        if (body.Length >= 3)
                        {
                            language ??= LanguageOf(body[..3]);
                        }

                        break;
                    case 0x59 when body.Length >= 8 && subtitling is null: // subtitling_descriptor (6.2.41), its first entry
                        language ??= LanguageOf(body[..3]);
                        subtitling = [body[4], body[5], body[6], body[7], body[3]];
                        break;
                }

                d += 2 + size;
            }

            streams.Add(new TsStreamEntry(type, pid, language, ac3, eac3, registration, dts, subtitling, teletext));
            at = next;
        }

        return true;
    }

    /// <summary>Gets an ISO 639-2 code from three ISO 8859-1 letters, or null for an empty or unknown one.</summary>
    private static string? LanguageOf(ReadOnlySpan<byte> code)
    {
        Span<char> letters = stackalloc char[3];
        for (int i = 0; i < 3; i++)
        {
            byte b = code[i];
            if (b is >= (byte)'A' and <= (byte)'Z')
            {
                b = (byte)(b + 32);
            }

            if (b is < (byte)'a' or > (byte)'z')
            {
                return null;
            }

            letters[i] = (char)b;
        }

        string language = new(letters);
        return language is "und" ? null : language;
    }
}

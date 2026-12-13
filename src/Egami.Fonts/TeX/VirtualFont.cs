using System.Buffers;
using System.Buffers.Binary;
using System.Text;

using Egami.Fonts.Parsing;

namespace Egami.Fonts.TeX;

/// <summary>
/// A TeX virtual font (a <c>VF</c> file): for each character, DVI commands that draw it from the characters of other fonts.
/// </summary>
/// <remarks>
/// <para>
/// A virtual font comes with a TFM file of the same name, which TeX reads; the VF file is for the program that draws the
/// page. Loading checks what Knuth's VFtoVP checks. A damaged part is repaired as VFtoVP repairs it, with a
/// <c>Font.BadVf</c> warning, or throws with <see cref="FontLoadOptions.Strict"/>.
/// </para>
/// <para>
/// Some checks need other files: pass the font's <see cref="TexFontMetrics"/>, and a way to load those of the fonts it takes
/// characters from, to have them made.
/// </para>
/// </remarks>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="tex-virtual-font"/>
/// </example>
public sealed partial class VirtualFont
{
    private const int LongCharacter = 242;
    private const int Preamble = 247;
    private const int Postamble = 248;
    private const int VfIdentification = 202;
    private const int DimensionLimit = 1 << 24;

    private readonly byte[] _comment;
    private readonly List<VirtualFontReference> _fonts = [];
    private readonly List<byte[]> _paths = [];
    private readonly Dictionary<int, int> _fontIndex = [];
    private readonly Dictionary<int, VirtualCharacter> _characters = [];

    // How many pops each packet was given at its end, for the property-list writer.
    private readonly Dictionary<int, int> _addedPops = []; // only the packets that pops were appended to
    private bool _perfect = true;

    // vftovp.web, sections 31 to 35 and 46.
    private VirtualFont(ReadOnlySpan<byte> data, TexFontMetrics? metrics, Func<VirtualFontReference, TexFontMetrics?>? localFonts, FontLoadOptions options)
    {
        if (data.Length < 3 || data[0] != Preamble)
        {
            throw Refuse(0, "The data is not a VF file: it does not begin with a preamble.");
        }

        if (data[1] != VfIdentification)
        {
            throw Refuse(1, "The VF identification byte is not 202.");
        }

        int commentLength = data[2];
        if (data.Length < 3 + commentLength + 8)
        {
            throw Refuse(data.Length, "The VF file ends inside its preamble.");
        }

        _comment = data.Slice(3, commentLength).ToArray();
        if (!IsBalanced(_comment))
        {
            Repair(options, 3, "The title is not balanced printable ASCII.");
        }

        int position = 3 + commentLength;
        Checksum = BinaryPrimitives.ReadUInt32BigEndian(data[position..]);
        DesignSize = new TexFixWord(BinaryPrimitives.ReadInt32BigEndian(data[(position + 4)..]));
        if (metrics is not null && !data.Slice(position, 8).SequenceEqual(metrics.HeaderStart))
        {
            Report(options, position, "The check sum or the design size differs from the TFM file's.");
        }

        position += 8;
        var localMetrics = new List<TexFontMetrics?>();
        var packets = new ArrayBufferWriter<byte>();
        var found = new List<(int Code, int Width, int Start, int Length, int AddedPops)>();
        while (true)
        {
            if (position >= data.Length)
            {
                Report(options, position, "The VF file ends without a postamble.");
                break;
            }

            int start = position;
            int command = data[position++];
            if (command == Postamble)
            {
                // Section 34: more 248s, up to a multiple of four bytes.
                while (position < data.Length && data[position++] == Postamble)
                {
                }

                if (position < data.Length)
                {
                    Report(options, position, "The VF file has bytes after its postamble.");
                }

                if (position % 4 != 0)
                {
                    Report(options, position, "The VF file's length is not a multiple of four.");
                }

                break;
            }

            if (command > LongCharacter)
            {
                if (found.Count > 0 || command >= Preamble)
                {
                    throw Refuse(start, $"Illegal byte {command} where a character packet should begin.");
                }

                ReadFont(data, ref position, command, localFonts, localMetrics, options);
                continue;
            }

            int length, code, width;
            if (command == LongCharacter)
            {
                length = Read(data, ref position, 4);
                code = Read(data, ref position, 4);
                width = Read(data, ref position, 4);
            }
            else
            {
                length = command;
                code = Read(data, ref position, 1);
                width = Read(data, ref position, 3);
            }

            if (metrics is not null)
            {
                if (code is < 0 or > 255 || !metrics.TryGetCharacter((byte)code, out TexCharacterMetrics size))
                {
                    throw Refuse(start, $"Character {code} has a packet, and the TFM file does not have it.");
                }

                if (size.Width.Raw != width)
                {
                    Report(options, start, $"Character {code}'s width differs from the TFM file's.");
                }
            }

            if (length < 0 || length > data.Length - position)
            {
                throw Refuse(start, $"Character {code}'s packet does not fit in the file.");
            }

            int from = packets.WrittenCount;
            int added = CopyPacket(data.Slice(position, length), position, localMetrics, packets, options);
            position += length;
            found.Add((code, width, from, packets.WrittenCount - from, added));
        }

        ReadOnlyMemory<byte> all = packets.WrittenSpan.ToArray();
        foreach ((int code, int width, int from, int length, int added) in found)
        {
            if (_characters.ContainsKey(code))
            {
                Report(options, 0, $"Character {code} has two packets; the earlier one is discarded.");
            }

            _characters[code] = new VirtualCharacter(code, new TexFixWord(width), all.Slice(from, length));
            if (added > 0)
            {
                _addedPops[code] = added;
            }
            else
            {
                _addedPops.Remove(code);
            }
        }

        if (metrics is not null)
        {
            for (int code = 0; code < 256; code++)
            {
                if (metrics.HasCharacter((byte)code) && !_characters.ContainsKey(code))
                {
                    Repair(options, data.Length, $"Character {code} has no packet.");
                }
            }
        }

        CharacterCodes = [.. _characters.Keys.Order()];
    }

    /// <summary>Gets the comment the file begins with, usually what made it. The bytes are read as Latin-1.</summary>
    public string Comment => Encoding.Latin1.GetString(_comment);

    /// <summary>Gets the check sum, which the font's TFM file should have too.</summary>
    public uint Checksum { get; }

    /// <summary>Gets the design size in TeX points.</summary>
    public TexFixWord DesignSize { get; }

    /// <summary>Gets the fonts the packets use, in the order the file declares them.</summary>
    public IReadOnlyList<VirtualFontReference> Fonts => _fonts;

    /// <summary>Gets the codes that have a packet, in ascending order.</summary>
    public IReadOnlyList<int> CharacterCodes { get; }

    /// <summary>Loads a VF file.</summary>
    /// <param name="data">The file. The data is copied.</param>
    /// <param name="options">How to load, or <see langword="null"/> for <see cref="FontLoadOptions.Default"/>.</param>
    /// <returns>The virtual font.</returns>
    /// <exception cref="CorruptDataException">
    /// The data is not a VF file, its structure is broken, or it is damaged and <see cref="FontLoadOptions.Strict"/> is set.
    /// </exception>
    /// <exception cref="LimitExceededException">The file is larger than the context's <see cref="SafetyLimits.MaxTotalBytes"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="tex-virtual-font"/>
    /// </example>
    public static VirtualFont Load(ReadOnlySpan<byte> data, FontLoadOptions? options = null)
    {
        options ??= FontLoadOptions.Default;
        Typeface.CheckSize(data.Length, options);
        return new VirtualFont(data, null, null, options);
    }

    /// <summary>Loads a VF file and checks it against its TFM file.</summary>
    /// <param name="data">The file. The data is copied.</param>
    /// <param name="metrics">The TFM file of the same font: every packet's character must be in it.</param>
    /// <param name="options">How to load, or <see langword="null"/> for <see cref="FontLoadOptions.Default"/>.</param>
    /// <returns>The virtual font.</returns>
    /// <exception cref="CorruptDataException">
    /// The data is not a VF file, its structure is broken, a packet's character is not in <paramref name="metrics"/>, or the
    /// file is damaged and <see cref="FontLoadOptions.Strict"/> is set.
    /// </exception>
    /// <exception cref="LimitExceededException">The file is larger than the context's <see cref="SafetyLimits.MaxTotalBytes"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="tex-virtual-font"/>
    /// </example>
    public static VirtualFont Load(ReadOnlySpan<byte> data, TexFontMetrics metrics, FontLoadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(metrics);
        options ??= FontLoadOptions.Default;
        Typeface.CheckSize(data.Length, options);
        return new VirtualFont(data, metrics, null, options);
    }

    /// <summary>Loads a VF file and checks it against its TFM file and those of the fonts it uses.</summary>
    /// <param name="data">The file. The data is copied.</param>
    /// <param name="metrics">The TFM file of the same font: every packet's character must be in it.</param>
    /// <param name="localFonts">
    /// Loads the TFM file of a font the packets use, and is called once for each. A character that font lacks is taken out of
    /// the packets, and its check sum and design size replace those the VF file declares. A font for which it returns
    /// <see langword="null"/> is not checked.
    /// </param>
    /// <param name="options">How to load, or <see langword="null"/> for <see cref="FontLoadOptions.Default"/>.</param>
    /// <returns>The virtual font.</returns>
    /// <exception cref="CorruptDataException">
    /// The data is not a VF file, its structure is broken, a packet's character is not in <paramref name="metrics"/>, or the
    /// file is damaged and <see cref="FontLoadOptions.Strict"/> is set.
    /// </exception>
    /// <exception cref="LimitExceededException">The file is larger than the context's <see cref="SafetyLimits.MaxTotalBytes"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="tex-virtual-font"/>
    /// </example>
    public static VirtualFont Load(
        ReadOnlySpan<byte> data, TexFontMetrics metrics, Func<VirtualFontReference, TexFontMetrics?> localFonts, FontLoadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(metrics);
        ArgumentNullException.ThrowIfNull(localFonts);
        options ??= FontLoadOptions.Default;
        Typeface.CheckSize(data.Length, options);
        return new VirtualFont(data, metrics, localFonts, options);
    }

    /// <summary>Loads a VF file from a stream, reading it to its end.</summary>
    /// <param name="stream">The stream; it is not closed.</param>
    /// <param name="options">How to load, or <see langword="null"/> for <see cref="FontLoadOptions.Default"/>.</param>
    /// <returns>The virtual font.</returns>
    /// <exception cref="CorruptDataException">
    /// The data is not a VF file, its structure is broken, or it is damaged and <see cref="FontLoadOptions.Strict"/> is set.
    /// </exception>
    /// <exception cref="LimitExceededException">The file is larger than the context's <see cref="SafetyLimits.MaxTotalBytes"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="tex-virtual-font"/>
    /// </example>
    public static VirtualFont Load(Stream stream, FontLoadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        options ??= FontLoadOptions.Default;
        return new VirtualFont(Typeface.ReadStream(stream, options), null, null, options);
    }

    /// <summary>Gets a character.</summary>
    /// <param name="code">The character code.</param>
    /// <param name="character">The character.</param>
    /// <returns><see langword="true"/> when the font has a packet for the code.</returns>
    public bool TryGetCharacter(int code, out VirtualCharacter character) => _characters.TryGetValue(code, out character);

    // Section 118: a title or a name is printable ASCII with balanced parentheses and no leading blank.
    private static bool IsBalanced(ReadOnlySpan<byte> text)
    {
        if (text.Length > 0 && text[0] == ' ')
        {
            return false;
        }

        int depth = 0;
        foreach (byte c in text)
        {
            if (c is < 32 or >= 127 || (c == ')' && depth == 0))
            {
                return false;
            }

            depth += c == '(' ? 1 : c == ')' ? -1 : 0;
        }

        return depth == 0;
    }

    // Section 45: a number of one to four bytes; only four bytes are signed, and bytes past the end are zero.
    private static int Read(ReadOnlySpan<byte> data, ref int position, int length)
    {
        int value = 0;
        for (int i = 0; i < length; i++)
        {
            value = (value << 8) | (position < data.Length ? data[position++] : 0);
        }

        return value;
    }

    // Sections 35 and 37 to 41.
    private void ReadFont(
        ReadOnlySpan<byte> data, ref int position, int command, Func<VirtualFontReference, TexFontMetrics?>? localFonts,
        List<TexFontMetrics?> localMetrics, FontLoadOptions options)
    {
        int start = position - 1;
        int number = Read(data, ref position, command - DviCommandReader.FntDef1 + 1);
        if (data.Length - position < 14)
        {
            throw Refuse(data.Length, "The VF file ends inside a font definition.");
        }

        ReadOnlySpan<byte> fixedPart = data.Slice(position, 14);
        position += 14;
        if (fixedPart[4] > 0)
        {
            throw Refuse(position - 10, "A local font's size is negative or 16 times the design size or more.");
        }

        int areaLength = fixedPart[12];
        int pathLength = areaLength + fixedPart[13];
        if (data.Length - position < pathLength)
        {
            throw Refuse(data.Length, "The VF file ends inside a font definition.");
        }

        byte[] path = data.Slice(position, pathLength).ToArray();
        position += pathLength;
        if (!IsBalanced(path.AsSpan(0, areaLength)))
        {
            Repair(options, start, "A local font's area is not balanced printable ASCII.");
        }

        if (pathLength == areaLength || !IsBalanced(path.AsSpan(areaLength)))
        {
            Repair(options, start, "A local font's name is empty or not balanced printable ASCII.");
        }

        var local = new VirtualFontReference(
            number,
            BinaryPrimitives.ReadUInt32BigEndian(fixedPart),
            new TexFixWord(BinaryPrimitives.ReadInt32BigEndian(fixedPart[4..])),
            new TexFixWord(BinaryPrimitives.ReadInt32BigEndian(fixedPart[8..])),
            Encoding.Latin1.GetString(path, 0, areaLength),
            Encoding.Latin1.GetString(path, areaLength, pathLength - areaLength));

        TexFontMetrics? metrics = localFonts?.Invoke(local);
        if (metrics is not null)
        {
            if (metrics.Checksum != 0 && metrics.Checksum != local.Checksum)
            {
                Report(options, start, $"The check sum of local font {local.Name} is replaced by its TFM file's.");
                local = local with { Checksum = metrics.Checksum };
            }

            int design = BinaryPrimitives.ReadInt32BigEndian(metrics.HeaderStart[4..]);
            if (design != local.DesignSize.Raw)
            {
                Report(options, start, $"The design size of local font {local.Name} is replaced by its TFM file's.");
                local = local with { DesignSize = new TexFixWord(design) };
            }
        }

        // The first definition of a number is the one the packets get.
        _fontIndex.TryAdd(number, _fonts.Count);
        _fonts.Add(local);
        _paths.Add(path);
        localMetrics.Add(metrics);
    }

    // Sections 124 to 130: copies a packet command by command, leaving out or mending what VFtoVP would. Returns how many pops
    // it had to add at the end.
    private int CopyPacket(
        ReadOnlySpan<byte> packet, int offset, List<TexFontMetrics?> localMetrics, ArrayBufferWriter<byte> output, FontLoadOptions options)
    {
        int position = 0;
        int depth = 0;
        int font = 0;
        while (position < packet.Length)
        {
            int start = position;
            int opcode = packet[position++];
            bool mended = false;
            switch (opcode)
            {
                case 138:
                    break;
                case 141:
                    depth++;
                    break;
                case 142:
                    if (depth == 0)
                    {
                        Repair(options, offset + start, "A packet has more pops than pushes.");
                        continue;
                    }

                    depth--;
                    break;
                case 132 or 137:
                    int height = Dimension(packet, ref position, 4, offset, ref mended, options);
                    int width = Dimension(packet, ref position, 4, offset, ref mended, options);
                    if (mended)
                    {
                        Write(output, opcode, height);
                        BinaryPrimitives.WriteInt32BigEndian(output.GetSpan(4), width);
                        output.Advance(4);
                        continue;
                    }

                    break;
                case (>= 143 and <= 146) or (>= 148 and <= 151) or (>= 153 and <= 156)
                    or (>= 157 and <= 160) or (>= 162 and <= 165) or (>= 167 and <= 170):
                    // The first opcode of each group takes one byte.
                    int first = opcode >= 167 ? 167 : opcode >= 162 ? 162 : opcode >= 157 ? 157 : opcode >= 153 ? 153 : opcode >= 148 ? 148 : 143;
                    int distance = Dimension(packet, ref position, opcode - first + 1, offset, ref mended, options);
                    if (mended)
                    {
                        Write(output, first + 3, distance);
                        continue;
                    }

                    break;
                case 147 or 152 or 161 or 166:
                    break;
                case >= DviCommandReader.FntNum0 and < DviCommandReader.Xxx1:
                    int number = opcode < DviCommandReader.Fnt1
                        ? opcode - DviCommandReader.FntNum0
                        : Operand(packet, ref position, opcode - DviCommandReader.Fnt1 + 1, false, offset, ref mended, options);
                    if (!_fontIndex.TryGetValue(number, out font))
                    {
                        font = _fonts.Count;
                        Repair(options, offset + start, $"A packet selects font {number}, which is not declared.");
                        continue;
                    }

                    if (mended)
                    {
                        Write(output, DviCommandReader.Fnt1 + 3, number);
                        continue;
                    }

                    break;
                case <= 131 or (>= 133 and <= 136):
                    bool put = opcode >= 133;
                    int code = opcode < DviCommandReader.Set1
                        ? opcode
                        : Operand(packet, ref position, opcode - (put ? 132 : 127), false, offset, ref mended, options);
                    if (code is < 0 or > 255)
                    {
                        Repair(options, offset + start, $"A packet sets character {code}, which is out of range.");
                        continue;
                    }

                    if (font >= _fonts.Count)
                    {
                        Repair(options, offset + start, $"A packet sets character {code} in an undeclared font.");
                        continue;
                    }

                    if (localMetrics[font] is { } metrics && !metrics.HasCharacter((byte)code))
                    {
                        Repair(options, offset + start, $"A packet sets character {code}, which its font does not have.");
                        continue;
                    }

                    if (mended)
                    {
                        Span<byte> set = output.GetSpan(2);
                        set[0] = (byte)(put ? 133 : DviCommandReader.Set1);
                        set[1] = (byte)code;
                        output.Advance(2);
                        continue;
                    }

                    break;
                case >= DviCommandReader.Xxx1 and < DviCommandReader.FntDef1:
                    int length = Operand(packet, ref position, opcode - DviCommandReader.Xxx1 + 1, false, offset, ref mended, options);
                    if (length < 0)
                    {
                        Repair(options, offset + start, "A special in a packet has a negative length.");
                        continue;
                    }

                    if (length > packet.Length - position)
                    {
                        Repair(options, offset + start, "A special is truncated to the packet's length.");
                        length = packet.Length - position;
                        mended = true;
                    }

                    if (mended)
                    {
                        Write(output, DviCommandReader.Xxx1 + 3, length);
                        output.Write(packet.Slice(position, length));
                        position += length;
                        continue;
                    }

                    position += length;
                    break;
                default:
                    Repair(options, offset + start, $"DVI code {opcode} may not be in a packet; it is ignored.");
                    continue;
            }

            output.Write(packet[start..position]);
        }

        if (depth > 0)
        {
            Repair(options, offset + packet.Length, "A packet has more pushes than pops.");
            output.GetSpan(depth)[..depth].Fill(142);
            output.Advance(depth);
        }

        return depth;

        static void Write(ArrayBufferWriter<byte> output, int opcode, int value)
        {
            Span<byte> bytes = output.GetSpan(5);
            bytes[0] = (byte)opcode;
            BinaryPrimitives.WriteInt32BigEndian(bytes[1..], value);
            output.Advance(5);
        }
    }

    // Section 125: an operand cut off by the end of the packet is made of the bytes there are.
    private int Operand(
        ReadOnlySpan<byte> packet, ref int position, int length, bool signed, int offset, ref bool mended, FontLoadOptions options)
    {
        if (length > packet.Length - position)
        {
            Repair(options, offset + packet.Length, "A packet ends inside a command.");
            length = packet.Length - position;
            mended = true;
        }

        if (length == 0)
        {
            return 0;
        }

        int value = packet[position++];
        if ((length == 4 || signed) && value >= 128)
        {
            value -= 256;
        }

        for (int i = 1; i < length; i++)
        {
            value = (value << 8) | packet[position++];
        }

        return value;
    }

    // Section 120: a dimension of 16 design sizes or more becomes zero.
    private int Dimension(ReadOnlySpan<byte> packet, ref int position, int length, int offset, ref bool mended, FontLoadOptions options)
    {
        int value = Operand(packet, ref position, length, true, offset, ref mended, options);
        if (value is <= -DimensionLimit or >= DimensionLimit)
        {
            Repair(options, offset + position, "An oversize dimension in a packet is zero.");
            mended = true;
            return 0;
        }

        return value;
    }

    private void Repair(FontLoadOptions options, long offset, string message)
    {
        _perfect = false;
        Report(options, offset, message);
    }

    private static void Report(FontLoadOptions options, long offset, string message) =>
        Typeface.Report(options, "Font.BadVf", message, offset);

    private static CorruptDataException Refuse(long offset, string message) => FontErrors.Corrupt(offset, message);
}

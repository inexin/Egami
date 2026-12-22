using System.Buffers.Binary;
using System.Text;

namespace Egami.ContentCredentials;

/// <summary>One box of a JUMBF (ISO/IEC 19566-5) or ISO base media structure: its type, header and payload.</summary>
internal readonly record struct Box(uint Type, int Start, int PayloadStart, int End)
{
    internal int PayloadLength => End - PayloadStart;
}

/// <summary>A JUMBF superbox's description: its type UUID, toggles and label.</summary>
internal readonly record struct JumbfDescription(Guid Type, byte Toggles, string? Label);

/// <summary>
/// The parts of JUMBF that the C2PA specification restates (its table 2 and clause 11.5.3): boxes, superboxes and their
/// description boxes.
/// </summary>
internal static class Jumbf
{
    internal const uint Superbox = 0x6A756D62; // jumb
    internal const uint Description = 0x6A756D64; // jumd
    internal const uint Cbor = 0x63626F72; // cbor
    internal const uint Json = 0x6A736F6E; // json
    internal const uint FileDescription = 0x62666462; // bfdb
    internal const uint BinaryData = 0x62696462; // bidb
    internal const uint UuidContent = 0x75756964; // uuid
    internal const uint Brotli = 0x62726F62; // brob
    internal const uint Free = 0x66726565; // free

    /// <summary>The most boxes one store may hold, a guard against hostile input.</summary>
    internal const int MaxBoxes = 100_000;

    // The JUMBF type UUIDs of C2PA table 2 share one tail after their four-character code.
    internal static Guid TypeOf(string code) =>
        new((uint)((code[0] << 24) | (code[1] << 16) | (code[2] << 8) | code[3]), 0x0011, 0x0010, 0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71);

    /// <summary>The JUMBF type of an embedded file superbox (ISO 19566-5, Annex B), which is not one of the C2PA types.</summary>
    internal static Guid EmbeddedFile { get; } = new("40cb0c32-bb8a-489d-a70b-2ad6f47f4369");

    internal static Guid Store { get; } = TypeOf("c2pa");

    internal static Guid StandardManifest { get; } = TypeOf("c2ma");

    internal static Guid DeprecatedManifest { get; } = TypeOf("c2md");

    internal static Guid UpdateManifest { get; } = TypeOf("c2um");

    internal static Guid CompressedManifest { get; } = TypeOf("c2cm");

    internal static Guid AssertionStore { get; } = TypeOf("c2as");

    internal static Guid Claim { get; } = TypeOf("c2cl");

    internal static Guid Signature { get; } = TypeOf("c2cs");

    /// <summary>
    /// Reads the box at <paramref name="position"/>, ending at or before <paramref name="end"/>. A length of 1 takes the 64-bit
    /// length after the type; a length of 0 runs to <paramref name="end"/>. Returns false when the box does not fit.
    /// </summary>
    internal static bool TryReadBox(ReadOnlySpan<byte> data, int position, int end, out Box box)
    {
        box = default;
        if (end - position < 8)
        {
            return false;
        }

        ulong length = BinaryPrimitives.ReadUInt32BigEndian(data[position..]);
        uint type = BinaryPrimitives.ReadUInt32BigEndian(data[(position + 4)..]);
        int header = 8;
        if (length == 1)
        {
            if (end - position < 16)
            {
                return false;
            }

            length = BinaryPrimitives.ReadUInt64BigEndian(data[(position + 8)..]);
            header = 16;
        }
        else if (length == 0)
        {
            length = (ulong)(end - position);
        }

        if (length < (ulong)header || length > (ulong)(end - position))
        {
            return false;
        }

        box = new Box(type, position, position + header, position + (int)length);
        return true;
    }

    /// <summary>
    /// Reads a jumb superbox: its description box, which comes first, and where the content boxes after it start. Returns
    /// false when the box is not a superbox with a well-formed description and an allowed label (11.5.3.3).
    /// </summary>
    internal static bool TryReadSuperbox(ReadOnlySpan<byte> data, Box box, out JumbfDescription description, out int contentStart)
    {
        description = default;
        contentStart = box.End;
        if (box.Type != Superbox || !TryReadBox(data, box.PayloadStart, box.End, out Box jumd) || jumd.Type != Description
            || jumd.PayloadLength < 17)
        {
            return false;
        }

        ReadOnlySpan<byte> payload = data[jumd.PayloadStart..jumd.End];
        Guid type = new(payload[..16], bigEndian: true);
        byte toggles = payload[16];
        string? label = null;
        if ((toggles & 0x02) != 0)
        {
            int length = payload[17..].IndexOf((byte)0);
            if (length < 0 || !TryReadLabel(payload.Slice(17, length), out label))
            {
                return false;
            }
        }

        description = new JumbfDescription(type, toggles, label);
        contentStart = jumd.End;
        return true;
    }

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private static bool TryReadLabel(ReadOnlySpan<byte> bytes, out string? label)
    {
        label = null;
        string text;
        try
        {
            text = StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return false;
        }

        foreach (char c in text)
        {
            if (c <= '\u001F' || c is (>= '\u007F' and <= '\u009F') or '/' or ';' or '?' or '#' or '\uFEFF' or '\uFFFF')
            {
                return false;
            }
        }

        label = text;
        return true;
    }
}

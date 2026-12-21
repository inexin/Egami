using System.Buffers.Binary;
using System.Text;

namespace Egami.ContentCredentials;

/// <summary>
/// Writes the JUMBF boxes of a C2PA manifest store (C2PA 11.5): every description box has its label and the requestable
/// toggle set (11.5.3.2).
/// </summary>
internal static class JumbfWriter
{
    /// <summary>Label present and requestable: the toggles every C2PA box needs.</summary>
    internal const byte Toggles = 0x03;

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    /// <summary>Returns whether a text may be a JUMBF label (11.5.3.3).</summary>
    internal static bool IsValidLabel(string label)
    {
        if (label.Length == 0)
        {
            return false;
        }

        foreach (char c in label)
        {
            if (c <= '\u001F' || c is (>= '\u007F' and <= '\u009F') or '/' or ';' or '?' or '#' or '\uFEFF' or '\uFFFF')
            {
                return false;
            }
        }

        // A lone surrogate (U+D800 to U+DFFF) cannot be written as UTF-8.
        return IsPaired(label);
    }

    private static bool IsPaired(string text)
    {
        try
        {
            StrictUtf8.GetByteCount(text);
            return true;
        }
        catch (EncoderFallbackException)
        {
            return false;
        }
    }

    /// <summary>Writes a box: its length, its four-character type and the content.</summary>
    internal static byte[] Box(uint type, params ReadOnlySpan<ReadOnlyMemory<byte>> content)
    {
        long length = 8;
        foreach (ReadOnlyMemory<byte> part in content)
        {
            length += part.Length;
        }

        if (length > int.MaxValue)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxMetadataBytes), int.MaxValue, length);
        }

        byte[] box = new byte[length];
        BinaryPrimitives.WriteUInt32BigEndian(box, (uint)length);
        BinaryPrimitives.WriteUInt32BigEndian(box.AsSpan(4), type);
        int at = 8;
        foreach (ReadOnlyMemory<byte> part in content)
        {
            part.Span.CopyTo(box.AsSpan(at));
            at += part.Length;
        }

        return box;
    }

    /// <summary>Writes a JUMBF description box (<c>jumd</c>): the type UUID, the toggles and the null-terminated label.</summary>
    internal static byte[] Description(Guid type, string label)
    {
        if (!IsValidLabel(label))
        {
            throw new ArgumentException($"\"{label}\" cannot be a JUMBF label.", nameof(label));
        }

        byte[] text = Encoding.UTF8.GetBytes(label);
        byte[] payload = new byte[16 + 1 + text.Length + 1];
        type.TryWriteBytes(payload, bigEndian: true, out _);
        payload[16] = Toggles;
        text.CopyTo(payload, 17);
        return Box(Jumbf.Description, payload);
    }

    /// <summary>Writes a superbox of a type and label with content boxes.</summary>
    internal static byte[] Super(Guid type, string label, params ReadOnlySpan<ReadOnlyMemory<byte>> content)
    {
        byte[] description = Description(type, label);
        ReadOnlyMemory<byte>[] parts = new ReadOnlyMemory<byte>[content.Length + 1];
        parts[0] = description;
        content.CopyTo(parts.AsSpan(1));
        return Box(Jumbf.Superbox, parts);
    }

    /// <summary>Writes a box that holds CBOR (<c>cbor</c>).</summary>
    internal static byte[] CborBox(ReadOnlyMemory<byte> cbor) => Box(Jumbf.Cbor, cbor);

    /// <summary>Writes an assertion superbox with a CBOR content box.</summary>
    internal static byte[] CborAssertion(string label, ReadOnlyMemory<byte> cbor) =>
        Super(Jumbf.TypeOf("cbor"), label, CborBox(cbor));

    /// <summary>Writes an assertion superbox with a JSON content box.</summary>
    internal static byte[] JsonAssertion(string label, ReadOnlyMemory<byte> json) =>
        Super(Jumbf.TypeOf("json"), label, Box(Jumbf.Json, json));

    /// <summary>
    /// Writes an embedded data assertion (16.6.6): an embedded file content type superbox, whose file description box names the
    /// IANA media type and whose binary data box holds the file.
    /// </summary>
    internal static byte[] EmbeddedAssertion(string label, string mediaType, ReadOnlyMemory<byte> data) =>
        Super(Jumbf.TypeOf("bfdb"), label, Box(Jumbf.FileDescription, (byte[])[0, .. Encoding.UTF8.GetBytes(mediaType), 0]), Box(Jumbf.BinaryData, data));

    /// <summary>Returns the content of a superbox: everything after its header, which a hashed URI hashes (9.4.2.3).</summary>
    internal static ReadOnlyMemory<byte> Content(byte[] box) => box.AsMemory(8);
}

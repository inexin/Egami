namespace Egami.ContentCredentials;

/// <summary>Writes the COSE_Sign1_Tagged structure of a claim signature (RFC 9052, 4.2; C2PA 12.3).</summary>
internal static class CoseWriter
{
    private const int PadKeySize = 4; // the text "pad"

    /// <summary>Returns the protected headers: the algorithm, the certificate chain (C2PA 12.3.2), and the claimed time of signing when there is one.</summary>
    internal static byte[] Protected(int algorithm, IReadOnlyList<ReadOnlyMemory<byte>> chain, long? issuedAt)
    {
        CborMap map = new();
        map.Add(1, algorithm);
        map.Add(33, chain.Count == 1 ? chain[0] : chain.ToArray());
        if (issuedAt is long time)
        {
            map.Add("iat", time);
        }

        return CborWriter.Encode(map);
    }

    /// <summary>Returns the bytes that are signed (RFC 9052, 4.4): the context, the protected headers, no external data and the payload.</summary>
    internal static byte[] ToBeSigned(ReadOnlySpan<byte> protectedHeaders, ReadOnlySpan<byte> payload, string context = "Signature1")
    {
        CborWriter writer = new();
        writer.WriteArrayHeader(4);
        writer.WriteText(context);
        writer.WriteBytes(protectedHeaders);
        writer.WriteBytes([]);
        writer.WriteBytes(payload);
        return writer.ToArray();
    }

    /// <summary>
    /// The size of a COSE_Sign1_Tagged without padding: the tag and array head, the three byte strings and the header map and
    /// payload, the map holding the <paramref name="entriesLength"/> bytes of its entries (see <see cref="Entry"/>).
    /// </summary>
    internal static int UnpaddedSize(int protectedLength, int signatureLength, int entriesLength = 0) =>
        2 + CborWriter.BytesSize(protectedLength) + 1 + entriesLength + 1 + CborWriter.BytesSize(signatureLength);

    /// <summary>Returns one entry of the unprotected header map: its label and value, encoded.</summary>
    internal static byte[] Entry(string label, object value)
    {
        CborMap map = new();
        map.Add(label, value);
        return CborWriter.Encode(map)[1..];
    }

    /// <summary>Returns how many extra bytes the unpadded structure can be grown by with the unprotected <c>pad</c> (11.7.2), at least <paramref name="wanted"/>.</summary>
    internal static int Extra(int wanted)
    {
        int extra = Math.Max(0, wanted);
        while (extra != 0 && PadLength(extra) < 0)
        {
            extra++;
        }

        return extra;
    }

    /// <summary>Returns the length of the <c>pad</c> that grows the structure by exactly <paramref name="extra"/> bytes, or -1 when none does.</summary>
    internal static int PadLength(int extra) => extra == 0 ? 0 : Fill(extra - PadKeySize);

    /// <summary>Returns the length of a byte string that takes up exactly <paramref name="size"/> bytes with its head, or -1 when none does.</summary>
    internal static int Fill(int size)
    {
        foreach (int head in (ReadOnlySpan<int>)[1, 2, 3, 5])
        {
            int length = size - head;
            if (length >= 0 && CborWriter.BytesSize(length) == size)
            {
                return length;
            }
        }

        return -1;
    }

    /// <summary>
    /// Writes the structure with the unprotected header entries <paramref name="entries"/> (<paramref name="entryCount"/> of
    /// them, each from <see cref="Entry"/>), grown by <paramref name="extra"/> bytes with the unprotected header <c>pad</c> (see
    /// <see cref="Extra"/>).
    /// </summary>
    internal static byte[] Sign1(
        ReadOnlySpan<byte> protectedHeaders, ReadOnlySpan<byte> entries, int entryCount, int extra, ReadOnlySpan<byte> signature)
    {
        CborWriter writer = new();
        writer.WriteTag(18);
        writer.WriteArrayHeader(4);
        writer.WriteBytes(protectedHeaders);
        writer.WriteMapHeader(entryCount + (extra == 0 ? 0 : 1));
        writer.WriteRaw(entries);
        if (extra != 0)
        {
            writer.WriteText("pad");
            writer.WriteBytes(new byte[PadLength(extra)]);
        }

        writer.WriteNull();
        writer.WriteBytes(signature);
        return writer.ToArray();
    }
}

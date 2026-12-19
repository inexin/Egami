using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Egami.ContentCredentials;

/// <summary>Why a claim signature cannot be checked: the specification's status code and a sentence.</summary>
internal readonly record struct Rejection(string Code, string Explanation);

/// <summary>A signature algorithm C2PA allows (12.3.1), by its COSE number.</summary>
internal sealed record CoseAlgorithm(int Number, string Name)
{
    private static readonly CoseAlgorithm[] Allowed =
    [
        new(-7, "ES256"), new(-35, "ES384"), new(-36, "ES512"), new(-9, "ESP256"), new(-51, "ESP384"), new(-52, "ESP512"),
        new(-37, "PS256"), new(-38, "PS384"), new(-39, "PS512"), new(-8, "EdDSA"),
        new(-48, "ML-DSA-44"), new(-49, "ML-DSA-65"), new(-50, "ML-DSA-87"),
    ];

    internal static CoseAlgorithm? Find(long number) => System.Array.Find(Allowed, a => a.Number == number);

    /// <summary>Verifies with the key of a certificate. A key that is not right for the algorithm verifies nothing.</summary>
    internal bool Verify(Certificate signer, ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature) => Number switch
    {
        -7 or -9 => Ecdsa(signer, "1.2.840.10045.3.1.7", HashAlgorithmName.SHA256, data, signature),
        -35 or -51 => Ecdsa(signer, "1.3.132.0.34", HashAlgorithmName.SHA384, data, signature),
        -36 or -52 => Ecdsa(signer, "1.3.132.0.35", HashAlgorithmName.SHA512, data, signature),
        -37 => SignatureAlgorithms.VerifyRsa(signer, HashAlgorithmName.SHA256, RSASignaturePadding.Pss, data, signature),
        -38 => SignatureAlgorithms.VerifyRsa(signer, HashAlgorithmName.SHA384, RSASignaturePadding.Pss, data, signature),
        -39 => SignatureAlgorithms.VerifyRsa(signer, HashAlgorithmName.SHA512, RSASignaturePadding.Pss, data, signature),
        -8 => SignatureAlgorithms.VerifyEd25519(signer, data, signature),
        -48 => SignatureAlgorithms.VerifyMlDsa(signer, SignatureAlgorithms.MlDsa44, data, signature),
        -49 => SignatureAlgorithms.VerifyMlDsa(signer, SignatureAlgorithms.MlDsa65, data, signature),
        _ => SignatureAlgorithms.VerifyMlDsa(signer, SignatureAlgorithms.MlDsa87, data, signature),
    };

    private static bool Ecdsa(
        Certificate signer, string curve, HashAlgorithmName hash, ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature) =>
        SignatureAlgorithms.NamedCurve(signer) == curve
        && SignatureAlgorithms.VerifyEcdsa(signer, hash, data, signature, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
}

/// <summary>A COSE_Sign1_Tagged structure (RFC 9052, 4.2) with a detached payload, as C2PA signs claims (12.3).</summary>
internal sealed class CoseSignature
{
    private const int CoseSign1Tag = 18;
    private const int MaxCertificates = 16;

    private CoseSignature()
    {
    }

    internal ReadOnlyMemory<byte> Protected { get; private init; }

    internal CborItem ProtectedHeaders { get; private init; } = null!;

    internal CborItem UnprotectedHeaders { get; private init; } = null!;

    /// <summary>Gets the signature field as it is encoded, head included: what a v2 time stamp stamps.</summary>
    internal ReadOnlyMemory<byte> EncodedSignature { get; private init; }

    internal ReadOnlyMemory<byte> Signature { get; private init; }

    /// <summary>Returns the structure, or <see langword="null"/> with the reason it cannot be validated.</summary>
    internal static CoseSignature? TryRead(ReadOnlyMemory<byte> data, out Rejection rejection)
    {
        rejection = new Rejection("claimSignature.mismatch", "The claim signature is not a COSE_Sign1_Tagged structure.");
        CborItem? tagged = CborItem.TryRead(data);
        if (tagged is not { Major: CborItem.Tag, Argument: CoseSign1Tag }
            || tagged.Items[0] is not { Major: CborItem.Array, Items: [var guarded, var open, var payload, var signature] }
            || guarded.Major != CborItem.Bytes || open.Major != CborItem.Map || signature.Major != CborItem.Bytes)
        {
            return null;
        }

        // Detached content is nil, never an empty string (12.3.2).
        if (payload is not { Major: CborItem.Simple, Argument: CborItem.Null })
        {
            rejection = rejection with { Explanation = "The claim signature's payload is not nil." };
            return null;
        }

        CborItem? headers = guarded.Content.IsEmpty ? null : CborItem.TryRead(guarded.Content);
        if (headers is not { Major: CborItem.Map } || !headers.HasUniqueLabels() || !open.HasUniqueLabels())
        {
            rejection = rejection with { Explanation = "The claim signature's headers are not maps with unique labels." };
            return null;
        }

        CoseSignature result = new()
        {
            Protected = guarded.Content,
            ProtectedHeaders = headers,
            UnprotectedHeaders = open,
            Signature = signature.Content,
            EncodedSignature = signature.Encoded,
        };
        return result.AllowsCriticalHeaders(out rejection) ? result : null;
    }

    // crit (label 2): every header it names must be understood (RFC 9052, 3.1).
    private bool AllowsCriticalHeaders(out Rejection rejection)
    {
        rejection = new Rejection("claimSignature.mismatch", "The claim signature marks a header critical that is not supported.");
        if (UnprotectedHeaders[2] is not null)
        {
            return false;
        }

        CborItem? critical = ProtectedHeaders[2];
        return critical is null
            || (critical is { Major: CborItem.Array, Items.Count: > 0 }
                && critical.Items.All(label => label.Integer is 1 or 33 || label.String is "x5chain" or "iat"));
    }

    /// <summary>Gets the algorithm of the protected header, or <see langword="null"/> when it is absent or not allowed.</summary>
    internal CoseAlgorithm? Algorithm => ProtectedHeaders[1]?.Integer is long number ? CoseAlgorithm.Find(number) : null;

    /// <summary>Gets a header from either bucket.</summary>
    internal CborItem? Header(string label) => ProtectedHeaders[label] ?? UnprotectedHeaders[label];

    /// <summary>Gets the claimed time of signing (12.3.4), or <see langword="null"/>.</summary>
    internal DateTimeOffset? ClaimedSigningTime
    {
        get
        {
            CborItem? item = ProtectedHeaders["iat"];
            if (item is { Major: CborItem.Tag, Argument: 1 })
            {
                item = item.Items[0];
            }

            double? seconds = item?.Integer;
            if (item is { Major: CborItem.Simple } && item.Encoded.Span[0] == 0xFB)
            {
                seconds = BinaryPrimitives.ReadDoubleBigEndian(item.Encoded.Span[1..]);
            }

            // The years DateTimeOffset holds.
            return seconds is >= -62e9 and <= 253e9 ? DateTimeOffset.UnixEpoch.AddSeconds(seconds.Value) : null;
        }
    }

    /// <summary>
    /// Returns the certificates of x5chain, the signer's first. Exactly one credential may be there (13.2), under label 33
    /// or "x5chain" in either bucket (13.5); when both labels are there, 33 counts.
    /// </summary>
    internal List<ReadOnlyMemory<byte>>? Chain(out Rejection rejection)
    {
        rejection = new Rejection("signingCredential.invalid", "The claim signature has no x5chain.");
        CborItem? numbered = ProtectedHeaders[33];
        CborItem? named = ProtectedHeaders["x5chain"];
        if ((numbered is not null && UnprotectedHeaders[33] is not null) || (named is not null && UnprotectedHeaders["x5chain"] is not null))
        {
            rejection = rejection with { Explanation = "The claim signature has x5chain in both header buckets." };
            return null;
        }

        CborItem? value = numbered ?? UnprotectedHeaders[33] ?? named ?? UnprotectedHeaders["x5chain"];
        if (value is null)
        {
            return null;
        }

        rejection = rejection with { Explanation = "x5chain is not a byte string or an array of up to 16 byte strings." };
        if (value.Major == CborItem.Bytes)
        {
            return [value.Content];
        }

        return value.Major == CborItem.Array && value.Items.Count is > 0 and <= MaxCertificates
            && value.Items.All(i => i.Major == CborItem.Bytes)
            ? [.. value.Items.Select(i => i.Content)]
            : null;
    }

    /// <summary>
    /// Returns the ToBeSigned value of RFC 9052, 4.4: Sig_structure with the context, the protected headers, no external
    /// data and the payload.
    /// </summary>
    internal byte[] ToBeSigned(string context, ReadOnlySpan<byte> payload)
    {
        ArrayBufferWriter<byte> writer = new(payload.Length + Protected.Length + 40);
        writer.Write([(byte)0x84]);
        WriteString(writer, 0x60, System.Text.Encoding.ASCII.GetBytes(context));
        WriteString(writer, 0x40, Protected.Span);
        WriteString(writer, 0x40, []);
        WriteString(writer, 0x40, payload);
        return writer.WrittenSpan.ToArray();
    }

    private static void WriteString(ArrayBufferWriter<byte> writer, int major, ReadOnlySpan<byte> content)
    {
        Span<byte> head = stackalloc byte[5];
        int length = 1;
        if (content.Length < 24)
        {
            head[0] = (byte)(major | content.Length);
        }
        else if (content.Length <= byte.MaxValue)
        {
            head[0] = (byte)(major | 24);
            head[1] = (byte)content.Length;
            length = 2;
        }
        else if (content.Length <= ushort.MaxValue)
        {
            head[0] = (byte)(major | 25);
            BinaryPrimitives.WriteUInt16BigEndian(head[1..], (ushort)content.Length);
            length = 3;
        }
        else
        {
            head[0] = (byte)(major | 26);
            BinaryPrimitives.WriteUInt32BigEndian(head[1..], (uint)content.Length);
            length = 5;
        }

        writer.Write(head[..length]);
        writer.Write(content);
    }
}

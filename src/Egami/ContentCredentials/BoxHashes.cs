using System.Security.Cryptography;

namespace Egami.ContentCredentials;

/// <summary>
/// The hashes of boxes of a store (C2PA 9.4.2.3), each box hashed once for each algorithm however many references name it.
/// </summary>
internal sealed class BoxHashes
{
    private readonly Dictionary<(ReadOnlyMemory<byte> Box, HashAlgorithmName Algorithm), byte[]> _hashes = [];

    internal bool Matches(HashAlgorithmName algorithm, ReadOnlyMemory<byte> box, ReadOnlyMemory<byte> expected)
    {
        if (!_hashes.TryGetValue((box, algorithm), out byte[]? hash))
        {
            _hashes[(box, algorithm)] = hash = CryptographicOperations.HashData(algorithm, box.Span);
        }

        return hash.AsSpan().SequenceEqual(expected.Span);
    }
}

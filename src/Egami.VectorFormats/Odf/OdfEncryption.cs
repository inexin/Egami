using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

using static Egami.VectorFormats.Odf.OdfNames;

namespace Egami.VectorFormats.Odf;

/// <summary>
/// Reads OpenDocument encryption (ODF 1.3 Part 2, 3.4 and 4.4 to 4.7): each encrypted file is deflated, then encrypted with a
/// key derived from the password and its own salt; the manifest says how. Blowfish in CFB mode with PBKDF2 (old files), AES in
/// CBC mode with PBKDF2 (ODF 1.2 and later), and AES in GCM mode with Argon2id over the whole package in one
/// <c>encrypted-package</c> file (LibreOffice's extension, from 24.2). Moved from Egap's ODF reader (same maintainer, MIT).
/// </summary>
internal static class OdfEncryption
{
    /// <summary>The file LibreOffice's whole-package encryption holds the real package in.</summary>
    public const string EncryptedPackage = "encrypted-package";

    /// <summary>The most PBKDF2 iterations one file may ask for; more is refused rather than spun for minutes.</summary>
    public const int MaxIterations = 10_000_000;

    /// <summary>The most PBKDF2 iterations all of a package's files may ask for together.</summary>
    public const long MaxTotalIterations = 20_000_000;

    /// <summary>The most memory Argon2id may ask for: 256 MiB (LibreOffice asks for 64 MiB).</summary>
    public const int MaxArgon2MemoryKib = 256 * 1024;

    /// <summary>The most Argon2id work, memory times passes: 1 GiB passed over once (LibreOffice asks for 64 MiB three times).</summary>
    public const long MaxArgon2Work = 1024 * 1024;

    /// <summary>The most Argon2id work all of a package's files may ask for together.</summary>
    public const long MaxTotalArgon2Work = 8 * MaxArgon2Work;

    /// <summary>The smallest key Argon2id derives (RFC 9106, 3.1).</summary>
    private const int MinArgon2KeySize = 4;

    private const string Blowfish = "Blowfish CFB";
    private const string BlowfishUrn = "urn:oasis:names:tc:opendocument:xmlns:manifest:1.0#blowfish";
    private const string Aes128Cbc = "http://www.w3.org/2001/04/xmlenc#aes128-cbc";
    private const string Aes192Cbc = "http://www.w3.org/2001/04/xmlenc#aes192-cbc";
    private const string Aes256Cbc = "http://www.w3.org/2001/04/xmlenc#aes256-cbc";
    private const string Aes128Gcm = "http://www.w3.org/2009/xmlenc11#aes128-gcm";
    private const string Aes192Gcm = "http://www.w3.org/2009/xmlenc11#aes192-gcm";
    private const string Aes256Gcm = "http://www.w3.org/2009/xmlenc11#aes256-gcm";
    private const string Sha256Dsig = "http://www.w3.org/2000/09/xmldsig#sha256";
    private const string Sha256Enc = "http://www.w3.org/2001/04/xmlenc#sha256";
    private const string Sha256Checksum = "urn:oasis:names:tc:opendocument:xmlns:manifest:1.0#sha256-1k";
    private const string Pbkdf2Urn = "urn:oasis:names:tc:opendocument:xmlns:manifest:1.0#pbkdf2";
    private const string Argon2idName = "urn:org:documentfoundation:names:experimental:office:manifest:argon2id";

    /// <summary>Returns whether any file of the manifest is encrypted.</summary>
    public static bool IsEncrypted(XElement manifest) =>
        manifest.Elements(ManifestNs + "file-entry").Any(e => e.Element(ManifestNs + "encryption-data") is not null);

    /// <summary>
    /// Decrypts every encrypted file of <paramref name="files"/> in place with <paramref name="password"/>. A whole-package
    /// encryption leaves the inner package's bytes as the only file, named <see cref="EncryptedPackage"/>.
    /// </summary>
    /// <exception cref="VectorPasswordException">No password was given, or it is not the right one.</exception>
    /// <exception cref="CorruptDataException">The encryption is one this package does not read, or the file is damaged.</exception>
    /// <exception cref="LimitExceededException">The key derivation or a file is past a limit.</exception>
    public static void Decrypt(Dictionary<string, byte[]> files, XElement manifest, string? password, long limit)
    {
        List<Encrypted> entries = [];
        HashSet<string> names = new(StringComparer.Ordinal);
        foreach (XElement entry in manifest.Elements(ManifestNs + "file-entry"))
        {
            if (entry.Element(ManifestNs + "encryption-data") is not { } data || entry.Attr(ManifestNs, "full-path") is not { } path)
            {
                continue;
            }

            string name = OdfPackage.NormalizePath(path);
            // A file is decrypted once: the manifest's first entry for it counts.
            if (files.TryGetValue(name, out byte[]? bytes) && names.Add(name))
            {
                entries.Add(Encrypted.Read(name, bytes, data, entry.Attr(ManifestNs, "size"), limit));
            }
        }

        if (entries.Count == 0)
        {
            return;
        }

        long total = entries.Sum(e => e.UsesPbkdf2 ? (long)e.Iterations : 0);
        if (total > MaxTotalIterations)
        {
            throw new LimitExceededException("MaxIterations", MaxTotalIterations, total);
        }

        long work = entries.Sum(e => e.Argon2Work);
        if (work > MaxTotalArgon2Work)
        {
            throw new LimitExceededException("MaxArgon2Work", MaxTotalArgon2Work, work);
        }

        if (password is null)
        {
            throw new VectorPasswordException("The drawing is encrypted: give its password in the load options.", wrongPassword: false);
        }

        // The password is checked on the smallest file: its checksum, or for GCM its tag, says whether the key is right.
        Encrypted probe = entries.MinBy(e => e.Data.Length)!;
        // The limit is on what all the files hold together: those stored as they are, and each plain text as it comes out.
        long held = files.Values.Sum(f => (long)f.Length) - entries.Sum(e => (long)e.Data.Length);
        if (!probe.TryDecrypt(password, limit - held, out byte[]? probed))
        {
            throw new VectorPasswordException("The password is wrong: the drawing is encrypted with another one.", wrongPassword: true);
        }

        files[probe.Name] = probed!;
        held += probed!.Length;
        foreach (Encrypted entry in entries)
        {
            if (entry == probe)
            {
                continue;
            }

            if (!entry.TryDecrypt(password, limit - held, out byte[]? plain))
            {
                // Files of one package share the password; one that does not decrypt with it is damaged.
                throw OdfPackage.Corrupt($"the encrypted file {entry.Name} does not decrypt with the drawing's password.");
            }

            files[entry.Name] = plain!;
            held += plain!.Length;
        }
    }

    /// <summary>One encrypted file and how to decrypt it.</summary>
    [SuppressMessage("Security", "CA5350", Justification = "ODF's legacy encryption, which old files use, is defined with SHA-1 start keys and checksums; this reads them, it never writes them.")]
    private sealed class Encrypted
    {
        private string _algorithm = "";
        private byte[] _iv = [];
        private string _startKeyName = "SHA1";
        private string _derivation = "";
        private byte[] _salt = [];
        private int _keySize;
        private int _argon2Memory;
        private int _argon2Lanes;
        private string? _checksumType;
        private byte[]? _checksum;
        private int _size;
        private long _limit;

        public string Name { get; private set; } = "";

        public byte[] Data { get; private set; } = [];

        public int Iterations { get; private set; }

        public bool UsesPbkdf2 => _derivation != Argon2idName;

        /// <summary>Gets the Argon2id work the file asks for, memory in KiB times passes; 0 for PBKDF2.</summary>
        public long Argon2Work => UsesPbkdf2 ? 0 : (long)_argon2Memory * Iterations;

        private bool IsAes => _algorithm is Aes128Cbc or Aes192Cbc or Aes256Cbc or Aes128Gcm or Aes192Gcm or Aes256Gcm;

        private bool IsGcm => _algorithm is Aes128Gcm or Aes192Gcm or Aes256Gcm;

        private int AesKeySize => _algorithm switch
        {
            Aes128Cbc or Aes128Gcm => 16,
            Aes192Cbc or Aes192Gcm => 24,
            _ => 32,
        };

        public static Encrypted Read(string name, byte[] data, XElement encryption, string? size, long limit)
        {
            XElement algorithm = encryption.Element(ManifestNs + "algorithm") ?? throw OdfPackage.Corrupt($"the encrypted file {name} names no algorithm.");
            XElement derivation = encryption.Element(ManifestNs + "key-derivation") ?? throw OdfPackage.Corrupt($"the encrypted file {name} names no key derivation.");
            XElement? start = encryption.Element(ManifestNs + "start-key-generation");
            Encrypted entry = new()
            {
                Name = name,
                Data = data,
                _limit = limit,
                _algorithm = algorithm.Attr(ManifestNs, "algorithm-name") ?? "",
                _iv = Base64(algorithm.Attr(ManifestNs, "initialisation-vector")),
                _startKeyName = start?.Attr(ManifestNs, "start-key-generation-name") ?? "SHA1",
                _derivation = derivation.Attr(ManifestNs, "key-derivation-name") ?? "",
                _salt = Base64(derivation.Attr(ManifestNs, "salt")),
                Iterations = OdfUnits.Int(derivation.Attr(ManifestNs, "iteration-count")) ?? OdfUnits.Int(derivation.Attr(LoExtNs, "argon2-iterations")) ?? 0,
                _argon2Memory = OdfUnits.Int(derivation.Attr(LoExtNs, "argon2-memory")) ?? 0,
                _argon2Lanes = OdfUnits.Int(derivation.Attr(LoExtNs, "argon2-lanes")) ?? 0,
                _checksumType = encryption.Attr(ManifestNs, "checksum-type"),
                _checksum = encryption.Attr(ManifestNs, "checksum") is { } sum ? Base64(sum) : null,
                _size = OdfUnits.Int(size) ?? -1,
            };
            entry._keySize = OdfUnits.Int(derivation.Attr(ManifestNs, "key-size")) ?? (entry.IsAes ? entry.AesKeySize : 16);
            entry.Check(name);
            return entry;
        }

        /// <summary>Decrypts and inflates the file; false when the key from <paramref name="password"/> is not its key.</summary>
        public bool TryDecrypt(string password, long room, out byte[]? plain)
        {
            plain = null;
            byte[] key = Key(password);
            byte[] compressed;
            if (_algorithm is Blowfish or BlowfishUrn)
            {
                if (_iv.Length != 8)
                {
                    throw OdfPackage.Corrupt($"the encrypted file {Name} has an initialisation vector that is not 8 bytes.");
                }

                // OpenOffice.org and LibreOffice feed back 64 bits; ODF names 8, which the checksum tells apart.
                Blowfish cipher = new(key);
                compressed = (byte[])Data.Clone();
                cipher.DecryptCfb64(_iv, compressed);
                if (_checksum is not null && !ChecksumMatches(compressed))
                {
                    compressed = (byte[])Data.Clone();
                    cipher.DecryptCfb8(_iv, compressed);
                }
            }
            else if (IsGcm)
            {
                // XML Encryption 1.1 (5.2.4): the 12-byte nonce, the cipher text, then the 16-byte tag.
                if (Data.Length < 28)
                {
                    throw OdfPackage.Corrupt($"the encrypted file {Name} is shorter than its nonce and tag.");
                }

                compressed = new byte[Data.Length - 28];
                try
                {
                    using AesGcm gcm = new(key, 16);
                    gcm.Decrypt(Data.AsSpan(0, 12), Data.AsSpan(12, compressed.Length), Data.AsSpan(Data.Length - 16), compressed);
                }
                catch (AuthenticationTagMismatchException)
                {
                    return false;
                }
            }
            else
            {
                if (Data.Length % 16 != 0 || _iv.Length != 16)
                {
                    throw OdfPackage.Corrupt($"the encrypted file {Name} is not a whole number of AES blocks.");
                }

                using Aes aes = Aes.Create();
                aes.Key = key;
                byte[] padded = aes.DecryptCbc(Data, _iv, PaddingMode.None);

                // XML Encryption's padding: the last byte counts the bytes added, 1 to 16 (xmlenc-core 5.2).
                int pad = padded.Length > 0 ? padded[^1] : 0;
                if (pad is < 1 or > 16 || pad > padded.Length)
                {
                    return _checksum is null ? throw OdfPackage.Corrupt($"the encrypted file {Name} has wrong padding.") : false;
                }

                compressed = padded[..^pad];
            }

            if (_checksum is not null && !ChecksumMatches(compressed))
            {
                return false;
            }

            plain = Inflate(compressed, room);
            if (plain is null)
            {
                // Without a checksum (GCM's tag already said the key is right) a file that does not inflate is damaged.
                return _checksum is null && !IsGcm ? false : throw OdfPackage.Corrupt($"the encrypted file {Name} does not inflate.");
            }

            return true;
        }

        private bool ChecksumMatches(ReadOnlySpan<byte> compressed)
        {
            ReadOnlySpan<byte> head = compressed[..Math.Min(1024, compressed.Length)];
            byte[] sum = _checksumType switch
            {
                Sha256Checksum or "SHA256/1K" => SHA256.HashData(head),
                _ => SHA1.HashData(head),
            };
            return sum.AsSpan().SequenceEqual(_checksum);
        }

        private byte[] Key(string password)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(password);
            byte[] startKey = _startKeyName switch
            {
                Sha256Dsig or Sha256Enc or "SHA256" => SHA256.HashData(bytes),
                _ => SHA1.HashData(bytes),
            };
            if (_derivation == Argon2idName)
            {
                return Argon2id.Hash(startKey, _salt, Iterations, _argon2Memory, _argon2Lanes, _keySize);
            }

            return Rfc2898DeriveBytes.Pbkdf2(startKey, _salt, Iterations, HashAlgorithmName.SHA1, _keySize);
        }

        private byte[]? Inflate(byte[] compressed, long room)
        {
            long limit = _size >= 0 ? Math.Min(_size, room) : room;
            try
            {
                using DeflateStream inflate = new(new MemoryStream(compressed, writable: false), CompressionMode.Decompress);
                using MemoryStream output = new();
                byte[] buffer = new byte[81920];
                int read;
                while ((read = inflate.Read(buffer)) > 0)
                {
                    if (output.Length + read > limit)
                    {
                        if (_size >= 0 && limit == _size)
                        {
                            return null;
                        }

                        throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), _limit, _limit - room + output.Length + read);
                    }

                    output.Write(buffer, 0, read);
                }

                return _size >= 0 && output.Length != _size ? null : output.ToArray();
            }
            catch (InvalidDataException)
            {
                return null;
            }
        }

        private void Check(string name)
        {
            if (_algorithm is not (Blowfish or BlowfishUrn) && !IsAes)
            {
                throw OdfPackage.Corrupt($"the encrypted file {name} uses {_algorithm}, an encryption this package does not read.");
            }

            if (_derivation is not ("PBKDF2" or Pbkdf2Urn or Argon2idName))
            {
                throw OdfPackage.Corrupt($"the encrypted file {name} derives its key with {_derivation}, which this package does not read.");
            }

            if (_size > _limit)
            {
                throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), _limit, _size);
            }

            if (_keySize is < 1 or > 64 || (IsAes && _keySize != AesKeySize) || (!IsAes && _keySize > 56))
            {
                throw OdfPackage.Corrupt($"the encrypted file {name} asks for a key of {_keySize} bytes, which its algorithm does not take.");
            }

            if (_derivation == Argon2idName)
            {
                if (_keySize < MinArgon2KeySize)
                {
                    throw OdfPackage.Corrupt($"the encrypted file {name} asks for a key of {_keySize} bytes, which Argon2id does not derive.");
                }

                if (Iterations < 1 || _argon2Lanes is < 1 or > 64 || _argon2Memory < 8 * _argon2Lanes)
                {
                    throw OdfPackage.Corrupt($"the encrypted file {name} asks for Argon2id with {Iterations} passes over {_argon2Memory} KiB in {_argon2Lanes} lanes, which is not a valid hash.");
                }

                if (_argon2Memory > MaxArgon2MemoryKib || (long)_argon2Memory * Iterations > MaxArgon2Work)
                {
                    throw new LimitExceededException("MaxArgon2Work", MaxArgon2Work, (long)_argon2Memory * Iterations);
                }
            }
            else if (Iterations is < 1 or > MaxIterations)
            {
                throw new LimitExceededException("MaxIterations", MaxIterations, Iterations);
            }
        }

        private static byte[] Base64(string? value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return [];
            }

            byte[] buffer = new byte[value.Length];
            return Convert.TryFromBase64String(value, buffer, out int written) ? buffer[..written] : [];
        }
    }
}

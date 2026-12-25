using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

using Egami.Cli.Host;
using Egami.ContentCredentials;

namespace Egami.Cli.Commands;

/// <summary>
/// A signing certificate and its key, loaded from files with .NET's own certificate types, ready to sign Content Credentials
/// (C2PA, 13.5): the signer's certificate and the certificate authorities between it and the trust anchor, in that order.
/// </summary>
internal sealed class SigningIdentity : IDisposable
{
    private readonly IDisposable _key;

    private SigningIdentity(IDisposable key, C2paSigner signer, string subject, string issuer, DateTimeOffset notBefore, DateTimeOffset notAfter, int chainLength, bool droppedRoot)
    {
        _key = key;
        Signer = signer;
        Subject = subject;
        Issuer = issuer;
        NotBefore = notBefore;
        NotAfter = notAfter;
        ChainLength = chainLength;
        DroppedRoot = droppedRoot;
    }

    /// <summary>Disposes the private key; the signer signs nothing afterwards.</summary>
    public void Dispose() => _key.Dispose();

    /// <summary>Gets the signer.</summary>
    public C2paSigner Signer { get; }

    /// <summary>Gets the signer certificate's subject.</summary>
    public string Subject { get; }

    /// <summary>Gets the signer certificate's issuer.</summary>
    public string Issuer { get; }

    /// <summary>Gets when the signer certificate starts to be valid.</summary>
    public DateTimeOffset NotBefore { get; }

    /// <summary>Gets when the signer certificate stops being valid.</summary>
    public DateTimeOffset NotAfter { get; }

    /// <summary>Gets how many certificates the signature carries.</summary>
    public int ChainLength { get; }

    /// <summary>Gets a value indicating whether a self-signed root was left out of the chain, as C2PA 13.5 asks.</summary>
    public bool DroppedRoot { get; }

    /// <summary>
    /// Loads the identity from a PEM file (the certificates, the signer's first or in any order, and the key unless
    /// <paramref name="keyFile"/> names it) or a PKCS #12 file (.pfx, .p12).
    /// </summary>
    /// <param name="certFile">The certificate file.</param>
    /// <param name="keyFile">The PEM key file, or <see langword="null"/> when the key is in <paramref name="certFile"/>.</param>
    /// <param name="password">The password, or <see langword="null"/> for none.</param>
    /// <param name="askPassword">Asks for the password when the files need one and none was given, or returns <see langword="null"/>.</param>
    /// <exception cref="UsageException">The files cannot be used, and why.</exception>
    public static SigningIdentity Load(string certFile, string? keyFile, string? password, Func<string, string?> askPassword, string passwordOption = "--password-env")
    {
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(certFile);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new UsageException($"--cert {certFile}: {error.Message}");
        }

        bool pem = IsPem(bytes);
        (X509Certificate2 leaf, List<X509Certificate2> others) = pem
            ? LoadPem(certFile, bytes, keyFile, password, askPassword, passwordOption)
            : LoadPkcs12(certFile, bytes, keyFile, password, askPassword, passwordOption);
        try
        {
            return Build(leaf, others);
        }
        finally
        {
            leaf.Dispose();
            foreach (X509Certificate2 other in others)
            {
                other.Dispose();
            }
        }
    }

    private static bool IsPem(byte[] bytes)
    {
        ReadOnlySpan<byte> head = bytes.AsSpan(0, Math.Min(bytes.Length, 4096));
        return head.IndexOf("-----BEGIN "u8) >= 0;
    }

    private static (X509Certificate2 Leaf, List<X509Certificate2> Others) LoadPem(
        string certFile, byte[] bytes, string? keyFile, string? password, Func<string, string?> askPassword, string passwordOption)
    {
        string text = System.Text.Encoding.UTF8.GetString(bytes);
        string keyText = text;
        if (keyFile is not null)
        {
            try
            {
                keyText = File.ReadAllText(keyFile);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                throw new UsageException($"--key {keyFile}: {error.Message}");
            }
        }

        List<string> blocks = CertificateBlocks(text);
        if (blocks.Count == 0)
        {
            throw new UsageException($"--cert {certFile}: the file holds no certificate (no BEGIN CERTIFICATE block).");
        }

        // The key's own block: a file that holds the certificates too has them before it.
        string? keyBlock = PrivateKeyBlock(keyText, out bool encrypted);
        if (keyBlock is null)
        {
            throw new UsageException(keyFile is null
                ? $"--cert {certFile}: the file holds no private key. Give it with --key, or use a .pfx file."
                : $"--key {keyFile}: the file holds no private key (no BEGIN PRIVATE KEY, RSA PRIVATE KEY or EC PRIVATE KEY block).");
        }

        string? secret = password;
        if (encrypted && secret is null)
        {
            secret = askPassword($"Password for {keyFile ?? certFile}");
            if (secret is null)
            {
                throw new UsageException($"The key in {keyFile ?? certFile} is encrypted: name an environment variable that holds its password with {passwordOption}.");
            }
        }

        X509Certificate2? leaf = null;
        List<X509Certificate2> rest = [];
        foreach (string block in blocks)
        {
            X509Certificate2 candidate;
            try
            {
                candidate = X509Certificate2.CreateFromPem(block);
            }
            catch (CryptographicException error)
            {
                throw new UsageException($"--cert {certFile}: a certificate cannot be read: {error.Message}");
            }

            if (leaf is null)
            {
                X509Certificate2? matched = TryPair(block, keyBlock, encrypted ? secret : null, encrypted, certFile, keyFile);
                if (matched is not null)
                {
                    candidate.Dispose();
                    leaf = matched;
                    continue;
                }
            }

            rest.Add(candidate);
        }

        if (leaf is null)
        {
            foreach (X509Certificate2 certificate in rest)
            {
                certificate.Dispose();
            }

            throw new UsageException(keyFile is null
                ? $"--cert {certFile}: no certificate in the file matches the private key in it."
                : $"--key {keyFile} is not the key of any certificate in {certFile}.");
        }

        return (leaf, rest);
    }

    private static string? PrivateKeyBlock(string text, out bool encrypted)
    {
        encrypted = false;
        ReadOnlySpan<char> rest = text;
        int offset = 0;
        while (PemEncoding.TryFind(rest, out PemFields fields))
        {
            ReadOnlySpan<char> label = rest[fields.Label];
            if (label.EndsWith("PRIVATE KEY", StringComparison.Ordinal))
            {
                encrypted = label.SequenceEqual("ENCRYPTED PRIVATE KEY");
                return text[(offset + fields.Location.Start.Value)..(offset + fields.Location.End.Value)];
            }

            offset += fields.Location.End.Value;
            rest = rest[fields.Location.End.Value..];
        }

        return null;
    }

    private static X509Certificate2? TryPair(string certificate, string key, string? password, bool encrypted, string certFile, string? keyFile)
    {
        try
        {
            return encrypted ? X509Certificate2.CreateFromEncryptedPem(certificate, key, password) : X509Certificate2.CreateFromPem(certificate, key);
        }
        catch (CryptographicException error) when (encrypted && IsWrongPassword(error))
        {
            throw new UsageException($"The password does not open the key in {keyFile ?? certFile}.");
        }
        catch (Exception error) when (error is CryptographicException or ArgumentException)
        {
            // Not this certificate's key, or a key .NET cannot read (a message from the first certificate would not help for a later one).
            return null;
        }
    }

    private static bool IsWrongPassword(CryptographicException error) =>
        error.Message.Contains("password", StringComparison.OrdinalIgnoreCase) || error.Message.Contains("decrypt", StringComparison.OrdinalIgnoreCase)
        || error.HResult is unchecked((int)0x80090005) or unchecked((int)0x8009000B);

    private static List<string> CertificateBlocks(string text)
    {
        List<string> blocks = [];
        const string Begin = "-----BEGIN CERTIFICATE-----";
        const string End = "-----END CERTIFICATE-----";
        int at = 0;
        while ((at = text.IndexOf(Begin, at, StringComparison.Ordinal)) >= 0)
        {
            int end = text.IndexOf(End, at, StringComparison.Ordinal);
            if (end < 0)
            {
                break;
            }

            end += End.Length;
            blocks.Add(text[at..end]);
            at = end;
        }

        return blocks;
    }

    private static (X509Certificate2 Leaf, List<X509Certificate2> Others) LoadPkcs12(
        string certFile, byte[] bytes, string? keyFile, string? password, Func<string, string?> askPassword, string passwordOption)
    {
        if (keyFile is not null)
        {
            throw new UsageException("--key goes with a PEM certificate file: a .pfx file holds its own key.");
        }

        X509Certificate2Collection? all = null;
        string? secret = password;

        // The key stays in memory only, except on macOS, which cannot do that and throws: its default puts the key in a temporary
        // keychain, a file under a random password that is deleted when the key is disposed.
        X509KeyStorageFlags storage = OperatingSystem.IsMacOS() ? X509KeyStorageFlags.DefaultKeySet : X509KeyStorageFlags.EphemeralKeySet;
        for (int attempt = 0; all is null; attempt++)
        {
            try
            {
                // An empty password is tried first, as a PFX made without one asks for none.
                all = X509CertificateLoader.LoadPkcs12Collection(bytes, secret ?? string.Empty, storage);
            }
            catch (CryptographicException error)
            {
                if (secret is null && attempt == 0)
                {
                    secret = askPassword($"Password for {certFile}");
                    if (secret is not null)
                    {
                        continue;
                    }

                    throw new UsageException($"{certFile} needs a password (or is not a PKCS #12 file): name an environment variable that holds it with {passwordOption}. {error.Message}");
                }

                throw new UsageException($"The password does not open {certFile}, or it is not a PKCS #12 file.");
            }
        }

        X509Certificate2? leaf = null;
        List<X509Certificate2> rest = [];
        foreach (X509Certificate2 certificate in all)
        {
            if (leaf is null && certificate.HasPrivateKey)
            {
                leaf = certificate;
            }
            else
            {
                rest.Add(certificate);
            }
        }

        if (leaf is null)
        {
            foreach (X509Certificate2 certificate in rest)
            {
                certificate.Dispose();
            }

            throw new UsageException($"--cert {certFile}: the file holds no private key.");
        }

        return (leaf, rest);
    }

    private static SigningIdentity Build(X509Certificate2 leaf, List<X509Certificate2> others)
    {
        // The chain runs from the signer's certificate to the one that issued the last: each certificate names the next as its issuer.
        List<X509Certificate2> chain = [leaf];
        List<X509Certificate2> remaining = [.. others];
        while (!IsSelfSigned(chain[^1]))
        {
            X509Certificate2? issuer = remaining.FirstOrDefault(c => Issues(c, chain[^1]));
            if (issuer is null)
            {
                break;
            }

            remaining.Remove(issuer);
            chain.Add(issuer);
        }

        if (remaining.Count > 0)
        {
            throw new UsageException(
                "The certificate file holds certificates that are not part of the signer's chain: "
                + string.Join("; ", remaining.Select(c => Safe(c.Subject))) + ". Remove them, or give the chain in order from the signer's certificate.");
        }

        bool droppedRoot = false;
        if (chain.Count > 1 && IsSelfSigned(chain[^1]))
        {
            // 13.5: the trust anchor's certificate should not be included.
            chain.RemoveAt(chain.Count - 1);
            droppedRoot = true;
        }

        List<ReadOnlyMemory<byte>> der = [.. chain.Select(c => (ReadOnlyMemory<byte>)c.RawData)];
        C2paSigner signer;
        IDisposable? key = null;
        try
        {
            if (leaf.GetECDsaPrivateKey() is { } ec)
            {
                key = ec;
                signer = C2paSigner.Create(ec, der);
            }
            else if (leaf.GetRSAPrivateKey() is { } rsa)
            {
                key = rsa;
                signer = C2paSigner.Create(rsa, der);
            }
#pragma warning disable SYSLIB5006 // .NET marks ML-DSA keys in certificates as experimental, as C2PA's own ML-DSA signatures are in Egami.
            else if (leaf.GetMLDsaPrivateKey() is { } mldsa)
            {
                key = mldsa;
                signer = C2paSigner.Create(mldsa, der);
            }
#pragma warning restore SYSLIB5006
            else
            {
                throw new UsageException("The key is not one Content Credentials sign with: ECDSA (P-256, P-384 or P-521), RSA of 2048 bits or more, or ML-DSA.");
            }
        }
        catch (Exception error) when (error is ArgumentException or CryptographicException or PlatformNotSupportedException)
        {
            key?.Dispose();
            throw new UsageException($"The key cannot sign Content Credentials: {error.Message}");
        }

        return new SigningIdentity(key!, signer, Safe(leaf.Subject), Safe(leaf.Issuer), leaf.NotBefore, leaf.NotAfter, chain.Count, droppedRoot);
    }

    private static bool IsSelfSigned(X509Certificate2 certificate) => certificate.SubjectName.RawData.AsSpan().SequenceEqual(certificate.IssuerName.RawData);

    // The candidate is the issuer of the certificate when its name is the certificate's issuer and, where both say, the key
    // identifiers agree.
    private static bool Issues(X509Certificate2 candidate, X509Certificate2 certificate)
    {
        if (!candidate.SubjectName.RawData.AsSpan().SequenceEqual(certificate.IssuerName.RawData))
        {
            return false;
        }

        X509SubjectKeyIdentifierExtension? subject = candidate.Extensions.OfType<X509SubjectKeyIdentifierExtension>().FirstOrDefault();
        X509AuthorityKeyIdentifierExtension? authority = certificate.Extensions.OfType<X509AuthorityKeyIdentifierExtension>().FirstOrDefault();
        return subject?.SubjectKeyIdentifierBytes is not { } id || authority?.KeyIdentifier is not { } wanted || id.Span.SequenceEqual(wanted.Span);
    }

    /// <summary>The time a certificate stops being valid, for a warning.</summary>
    public static string Day(DateTimeOffset time) => time.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Safe(string text) => CredentialsCommands.Safe(text);
}

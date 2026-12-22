using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

using Egami.ContentCredentials;

namespace Egami.Fuzz;

/// <summary>
/// The sign target. The input is an image file, read from its third byte; the first two pick what to sign it with: the
/// manifest (title, actions, source type, generator, ingredient title), the options (thumbnails, update room, a required valid
/// parent, a sidecar, a time) and whether to add an update manifest afterwards. Signing may fail only with the documented
/// exceptions (an <see cref="EgamiException"/>, or <see cref="InvalidOperationException"/> where a new creation meets a file
/// that holds credentials). A signed file must verify as valid, with the test authority as its trust anchor, and an update
/// that is written must verify too. The signer's key is made once for the run.
/// </summary>
internal static class SignFuzzTarget
{
    private static (C2paSigner Signer, byte[] Authority)? s_credential;

    private static readonly string[] s_actions =
    [
        C2paActionName.Cropped, C2paActionName.Resized, C2paActionName.Edited, C2paActionName.Filtered, C2paActionName.Converted,
        C2paActionName.Orientation, C2paActionName.Enhanced, C2paActionName.Unknown,
    ];

    private static readonly string[] s_sources =
    [
        C2paDigitalSourceType.DigitalCapture, C2paDigitalSourceType.TrainedAlgorithmicMedia, C2paDigitalSourceType.Composite,
        C2paDigitalSourceType.ScreenCapture, C2paDigitalSourceType.Empty,
    ];

    private static readonly EgamiContext s_context = EgamiContext.Default with
    {
        Limits = SafetyLimits.Default with { MaxPixels = 4_000_000, MaxTotalBytes = 64L * 1024 * 1024, MaxMetadataBytes = 4 * 1024 * 1024 },
    };

    public static void Run(byte[] data)
    {
        if (data.Length < 3)
        {
            return;
        }

        (C2paSigner signer, byte[] authority) = Credential();
        byte a = data[0], b = data[1];
        byte[] file = data[2..];

        C2paManifestBuilder manifest = new();
        if ((a & 1) != 0)
        {
            manifest.Title = "fuzz-" + (b & 0x3f);
        }

        if ((a & 2) != 0)
        {
            manifest.ParentTitle = "parent";
        }

        if ((a & 4) != 0)
        {
            manifest.Generator = new C2paGenerator { Name = "Fuzz", Version = (b & 7).ToString(System.Globalization.CultureInfo.InvariantCulture) };
        }

        bool created = (a & 8) != 0;
        if (created)
        {
            manifest.DigitalSourceType = s_sources[(b >> 3) % s_sources.Length];
        }

        for (int i = 0; i < ((a >> 4) & 3); i++)
        {
            manifest.Actions.Add(new C2paActionEntry(s_actions[(b + i) % s_actions.Length]));
        }

        C2paSigningOptions options = new()
        {
            Thumbnails = (a & 0x40) != 0,
            RequireValidParent = (b & 0x80) != 0 && (a & 0x80) != 0,
            UpdateRoom = (b & 0x40) != 0 ? 12000 : 0,
            Time = DateTimeOffset.UtcNow,
        };

        using MemoryStream signed = new();
        C2paSigningResult result;
        try
        {
            result = Raster.SignContentCredentials(new MemoryStream(file), signed, signer, manifest, options, s_context);
        }
        catch (EgamiException)
        {
            return;
        }
        catch (InvalidOperationException) when (created)
        {
            // A new creation declared for a file that holds credentials.
            return;
        }

        ContentCredentialsOptions verifyOptions = new() { TrustAnchors = { new C2paTrustAnchor(authority) } };
        C2paVerification? verified = Raster.VerifyContentCredentials((ReadOnlyMemory<byte>)signed.ToArray(), verifyOptions, s_context);
        // A file whose own credentials did not verify is signed with them as an invalid parent, and the manifest holds the failure.
        bool parentValid = result.ParentState is null or >= C2paValidationState.Valid;
        if (verified is null || !(parentValid ? verified.IsAssetValid : verified.IsContentValid) || verified.Store.ActiveManifest?.Label != result.ManifestLabel)
        {
            throw new InvalidOperationException(verified is null
                ? $"A signed file holds no credentials ({signed.Length} bytes, sidecar {options.Sidecar})."
                : $"A signed file does not verify: {verified.State}, asset valid {verified.IsAssetValid}, label {verified.Store.ActiveManifest?.Label == result.ManifestLabel}.");
        }

        if (options.UpdateRoom == 0)
        {
            return;
        }

        C2paManifestBuilder update = new();
        update.Actions.Add(new C2paActionEntry(C2paActionName.Published));
        using MemoryStream updated = new();
        try
        {
            Raster.UpdateContentCredentials(new MemoryStream(signed.ToArray()), updated, signer, update, new C2paSigningOptions { Time = DateTimeOffset.UtcNow }, s_context);
        }
        catch (Exception e) when (e is EgamiException or InvalidOperationException)
        {
            return;
        }

        C2paVerification? after = Raster.VerifyContentCredentials((ReadOnlyMemory<byte>)updated.ToArray(), verifyOptions, s_context);
        if (after is null || !(parentValid ? after.IsAssetValid : after.IsContentValid))
        {
            throw new InvalidOperationException($"An updated file does not verify: {after?.State}.");
        }
    }

    // A test authority and a signer it issued, made on first use because instrumented code may not run before AFL++ is set up.
    private static (C2paSigner Signer, byte[] Authority) Credential()
    {
        if (s_credential is { } made)
        {
            return made;
        }

        using ECDsa authorityKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        CertificateRequest authority = new("CN=Fuzz Authority, O=Egami Fuzz", authorityKey, HashAlgorithmName.SHA256);
        authority.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        authority.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        authority.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(authority.PublicKey, false));
        using X509Certificate2 root = authority.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));

        ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        CertificateRequest leaf = new("CN=Fuzz Signer, O=Egami Fuzz", key, HashAlgorithmName.SHA256);
        leaf.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        leaf.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(ContentCredentialsOptions.ClaimSigningPurpose)], false));
        leaf.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(leaf.PublicKey, false));
        leaf.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(root, true, false));
        using X509Certificate2 certificate = leaf.Create(root, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddMonths(6), [1, 2, 3, 4]);

        s_credential = (C2paSigner.Create(key, [certificate.RawData, root.RawData]), root.RawData);
        return s_credential.Value;
    }
}

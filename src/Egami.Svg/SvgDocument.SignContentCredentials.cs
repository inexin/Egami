using Egami.ContentCredentials;

namespace Egami.Svg;

public sealed partial class SvgDocument
{
    /// <summary>
    /// Signs an SVG file in place with Content Credentials (C2PA 2.5): a new manifest that records what was done to it, signed
    /// with your key, written into the file as the Base64 text of a <c>c2pa:manifest</c> element in its <c>metadata</c> element
    /// (C2PA specification, A.3.3). The file is not parsed or written again as a document: every other byte stays as it was.
    /// </summary>
    /// <remarks>
    /// Sign the file once it is finished: the hard binding is a hash of every byte of the file but the Base64 text, so any
    /// edit afterwards, even to the whitespace, makes it fail. Credentials the file already holds are checked and kept as the
    /// new manifest's parent. See <see cref="Raster.SignContentCredentials(string, C2paSigner, C2paManifestBuilder?, C2paSigningOptions?, EgamiContext?)"/>
    /// for what a signature does and does not promise.
    /// </remarks>
    /// <param name="path">The SVG file, in UTF-8. With <see cref="C2paSigningOptions.Sidecar"/> it is left as it is and <c>path.c2pa</c> is written.</param>
    /// <param name="signer">The key and certificates to sign with.</param>
    /// <param name="manifest">What to record, or <see langword="null"/> for a file that was opened and saved again.</param>
    /// <param name="options">How to sign, or <see langword="null"/> for the defaults.</param>
    /// <param name="context">The context whose limits and diagnostics apply, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <returns>What was written and what the signing noticed.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="UnsupportedFormatException">The file is not an SVG, or it is not in UTF-8.</exception>
    /// <exception cref="CorruptDataException">The file's tags do not close, or it holds more than one manifest store.</exception>
    /// <exception cref="LimitExceededException">The file breaks a limit of the context.</exception>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="IOException">The file cannot be read or written.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/SvgContentCredentials.cs" region="sign"/>
    /// </example>
    public static C2paSigningResult SignContentCredentials(
        string path, C2paSigner signer, C2paManifestBuilder? manifest = null, C2paSigningOptions? options = null,
        EgamiContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(signer);
        return Raster.SignInPlaceAsync(path, signer, manifest, options, context, sync: true, null, SvgSigning.Format, CancellationToken.None)
            .GetAwaiter().GetResult();
    }

    /// <summary>Signs an SVG file in place, awaiting the signer. See <see cref="SignContentCredentials(string, C2paSigner, C2paManifestBuilder?, C2paSigningOptions?, EgamiContext?)"/>.</summary>
    /// <param name="path">The SVG file.</param>
    /// <param name="signer">The key and certificates to sign with.</param>
    /// <param name="manifest">What to record, or <see langword="null"/>.</param>
    /// <param name="options">How to sign, or <see langword="null"/>.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="cancellationToken">Cancels the signing before the file is replaced.</param>
    /// <returns>What was written and what the signing noticed.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="UnsupportedFormatException">The file is not an SVG, or it is not in UTF-8.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <exception cref="IOException">The file cannot be read or written.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/SvgContentCredentials.cs" region="sign"/>
    /// </example>
    public static Task<C2paSigningResult> SignContentCredentialsAsync(
        string path, C2paSigner signer, C2paManifestBuilder? manifest = null, C2paSigningOptions? options = null,
        EgamiContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(signer);
        return Raster.SignInPlaceAsync(path, signer, manifest, options, context, sync: false, null, SvgSigning.Format, cancellationToken);
    }

    /// <summary>
    /// Signs an SVG file with Content Credentials and writes the result to another file. See
    /// <see cref="SignContentCredentials(string, C2paSigner, C2paManifestBuilder?, C2paSigningOptions?, EgamiContext?)"/>.
    /// </summary>
    /// <param name="sourcePath">The SVG file to sign. It is not changed.</param>
    /// <param name="destinationPath">The signed file, or the sidecar with <see cref="C2paSigningOptions.Sidecar"/>. It is replaced if it exists.</param>
    /// <param name="signer">The key and certificates to sign with.</param>
    /// <param name="manifest">What to record, or <see langword="null"/>.</param>
    /// <param name="options">How to sign, or <see langword="null"/>.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <returns>What was written and what the signing noticed.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="UnsupportedFormatException">The file is not an SVG, or it is not in UTF-8.</exception>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="IOException">A file cannot be read or written.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/SvgContentCredentials.cs" region="sign-streams"/>
    /// </example>
    public static C2paSigningResult SignContentCredentials(
        string sourcePath, string destinationPath, C2paSigner signer, C2paManifestBuilder? manifest = null,
        C2paSigningOptions? options = null, EgamiContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(sourcePath);
        ArgumentNullException.ThrowIfNull(destinationPath);
        ArgumentNullException.ThrowIfNull(signer);
        return Raster.SignToPathAsync(
            sourcePath, destinationPath, signer, manifest, options, context, sync: true, null, SvgSigning.Format, CancellationToken.None)
            .GetAwaiter().GetResult();
    }

    /// <summary>Signs an SVG file and writes the result to another file, awaiting the signer. See <see cref="SignContentCredentials(string, string, C2paSigner, C2paManifestBuilder?, C2paSigningOptions?, EgamiContext?)"/>.</summary>
    /// <param name="sourcePath">The SVG file to sign.</param>
    /// <param name="destinationPath">The signed file, or the sidecar.</param>
    /// <param name="signer">The key and certificates to sign with.</param>
    /// <param name="manifest">What to record, or <see langword="null"/>.</param>
    /// <param name="options">How to sign, or <see langword="null"/>.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="cancellationToken">Cancels the signing before the destination is replaced.</param>
    /// <returns>What was written and what the signing noticed.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <exception cref="IOException">A file cannot be read or written.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/SvgContentCredentials.cs" region="sign-streams"/>
    /// </example>
    public static Task<C2paSigningResult> SignContentCredentialsAsync(
        string sourcePath, string destinationPath, C2paSigner signer, C2paManifestBuilder? manifest = null,
        C2paSigningOptions? options = null, EgamiContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sourcePath);
        ArgumentNullException.ThrowIfNull(destinationPath);
        ArgumentNullException.ThrowIfNull(signer);
        return Raster.SignToPathAsync(
            sourcePath, destinationPath, signer, manifest, options, context, sync: false, null, SvgSigning.Format, cancellationToken);
    }

    /// <summary>
    /// Signs an SVG file in a stream with Content Credentials and writes the signed file to another stream. See
    /// <see cref="SignContentCredentials(string, C2paSigner, C2paManifestBuilder?, C2paSigningOptions?, EgamiContext?)"/>.
    /// </summary>
    /// <param name="source">The SVG file, read from its current position to its end. A stream that cannot seek is read into memory.</param>
    /// <param name="destination">Where to write. With <see cref="C2paSigningOptions.Sidecar"/> it receives the store alone.</param>
    /// <param name="signer">The key and certificates to sign with.</param>
    /// <param name="manifest">What to record, or <see langword="null"/>.</param>
    /// <param name="options">How to sign, or <see langword="null"/>.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <returns>What was written and what the signing noticed.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="UnsupportedFormatException">The data is not an SVG, or it is not in UTF-8.</exception>
    /// <exception cref="IOException">A stream cannot be read or written.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/SvgContentCredentials.cs" region="sign-streams"/>
    /// </example>
    public static C2paSigningResult SignContentCredentials(
        Stream source, Stream destination, C2paSigner signer, C2paManifestBuilder? manifest = null,
        C2paSigningOptions? options = null, EgamiContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(signer);
        EgamiContext used = context ?? EgamiContext.Default;
        using MemoryStream? held = Raster.BufferedIfNeeded(source, used);
        return Raster.SignFileAsync(
            held ?? source, null, null, destination, signer, manifest, options, used, sync: true, null, SvgSigning.Format, CancellationToken.None)
            .GetAwaiter().GetResult().Result;
    }

    /// <summary>Signs an SVG file in a stream, awaiting the signer. See <see cref="SignContentCredentials(Stream, Stream, C2paSigner, C2paManifestBuilder?, C2paSigningOptions?, EgamiContext?)"/>.</summary>
    /// <param name="source">The SVG file.</param>
    /// <param name="destination">Where to write.</param>
    /// <param name="signer">The key and certificates to sign with.</param>
    /// <param name="manifest">What to record, or <see langword="null"/>.</param>
    /// <param name="options">How to sign, or <see langword="null"/>.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="cancellationToken">Cancels the signing.</param>
    /// <returns>What was written and what the signing noticed.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/SvgContentCredentials.cs" region="sign-streams"/>
    /// </example>
    public static async Task<C2paSigningResult> SignContentCredentialsAsync(
        Stream source, Stream destination, C2paSigner signer, C2paManifestBuilder? manifest = null,
        C2paSigningOptions? options = null, EgamiContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(signer);
        EgamiContext used = context ?? EgamiContext.Default;
        using MemoryStream? held = Raster.BufferedIfNeeded(source, used);
        return (await Raster.SignFileAsync(
            held ?? source, null, null, destination, signer, manifest, options, used, sync: false, null, SvgSigning.Format, cancellationToken)
            .ConfigureAwait(false)).Result;
    }

    /// <summary>
    /// Validates the Content Credentials of an SVG file: the signatures of its manifests, and that the file matches the hard binding
    /// of the active one. The signer's trust is checked as <see cref="Raster.VerifyContentCredentials(Stream, ContentCredentialsOptions?, EgamiContext?)"/> does.
    /// </summary>
    /// <param name="stream">The SVG file, which must be seekable, read from its current position to its end.</param>
    /// <param name="options">What to trust, or <see langword="null"/> for nothing.</param>
    /// <param name="context">The context whose limits apply, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <returns>The result, or <see langword="null"/> when the file holds no Content Credentials.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <exception cref="UnsupportedFormatException">The data is not an SVG, or it is not in UTF-8.</exception>
    /// <exception cref="LimitExceededException">The file breaks a limit of the context.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/SvgContentCredentials.cs" region="verify"/>
    /// </example>
    public static C2paVerification? VerifyContentCredentials(Stream stream, ContentCredentialsOptions? options = null, EgamiContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return SvgSigning.CheckAsync(stream, options ?? new ContentCredentialsOptions(), context ?? EgamiContext.Default, sync: true, CancellationToken.None)
            .AsTask().GetAwaiter().GetResult().Verification;
    }

    /// <summary>Validates the Content Credentials of an SVG file. See <see cref="VerifyContentCredentials(Stream, ContentCredentialsOptions?, EgamiContext?)"/>.</summary>
    /// <param name="path">The SVG file.</param>
    /// <param name="options">What to trust, or <see langword="null"/> for nothing.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <returns>The result, or <see langword="null"/> when the file holds no Content Credentials.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="UnsupportedFormatException">The data is not an SVG, or it is not in UTF-8.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/SvgContentCredentials.cs" region="verify"/>
    /// </example>
    public static C2paVerification? VerifyContentCredentials(string path, ContentCredentialsOptions? options = null, EgamiContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        using FileStream stream = Raster.OpenRead(path);
        return VerifyContentCredentials(stream, options, context);
    }
}

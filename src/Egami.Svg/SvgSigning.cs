using System.Text;

using Egami.ContentCredentials;

namespace Egami.Svg;

/// <summary>Reads and writes the Content Credentials of an SVG file, for the core's signing engine and validator.</summary>
internal static class SvgSigning
{
    internal static Raster.SigningFormat Format { get; } = new()
    {
        MediaType = "image/svg+xml",
        Check = CheckAsync,
        Plan = Plan,
    };

    internal static async ValueTask<(C2paVerification? Verification, ContentCredentialsLocator.Found? Found)> CheckAsync(
        Stream stream, ContentCredentialsOptions options, EgamiContext context, bool sync, CancellationToken cancellationToken)
    {
        long start = stream.Position;
        byte[] bytes = ReadAll(stream, context);
        stream.Position = start;
        SvgContentCredentialsFile file = SvgContentCredentialsFile.Read(bytes);
        if (file.ManifestText() is not (long at, long length) || file.Manifests.Count != 1)
        {
            return (null, null);
        }

        string text = Encoding.UTF8.GetString(bytes, (int)at, (int)length);
        byte[] decoded = new byte[(text.Length / 4 * 3) + 3];
        int written = Convert.TryFromBase64String(text.Trim(), decoded, out int count) ? count : 0;
        C2paManifestStore store = C2paManifestStore.Parse(decoded.AsMemory(0, written), context);
        ContentCredentialsLocator.Found found = new(decoded[..written]) { Ranges = [(at, length)] };
        IReadOnlyList<C2paSignatureVerification> signatures = sync
            ? store.VerifySignatures(options)
            : await store.VerifySignaturesAsync(options, cancellationToken).ConfigureAwait(false);
        C2paVerification verification = ContentVerifier.Verify(
            store, signatures, stream, found, null, context.Limits, options.Time ?? DateTimeOffset.UtcNow);
        stream.Position = start;
        return (verification, found);
    }

    // The store goes in a c2pa:manifest element of the metadata element, replacing the one that is there.
    internal static StoreEmbedding? Plan(Stream stream, long start, long length, ContentCredentialsLocator.Found? old)
    {
        stream.Position = start;
        byte[] bytes = new byte[length];
        stream.ReadExactly(bytes);
        stream.Position = start;
        SvgContentCredentialsFile file = SvgContentCredentialsFile.Read(bytes);
        if (file.Manifests.Count > 1)
        {
            throw new CorruptDataException("SVG", 0, "The SVG holds more than one manifest store, so its Content Credentials cannot be kept.");
        }

        List<(long Offset, long Length)> removed = [];
        List<TextEdit> edits = [];
        bool declareOnRoot = !file.RootBindsPrefix && !file.RootBindsPrefixElsewhere;
        string declaration = " xmlns:c2pa=\"" + SvgContentCredentialsFile.Namespace + "\"";
        if (declareOnRoot)
        {
            edits.Add(new TextEdit(file.RootNameEnd, Encoding.UTF8.GetBytes(declaration)));
        }

        string name = file.Manifests.Count == 1 ? file.ManifestName : "c2pa:manifest";
        string open = "<" + name + (file.RootBindsPrefixElsewhere && file.Manifests.Count == 0 ? declaration : "") + ">";
        string close = "</" + name + ">";
        int colon = file.RootName.IndexOf(':', StringComparison.Ordinal);
        string prefix = colon < 0 ? "" : file.RootName[..(colon + 1)];
        if (file.Manifests.Count == 1)
        {
            SvgContentCredentialsFile.Span manifest = file.Manifests[0];
            if (manifest.SelfClosing)
            {
                removed.Add((manifest.SlashAt, 2));
                edits.Add(new TextEdit(manifest.SlashAt, [(byte)'>'], Store: true, After: Encoding.UTF8.GetBytes(close)));
            }
            else
            {
                removed.Add((manifest.ContentStart, manifest.CloseStart - manifest.ContentStart));
                edits.Add(new TextEdit(manifest.ContentStart, [], Store: true));
            }
        }
        else if (file.Metadata is { } metadata)
        {
            if (metadata.SelfClosing)
            {
                removed.Add((metadata.SlashAt, 2));
                edits.Add(new TextEdit(
                    metadata.SlashAt, Encoding.UTF8.GetBytes(">" + open), Store: true, After: Encoding.UTF8.GetBytes(close + "</" + metadata.Name + ">")));
            }
            else
            {
                edits.Add(new TextEdit(metadata.CloseStart, Encoding.UTF8.GetBytes(open), Store: true, After: Encoding.UTF8.GetBytes(close)));
            }
        }
        else if (file.RootSelfClosing)
        {
            removed.Add((file.RootStartEnd, 2));
            edits.Add(new TextEdit(
                file.RootStartEnd, Encoding.UTF8.GetBytes($"><{prefix}metadata>" + open), Store: true,
                After: Encoding.UTF8.GetBytes($"{close}</{prefix}metadata></{file.RootName}>")));
        }
        else
        {
            edits.Add(new TextEdit(
                file.RootStartEnd + 1, Encoding.UTF8.GetBytes($"<{prefix}metadata>" + open), Store: true,
                After: Encoding.UTF8.GetBytes($"{close}</{prefix}metadata>")));
        }

        return new TextEmbedding(length, removed, edits);
    }

    private static byte[] ReadAll(Stream stream, EgamiContext context)
    {
        long length = stream.Length - stream.Position;
        if (length > context.Limits.MaxTotalBytes)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), context.Limits.MaxTotalBytes, length);
        }

        byte[] bytes = new byte[length];
        stream.ReadExactly(bytes);
        return bytes;
    }
}

using Egami.ContentCredentials;

namespace Egami.Svg;

public sealed partial class SvgDocument
{
    private const string C2paNamespace = "http://c2pa.org/manifest";

    /// <summary>
    /// Reads the C2PA manifest store (Content Credentials) the document carries: the Base64 text of a <c>c2pa:manifest</c>
    /// element in its <c>metadata</c> element (C2PA specification, A.3.3). Nothing about it is verified.
    /// </summary>
    /// <param name="context">The context whose limits apply, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <returns>
    /// The store, or <see langword="null"/> when there is none, or more than one. Text that is not Base64 gives a store with no
    /// manifests and a <c>manifest.inaccessible.malformed</c> status.
    /// </returns>
    /// <exception cref="LimitExceededException">The store breaks <see cref="SafetyLimits.MaxMetadataBytes"/>.</exception>
    /// <exception cref="CorruptDataException">The store is built to exhaust resources, such as by nesting too deeply.</exception>
    public C2paManifestStore? ReadContentCredentials(EgamiContext? context = null)
    {
        SvgElement? found = null;
        foreach (SvgElement metadata in Root.Elements("metadata"))
        {
            foreach (SvgElement element in metadata.Children.OfType<SvgElement>())
            {
                if (element.Name == "manifest" && element.Namespace == C2paNamespace)
                {
                    if (found is not null)
                    {
                        return null;
                    }

                    found = element;
                }
            }
        }

        if (found is null)
        {
            return null;
        }

        string text = found.Text;
        byte[] store = new byte[(text.Length / 4 * 3) + 3];
        int length = Convert.TryFromBase64String(text.Trim(), store, out int written) ? written : 0;
        return C2paManifestStore.Parse(store.AsMemory(0, length), context);
    }
}

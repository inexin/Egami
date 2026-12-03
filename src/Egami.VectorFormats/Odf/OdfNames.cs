using System.Xml.Linq;

namespace Egami.VectorFormats.Odf;

/// <summary>The XML namespaces of OpenDocument (ODF 1.3 Part 3, 3.2) and its media types for drawings.</summary>
internal static class OdfNames
{
    public static readonly XNamespace OfficeNs = "urn:oasis:names:tc:opendocument:xmlns:office:1.0";
    public static readonly XNamespace StyleNs = "urn:oasis:names:tc:opendocument:xmlns:style:1.0";
    public static readonly XNamespace TextNs = "urn:oasis:names:tc:opendocument:xmlns:text:1.0";
    public static readonly XNamespace TableNs = "urn:oasis:names:tc:opendocument:xmlns:table:1.0";
    public static readonly XNamespace DrawNs = "urn:oasis:names:tc:opendocument:xmlns:drawing:1.0";
    public static readonly XNamespace FoNs = "urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0";
    public static readonly XNamespace XLinkNs = "http://www.w3.org/1999/xlink";
    public static readonly XNamespace SvgNs = "urn:oasis:names:tc:opendocument:xmlns:svg-compatible:1.0";
    public static readonly XNamespace ManifestNs = "urn:oasis:names:tc:opendocument:xmlns:manifest:1.0";
    public static readonly XNamespace PresentationNs = "urn:oasis:names:tc:opendocument:xmlns:presentation:1.0";
    public static readonly XNamespace Dr3dNs = "urn:oasis:names:tc:opendocument:xmlns:dr3d:1.0";
    public static readonly XNamespace NumberNs = "urn:oasis:names:tc:opendocument:xmlns:datastyle:1.0";

    /// <summary>LibreOffice's extension namespace for features ODF does not have yet.</summary>
    public static readonly XNamespace LoExtNs = "urn:org:documentfoundation:names:experimental:office:xmlns:loext:1.0";

    /// <summary>The media type of a drawing (ODG, and FODG's office:mimetype).</summary>
    public const string GraphicsMediaType = "application/vnd.oasis.opendocument.graphics";

    /// <summary>The media type of a drawing template (OTG).</summary>
    public const string GraphicsTemplateMediaType = "application/vnd.oasis.opendocument.graphics-template";

    /// <summary>The attribute <paramref name="name"/> in <paramref name="ns"/>, or null.</summary>
    public static string? Attr(this XElement element, XNamespace ns, string name) => element.Attribute(ns + name)?.Value;
}

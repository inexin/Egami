using Egami.Drawing;

namespace Egami.Metafiles;

/// <summary>
/// An object of a CGM picture: an application structure (ISO/IEC 8632-1 clause 6.13) with its attributes as WebCGM 2.1
/// defines them, such as a hotspot with a link or a layer. WMF and EMF files have none.
/// </summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Metafiles.cs" region="metafile-objects"/>
/// </example>
public sealed class MetafileObject
{
    internal MetafileObject(string id, string type)
    {
        Id = id;
        Type = type;
    }

    /// <summary>Gets the structure's identifier, unique within the file.</summary>
    public string Id { get; }

    /// <summary>Gets the structure's type; WebCGM has "grobject", "layer", "para", "subpara" and "grnode".</summary>
    public string Type { get; }

    /// <summary>Gets the object this one stands in, or <see langword="null"/> at the top of the picture.</summary>
    public MetafileObject? Parent { get; internal init; }

    /// <summary>Gets the common names ("name" attributes), which need not be unique; often one or none.</summary>
    public IReadOnlyList<string> Names { get; internal init; } = [];

    /// <summary>Gets the links ("linkuri" attributes), in file order.</summary>
    public IReadOnlyList<MetafileLink> Links { get; internal init; } = [];

    /// <summary>
    /// Gets the area the "region" attribute gives the object, in the frame's points (the coordinates of
    /// <see cref="Metafile.Frame"/>), filled even-odd; <see langword="null"/> where the file gives none, and the object's
    /// area is then what it draws.
    /// </summary>
    public Drawing.Path? Region { get; internal init; }

    /// <summary>Gets the view ("viewcontext" attribute) to show when going to the object, in the frame's points, or <see langword="null"/>.</summary>
    public RectF? ViewContext { get; internal init; }

    /// <summary>Gets the tool tip ("screentip" attribute), or <see langword="null"/>.</summary>
    public string? ScreenTip { get; internal init; }

    /// <summary>Gets the text the object shows ("content" attribute), for searching, or <see langword="null"/>.</summary>
    public string? Content { get; internal init; }

    /// <summary>
    /// Gets the name of the layer the object belongs to: its own "layername", or that of the nearest layer around it;
    /// <see langword="null"/> outside any layer.
    /// </summary>
    public string? LayerName { get; internal init; }

    /// <summary>Gets the layer's description ("layerdesc" attribute), or <see langword="null"/>.</summary>
    public string? LayerDescription { get; internal init; }

    /// <summary>
    /// Gets a value indicating whether the object is drawn: its "visibility" attribute, or else that of the objects around it.
    /// </summary>
    public bool IsVisible { get; internal init; } = true;

    /// <summary>
    /// Gets a value indicating whether a viewer lets the object be clicked: its "interactivity" attribute, or else that of
    /// the objects around it. An object that is not drawn cannot be clicked either.
    /// </summary>
    public bool IsInteractive { get; internal init; } = true;
}

/// <summary>A link of a <see cref="MetafileObject"/> (WebCGM 2.1 "linkuri").</summary>
/// <param name="Uri">The destination, as the file writes it: an IRI, or a fragment such as "#id(part7)".</param>
/// <param name="Title">The link's title, which may be empty.</param>
/// <param name="Behavior">Where to open the destination, such as "_blank", which may be empty.</param>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Metafiles.cs" region="metafile-objects"/>
/// </example>
public sealed record MetafileLink(string Uri, string Title, string Behavior);

namespace Egami.VectorFormats;

/// <summary>
/// A layer of a drawing: its name and how the file shows it. Shapes on a layer that is not <see cref="Visible"/> are not drawn,
/// unless <see cref="VectorRenderOptions.LayerVisibility"/> says otherwise.
/// </summary>
/// <param name="Name">The layer's name, as shapes name it.</param>
/// <param name="Visible">Whether the layer shows on screen.</param>
/// <param name="Printable">Whether the layer prints.</param>
/// <param name="Locked">Whether the layer is locked against editing.</param>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/VectorFormats.cs" region="layers"/>
/// </example>
public sealed record class VectorLayer(string Name, bool Visible, bool Printable, bool Locked);

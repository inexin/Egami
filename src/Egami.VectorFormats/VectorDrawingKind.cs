namespace Egami.VectorFormats;

/// <summary>What kind of file a <see cref="VectorDrawing"/> was read from.</summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/VectorFormats.cs" region="load"/>
/// </example>
public enum VectorDrawingKind
{
    /// <summary>An OpenDocument drawing (.odg), a ZIP package.</summary>
    Odg = 0,

    /// <summary>An OpenDocument drawing template (.otg), a ZIP package.</summary>
    Otg = 1,

    /// <summary>A flat OpenDocument drawing (.fodg), one XML file.</summary>
    Fodg = 2,

    /// <summary>A CorelDRAW drawing (.cdr, or the .cdt template), from CorelDRAW 7 on: a RIFF file, or a ZIP holding one.</summary>
    Cdr = 3,

    /// <summary>
    /// A Corel Presentation Exchange drawing (.cmx) of CorelDRAW 5 and later, 16-bit or 32-bit, or a CorelDRAW 7 clip-art file
    /// that packs one.
    /// </summary>
    Cmx = 4,
}

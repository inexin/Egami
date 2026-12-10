namespace Egami.VectorFormats;

/// <summary>How <see cref="VectorDrawing"/> reads a file: the password of an encrypted drawing, the limits and diagnostics.</summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/VectorFormats.cs" region="password"/>
/// </example>
public sealed record class VectorLoadOptions
{
    /// <summary>Gets the defaults: no password, the default context.</summary>
    public static VectorLoadOptions Default { get; } = new();

    /// <summary>Gets the password of an encrypted drawing, or <see langword="null"/>.</summary>
    public string? Password { get; init; }

    /// <summary>
    /// Gets the context whose limits bound the load, whose formats read the pictures a drawing holds, and whose diagnostics
    /// receive what the load skipped, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.
    /// </summary>
    public EgamiContext? Context { get; init; }

    internal EgamiContext EffectiveContext => Context ?? EgamiContext.Default;
}

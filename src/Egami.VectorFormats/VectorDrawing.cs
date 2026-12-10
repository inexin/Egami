using Egami.Pixels;
using Egami.VectorFormats.Odf;
using Egami.VectorFormats.Odg;

namespace Egami.VectorFormats;

/// <summary>
/// A vector drawing read from a file: an OpenDocument drawing (.odg, the .otg template, or the flat .fodg), its pages, layers and
/// thumbnail. Loading reads the whole file and every picture in it, so <see cref="Warnings"/> holds all that the load skipped; a
/// page then draws onto any Egami.Drawing canvas. A drawing is immutable and safe to draw from many threads.
/// </summary>
/// <remarks>
/// What a drawing holds that cannot be drawn, such as a 3D scene or a form control, is left out and reported as a warning; a
/// broken or hostile file throws <see cref="CorruptDataException"/> or <see cref="LimitExceededException"/> and never hangs.
/// </remarks>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/VectorFormats.cs" region="load"/>
/// </example>
public sealed class VectorDrawing
{
    private VectorDrawing(OdgDocument document, IReadOnlyList<EgamiDiagnostic> warnings, EgamiContext context)
    {
        Kind = document.Kind;
        Thumbnail = document.Thumbnail;
        Layers = document.Layers.AsReadOnly();
        Warnings = warnings;
        Context = context;
        VectorPage[] pages = new VectorPage[document.Pages.Count];
        for (int i = 0; i < pages.Length; i++)
        {
            pages[i] = new VectorPage(this, document.Pages[i], i);
        }

        Pages = Array.AsReadOnly(pages);
    }

    /// <summary>Gets what kind of file the drawing was read from.</summary>
    public VectorDrawingKind Kind { get; }

    /// <summary>Gets the pages, in order.</summary>
    public IReadOnlyList<VectorPage> Pages { get; }

    /// <summary>Gets the layers the drawing defines, in the order the file gives them.</summary>
    public IReadOnlyList<VectorLayer> Layers { get; }

    /// <summary>Gets the small picture of the first page the file keeps (Thumbnails/thumbnail.png), or <see langword="null"/>.</summary>
    public Raster<Rgba8>? Thumbnail { get; }

    /// <summary>Gets what the load skipped or assumed, such as a shape kind that is not drawn or a picture that would not read.</summary>
    public IReadOnlyList<EgamiDiagnostic> Warnings { get; }

    /// <summary>Gets the context the drawing was loaded with.</summary>
    internal EgamiContext Context { get; }

    /// <summary>Reads a drawing file: .odg, .otg or .fodg.</summary>
    /// <param name="path">The file.</param>
    /// <param name="options">The password and context, or <see langword="null"/> for the defaults.</param>
    /// <returns>The drawing.</returns>
    /// <exception cref="CorruptDataException">The file is no drawing this package reads, or it is broken.</exception>
    /// <exception cref="VectorPasswordException">The drawing is encrypted and the password is missing or wrong.</exception>
    /// <exception cref="LimitExceededException">The drawing breaks one of the context's limits.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/VectorFormats.cs" region="load"/>
    /// </example>
    public static VectorDrawing Load(string path, VectorLoadOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        using FileStream stream = File.OpenRead(path);
        return Load(stream, options);
    }

    /// <summary>Reads a drawing from a stream, from its current position to its end.</summary>
    /// <param name="stream">The stream; it is read to its end and left open.</param>
    /// <param name="options">The password and context, or <see langword="null"/> for the defaults.</param>
    /// <returns>The drawing.</returns>
    /// <exception cref="CorruptDataException">The data is no drawing this package reads, or it is broken.</exception>
    /// <exception cref="VectorPasswordException">The drawing is encrypted and the password is missing or wrong.</exception>
    /// <exception cref="LimitExceededException">The drawing breaks one of the context's limits.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/VectorFormats.cs" region="password"/>
    /// </example>
    public static VectorDrawing Load(Stream stream, VectorLoadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        options ??= VectorLoadOptions.Default;
        return Read(ReadAll(stream, options.EffectiveContext.Limits), options);
    }

    /// <summary>Reads a drawing from bytes.</summary>
    /// <param name="data">The file's bytes; they are copied, so the memory can be reused once this returns.</param>
    /// <param name="options">The password and context, or <see langword="null"/> for the defaults.</param>
    /// <returns>The drawing.</returns>
    /// <exception cref="CorruptDataException">The data is no drawing this package reads, or it is broken.</exception>
    /// <exception cref="VectorPasswordException">The drawing is encrypted and the password is missing or wrong.</exception>
    /// <exception cref="LimitExceededException">The drawing breaks one of the context's limits.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/VectorFormats.cs" region="password"/>
    /// </example>
    public static VectorDrawing Load(ReadOnlyMemory<byte> data, VectorLoadOptions? options = null)
    {
        options ??= VectorLoadOptions.Default;
        SafetyLimits limits = options.EffectiveContext.Limits;
        if (data.Length > limits.MaxTotalBytes)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), limits.MaxTotalBytes, data.Length);
        }

        return Read(data.ToArray(), options);
    }

    /// <summary>Reads a drawing, its warnings kept for the caller rather than sent to the context's diagnostics.</summary>
    internal static VectorDrawing Read(byte[] data, VectorLoadOptions options, bool deliver = true)
    {
        EgamiContext context = options.EffectiveContext;
        OdgReport report = new();
        OdgDocument document = Cdr.CmxReader.Matches(data)
            ? Cdr.CmxReader.Read(data, context, report)
            : Cdr.CdrReader.Matches(data) && !OdfPackage.IsDrawing(OdfPackage.MediaTypeOfZip(data))
            ? Cdr.CdrReader.Read(data, context, report)
            : OdgReader.Read(data, options.Password, context, report);
        if (deliver)
        {
            report.Deliver(context);
        }

        return new VectorDrawing(document, report.Warnings, context);
    }

    /// <summary>Reads a stream to its end, within the limits.</summary>
    internal static byte[] ReadAll(Stream stream, SafetyLimits limits)
    {
        long max = Math.Min(limits.MaxTotalBytes, Array.MaxLength);
        if (stream.CanSeek)
        {
            long remaining = stream.Length - stream.Position;
            if (remaining > max)
            {
                throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), limits.MaxTotalBytes, remaining);
            }
        }

        using MemoryStream buffer = new();
        byte[] chunk = new byte[81920];
        int read;
        while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
        {
            if (buffer.Length + read > max)
            {
                throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), limits.MaxTotalBytes, buffer.Length + read);
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    /// <summary>Returns whether bytes start like an OpenDocument drawing: an ODF graphics package or a flat ODF drawing.</summary>
    internal static bool Matches(ReadOnlySpan<byte> head) =>
        OdfPackage.IsZip(head) ? OdfPackage.IsDrawing(OdfPackage.MediaTypeOfZip(head)) : OdfPackage.IsFlatDrawing(head);
}

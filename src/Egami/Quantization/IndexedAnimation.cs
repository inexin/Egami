using Egami.Formats;
using Egami.Metadata;

namespace Egami.Quantization;

/// <summary>
/// An animation as palette indices: every frame of a GIF or palette APNG as the file stores it, each with its own rectangle and
/// palette. Nothing is drawn or composed. Dispose it to return the frames' pooled indices.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Palettes.cs" region="indexed-animation"/>
/// </example>
public sealed class IndexedAnimation : IDisposable
{
    internal IndexedAnimation(int canvasWidth, int canvasHeight, Palette? globalPalette, int? backgroundIndex, IReadOnlyList<IndexedAnimationFrame> frames, RasterMetadata metadata)
    {
        CanvasWidth = canvasWidth;
        CanvasHeight = canvasHeight;
        GlobalPalette = globalPalette;
        BackgroundIndex = backgroundIndex;
        Frames = frames;
        Metadata = metadata;
    }

    /// <summary>Gets the width of the canvas the frames are placed on.</summary>
    public int CanvasWidth { get; }

    /// <summary>Gets the height of the canvas the frames are placed on.</summary>
    public int CanvasHeight { get; }

    /// <summary>Gets the palette the whole file shares (a GIF's global color table, a PNG's PLTE), or <see langword="null"/>.</summary>
    public Palette? GlobalPalette { get; }

    /// <summary>Gets a GIF's background color index into <see cref="GlobalPalette"/>, or <see langword="null"/>.</summary>
    public int? BackgroundIndex { get; }

    /// <summary>Gets how many times the animation plays, 0 for forever.</summary>
    public int LoopCount => Metadata.LoopCount;

    /// <summary>Gets the frames in file order.</summary>
    public IReadOnlyList<IndexedAnimationFrame> Frames { get; }

    /// <summary>Gets the metadata the file holds, with any warnings from a lenient read.</summary>
    public RasterMetadata Metadata { get; }

    /// <summary>
    /// Reads every frame of a GIF or palette PNG as palette indices. A still image gives one frame. <see cref="ReaderOptions.Frames"/>
    /// picks which frames to read.
    /// </summary>
    /// <param name="stream">The encoded image. It is read from its current position and left open.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="options">How to read, or <see langword="null"/> for <see cref="ReaderOptions.Default"/>.</param>
    /// <returns>The animation. The caller must dispose it.</returns>
    /// <exception cref="NotSupportedException">
    /// The file is not a GIF or a palette PNG. Also thrown for <see cref="ReaderOptions.Region"/>,
    /// <see cref="ReaderOptions.MinimumSize"/> and <see cref="ReaderOptions.ConvertColorTo"/>.
    /// </exception>
    /// <exception cref="UnsupportedFormatException">No registered format matches the data.</exception>
    /// <exception cref="CorruptDataException">The data breaks the format's rules.</exception>
    /// <exception cref="LimitExceededException">The image breaks a safety limit.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Palettes.cs" region="indexed-animation"/>
    /// </example>
    public static IndexedAnimation Load(Stream stream, EgamiContext? context = null, ReaderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        options ??= ReaderOptions.Default;
        IndexedImage.CheckOptions(options);
        return FormatPipeline.Run(stream, context ?? EgamiContext.Default, options, (format, input) =>
        {
            IIndexedAnimationReader reader = format.Reader as IIndexedAnimationReader
                ?? throw new NotSupportedException($"{format.Name} files have no indexed animation; IndexedImage.Load reads a still image's indices.");
            IndexedAnimation animation = reader.ReadIndexedAnimation(input, options);
            input.Watch(animation.Metadata);
            return animation;
        }, CancellationToken.None);
    }

    /// <summary>Reads every frame of an image file as palette indices. See <see cref="Load(Stream, EgamiContext?, ReaderOptions?)"/>.</summary>
    /// <param name="path">The file path.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="options">How to read, or <see langword="null"/> for <see cref="ReaderOptions.Default"/>.</param>
    /// <returns>The animation. The caller must dispose it.</returns>
    /// <exception cref="NotSupportedException">The file is not a GIF or a palette PNG.</exception>
    /// <exception cref="UnsupportedFormatException">No registered format matches the data.</exception>
    /// <exception cref="CorruptDataException">The data breaks the format's rules.</exception>
    /// <exception cref="LimitExceededException">The image breaks a safety limit.</exception>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Palettes.cs" region="indexed-animation"/>
    /// </example>
    public static IndexedAnimation Load(string path, EgamiContext? context = null, ReaderOptions? options = null)
    {
        using FileStream stream = Raster.OpenRead(path);
        return Load(stream, context, options);
    }

    /// <summary>Reads every frame of an image in memory as palette indices. See <see cref="Load(Stream, EgamiContext?, ReaderOptions?)"/>.</summary>
    /// <param name="data">The encoded image.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="options">How to read, or <see langword="null"/> for <see cref="ReaderOptions.Default"/>.</param>
    /// <returns>The animation. The caller must dispose it.</returns>
    /// <exception cref="NotSupportedException">The file is not a GIF or a palette PNG.</exception>
    /// <exception cref="UnsupportedFormatException">No registered format matches the data.</exception>
    /// <exception cref="CorruptDataException">The data breaks the format's rules.</exception>
    /// <exception cref="LimitExceededException">The image breaks a safety limit.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Palettes.cs" region="indexed-animation"/>
    /// </example>
    public static IndexedAnimation Load(ReadOnlyMemory<byte> data, EgamiContext? context = null, ReaderOptions? options = null)
    {
        using MemoryStream stream = Raster.AsStream(data);
        return Load(stream, context, options);
    }

    /// <summary>Returns every frame's pooled indices.</summary>
    public void Dispose()
    {
        foreach (IndexedAnimationFrame frame in Frames)
        {
            frame.Image.Dispose();
        }
    }
}

/// <summary>One frame of an <see cref="IndexedAnimation"/>, as the file stores it.</summary>
/// <param name="Image">The frame's own pixels and palette.</param>
/// <param name="X">The left edge of the frame on the canvas.</param>
/// <param name="Y">The top edge of the frame on the canvas.</param>
/// <param name="Duration">How long the frame shows.</param>
/// <param name="Disposal">What happens to the frame's area before the next frame.</param>
/// <param name="Blend">How the frame is drawn on the canvas.</param>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Palettes.cs" region="indexed-animation"/>
/// </example>
public sealed record IndexedAnimationFrame(IndexedImage Image, int X, int Y, TimeSpan Duration, FrameDisposal Disposal, FrameBlend Blend);

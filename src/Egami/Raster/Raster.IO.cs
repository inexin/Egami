using Egami.Formats;
using Egami.Pixels;

namespace Egami;

/// <content>Loading, probing and saving.</content>
public abstract partial class Raster
{
    /// <summary>
    /// Detects the format from the first bytes and decodes the image in the pixel type that best fits it,
    /// such as <see cref="Rgb8"/> for a color image without alpha or <see cref="Gray16"/> for a 16-bit gray one.
    /// </summary>
    /// <param name="stream">The encoded image. It is read from its current position and left open; a seekable stream ends just past the image.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="options">How to read, or <see langword="null"/> for <see cref="ReaderOptions.Default"/>.</param>
    /// <returns>The raster. The caller must dispose it.</returns>
    /// <exception cref="UnsupportedFormatException">No registered format matches the data.</exception>
    /// <exception cref="CorruptDataException">The data breaks the format's rules.</exception>
    /// <exception cref="LimitExceededException">The image breaks a safety limit.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/GettingStarted.cs" region="load-edit-save"/>
    /// </example>
    public static Raster Load(Stream stream, EgamiContext? context = null, ReaderOptions? options = null)
    {
        return FormatPipeline.Load(stream, context ?? EgamiContext.Default, options ?? ReaderOptions.Default, CancellationToken.None);
    }

    /// <summary>Loads an image file. See <see cref="Load(Stream, EgamiContext?, ReaderOptions?)"/>.</summary>
    /// <param name="path">The file path.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="options">How to read, or <see langword="null"/> for <see cref="ReaderOptions.Default"/>.</param>
    /// <returns>The raster. The caller must dispose it.</returns>
    /// <exception cref="UnsupportedFormatException">No registered format matches the data.</exception>
    /// <exception cref="CorruptDataException">The data breaks the format's rules.</exception>
    /// <exception cref="LimitExceededException">The image breaks a safety limit.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="IOException">The file cannot be read.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/GettingStarted.cs" region="load-edit-save"/>
    /// </example>
    public static Raster Load(string path, EgamiContext? context = null, ReaderOptions? options = null)
    {
        Raster raster;
        using (FileStream stream = OpenRead(path))
        {
            raster = Load(stream, context, options);
        }

        return WorldFileSidecar.Attach(path, raster, context, options);
    }

    /// <summary>Loads an image from bytes in memory. See <see cref="Load(Stream, EgamiContext?, ReaderOptions?)"/>.</summary>
    /// <param name="data">The encoded image.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="options">How to read, or <see langword="null"/> for <see cref="ReaderOptions.Default"/>.</param>
    /// <returns>The raster. The caller must dispose it.</returns>
    /// <exception cref="UnsupportedFormatException">No registered format matches the data.</exception>
    /// <exception cref="CorruptDataException">The data breaks the format's rules.</exception>
    /// <exception cref="LimitExceededException">The image breaks a safety limit.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/GettingStarted.cs" region="load-edit-save"/>
    /// </example>
    public static Raster Load(ReadOnlyMemory<byte> data, EgamiContext? context = null, ReaderOptions? options = null)
    {
        using MemoryStream stream = AsStream(data);
        return Load(stream, context, options);
    }

    /// <summary>
    /// Detects the format and decodes the image straight into <typeparamref name="TPixel"/>, converting row by row while decoding.
    /// See <see cref="Load(Stream, EgamiContext?, ReaderOptions?)"/>.
    /// </summary>
    /// <typeparam name="TPixel">The pixel type to produce.</typeparam>
    /// <param name="stream">The encoded image.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="options">How to read, or <see langword="null"/> for <see cref="ReaderOptions.Default"/>.</param>
    /// <returns>The raster. The caller must dispose it.</returns>
    /// <exception cref="UnsupportedFormatException">No registered format matches the data.</exception>
    /// <exception cref="CorruptDataException">The data breaks the format's rules.</exception>
    /// <exception cref="LimitExceededException">The image breaks a safety limit.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/GettingStarted.cs" region="pixel-types"/>
    /// </example>
    public static Raster<TPixel> Load<TPixel>(Stream stream, EgamiContext? context = null, ReaderOptions? options = null)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        return FormatPipeline.Load<TPixel>(stream, context ?? EgamiContext.Default, options ?? ReaderOptions.Default, CancellationToken.None);
    }

    /// <summary>Loads an image file as <typeparamref name="TPixel"/>.</summary>
    /// <typeparam name="TPixel">The pixel type to produce.</typeparam>
    /// <param name="path">The file path.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="options">How to read, or <see langword="null"/> for <see cref="ReaderOptions.Default"/>.</param>
    /// <returns>The raster. The caller must dispose it.</returns>
    /// <exception cref="UnsupportedFormatException">No registered format matches the data.</exception>
    /// <exception cref="CorruptDataException">The data breaks the format's rules.</exception>
    /// <exception cref="LimitExceededException">The image breaks a safety limit.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="IOException">The file cannot be read.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/GettingStarted.cs" region="pixel-types"/>
    /// </example>
    public static Raster<TPixel> Load<TPixel>(string path, EgamiContext? context = null, ReaderOptions? options = null)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        Raster<TPixel> raster;
        using (FileStream stream = OpenRead(path))
        {
            raster = Load<TPixel>(stream, context, options);
        }

        return WorldFileSidecar.Attach(path, raster, context, options);
    }

    /// <summary>Loads an image from bytes in memory as <typeparamref name="TPixel"/>.</summary>
    /// <typeparam name="TPixel">The pixel type to produce.</typeparam>
    /// <param name="data">The encoded image.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="options">How to read, or <see langword="null"/> for <see cref="ReaderOptions.Default"/>.</param>
    /// <returns>The raster. The caller must dispose it.</returns>
    /// <exception cref="UnsupportedFormatException">No registered format matches the data.</exception>
    /// <exception cref="CorruptDataException">The data breaks the format's rules.</exception>
    /// <exception cref="LimitExceededException">The image breaks a safety limit.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/GettingStarted.cs" region="pixel-types"/>
    /// </example>
    public static Raster<TPixel> Load<TPixel>(ReadOnlyMemory<byte> data, EgamiContext? context = null, ReaderOptions? options = null)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        using MemoryStream stream = AsStream(data);
        return Load<TPixel>(stream, context, options);
    }

    /// <summary>
    /// Decodes the first frame <see cref="ReaderOptions.Frames"/> selects into a raster the caller already has, so pooled images
    /// and video frames reuse their memory. <paramref name="target"/>'s metadata is replaced with the file's; only working
    /// buffers are allocated.
    /// </summary>
    /// <typeparam name="TPixel">The target's pixel type.</typeparam>
    /// <param name="stream">The encoded image. It is read from its current position and left open.</param>
    /// <param name="target">Where to decode: the size the image decodes to, after <see cref="ReaderOptions.Region"/> and <see cref="ReaderOptions.MinimumSize"/>. Only its first frame is written.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="options">How to read, or <see langword="null"/> for <see cref="ReaderOptions.Default"/>.</param>
    /// <exception cref="ArgumentException"><paramref name="target"/> is not the size the image decodes to; the message names both sizes.</exception>
    /// <exception cref="UnsupportedFormatException">No registered format matches the data.</exception>
    /// <exception cref="CorruptDataException">The data breaks the format's rules.</exception>
    /// <exception cref="LimitExceededException">The image breaks a safety limit.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> or <paramref name="target"/> is <see langword="null"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Streaming.cs" region="load-into"/>
    /// </example>
    public static void LoadInto<TPixel>(Stream stream, Raster<TPixel> target, EgamiContext? context = null, ReaderOptions? options = null)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(target);
        using TraceSpan span = Tracer.Start(Tracer.Load, stream);
        try
        {
            LoadIntoCore(stream, target, context, options);
            span.Tag(target);
        }
        catch (Exception e) when (span.Fail(e))
        {
            throw;
        }
    }

    private static void LoadIntoCore<TPixel>(Stream stream, Raster<TPixel> target, EgamiContext? context, ReaderOptions? options)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        using RasterDecoder decoder = RasterDecoder.Open(stream, context, options, owned: null);
        decoder.CheckSize(target, nameof(target));
        Metadata.FrameMetadata frame = decoder.ReadFrame(target) ?? throw new ArgumentException("The options select no frame.", nameof(options));
        target.Metadata.ReplaceWith(decoder.Metadata.Copy());
        target.Metadata.FormatName ??= decoder.Info.Format.Name;
        Metadata.FrameMetadata first = target.Frames[0].Metadata;
        first.Delay = frame.Delay;
        first.Disposal = frame.Disposal;
        first.Blend = frame.Blend;
        first.Bounds = frame.Bounds;
        first.FormatDetails = frame.FormatDetails;
    }

    /// <summary>Decodes an image file into a raster the caller already has. See <see cref="LoadInto{TPixel}(Stream, Raster{TPixel}, EgamiContext?, ReaderOptions?)"/>.</summary>
    /// <typeparam name="TPixel">The target's pixel type.</typeparam>
    /// <param name="path">The file path.</param>
    /// <param name="target">Where to decode: the size the image decodes to. Only its first frame is written.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="options">How to read, or <see langword="null"/> for <see cref="ReaderOptions.Default"/>.</param>
    /// <exception cref="ArgumentException"><paramref name="target"/> is not the size the image decodes to; the message names both sizes.</exception>
    /// <exception cref="UnsupportedFormatException">No registered format matches the data.</exception>
    /// <exception cref="CorruptDataException">The data breaks the format's rules.</exception>
    /// <exception cref="LimitExceededException">The image breaks a safety limit.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> or <paramref name="target"/> is <see langword="null"/>.</exception>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="IOException">The file cannot be read.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Streaming.cs" region="load-into"/>
    /// </example>
    public static void LoadInto<TPixel>(string path, Raster<TPixel> target, EgamiContext? context = null, ReaderOptions? options = null)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        using FileStream stream = OpenRead(path);
        LoadInto(stream, target, context, options);
    }

    /// <summary>Decodes an image from bytes in memory into a raster the caller already has. See <see cref="LoadInto{TPixel}(Stream, Raster{TPixel}, EgamiContext?, ReaderOptions?)"/>.</summary>
    /// <typeparam name="TPixel">The target's pixel type.</typeparam>
    /// <param name="data">The encoded image.</param>
    /// <param name="target">Where to decode: the size the image decodes to. Only its first frame is written.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="options">How to read, or <see langword="null"/> for <see cref="ReaderOptions.Default"/>.</param>
    /// <exception cref="ArgumentException"><paramref name="target"/> is not the size the image decodes to; the message names both sizes.</exception>
    /// <exception cref="UnsupportedFormatException">No registered format matches the data.</exception>
    /// <exception cref="CorruptDataException">The data breaks the format's rules.</exception>
    /// <exception cref="LimitExceededException">The image breaks a safety limit.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="target"/> is <see langword="null"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Streaming.cs" region="load-into"/>
    /// </example>
    public static void LoadInto<TPixel>(ReadOnlyMemory<byte> data, Raster<TPixel> target, EgamiContext? context = null, ReaderOptions? options = null)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        using MemoryStream stream = AsStream(data);
        LoadInto(stream, target, context, options);
    }

    /// <summary>
    /// Reads the encoded image asynchronously. A stream that cannot seek, such as an upload, is decoded 256 KB at a time as it
    /// arrives, so decoding overlaps the wait and only the bytes since the decode's last step are held, not the whole file. A
    /// seekable stream, and formats from plugins, files decoded into a buffer first (such as bottom-up BMP) and progressive JPEG,
    /// are read whole and then decoded; the bytes held count against <see cref="SafetyLimits.MaxTotalBytes"/>. Decoding itself is
    /// synchronous, since it is CPU-bound.
    /// </summary>
    /// <param name="stream">The encoded image.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="options">How to read, or <see langword="null"/> for <see cref="ReaderOptions.Default"/>.</param>
    /// <param name="cancellationToken">Cancels reading and, between rows, decoding.</param>
    /// <returns>The raster. The caller must dispose it.</returns>
    /// <exception cref="UnsupportedFormatException">No registered format matches the data.</exception>
    /// <exception cref="CorruptDataException">The data breaks the format's rules.</exception>
    /// <exception cref="LimitExceededException">The image breaks a safety limit.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/GettingStarted.cs" region="async"/>
    /// </example>
    public static Task<Raster> LoadAsync(Stream stream, EgamiContext? context = null, ReaderOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return FormatPipeline.LoadAsync(stream, context ?? EgamiContext.Default, options ?? ReaderOptions.Default, cancellationToken);
    }

    /// <summary>Loads an image file asynchronously. See <see cref="LoadAsync(Stream, EgamiContext?, ReaderOptions?, CancellationToken)"/>.</summary>
    /// <param name="path">The file path.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="options">How to read, or <see langword="null"/> for <see cref="ReaderOptions.Default"/>.</param>
    /// <param name="cancellationToken">Cancels reading and decoding.</param>
    /// <returns>The raster. The caller must dispose it.</returns>
    /// <exception cref="UnsupportedFormatException">No registered format matches the data.</exception>
    /// <exception cref="CorruptDataException">The data breaks the format's rules.</exception>
    /// <exception cref="LimitExceededException">The image breaks a safety limit.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="IOException">The file cannot be read.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/GettingStarted.cs" region="async"/>
    /// </example>
    public static async Task<Raster> LoadAsync(string path, EgamiContext? context = null, ReaderOptions? options = null, CancellationToken cancellationToken = default)
    {
        FileStream stream = OpenRead(path, async: true);
        await using (stream.ConfigureAwait(false))
        {
            return WorldFileSidecar.Attach(path, await LoadAsync(stream, context, options, cancellationToken).ConfigureAwait(false), context, options);
        }
    }

    /// <summary>Reads the encoded image asynchronously, decoding it as <typeparamref name="TPixel"/> as it arrives. See <see cref="LoadAsync(Stream, EgamiContext?, ReaderOptions?, CancellationToken)"/>.</summary>
    /// <typeparam name="TPixel">The pixel type to produce.</typeparam>
    /// <param name="stream">The encoded image.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="options">How to read, or <see langword="null"/> for <see cref="ReaderOptions.Default"/>.</param>
    /// <param name="cancellationToken">Cancels reading and decoding.</param>
    /// <returns>The raster. The caller must dispose it.</returns>
    /// <exception cref="UnsupportedFormatException">No registered format matches the data.</exception>
    /// <exception cref="CorruptDataException">The data breaks the format's rules.</exception>
    /// <exception cref="LimitExceededException">The image breaks a safety limit.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/GettingStarted.cs" region="async"/>
    /// </example>
    public static Task<Raster<TPixel>> LoadAsync<TPixel>(Stream stream, EgamiContext? context = null, ReaderOptions? options = null, CancellationToken cancellationToken = default)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        ArgumentNullException.ThrowIfNull(stream);
        return FormatPipeline.LoadAsync<TPixel>(stream, context ?? EgamiContext.Default, options ?? ReaderOptions.Default, cancellationToken);
    }

    /// <summary>Loads an image file asynchronously as <typeparamref name="TPixel"/>.</summary>
    /// <typeparam name="TPixel">The pixel type to produce.</typeparam>
    /// <param name="path">The file path.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="options">How to read, or <see langword="null"/> for <see cref="ReaderOptions.Default"/>.</param>
    /// <param name="cancellationToken">Cancels reading and decoding.</param>
    /// <returns>The raster. The caller must dispose it.</returns>
    /// <exception cref="UnsupportedFormatException">No registered format matches the data.</exception>
    /// <exception cref="CorruptDataException">The data breaks the format's rules.</exception>
    /// <exception cref="LimitExceededException">The image breaks a safety limit.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="IOException">The file cannot be read.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/GettingStarted.cs" region="async"/>
    /// </example>
    public static async Task<Raster<TPixel>> LoadAsync<TPixel>(string path, EgamiContext? context = null, ReaderOptions? options = null, CancellationToken cancellationToken = default)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        FileStream stream = OpenRead(path, async: true);
        await using (stream.ConfigureAwait(false))
        {
            return WorldFileSidecar.Attach(path, await LoadAsync<TPixel>(stream, context, options, cancellationToken).ConfigureAwait(false), context, options);
        }
    }

    /// <summary>
    /// Reads only the header: format, size, natural pixel layout, frame count when cheap, metadata presence and the estimated memory
    /// a full load would allocate. No pixel memory is allocated.
    /// </summary>
    /// <param name="stream">The encoded image. A seekable stream ends just past the bytes read.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="options">
    /// Reader options, or <see langword="null"/> for the defaults. <see cref="ReaderOptions.MinimumSize"/> lowers the estimate for
    /// formats that can decode at a smaller scale, and <see cref="ReaderOptions.Recovery"/> applies to the header.
    /// </param>
    /// <returns>What the header says.</returns>
    /// <exception cref="UnsupportedFormatException">No registered format matches the data.</exception>
    /// <exception cref="CorruptDataException">The header breaks the format's rules.</exception>
    /// <exception cref="LimitExceededException">The header breaks a safety limit, such as the metadata size.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Cookbook.cs" region="read-size"/>
    /// </example>
    public static RasterInfo Probe(Stream stream, EgamiContext? context = null, ReaderOptions? options = null)
    {
        return FormatPipeline.Probe(stream, context ?? EgamiContext.Default, options ?? ReaderOptions.Default, CancellationToken.None);
    }

    /// <summary>Reads only the header of an image file. See <see cref="Probe(Stream, EgamiContext?, ReaderOptions?)"/>.</summary>
    /// <param name="path">The file path.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="options">
    /// Reader options, or <see langword="null"/> for the defaults. <see cref="ReaderOptions.MinimumSize"/> lowers the estimate for
    /// formats that can decode at a smaller scale, and <see cref="ReaderOptions.Recovery"/> applies to the header.
    /// </param>
    /// <returns>What the header says.</returns>
    /// <exception cref="UnsupportedFormatException">No registered format matches the data.</exception>
    /// <exception cref="CorruptDataException">The header breaks the format's rules.</exception>
    /// <exception cref="LimitExceededException">The header breaks a safety limit, such as the metadata size.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="IOException">The file cannot be read.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Cookbook.cs" region="read-size"/>
    /// </example>
    public static RasterInfo Probe(string path, EgamiContext? context = null, ReaderOptions? options = null)
    {
        RasterInfo info;
        using (FileStream stream = OpenRead(path))
        {
            info = Probe(stream, context, options);
        }

        return WorldFileSidecar.Attach(path, info, context, options);
    }

    /// <summary>Reads only the header of an image in memory. See <see cref="Probe(Stream, EgamiContext?, ReaderOptions?)"/>.</summary>
    /// <param name="data">The encoded image.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="options">
    /// Reader options, or <see langword="null"/> for the defaults. <see cref="ReaderOptions.MinimumSize"/> lowers the estimate for
    /// formats that can decode at a smaller scale, and <see cref="ReaderOptions.Recovery"/> applies to the header.
    /// </param>
    /// <returns>What the header says.</returns>
    /// <exception cref="UnsupportedFormatException">No registered format matches the data.</exception>
    /// <exception cref="CorruptDataException">The header breaks the format's rules.</exception>
    /// <exception cref="LimitExceededException">The header breaks a safety limit, such as the metadata size.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Cookbook.cs" region="read-size"/>
    /// </example>
    public static RasterInfo Probe(ReadOnlyMemory<byte> data, EgamiContext? context = null, ReaderOptions? options = null)
    {
        using MemoryStream stream = AsStream(data);
        return Probe(stream, context, options);
    }

    /// <summary>
    /// Reads the header asynchronously, reading only as much of the stream as the header needs (at least 64 KB, or all of it if
    /// shorter). See <see cref="Probe(Stream, EgamiContext?, ReaderOptions?)"/>.
    /// </summary>
    /// <param name="stream">The encoded image.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="options">
    /// Reader options, or <see langword="null"/> for the defaults. <see cref="ReaderOptions.MinimumSize"/> lowers the estimate for
    /// formats that can decode at a smaller scale, and <see cref="ReaderOptions.Recovery"/> applies to the header.
    /// </param>
    /// <param name="cancellationToken">Cancels reading.</param>
    /// <returns>What the header says.</returns>
    /// <exception cref="UnsupportedFormatException">No registered format matches the data.</exception>
    /// <exception cref="CorruptDataException">The header breaks the format's rules.</exception>
    /// <exception cref="LimitExceededException">The header breaks a safety limit, such as the metadata size.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ApiExamples.cs" region="probe-async"/>
    /// </example>
    public static Task<RasterInfo> ProbeAsync(Stream stream, EgamiContext? context = null, ReaderOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        context ??= EgamiContext.Default;
        return FormatPipeline.ProbeAsync(stream, context, options ?? ReaderOptions.Default, cancellationToken);
    }

    /// <summary>Reads the header of an image file asynchronously. See <see cref="Probe(Stream, EgamiContext?, ReaderOptions?)"/>.</summary>
    /// <param name="path">The file path.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="options">
    /// Reader options, or <see langword="null"/> for the defaults. <see cref="ReaderOptions.MinimumSize"/> lowers the estimate for
    /// formats that can decode at a smaller scale, and <see cref="ReaderOptions.Recovery"/> applies to the header.
    /// </param>
    /// <param name="cancellationToken">Cancels reading.</param>
    /// <returns>What the header says.</returns>
    /// <exception cref="UnsupportedFormatException">No registered format matches the data.</exception>
    /// <exception cref="CorruptDataException">The header breaks the format's rules.</exception>
    /// <exception cref="LimitExceededException">The header breaks a safety limit, such as the metadata size.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="IOException">The file cannot be read.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ApiExamples.cs" region="probe-async"/>
    /// </example>
    public static async Task<RasterInfo> ProbeAsync(string path, EgamiContext? context = null, ReaderOptions? options = null, CancellationToken cancellationToken = default)
    {
        FileStream stream = OpenRead(path, async: true);
        await using (stream.ConfigureAwait(false))
        {
            return WorldFileSidecar.Attach(path, await ProbeAsync(stream, context, options, cancellationToken).ConfigureAwait(false), context, options);
        }
    }

    /// <summary>Encodes the raster in <paramref name="format"/>. The raster is not changed.</summary>
    /// <param name="stream">Where to write, from its current position. It is left open.</param>
    /// <param name="format">The format.</param>
    /// <param name="options">The format's options, or <see langword="null"/> for its defaults.</param>
    /// <exception cref="UnsupportedFormatException">The format has no writer.</exception>
    /// <exception cref="ObjectDisposedException">The raster has been disposed.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Formats.cs" region="png"/>
    /// </example>
    public void Save(Stream stream, FormatInfo format, WriterOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(format);
        using TraceSpan span = Tracer.Start(Tracer.Save, stream);
        span.Tag(this, format.Name);
        try
        {
            WriterOptions used = options ?? WriterOptions.Default;
            if (used.ContentCredentials is { } signing)
            {
                SaveSignedAsync(
                    this, Context, stream, signing, e =>
                    {
                        FormatPipeline.Save(e, format, used, WriteWith);
                        return Task.CompletedTask;
                    },
                    sync: true, CancellationToken.None).GetAwaiter().GetResult();
                return;
            }

            FormatPipeline.Save(stream, format, used, WriteWith);
        }
        catch (Exception e) when (span.Fail(e))
        {
            throw;
        }
    }

    /// <summary>Encodes the raster as <see cref="Save(Stream, FormatInfo, WriterOptions?)"/> does, but does not sign it (the caller signs what it makes of this).</summary>
    internal void SaveUnsigned(Stream stream, FormatInfo format, WriterOptions? options)
    {
        FormatPipeline.Save(stream, format, options ?? WriterOptions.Default, WriteWith);
    }

    /// <summary>
    /// Encodes the raster in <paramref name="format"/> as <see cref="Save(Stream, FormatInfo, WriterOptions?)"/> does, reporting how
    /// far it has come and stopping when <paramref name="cancellationToken"/> is canceled.
    /// </summary>
    /// <param name="stream">Where to write, from its current position. It is left open.</param>
    /// <param name="format">The format.</param>
    /// <param name="options">The format's options, or <see langword="null"/> for its defaults.</param>
    /// <param name="progress">Gets <see cref="SaveProgress"/> reports, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the encode between bands of rows, and inside the codecs that count their own work.</param>
    /// <exception cref="UnsupportedFormatException">The format has no writer.</exception>
    /// <exception cref="ObjectDisposedException">The raster has been disposed.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/GettingStarted.cs" region="save-progress"/>
    /// </example>
    public void Save(Stream stream, FormatInfo format, WriterOptions? options, IProgress<SaveProgress>? progress, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(format);
        SaveReporter? reporter = SaveReporter.For(progress, cancellationToken);
        if (reporter is null)
        {
            Save(stream, format, options);
            return;
        }

        using (reporter.Enter(stream))
        {
            Save(stream, format, options);
        }

        reporter.Finish();
    }

    /// <summary>
    /// Encodes the raster in the named format, reporting progress. See
    /// <see cref="Save(Stream, FormatInfo, WriterOptions?, IProgress{SaveProgress}?, CancellationToken)"/>.
    /// </summary>
    /// <param name="stream">Where to write, from its current position. It is left open.</param>
    /// <param name="formatNameOrExtension">The format's name or one of its extensions, ignoring case.</param>
    /// <param name="options">The format's options, or <see langword="null"/> for its defaults.</param>
    /// <param name="progress">Gets <see cref="SaveProgress"/> reports, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the encode between bands of rows, and inside the codecs that count their own work.</param>
    /// <exception cref="UnsupportedFormatException">No registered format matches, or it has no writer.</exception>
    /// <exception cref="ObjectDisposedException">The raster has been disposed.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/GettingStarted.cs" region="save-progress"/>
    /// </example>
    public void Save(Stream stream, string formatNameOrExtension, WriterOptions? options, IProgress<SaveProgress>? progress, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(formatNameOrExtension);
        Save(stream, FormatPipeline.FormatForName(Context, formatNameOrExtension), options, progress, cancellationToken);
    }

    /// <summary>Encodes the raster in the registered format with this name or file extension, such as "PNG" or ".png".</summary>
    /// <param name="stream">Where to write, from its current position. It is left open.</param>
    /// <param name="formatNameOrExtension">The format's name or one of its extensions, ignoring case.</param>
    /// <param name="options">The format's options, or <see langword="null"/> for its defaults.</param>
    /// <exception cref="UnsupportedFormatException">No registered format matches, or it has no writer.</exception>
    /// <exception cref="ObjectDisposedException">The raster has been disposed.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Formats.cs" region="png"/>
    /// </example>
    public void Save(Stream stream, string formatNameOrExtension, WriterOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(formatNameOrExtension);
        Save(stream, FormatPipeline.FormatForName(Context, formatNameOrExtension), options);
    }

    /// <summary>
    /// Encodes the raster to a file, choosing the format from the file extension. An existing file is replaced.
    /// If encoding fails, the partly written file is deleted. For Netpbm, the extension also chooses the variant when
    /// <see cref="Formats.Pnm.PnmWriterOptions.Kind"/> is <see cref="Formats.Pnm.PnmKind.Auto"/>: .pbm, .pgm, .ppm, .pam or .pfm.
    /// </summary>
    /// <param name="path">The file path.</param>
    /// <param name="options">The format's options, or <see langword="null"/> for its defaults.</param>
    /// <exception cref="UnsupportedFormatException">No registered format uses the extension, or it has no writer.</exception>
    /// <exception cref="ObjectDisposedException">The raster has been disposed.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    /// <exception cref="IOException">The file cannot be written.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Formats.cs" region="png"/>
    /// </example>
    public void Save(string path, WriterOptions? options = null)
    {
        FormatInfo format = FormatPipeline.FormatForPath(Context, path);
        WriterOptions? asked = options;
        options = FormatPipeline.OptionsForPath(format, path, options);
        CheckSave(format);
        WriteFile(path, stream => Save(stream, format, options), options);
        WorldFileSidecar.Write(path, Metadata, asked);
    }

    /// <summary>
    /// Encodes the raster to a file as <see cref="Save(string, WriterOptions?)"/> does, reporting progress. If the save fails or is
    /// canceled, the partly written file is deleted.
    /// </summary>
    /// <param name="path">The file path.</param>
    /// <param name="options">The format's options, or <see langword="null"/> for its defaults.</param>
    /// <param name="progress">Gets <see cref="SaveProgress"/> reports, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the encode between bands of rows, and inside the codecs that count their own work.</param>
    /// <exception cref="UnsupportedFormatException">No registered format uses the extension, or it has no writer.</exception>
    /// <exception cref="ObjectDisposedException">The raster has been disposed.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    /// <exception cref="IOException">The file cannot be written.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/GettingStarted.cs" region="save-progress"/>
    /// </example>
    public void Save(string path, WriterOptions? options, IProgress<SaveProgress>? progress, CancellationToken cancellationToken = default)
    {
        FormatInfo format = FormatPipeline.FormatForPath(Context, path);
        WriterOptions? asked = options;
        options = FormatPipeline.OptionsForPath(format, path, options);
        CheckSave(format, cancellationToken);
        WriteFile(path, stream => Save(stream, format, options, progress, cancellationToken), options);
        WorldFileSidecar.Write(path, Metadata, asked);
    }

    /// <summary>
    /// Encodes the raster into a pooled buffer, then writes it to <paramref name="stream"/> asynchronously.
    /// See <see cref="Save(Stream, FormatInfo, WriterOptions?)"/>.
    /// </summary>
    /// <param name="stream">Where to write. It is left open.</param>
    /// <param name="format">The format.</param>
    /// <param name="options">The format's options, or <see langword="null"/> for its defaults.</param>
    /// <param name="cancellationToken">Cancels before encoding and while writing.</param>
    /// <returns>A task that completes when the data is written.</returns>
    /// <exception cref="UnsupportedFormatException">No registered format matches, or it has no writer.</exception>
    /// <exception cref="ObjectDisposedException">The raster has been disposed.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/GettingStarted.cs" region="async"/>
    /// </example>
    public async Task SaveAsync(Stream stream, FormatInfo format, WriterOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(format);
        cancellationToken.ThrowIfCancellationRequested();
        await FormatPipeline.SaveAsync(this, stream, format, options ?? WriterOptions.Default, null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Encodes the raster and writes it to <paramref name="stream"/> asynchronously, reporting progress. See
    /// <see cref="SaveAsync(Stream, FormatInfo, WriterOptions?, CancellationToken)"/>.
    /// </summary>
    /// <param name="stream">Where to write. It is left open.</param>
    /// <param name="format">The format.</param>
    /// <param name="options">The format's options, or <see langword="null"/> for its defaults.</param>
    /// <param name="progress">Gets <see cref="SaveProgress"/> reports, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the encode between bands of rows, inside the codecs that count their own work, and while writing.</param>
    /// <returns>A task that completes when the data is written.</returns>
    /// <exception cref="UnsupportedFormatException">No registered format matches, or it has no writer.</exception>
    /// <exception cref="ObjectDisposedException">The raster has been disposed.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/GettingStarted.cs" region="save-progress"/>
    /// </example>
    public async Task SaveAsync(Stream stream, FormatInfo format, WriterOptions? options, IProgress<SaveProgress>? progress, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(format);
        cancellationToken.ThrowIfCancellationRequested();
        SaveReporter? reporter = SaveReporter.For(progress, cancellationToken);
        await FormatPipeline.SaveAsync(this, stream, format, options ?? WriterOptions.Default, reporter, cancellationToken).ConfigureAwait(false);
        reporter?.Finish();
    }

    /// <summary>Encodes the raster in the named format and writes it asynchronously, reporting progress.</summary>
    /// <param name="stream">Where to write. It is left open.</param>
    /// <param name="formatNameOrExtension">The format's name or one of its extensions, ignoring case.</param>
    /// <param name="options">The format's options, or <see langword="null"/> for its defaults.</param>
    /// <param name="progress">Gets <see cref="SaveProgress"/> reports, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the encode between bands of rows, inside the codecs that count their own work, and while writing.</param>
    /// <returns>A task that completes when the data is written.</returns>
    /// <exception cref="UnsupportedFormatException">No registered format matches, or it has no writer.</exception>
    /// <exception cref="ObjectDisposedException">The raster has been disposed.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/GettingStarted.cs" region="save-progress"/>
    /// </example>
    public Task SaveAsync(Stream stream, string formatNameOrExtension, WriterOptions? options, IProgress<SaveProgress>? progress, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(formatNameOrExtension);
        return SaveAsync(stream, FormatPipeline.FormatForName(Context, formatNameOrExtension), options, progress, cancellationToken);
    }

    /// <summary>
    /// Encodes the raster to a file asynchronously, reporting progress. If the save fails or is canceled, the partly written file
    /// is deleted.
    /// </summary>
    /// <param name="path">The file path.</param>
    /// <param name="options">The format's options, or <see langword="null"/> for its defaults.</param>
    /// <param name="progress">Gets <see cref="SaveProgress"/> reports, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the encode between bands of rows, inside the codecs that count their own work, and while writing.</param>
    /// <returns>A task that completes when the file is written.</returns>
    /// <exception cref="UnsupportedFormatException">No registered format matches, or it has no writer.</exception>
    /// <exception cref="ObjectDisposedException">The raster has been disposed.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    /// <exception cref="IOException">The file cannot be written.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/GettingStarted.cs" region="save-progress"/>
    /// </example>
    public async Task SaveAsync(string path, WriterOptions? options, IProgress<SaveProgress>? progress, CancellationToken cancellationToken = default)
    {
        FormatInfo format = FormatPipeline.FormatForPath(Context, path);
        WriterOptions? asked = options;
        options = FormatPipeline.OptionsForPath(format, path, options);
        CheckSave(format, cancellationToken);
        await WriteFileAsync(path, stream => SaveAsync(stream, format, options, progress, cancellationToken), options).ConfigureAwait(false);

        WorldFileSidecar.Write(path, Metadata, asked);
    }

    /// <summary>Encodes the raster in the named format and writes it asynchronously.</summary>
    /// <param name="stream">Where to write. It is left open.</param>
    /// <param name="formatNameOrExtension">The format's name or one of its extensions, ignoring case.</param>
    /// <param name="options">The format's options, or <see langword="null"/> for its defaults.</param>
    /// <param name="cancellationToken">Cancels before encoding and while writing.</param>
    /// <returns>A task that completes when the data is written.</returns>
    /// <exception cref="UnsupportedFormatException">No registered format matches, or it has no writer.</exception>
    /// <exception cref="ObjectDisposedException">The raster has been disposed.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/GettingStarted.cs" region="async"/>
    /// </example>
    public Task SaveAsync(Stream stream, string formatNameOrExtension, WriterOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(formatNameOrExtension);
        return SaveAsync(stream, FormatPipeline.FormatForName(Context, formatNameOrExtension), options, cancellationToken);
    }

    /// <summary>Encodes the raster to a file asynchronously, choosing the format from the file extension.</summary>
    /// <param name="path">The file path.</param>
    /// <param name="options">The format's options, or <see langword="null"/> for its defaults.</param>
    /// <param name="cancellationToken">Cancels before encoding and while writing.</param>
    /// <returns>A task that completes when the file is written.</returns>
    /// <exception cref="UnsupportedFormatException">No registered format matches, or it has no writer.</exception>
    /// <exception cref="ObjectDisposedException">The raster has been disposed.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    /// <exception cref="IOException">The file cannot be written.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/GettingStarted.cs" region="async"/>
    /// </example>
    public async Task SaveAsync(string path, WriterOptions? options = null, CancellationToken cancellationToken = default)
    {
        FormatInfo format = FormatPipeline.FormatForPath(Context, path);
        WriterOptions? asked = options;
        options = FormatPipeline.OptionsForPath(format, path, options);
        CheckSave(format, cancellationToken);
        await WriteFileAsync(path, stream => SaveAsync(stream, format, options, cancellationToken), options).ConfigureAwait(false);

        WorldFileSidecar.Write(path, Metadata, asked);
    }

    internal static FileStream OpenRead(string path, bool async = false)
    {
        ArgumentNullException.ThrowIfNull(path);
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, async ? FileOptions.Asynchronous | FileOptions.SequentialScan : FileOptions.SequentialScan);
    }

    internal static MemoryStream AsStream(ReadOnlyMemory<byte> data)
    {
        return System.Runtime.InteropServices.MemoryMarshal.TryGetArray(data, out ArraySegment<byte> segment)
            ? new MemoryStream(segment.Array!, segment.Offset, segment.Count, writable: false, publiclyVisible: true)
            : new MemoryStream(data.ToArray(), 0, data.Length, writable: false, publiclyVisible: true);
    }

    // What a save refuses before it writes anything, checked before the file at the path is opened: a save that cannot start leaves
    // the file that is there as it was.
    private void CheckSave(FormatInfo format, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        _ = FormatPipeline.WriterFor(format);
        cancellationToken.ThrowIfCancellationRequested();
    }

    internal static void WriteFile(string path, Action<Stream> write, WriterOptions? options = null)
    {
        // A file that is signed as it is saved may be signed from the file it replaces (C2paSaveSigning.ParentPath): it is written
        // beside the target and replaces it only when it is whole, so a failure leaves what was there.
        bool beside = options?.ContentCredentials is not null;
        string target = beside ? TemporaryBeside(path) : path;

        // Outside the try: a file that cannot be opened has not been written to, so it must not be deleted.
        FileStream stream = beside ? ReplacementFile.Create(target, path) : new(target, FileMode.Create, FileAccess.Write, FileShare.None);
        try
        {
            using (stream)
            {
                write(stream);
            }
        }
        catch
        {
            File.Delete(target);
            throw;
        }

        // Outside the try: a failed replace tidies up after itself.
        if (beside)
        {
            ReplaceWithTemporary(target, path);
        }
    }

    /// <summary>Writes a file as <see cref="WriteFile(string, Action{Stream}, WriterOptions?)"/> does, asynchronously.</summary>
    internal static async Task WriteFileAsync(string path, Func<Stream, Task> write, WriterOptions? options)
    {
        bool beside = options?.ContentCredentials is not null;
        string target = beside ? TemporaryBeside(path) : path;
        FileStream stream = beside
            ? ReplacementFile.Create(target, path, options: FileOptions.Asynchronous)
            : new(target, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous);
        try
        {
            await using (stream.ConfigureAwait(false))
            {
                await write(stream).ConfigureAwait(false);
            }
        }
        catch
        {
            File.Delete(target);
            throw;
        }

        if (beside)
        {
            ReplaceWithTemporary(target, path);
        }
    }

    /// <summary>Returns a name for a file in the folder of <paramref name="path"/>, to be written whole before it takes the place of <paramref name="path"/>.</summary>
    internal static string TemporaryBeside(string path)
    {
        string full = LinkTarget(path);
        return Path.Combine(Path.GetDirectoryName(full)!, Path.GetFileName(full) + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp");
    }

    // The file a replacement is made for: a symbolic link keeps pointing where it did, and the file it names is the one replaced.
    private static string LinkTarget(string path)
    {
        string full = Path.GetFullPath(path);
        return File.Exists(full) && File.ResolveLinkTarget(full, returnFinalTarget: true) is FileSystemInfo target ? target.FullName : full;
    }

    /// <summary>Puts the finished <paramref name="temporary"/> file in the place of <paramref name="path"/>, which may not exist yet.</summary>
    /// <remarks><paramref name="replace"/> stands in for <see cref="File.Replace(string, string, string?)"/> where given.</remarks>
    internal static void ReplaceWithTemporary(string temporary, string path, Action<string, string>? replace = null)
    {
        string full = LinkTarget(path);
        bool existed = File.Exists(full);
        try
        {
            if (existed)
            {
                ReplacementFile.KeepMode(temporary, full);
                if (replace is null)
                {
                    File.Replace(temporary, full, null);
                }
                else
                {
                    replace(temporary, full);
                }
            }
            else
            {
                File.Move(temporary, full);
            }
        }
        catch
        {
            // A replace that fails part way may have taken the target away: the new file is then kept.
            if (!existed || File.Exists(full))
            {
                File.Delete(temporary);
            }

            throw;
        }
    }
}

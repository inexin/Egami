using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Text.Json;

using Egami.AnimationFrameDrawing;
using Egami.Drawing;
using Egami.Pixels;
using Egami.VectorFormats.Lottie;

namespace Egami.VectorFormats;

/// <summary>
/// A Lottie animation (specification 1.0.1), loaded once and drawn at any moment and size. It does not change once loaded, so
/// threads may draw from one at the same time. Expressions are not run, and nothing outside the file is opened unless
/// <see cref="LottieLoadOptions.Resolver"/> allows it; what is skipped is in <see cref="Warnings"/>.
/// </summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/VectorFormats.cs" region="lottie"/>
/// </example>
public sealed class LottieAnimation
{
    /// <summary>The frame rate frames are drawn at when the file's is higher and none is asked for.</summary>
    private const double MaxDefaultRate = 30;

    private readonly Document _document;
    private readonly EgamiContext _context;

    private LottieAnimation(Document document, IReadOnlyList<EgamiDiagnostic> warnings, EgamiContext context, string[] animations, string[] themes, string? animation, string? theme)
    {
        AnimationIds = Array.AsReadOnly(animations);
        ThemeIds = Array.AsReadOnly(themes);
        AnimationId = animation;
        ThemeId = theme;
        _document = document;
        _context = context;
        Warnings = warnings;
        Markers = Array.AsReadOnly(document.Markers);
        SlotIds = Array.AsReadOnly(document.Slots);
    }

    /// <summary>Gets the animation's width and height in pixels.</summary>
    public Vector2 Size => new(_document.Width, _document.Height);

    /// <summary>Gets the frames a second the animation was made at.</summary>
    public double FrameRate => _document.FrameRate;

    /// <summary>Gets how long one run of the animation lasts.</summary>
    public TimeSpan Duration => TimeSpan.FromSeconds(Math.Clamp(((double)_document.OutPoint - _document.InPoint) / _document.FrameRate, 0, 1e9));

    /// <summary>Gets the animation's name, empty when the file gives none.</summary>
    public string Name => _document.Name;

    /// <summary>Gets the specification version the file states, as 10001 for 1.0.1, or <see langword="null"/>.</summary>
    public int? SpecVersion => _document.SpecVersion;

    /// <summary>Gets the named moments of the animation.</summary>
    public IReadOnlyList<LottieMarker> Markers { get; }

    /// <summary>Gets the names of the file's slots, the values it lets a theme replace.</summary>
    public IReadOnlyList<string> SlotIds { get; }

    /// <summary>Gets the ids of the animations a .lottie package holds, in its order; empty for a .json or .tgs file.</summary>
    public IReadOnlyList<string> AnimationIds { get; }

    /// <summary>Gets the ids of a .lottie package's themes; empty for a .json or .tgs file.</summary>
    public IReadOnlyList<string> ThemeIds { get; }

    /// <summary>Gets the id of the animation loaded from a .lottie package, or <see langword="null"/> for a .json or .tgs file.</summary>
    public string? AnimationId { get; }

    /// <summary>Gets the id of the theme applied, or <see langword="null"/> when none is.</summary>
    public string? ThemeId { get; }

    /// <summary>Gets what the load left out or changed.</summary>
    public IReadOnlyList<EgamiDiagnostic> Warnings { get; }

    /// <summary>Loads an animation from a file; relative picture names are resolved against its folder.</summary>
    /// <param name="path">The file.</param>
    /// <param name="options">How to load, or <see langword="null"/> for the defaults.</param>
    /// <returns>The animation.</returns>
    /// <exception cref="CorruptDataException">The file is not a Lottie animation.</exception>
    /// <exception cref="LimitExceededException">The file passes a safety limit.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/VectorFormats.cs" region="lottie"/>
    /// </example>
    public static LottieAnimation Load(string path, LottieLoadOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        options ??= LottieLoadOptions.Default;
        options = options with { BaseUri = options.BaseUri ?? new Uri(System.IO.Path.GetFullPath(path)) };
        using FileStream stream = File.OpenRead(path);
        return Load(stream, options);
    }

    /// <summary>Loads an animation from a stream.</summary>
    /// <param name="stream">The stream, read to its end.</param>
    /// <param name="options">How to load, or <see langword="null"/> for the defaults.</param>
    /// <returns>The animation.</returns>
    /// <exception cref="CorruptDataException">The data is not a Lottie animation.</exception>
    /// <exception cref="LimitExceededException">The data passes a safety limit.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/VectorFormats.cs" region="lottie-resolver"/>
    /// </example>
    public static LottieAnimation Load(Stream stream, LottieLoadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        options ??= LottieLoadOptions.Default;
        return Read(VectorDrawing.ReadAll(stream, options.EffectiveContext.Limits), options);
    }

    /// <summary>Loads an animation from memory.</summary>
    /// <param name="data">The file's bytes.</param>
    /// <param name="options">How to load, or <see langword="null"/> for the defaults.</param>
    /// <returns>The animation.</returns>
    /// <exception cref="CorruptDataException">The data is not a Lottie animation.</exception>
    /// <exception cref="LimitExceededException">The data passes a safety limit.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/VectorFormats.cs" region="lottie-frames"/>
    /// </example>
    public static LottieAnimation Load(ReadOnlyMemory<byte> data, LottieLoadOptions? options = null)
    {
        options ??= LottieLoadOptions.Default;
        SafetyLimits limits = options.EffectiveContext.Limits;
        if (data.Length > limits.MaxTotalBytes)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), limits.MaxTotalBytes, data.Length);
        }

        return Read(data, options);
    }

    /// <summary>Draws the moment <paramref name="time"/> of the animation into a rectangle of a canvas.</summary>
    /// <param name="canvas">The canvas, which keeps the drawing as vectors where it can.</param>
    /// <param name="destination">Where the animation's frame goes.</param>
    /// <param name="time">The moment; past the end, the last one.</param>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/VectorFormats.cs" region="lottie-draw"/>
    /// </example>
    public void Draw(Canvas canvas, RectF destination, TimeSpan time = default)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentOutOfRangeException.ThrowIfLessThan(time, TimeSpan.Zero);
        if (destination.IsEmpty)
        {
            return;
        }

        int count = canvas.Save();
        try
        {
            canvas.Translate(destination.X, destination.Y);
            canvas.Scale(destination.Width / _document.Width, destination.Height / _document.Height);
            canvas.ClipRect(new RectF(0, 0, _document.Width, _document.Height));
            new Renderer(_document).Draw(canvas, FrameAt(time), _context.Limits.MaxTotalBytes, LayerBytes(canvas));
        }
        finally
        {
            canvas.RestoreToCount(count);
        }
    }

    /// <summary>Rasterizes one moment of the animation.</summary>
    /// <typeparam name="TPixel">The pixel type.</typeparam>
    /// <param name="time">The moment; past the end, the last one.</param>
    /// <param name="options">How to rasterize, or <see langword="null"/> for the defaults.</param>
    /// <returns>The picture.</returns>
    /// <exception cref="LimitExceededException">The picture passes a safety limit.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/VectorFormats.cs" region="lottie"/>
    /// </example>
    public Raster<TPixel> Rasterize<TPixel>(TimeSpan time = default, LottieRenderOptions? options = null)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(time, TimeSpan.Zero);
        options ??= LottieRenderOptions.Default;
        EgamiContext context = options.Context ?? _context;
        (int width, int height) = PixelSize(options, context.Limits);
        return RasterizeAt<TPixel>(width, height, context, options, time);
    }

    /// <summary>Rasterizes the animation: a raster with a frame for each drawn moment, its delays and loop count set.</summary>
    /// <typeparam name="TPixel">The pixel type.</typeparam>
    /// <param name="options">Which frames and how, or <see langword="null"/> for the defaults.</param>
    /// <returns>The animation.</returns>
    /// <exception cref="LimitExceededException">The frames pass a safety limit.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/VectorFormats.cs" region="lottie-animation"/>
    /// </example>
    public Raster<TPixel> RasterizeAnimation<TPixel>(LottieAnimationOptions? options = null)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        options ??= LottieAnimationOptions.Default;
        LottieRenderOptions render = options.Render ?? LottieRenderOptions.Default;
        EgamiContext context = render.Context ?? _context;
        (int width, int height) = PixelSize(render, context.Limits);
        FramePlan plan = Plan(options);
        AnimationFrames.Check<TPixel>(plan.Count, plan.Count, width, height, context.Limits);
        return AnimationFrames.Collect(Frames<TPixel>(plan, width, height, context, render, options.MergeDuplicates), plan.Loops);
    }

    /// <summary>The frames of the animation one at a time, drawn as they are asked for; dispose each raster.</summary>
    /// <typeparam name="TPixel">The pixel type.</typeparam>
    /// <param name="options">Which frames and how, or <see langword="null"/> for the defaults.</param>
    /// <returns>The frames.</returns>
    /// <exception cref="LimitExceededException">The frames pass a safety limit.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/VectorFormats.cs" region="lottie-frames"/>
    /// </example>
    public IEnumerable<LottieFrame<TPixel>> RenderFrames<TPixel>(LottieAnimationOptions? options = null)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        options ??= LottieAnimationOptions.Default;
        LottieRenderOptions render = options.Render ?? LottieRenderOptions.Default;
        EgamiContext context = render.Context ?? _context;
        (int width, int height) = PixelSize(render, context.Limits);
        FramePlan plan = Plan(options);
        AnimationFrames.Check<TPixel>(plan.Count, Math.Min(plan.Count, AnimationFrames.Threads(plan.Count, context.MaxParallelism) + 1), width, height, context.Limits);
        return Wrap(Frames<TPixel>(plan, width, height, context, render, options.MergeDuplicates));
    }

    internal static LottieAnimation Read(ReadOnlyMemory<byte> data, LottieLoadOptions options, bool deliver = true)
    {
        EgamiContext context = options.EffectiveContext;
        LottieReport report = new();
        if (LottiePackage.IsGzip(data.Span))
        {
            data = LottiePackage.Gunzip(data, context.Limits);
        }

        using LottiePackage? package = LottiePackage.IsZip(data.Span) ? LottiePackage.Open(data, context.Limits) : null;
        PackagedAnimation? chosen = null;
        byte[]? theme = null;
        string? themeId = null;
        if (package is not null)
        {
            string wanted = options.AnimationId ?? package.Initial ?? package.Animations[0].Id;
            chosen = Array.Find(package.Animations, a => a.Id == wanted);
            if (chosen is null)
            {
                chosen = options.AnimationId is null ? package.Animations[0]
                    : throw new ArgumentException($"The package has no animation \"{wanted}\"; it has {Names(package.Animations.Select(a => a.Id))}.", nameof(options));
            }

            data = package.Animation(chosen.Id)
                ?? throw new CorruptDataException("Lottie", 0, "The manifest of the .lottie package names an animation it does not hold.");
            themeId = options.ThemeId ?? chosen.InitialTheme;
            if (string.IsNullOrEmpty(themeId))
            {
                themeId = null;
            }
            else
            {
                theme = package.Theme(themeId);
                if (theme is null)
                {
                    if (options.ThemeId is not null)
                    {
                        throw new ArgumentException($"The package has no theme \"{themeId}\"; it has {Names(package.Themes)}.", nameof(options));
                    }

                    report.Warn("Lottie.Theme", "The theme the package starts with is not in it.");
                    themeId = null;
                }
            }
        }
        else if (options.AnimationId is not null || !string.IsNullOrEmpty(options.ThemeId))
        {
            throw new ArgumentException("Only a .lottie package has animations and themes to choose from.", nameof(options));
        }

        Document document = Reader.Read(data, options, context, report, package, theme, chosen?.Id ?? "");
        if (deliver)
        {
            report.Deliver(context);
        }

        return new LottieAnimation(document, report.Warnings, context,
            package is null ? [] : [.. package.Animations.Select(a => a.Id)], package?.Themes ?? [], chosen?.Id, themeId);
    }

    private static string Names(IEnumerable<string> ids)
    {
        string names = string.Join(", ", ids.Take(20));
        return names.Length == 0 ? "none" : names;
    }

    /// <summary>
    /// Whether leading bytes are those of a Lottie file: a JSON object whose keys within them are Lottie's. That is the frame
    /// rate "fr" with two more top-level keys, or, where keys stand in alphabetical order and "fr" comes late, a layer with a
    /// transform "ks" or "ddd", or an asset with an "id" and a picture or layers.
    /// </summary>
    internal static bool Matches(ReadOnlySpan<byte> header)
    {
        // A caller may pass a whole file; only its start is searched.
        header = header[..Math.Min(header.Length, VectorFormat.Lottie.SignatureLength)];

        // A .tgs is gzipped Lottie, a .lottie package a ZIP.
        if (LottiePackage.IsGzip(header))
        {
            return MatchesJson(Unpacked(header.ToArray(), gzip: true));
        }

        return LottiePackage.IsZip(header) ? MatchesPackage(header) : MatchesJson(header);
    }

    // What the start of a compressed stream holds; the header may cut it anywhere.
    private static byte[] Unpacked(byte[] data, bool gzip, int offset = 0)
    {
        byte[] start = new byte[4096];
        int length = 0;
        try
        {
            using MemoryStream input = new(data, offset, data.Length - offset, writable: false);
            using Stream stream = gzip ? new GZipStream(input, CompressionMode.Decompress) : new DeflateStream(input, CompressionMode.Decompress);
            int read;
            while (length < start.Length && (read = stream.Read(start, length, start.Length - length)) > 0)
            {
                length += read;
            }
        }
        catch (InvalidDataException)
        {
        }

        return start[..length];
    }

    // Whether a ZIP's first local headers are a dotLottie package's: a manifest that lists animations, or a Lottie file in
    // one of its animation folders.
    private static bool MatchesPackage(ReadOnlySpan<byte> header)
    {
        for (int at = 0; at + 30 <= header.Length; at++)
        {
            int next = header[at..].IndexOf("PK\u0003\u0004"u8);
            if (next < 0 || at + next + 30 > header.Length)
            {
                break;
            }

            at += next;
            int method = BinaryPrimitives.ReadUInt16LittleEndian(header[(at + 8)..]);
            int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(header[(at + 26)..]);
            int extraLength = BinaryPrimitives.ReadUInt16LittleEndian(header[(at + 28)..]);
            if (at + 30 + nameLength > header.Length)
            {
                break;
            }

            ReadOnlySpan<byte> name = header.Slice(at + 30, nameLength);
            bool manifest = name.SequenceEqual("manifest.json"u8);
            bool animation = (name.StartsWith("a/"u8) || name.StartsWith("animations/"u8)) && name.EndsWith(".json"u8);
            int data = at + 30 + nameLength + extraLength;
            if ((manifest || animation) && data < header.Length && method is 0 or 8)
            {
                byte[] content = method == 8 ? Unpacked(header.ToArray(), gzip: false, data) : header[data..].ToArray();
                if (manifest ? content.AsSpan().IndexOf("\"animations\""u8) >= 0 : MatchesJson(content))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool MatchesJson(ReadOnlySpan<byte> header)
    {
        if (header.StartsWith("\uFEFF"u8))
        {
            header = header[3..];
        }

        ReadOnlySpan<byte> text = header.TrimStart(" \t\r\n"u8);
        if (text.IsEmpty || text[0] != (byte)'{')
        {
            return false;
        }

        // The header may stop anywhere; a reader told more is coming stops there without an error.
        Utf8JsonReader reader = new(text, isFinalBlock: false, new JsonReaderState(new JsonReaderOptions { MaxDepth = 256, AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }));
        bool rate = false, assetId = false, assetWidth = false;
        int others = 0;
        Section section = Section.Other;
        try
        {
            while (reader.Read())
            {
                if (reader.TokenType != JsonTokenType.PropertyName)
                {
                    continue;
                }

                if (reader.CurrentDepth == 1)
                {
                    section = reader.ValueTextEquals("layers"u8) ? Section.Layers : reader.ValueTextEquals("assets"u8) ? Section.Assets : Section.Other;
                    if (reader.ValueTextEquals("fr"u8))
                    {
                        rate = true;
                    }
                    else if (section == Section.Layers || reader.ValueTextEquals("w"u8) || reader.ValueTextEquals("h"u8) || reader.ValueTextEquals("ip"u8) || reader.ValueTextEquals("op"u8) || reader.ValueTextEquals("v"u8))
                    {
                        others++;
                    }

                    if (rate && others >= 2)
                    {
                        return true;
                    }
                }
                else if (reader.CurrentDepth == 3 && section == Section.Layers)
                {
                    if (reader.ValueTextEquals("ks"u8) || reader.ValueTextEquals("ddd"u8))
                    {
                        return true;
                    }
                }
                else if (reader.CurrentDepth == 3 && section == Section.Assets)
                {
                    assetId |= reader.ValueTextEquals("id"u8);
                    assetWidth |= reader.ValueTextEquals("w"u8);
                    if (assetId && (reader.ValueTextEquals("layers"u8) || (assetWidth && reader.ValueTextEquals("p"u8))))
                    {
                        return true;
                    }
                }
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
        }

        return false;
    }

    private enum Section
    {
        Other,
        Layers,
        Assets,
    }

    internal FramePlan Plan(LottieAnimationOptions options)
    {
        double rate = options.FrameRate ?? Math.Min(FrameRate, MaxDefaultRate);
        TimeSpan rest = Duration - options.Start;
        TimeSpan length = options.Length ?? (rest > TimeSpan.Zero ? rest : TimeSpan.Zero);
        return FramePlan.Of(options.Start, length.Ticks, rate, endInclusive: false, loops: true, warning: null);
    }

    internal (int Width, int Height) PixelSize(LottieRenderOptions options, SafetyLimits limits, double scale = 1)
    {
        double w = _document.Width, h = _document.Height;
        double width, height;
        if (options.Width is int given)
        {
            width = given;
            height = options.Height ?? Math.Max(1, Math.Round(h * given / w));
        }
        else if (options.Height is int tall)
        {
            height = tall;
            width = Math.Max(1, Math.Round(w * tall / h));
        }
        else
        {
            width = Math.Max(1, Math.Ceiling(w * scale));
            height = Math.Max(1, Math.Ceiling(h * scale));
        }

        if (width > limits.MaxWidth)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxWidth), limits.MaxWidth, (long)width);
        }

        if (height > limits.MaxHeight)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxHeight), limits.MaxHeight, (long)height);
        }

        if (width * height > limits.MaxPixels)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxPixels), limits.MaxPixels, (long)Math.Min(width * height, long.MaxValue));
        }

        return ((int)width, (int)height);
    }

    internal IEnumerable<DrawnFrame<TPixel>> Frames<TPixel>(FramePlan plan, int width, int height, EgamiContext context, LottieRenderOptions render, bool merge)
        where TPixel : unmanaged, IPixelType<TPixel> =>
        AnimationFrames.Draw(plan, context.MaxParallelism, time => RasterizeAt<TPixel>(width, height, context, render, time), merge);

    private static IEnumerable<LottieFrame<TPixel>> Wrap<TPixel>(IEnumerable<DrawnFrame<TPixel>> frames)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        foreach (DrawnFrame<TPixel> frame in frames)
        {
            yield return new LottieFrame<TPixel>(frame.Raster, frame.Time, frame.Duration);
        }
    }

    // The frame number a moment shows: times that a frame rate cuts fall on whole frames, and the end shows the last moment.
    private double FrameAt(TimeSpan time)
    {
        double frame = _document.InPoint + (time.TotalSeconds * _document.FrameRate);
        double whole = Math.Round(frame);
        if (Math.Abs(frame - whole) < 1e-3)
        {
            frame = whole;
        }

        return frame < _document.OutPoint ? frame : Math.Max(_document.InPoint, _document.OutPoint - 1e-3);
    }

    // What a pixel of a layer takes: 4 bytes on a raster of 8-bit pixels, 16 on a deeper one, and on an ink canvas its
    // plates with the alpha plane at their depth. A canvas that draws on no raster holds no layers' pixels; it is counted as
    // the usual one.
    private static int LayerBytes(Canvas canvas)
    {
        if (canvas is InkCanvas { Raster: InkRaster ink })
        {
            return (ink.Plates.Count + 1) * (ink.Depth == InkDepth.Unorm16 ? 2 : 1);
        }

        Type type = canvas.GetType();
        if (!type.IsGenericType || type.GetGenericTypeDefinition() != typeof(RasterCanvas<>))
        {
            return 4;
        }

        Type pixel = type.GenericTypeArguments[0];
        return pixel == typeof(Rgba8) || pixel == typeof(Bgra8) || pixel == typeof(Argb8) || pixel == typeof(Abgr8) || pixel == typeof(Rgb8)
            || pixel == typeof(Bgr8) || pixel == typeof(Gray8) || pixel == typeof(GrayAlpha8) || pixel == typeof(Alpha8) || pixel == typeof(Cmyk8)
            || pixel == typeof(PremulRgba8) || pixel == typeof(PremulBgra8) ? 4 : 16;
    }

    internal Raster<TPixel> RasterizeAt<TPixel>(int width, int height, EgamiContext context, LottieRenderOptions options, TimeSpan time)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        Raster<TPixel> raster = Raster.Create<TPixel>(width, height, context);
        try
        {
            using RasterCanvas<TPixel> canvas = new(raster, options.CanvasOptions);
            if (options.Background.A > 0)
            {
                canvas.Clear(options.Background);
            }

            canvas.Scale(width / _document.Width, height / _document.Height);
            new Renderer(_document).Draw(canvas, FrameAt(time), context.Limits.MaxTotalBytes, TPixel.Layout.ChannelType == PixelChannelType.Unorm8 ? 4 : 16);
            return raster;
        }
        catch
        {
            raster.Dispose();
            throw;
        }
    }
}

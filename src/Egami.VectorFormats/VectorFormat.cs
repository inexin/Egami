using Egami.AnimationFrameDrawing;
using Egami.Formats;
using Egami.Pixels;
using Egami.VectorFormats.Odg;

namespace Egami.VectorFormats;

/// <summary>
/// The vector drawing formats as Egami formats: registered with <see cref="EgamiContext.WithFormat"/>, <c>Raster.Load</c> draws a
/// page (page 1 unless <see cref="ReaderOptions.Frames"/> picks another) at its size at 96 DPI, or
/// <see cref="VectorDecodeOptions.Dpi"/>, onto a white <see cref="Rgba8"/> raster, and <c>Raster.Probe</c> gives that size and the
/// page count. Text uses the installed fonts. For your own fonts, a target size, a background or hidden layers, load a
/// <see cref="VectorDrawing"/> and call <see cref="VectorPage.Rasterize{TPixel}(VectorRenderOptions?)"/>.
/// </summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/VectorFormats.cs" region="format"/>
/// </example>
public static class VectorFormat
{
    /// <summary>
    /// How many leading bytes detection looks at: a package names its media type in its first 100 bytes; a flat file's root
    /// element names it after its namespace declarations.
    /// </summary>
    private const int HeaderLength = 4096;

    /// <summary>
    /// Gets the OpenDocument drawing format: .odg drawings, .otg templates and flat .fodg files, told by the package's
    /// <c>mimetype</c> entry or the flat file's <c>office:mimetype</c>.
    /// </summary>
    public static FormatInfo Odg { get; } = new()
    {
        Name = "ODG",
        MimeTypes = ["application/vnd.oasis.opendocument.graphics", "application/vnd.oasis.opendocument.graphics-template", "application/vnd.oasis.opendocument.graphics-flat-xml"],
        Extensions = ["odg", "otg", "fodg"],
        SignatureLength = HeaderLength,
        Matches = VectorDrawing.Matches,
        Reader = new DrawingReader(() => Odg!),
    };

    /// <summary>
    /// Gets the CorelDRAW format: .cdr drawings and .cdt templates of CorelDRAW 3 and later, told by their RIFF header or by
    /// the ZIP container's content stream. Files of CorelDRAW 1 and 2 are recognised and fail with an
    /// <see cref="UnsupportedFormatException"/>.
    /// </summary>
    public static FormatInfo Cdr { get; } = new()
    {
        Name = "CDR",
        MimeTypes = ["application/vnd.corel-draw", "application/x-cdr", "image/x-cdr"],
        Extensions = ["cdr", "cdt"],
        SignatureLength = HeaderLength,
        Matches = Egami.VectorFormats.Cdr.CdrReader.Matches,
        Reader = new DrawingReader(() => Cdr!),
    };

    /// <summary>
    /// Gets the Corel Presentation Exchange format: .cmx drawings of CorelDRAW 5 and later, 16-bit and 32-bit, little-endian
    /// (<c>RIFF</c>) and big-endian (<c>RIFX</c>), told by their header.
    /// </summary>
    public static FormatInfo Cmx { get; } = new()
    {
        Name = "CMX",
        MimeTypes = ["image/x-cmx", "application/x-cmx"],
        Extensions = ["cmx"],
        SignatureLength = HeaderLength,
        Matches = Egami.VectorFormats.Cdr.CmxReader.Matches,
        Reader = new DrawingReader(() => Cmx!),
    };

    /// <summary>
    /// Gets the Lottie animation format: a .json file whose first keys are Lottie's, a .lottie package or a Telegram sticker
    /// (.tgs, gzipped Lottie). <c>Raster.Load</c> draws every frame of a package's first animation at
    /// the file's frame rate, 30 a second at most, at the animation's size (times <see cref="VectorDecodeOptions.Dpi"/> over
    /// 96), on a transparent background, looping; <see cref="ReaderOptions.Frames"/> picks some. Nothing outside the file is
    /// opened: load a <see cref="LottieAnimation"/> with a resolver for that.
    /// </summary>
    public static FormatInfo Lottie { get; } = new()
    {
        Name = "Lottie",
        MimeTypes = ["video/lottie+json", "application/zip+dotlottie", "application/x-tgsticker"],
        Extensions = ["json", "lottie.json", "lottie", "tgs"],
        SignatureLength = HeaderLength,
        Matches = LottieAnimation.Matches,
        Reader = new LottieReader(),
    };

    /// <summary>Reads Lottie animations: the file is loaded from the input and its frames drawn.</summary>
    private sealed class LottieReader : IFormatReader
    {
        public RasterInfo ReadInfo(EgamiInput input, ReaderOptions options)
        {
            LottieAnimation animation = Load(input, options);
            (int width, int height) = animation.PixelSize(LottieRenderOptions.Default, input.Context.Limits, Scale(options));
            long frames = Still(options) is null ? animation.Plan(Animation(options)).Count : 1;
            return new RasterInfo
            {
                Format = Lottie,
                Width = width,
                Height = height,
                Layout = Rgba8.Layout,
                FrameCount = (int)Math.Min(frames, int.MaxValue),
                ImageCount = 1,
                EstimatedBytes = (long)Math.Min(4.0 * width * height * frames, long.MaxValue),
            };
        }

        public Raster<TPixel> Read<TPixel>(EgamiInput input, ReaderOptions options)
            where TPixel : unmanaged, IPixelType<TPixel>
        {
            LottieAnimation animation = Load(input, options);
            (int width, int height) = animation.PixelSize(LottieRenderOptions.Default, input.Context.Limits, Scale(options));
            Raster<TPixel> raster;
            if (Still(options) is TimeSpan moment)
            {
                input.CheckMemory((long)System.Runtime.CompilerServices.Unsafe.SizeOf<TPixel>() * width * height);
                raster = animation.RasterizeAt<TPixel>(width, height, input.Context, LottieRenderOptions.Default, moment);
            }
            else
            {
                FramePlan plan = animation.Plan(Animation(options));
                input.CheckFrameCount(plan.Count);
                input.CheckMemory((long)Math.Min((double)System.Runtime.CompilerServices.Unsafe.SizeOf<TPixel>() * width * height * plan.Count, long.MaxValue));
                IEnumerable<DrawnFrame<TPixel>> frames = animation.Frames<TPixel>(plan, width, height, input.Context, LottieRenderOptions.Default, merge: true);
                if (!options.Frames.Equals(Range.All))
                {
                    frames = AnimationFrames.Select(frames, options.Frames);
                }

                raster = AnimationFrames.Collect(frames, plan.Loops);
            }

            foreach (EgamiDiagnostic warning in animation.Warnings)
            {
                input.Warn(raster, warning.Id, warning.Message, warning.Offset);
            }

            return raster;
        }

        public Raster Read(EgamiInput input, ReaderOptions options) => Read<Rgba8>(input, options);

        private static double Scale(ReaderOptions options) => options switch
        {
            LottieDecodeOptions lottie => lottie.Scale,
            VectorDecodeOptions vector => vector.Dpi / 96.0,
            _ => 1,
        };

        // The one moment asked for, when it is not an animation from there on.
        private static TimeSpan? Still(ReaderOptions options)
            => options is LottieDecodeOptions { AnimationFrameRate: null } lottie ? lottie.Time : null;

        private static LottieAnimationOptions Animation(ReaderOptions options)
            => options is LottieDecodeOptions lottie
                ? new LottieAnimationOptions { FrameRate = lottie.AnimationFrameRate, Start = lottie.Time ?? TimeSpan.Zero }
                : LottieAnimationOptions.Default;

        private static LottieAnimation Load(EgamiInput input, ReaderOptions options)
        {
            using InputStream stream = new(input);
            LottieDecodeOptions? lottie = options as LottieDecodeOptions;
            LottieLoadOptions load = new()
            {
                Context = input.Context with { Diagnostics = null },
                AnimationId = lottie?.AnimationId,
                ThemeId = lottie?.ThemeId,
                Slots = lottie?.Slots,
            };
            return LottieAnimation.Read(VectorDrawing.ReadAll(stream, input.Context.Limits), load, deliver: false);
        }
    }

    /// <summary>Reads drawings through Egami.VectorFormats: the file is loaded from the input and a page drawn at its size.</summary>
    private sealed class DrawingReader(Func<FormatInfo> format) : IFormatReader
    {
        public RasterInfo ReadInfo(EgamiInput input, ReaderOptions options)
        {
            VectorDrawing drawing = Load(input, options);
            VectorPage page = Page(drawing, options);
            (int width, int height) = page.PixelSize(RenderOptions(options, input));
            return new RasterInfo
            {
                Format = format(),
                Width = width,
                Height = height,
                Layout = Rgba8.Layout,
                FrameCount = drawing.Pages.Count,
                ImageCount = drawing.Pages.Count,
                EstimatedBytes = 4L * width * height,
            };
        }

        public Raster<TPixel> Read<TPixel>(EgamiInput input, ReaderOptions options)
            where TPixel : unmanaged, IPixelType<TPixel>
        {
            VectorDrawing drawing = Load(input, options);
            VectorPage page = Page(drawing, options);
            VectorRenderOptions render = RenderOptions(options, input);
            (int width, int height) = page.PixelSize(render);
            input.CheckMemory((long)System.Runtime.CompilerServices.Unsafe.SizeOf<TPixel>() * width * height);
            OdgReport report = new() { Page = page.Index };
            Raster<TPixel> raster = page.RasterizeCore<TPixel>(render, report);
            foreach (EgamiDiagnostic warning in drawing.Warnings.Concat(report.Warnings))
            {
                input.Warn(raster, warning.Id, warning.Message, warning.Offset);
            }

            return raster;
        }

        public Raster Read(EgamiInput input, ReaderOptions options) => Read<Rgba8>(input, options);

        private static VectorRenderOptions RenderOptions(ReaderOptions options, EgamiInput input) => new()
        {
            Dpi = options is VectorDecodeOptions v ? v.Dpi : 96,
            Context = input.Context,
        };

        /// <summary>The page the options' frame range starts at.</summary>
        private static VectorPage Page(VectorDrawing drawing, ReaderOptions options)
        {
            int index = options.Frames.Start.GetOffset(drawing.Pages.Count);
            if (index < 0 || index >= drawing.Pages.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(options), $"The drawing has {drawing.Pages.Count} pages; page {index + 1} was asked for.");
            }

            return drawing.Pages[index];
        }

        /// <summary>Loads the drawing, its warnings kept for the raster's metadata rather than sent at once.</summary>
        private static VectorDrawing Load(EgamiInput input, ReaderOptions options)
        {
            using InputStream stream = new(input);
            VectorLoadOptions load = new()
            {
                Context = input.Context with { Diagnostics = null },
                Password = (options as VectorDecodeOptions)?.Password,
            };

            return VectorDrawing.Read(VectorDrawing.ReadAll(stream, input.Context.Limits), load, deliver: false);
        }
    }

    /// <summary>A read-only stream over the input, so the file is read without copying it first.</summary>
    private sealed class InputStream(EgamiInput input) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => input.Position; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => input.Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer) => input.Read(buffer);

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

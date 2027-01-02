using Egami.Cli.Host;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Cli.Steps;

/// <summary>
/// The tool's own steps: <c>resize</c> with the size syntax and fit modes (Q7), <c>flip</c> with a direction,
/// <c>inpaint</c>, which takes its mask as an image file, and <c>deblur</c>, which builds its point spread from options.
/// </summary>
internal static class BuiltinSteps
{
    /// <summary>The fit modes, as <c>--fit</c> spells them.</summary>
    public static readonly string[] FitNames = ["contain", "cover", "fill", "pad"];

    private static readonly string[] FlipNames = ["horizontal", "vertical", "both"];

    /// <summary>Creates the built-in steps; <paramref name="generated"/> holds the generated ones, for their choice parsers.</summary>
    public static IEnumerable<StepInfo> Create(IReadOnlyDictionary<string, StepInfo> generated)
    {
        _ = generated;
        yield return Resize();
        yield return Flip();
        yield return Inpaint();
        yield return Deblur();
    }

    /// <summary>The parameters of <c>resize</c>, shared with the resize and thumbnail commands.</summary>
    public static ParamInfo[] ResizeParameters { get; } =
    [
        new("size", "size", static text => SizeSpec.Parse(text), true, null, "The size: W, xH, WxH or P%, optionally followed by ! (ignore the aspect ratio), ^ (fill the box), > (only shrink) or < (only enlarge).", null),
        new("fit", "choice", static text => ValueParsers.Enum<FitMode>(text), false, "contain", "How the image fills a WxH box: inside it (contain), filling and cropped (cover), stretched (fill) or inside and padded (pad).", FitNames),
        new("gravity", "choice", static text => ValueParsers.Enum<Anchor>(text), false, "center", "Which part stays for cover, and where the image sits for pad.", Enum.GetNames<Anchor>().Select(ValueParsers.Kebab).ToArray()),
        new("filter", "choice", static text => ValueParsers.Enum<ResampleFilter>(text), false, "bicubic", "The resampling kernel; bicubic is Catmull-Rom.", Enum.GetNames<ResampleFilter>().Select(ValueParsers.Kebab).ToArray()),
        new("linear", "bool", ValueParsers.Bool, false, "false", "Blend pixels in linear light rather than as encoded.", null),
        new("background", "color", ValueParsers.Color, false, "transparent", "The color pad fills with.", null),
    ];

    /// <summary>Adds a resize to a chain: the library's Fit, Cover, Pad or Resize, as the size and fit mode ask.</summary>
    public static void AddResize(RasterOps ops, SizeSpec spec, FitMode fit, Anchor gravity, ResampleFilter filter, bool linear, Rgba8 background, Size source)
    {
        ColorSpace space = linear ? ColorSpace.Linear : ColorSpace.Encoded;
        bool box = spec.Width is not null && spec.Height is not null && !spec.WidthPercent && !spec.HeightPercent;
        // ^ fills the box and < only enlarges; cover and pad still crop or pad to it, rather than stretch.
        if (box && !spec.Exact && (fit is FitMode.Cover or FitMode.Pad || (!spec.Minimum && !spec.OnlyEnlarge)))
        {
            int w = (int)spec.Width!.Value, h = (int)spec.Height!.Value;
            if (spec.OnlyEnlarge && (fit == FitMode.Cover ? source.Width >= w && source.Height >= h : source.Width > w || source.Height > h))
            {
                return;
            }

            switch (fit)
            {
                case FitMode.Contain:
                    ops.Fit(w, h, filter, space, enlarge: !spec.OnlyShrink);
                    return;
                case FitMode.Cover:
                    if (!spec.OnlyShrink || (source.Width >= w && source.Height >= h))
                    {
                        if (!spec.OnlyShrink || source.Width > w || source.Height > h)
                        {
                            ops.Cover(w, h, gravity, filter, space);
                        }
                    }
                    else if (source.Width > w || source.Height > h)
                    {
                        // A side shorter than the box stays as it is, and the other is cropped to the box.
                        ops.Crop(Place(gravity, source, new Size(Math.Min(w, source.Width), Math.Min(h, source.Height))));
                    }

                    return;
                case FitMode.Pad:
                    ops.Fit(w, h, filter, space, enlarge: !spec.OnlyShrink);
                    ops.Pad(w, h, background, gravity);
                    return;
            }
        }

        Size target = spec.Target(source, fit);
        if (target != source)
        {
            ops.Resize(target.Width, target.Height, filter, space);
        }
    }

    // The part of an image that an anchor keeps, as whole pixels.
    private static Rect Place(Anchor anchor, Size of, Size keep)
    {
        int x = of.Width - keep.Width, y = of.Height - keep.Height;
        x = anchor is Anchor.TopLeft or Anchor.Left or Anchor.BottomLeft ? 0 : anchor is Anchor.TopRight or Anchor.Right or Anchor.BottomRight ? x : x / 2;
        y = anchor is Anchor.TopLeft or Anchor.Top or Anchor.TopRight ? 0 : anchor is Anchor.BottomLeft or Anchor.Bottom or Anchor.BottomRight ? y : y / 2;
        return new Rect(x, y, keep.Width, keep.Height);
    }

    private static StepInfo Resize()
    {
        return new StepInfo(
            "resize",
            "Resize",
            "Resizes to a size in the size syntax (W, xH, WxH, P%, with !, ^, > or <) with a fit mode.",
            [new OverloadInfo(ResizeParameters)],
            static (_, _, _) => throw new InvalidOperationException("resize needs the image's size."))
        {
            Sized = static (ops, args, size) => AddResize(
                ops,
                (SizeSpec)args[0]!,
                args[1] is FitMode fit ? fit : FitMode.Contain,
                args[2] is Anchor gravity ? gravity : Anchor.Center,
                args[3] is ResampleFilter filter ? filter : ResampleFilter.Bicubic,
                args[4] is true,
                args[5] is Rgba8 background ? background : default,
                size),
            Streams = true,
        };
    }

    private static StepInfo Flip()
    {
        return new StepInfo(
            "flip",
            "Flip",
            "Mirrors the image: horizontal (left to right), vertical (top to bottom) or both.",
            [new OverloadInfo([new("direction", "choice", static text => FlipNames[(int)ValueParsers.Choice(text, FlipNames, [0, 1, 2])], true, null, "Which way to mirror: horizontal (left to right), vertical (top to bottom) or both.", FlipNames)])],
            static (ops, _, args) =>
            {
                string direction = (string)args[0]!;
                if (direction is "horizontal" or "both")
                {
                    ops.FlipHorizontal();
                }

                if (direction is "vertical" or "both")
                {
                    ops.FlipVertical();
                }
            })
        {
            KeepsSize = true,
        };
    }

    private static StepInfo Inpaint()
    {
        return new StepInfo(
            "inpaint",
            "Inpaint",
            "Fills the pixels a mask image covers from the pixels around them, so scratches, wires, text and blemishes disappear: by Telea's fast marching method, or by copying patches of the picture (Criminisi, Pérez and Toyama's exemplar-based method).",
            [
                new OverloadInfo(
                [
                    new("mask", "image", ValueParsers.Image, true, null, "The mask image, placed at the top-left corner: its gray value, or its alpha if it has alpha, is the coverage; any coverage above 0 is part of the hole.", null),
                    new("radius", "int", ValueParsers.Int, false, "5", "How far around each hole pixel, from 1 to 50 pixels, the known pixels the fast method fills it from lie.", null),
                    new("grow", "int", ValueParsers.Int, false, "0", "How many pixels, 0 to 100, the hole grows by before it is filled.", null),
                    new("invert", "bool", ValueParsers.Bool, false, "false", "Fill what the mask leaves uncovered instead.", null),
                    new("method", "choice", static text => ValueParsers.Enum<InpaintMethod>(text), false, "fast", "How the hole is filled: smoothly from its edge (fast), or with patches copied from the rest of the picture, which carries texture and edges across wide holes (patch).", Enum.GetNames<InpaintMethod>().Select(ValueParsers.Kebab).ToArray()),
                    new("patch-size", "int", ValueParsers.Int, false, "9", "The side of the patches the patch method compares and copies, an odd number from 3 to 31 pixels.", null),
                    new("search-radius", "int", ValueParsers.Int, false, "0", "How far, in pixels, the patch method looks for a patch; 0 looks over the whole picture.", null),
                ]),
            ],
            static (ops, _, args) => ops.Inpaint(
                new Mask((Raster)args[0]!, Inverted: args[3] is true),
                new InpaintOptions
                {
                    Radius = args[1] is int radius ? radius : 5,
                    Grow = args[2] is int grow ? grow : 0,
                    Method = args[4] is InpaintMethod method ? method : InpaintMethod.Fast,
                    PatchSize = args[5] is int patch ? patch : 9,
                    SearchRadius = args[6] is int search ? search : 0,
                }))
        {
            KeepsSize = true,
        };
    }

    private static StepInfo Deblur()
    {
        static ParamInfo[] Overload(ParamInfo spread) =>
        [
            spread,
            new("noise", "number", ValueParsers.Float, false, null, "The noise's standard deviation in levels of 255, such as 2; measured from the picture when left out.", null),
            new("method", "choice", static text => ValueParsers.Enum<DeblurMethod>(text), false, "wiener", "How the blur is undone: wiener divides by the blur's spectrum in one pass, holding back where noise would be amplified; richardson-lucy corrects an estimate step by step, slower and with less ringing at hard edges.", Enum.GetNames<DeblurMethod>().Select(ValueParsers.Kebab).ToArray()),
            new("iterations", "int", ValueParsers.Int, false, "30", "The steps richardson-lucy takes, from 1 to 1000; more sharpen further and take longer.", null),
            new("color-space", "choice", static text => ValueParsers.Enum<ColorSpace>(text), false, "linear", "Where the blur is undone: linear for a lens or a moving camera, encoded for a blur applied to stored values.", Enum.GetNames<ColorSpace>().Select(ValueParsers.Kebab).ToArray()),
        ];

        return new StepInfo(
            "deblur",
            "Deblur",
            "Undoes a blur whose shape is known: soft focus (a Gaussian), an out-of-focus lens (a disc), camera shake along a line (a streak), or any point spread given as a file, by Wiener's filter or the Richardson-Lucy method, with the noise measured or given.",
            [
                new OverloadInfo(Overload(new("gaussian", "number", ValueParsers.Float, true, null, "The Gaussian's standard deviation in pixels, above 0 and at most 13.", null))),
                new OverloadInfo(Overload(new("disc", "number", ValueParsers.Float, true, null, "The out-of-focus disc's radius in pixels, above 0 and at most 40.", null))),
                new OverloadInfo(Overload(new("motion", "length,angle", static text => ParseMotion(text), true, null, "The streak's length in pixels (0 to 80) and its angle in degrees, clockwise from the x axis, such as 15,30.", null))),
                new OverloadInfo(Overload(new("kernel", "file", static text => ParseSpread(text), true, null, "A point spread file: a picture of one point's light, odd width and height up to 81, its gray levels the shares; or a text file of weights, one row per line, laid out as a convolution kernel applies them.", null))),
            ],
            static (ops, overload, args) =>
            {
                PointSpread psf = overload switch
                {
                    0 => PointSpread.Gaussian((float)args[0]!),
                    1 => PointSpread.Disc((float)args[0]!),
                    2 => PointSpread.Motion(((System.Numerics.Vector2)args[0]!).X, ((System.Numerics.Vector2)args[0]!).Y),
                    _ => (PointSpread)args[0]!,
                };
                ops.Deblur(psf, new DeblurOptions
                {
                    Noise = args[1] is float noise ? noise / 255 : null,
                    Method = args[2] is DeblurMethod method ? method : DeblurMethod.Wiener,
                    Iterations = args[3] is int iterations ? iterations : 30,
                    ColorSpace = args[4] is ColorSpace space ? space : ColorSpace.Linear,
                });
            })
        {
            KeepsSize = true,
        };
    }

    /// <summary>A streak as <c>length,angle</c>.</summary>
    private static System.Numerics.Vector2 ParseMotion(string text)
    {
        string[] parts = text.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length != 2)
        {
            throw new UsageException($"'{text}' is not a streak; write it as length,angle, such as 15,30.");
        }

        return new System.Numerics.Vector2((float)ValueParsers.ParseDouble(parts[0]), (float)ValueParsers.ParseDouble(parts[1]));
    }

    /// <summary>
    /// A point spread file: numbers in a .txt, .csv or .tsv file are a convolution kernel's weights, row by row
    /// (<c>PointSpread.FromKernel</c>); any other file is a picture of the spread itself, its gray levels the shares.
    /// </summary>
    private static PointSpread ParseSpread(string text)
    {
        CliSession session = ValueParsers.Session ?? throw new InvalidOperationException("No session to read files with.");
        string path = session.ResolvePath(text);
        string extension = Path.GetExtension(path).ToLowerInvariant();
        try
        {
            if (extension is ".txt" or ".csv" or ".tsv")
            {
                string[] lines = [.. File.ReadAllLines(path).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#'))];
                float[][] rows = [.. lines.Select(l => l.Split([' ', '\t', ',', ';'], StringSplitOptions.RemoveEmptyEntries).Select(v => (float)ValueParsers.ParseDouble(v)).ToArray())];
                int width = rows.Length == 0 ? 0 : rows[0].Length;
                if (width == 0 || rows.Any(r => r.Length != width) || width % 2 == 0 || rows.Length % 2 == 0)
                {
                    throw new UsageException($"{text}: a kernel needs rows of the same odd count of numbers, and an odd count of rows.");
                }

                return PointSpread.FromKernel(new ConvolutionKernel(width, rows.Length, [.. rows.SelectMany(r => r)]));
            }

            using Raster picture = session.LoadImage(text);
            using Raster<Gray16> gray = picture.As<Gray16>();
            if (gray.Width % 2 == 0 || gray.Height % 2 == 0)
            {
                throw new UsageException($"{text}: a point spread picture needs an odd width and height, the point in the middle.");
            }

            // The picture shows where the light lands; a kernel reads the other way, so the weights go in turned half around.
            float[] weights = new float[gray.Width * gray.Height];
            for (int y = 0; y < gray.Height; y++)
            {
                ReadOnlySpan<Gray16> row = gray.Row(y);
                for (int x = 0; x < gray.Width; x++)
                {
                    weights[((gray.Height - 1 - y) * gray.Width) + gray.Width - 1 - x] = row[x].L;
                }
            }

            return PointSpread.FromKernel(new ConvolutionKernel(gray.Width, gray.Height, weights));
        }
        catch (ArgumentException error)
        {
            throw new UsageException($"{text}: {error.Message}");
        }
    }
}

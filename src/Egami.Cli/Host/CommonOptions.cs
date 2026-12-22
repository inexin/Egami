using System.CommandLine;
using System.CommandLine.Parsing;

using Egami.Cli.Pipeline;

namespace Egami.Cli.Host;

/// <summary>
/// The options every command shares (CLI design Q13): verbosity, quiet, safety limits and formats in preview. One set per command tree, since an
/// option belongs to the commands it is added to.
/// </summary>
internal sealed class GlobalOptions
{
    public Option<bool> Verbose { get; } = new("--verbose", "-v") { Description = "Write information to standard error.", Recursive = true };

    public Option<bool> Debug { get; } = new("--debug", "-vv") { Description = "Write debugging detail to standard error.", Recursive = true };

    public Option<bool> Quiet { get; } = new("--quiet", "-q") { Description = "Write only errors to standard error.", Recursive = true };

    public Option<string?> Limit { get; } = new("--limit")
    {
        Description = "Safety limits, such as pixels=100M,memory=2GB,frames=500 (names: pixels, width, height, frames, memory, metadata). EGAMI_LIMITS sets them too.",
        HelpName = "name=value,...",
        Recursive = true,
    };

    public Option<bool> PreviewFormats { get; } = new("--preview-formats")
    {
        Description = "Also read and write the formats in preview (DICOM in this release); they may change or go in any minor release.",
        Recursive = true,
    };

    /// <summary>Gets the <c>--raw-*</c> options of camera RAW inputs.</summary>
    /// <summary>Gets <c>--trace</c>, shown in the help; the command line's own <see cref="TraceFile.Run"/> takes it out before parsing, so it reaches the parser only in a tool call of the MCP server, which refuses it.</summary>
    public Option<string?> Trace { get; } = new(TraceFile.Switch) { Description = TraceFile.Description, HelpName = "file.json", Recursive = true };

    public RawOptions Raw { get; } = new();

    /// <summary>Gets <c>--animate</c> and <c>--at</c>, for SVG inputs.</summary>
    public SvgOptions Svg { get; } = new();

    /// <summary>Gets <c>--animation</c>, <c>--theme</c> and <c>--slot</c>, for Lottie inputs.</summary>
    public LottieOptions Lottie { get; } = new();

    /// <summary>Gets <c>--page</c> and <c>--dpi</c>, for OpenDocument drawing inputs.</summary>
    public VectorOptions Vector { get; } = new();

    /// <summary>Adds the shared options to the root command and keeps them on the session.</summary>
    public static void AddTo(Command root, CliSession session)
    {
        GlobalOptions options = new();
        root.Options.Add(options.Verbose);
        root.Options.Add(options.Debug);
        root.Options.Add(options.Quiet);
        root.Options.Add(options.Limit);
        root.Options.Add(options.PreviewFormats);
        root.Options.Add(options.Trace);
        options.Raw.AddTo(root);
        options.Svg.AddTo(root);
        options.Lottie.AddTo(root);
        options.Vector.AddTo(root);
        session.Globals = options;
    }

    /// <summary>Configures the session from the shared options.</summary>
    public static void Configure(CliSession session, ParseResult result, int maxParallelism = 0)
    {
        GlobalOptions options = session.Globals ?? throw new InvalidOperationException("The command tree has no shared options.");
        if (result.GetValue(options.Trace) is not null)
        {
            throw new UsageException("--trace is taken by the tool's own command line (egami mcp --trace file.json), not by a tool call.");
        }

        Verbosity verbosity = result.GetValue(options.Quiet) ? Verbosity.Quiet
            : result.GetValue(options.Debug) ? Verbosity.Debug
            : result.GetValue(options.Verbose) ? Verbosity.Verbose
            : Verbosity.Normal;
        session.Configure(verbosity, result.GetValue(options.Limit), maxParallelism, result.GetValue(options.PreviewFormats));
        session.Raw = options.Raw.From(result);
        session.Svg = options.Svg.From(result);
        session.Lottie = options.Lottie.From(session, result);
        session.Vector = options.Vector.From(result);
        session.Dpi = options.Vector.DpiOf(result);
    }
}

/// <summary>The options of commands that write images: output, format, writer settings, reading and batches.</summary>
internal sealed class ImageOptions
{
    public Argument<string[]> Inputs { get; } = new("inputs")
    {
        Description = "Image files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.",
        Arity = ArgumentArity.OneOrMore,
    };

    public Option<string?> Output { get; } = new("--output", "-o")
    {
        Description = "Where to write: a file, a folder, a template with {name}, {ext}, {dir}, {index} and {format}, or - for standard output.",
        HelpName = "path",
    };

    public Option<string?> Format { get; } = new("--format", "-f")
    {
        Description = "The output format by name or extension, when -o's extension does not say (and always for -o -).",
        HelpName = "format",
    };

    public Option<int?> Quality { get; } = new("--quality") { Description = "Lossy quality from 0 to 100 (JPEG, WebP, AVIF, JPEG XL, TIFF's JPEG).", HelpName = "0-100" };

    public Option<bool?> Lossless { get; } = new("--lossless") { Description = "Lossless encoding (WebP, AVIF, JPEG XL, and lossless JPEG with the predictor picked per image)." };

    public Option<int?> Effort { get; } = new("--effort") { Description = "Encoder effort: higher is smaller and slower (WebP, AVIF, JPEG XL).", HelpName = "level" };

    public Option<int?> BitDepth { get; } = new("--bit-depth") { Description = "Bits per channel to write (PNG, AVIF).", HelpName = "bits" };

    public Option<bool?> Progressive { get; } = new("--progressive") { Description = "Write the image so viewers show it coarse first, then sharper as it arrives (AVIF layers, JPEG and JPEG XL progressive)." };

    public Option<bool?> Arithmetic { get; } = new("--arithmetic") { Description = "Arithmetic coding instead of Huffman: smaller files with the same pixels, which browsers do not read (JPEG)." };

    public Option<int?> TargetSize { get; } = new("--target-size") { Description = "Search the quality for the largest file not above this many bytes (AVIF).", HelpName = "bytes" };

    public Option<int?> GainMapQuality { get; } = new("--qgain-map") { Description = "Quality of the gain map from 0 to 100, as avifenc's --qgain-map (AVIF).", HelpName = "0-100" };

    public Option<int?> Denoise { get; } = new("--denoise") { Description = "Take film grain out before coding and write it as AV1 film grain, 0 to 50 (AVIF).", HelpName = "0-50" };

    public Option<bool> Cog { get; } = new("--cog")
    {
        Description = "Write a Cloud Optimized GeoTIFF: tiled, with overviews, in GDAL's COG layout, for map servers and web maps (TIFF only; "
            + "--set tiff.tile-size, tiff.overview-filter, tiff.overview-count and tiff.parallel-compression choose more).",
    };

    public Option<bool> Strip { get; } = new("--strip") { Description = "Leave out metadata (EXIF, XMP, IPTC, text, resolution) but keep the color profile, so colors stay right." };

    public Option<string[]> Set { get; } = new("--set")
    {
        Description = "Any writer setting as fmt.key=value, such as png.compression-level=9; 'egami formats png' lists the keys.",
        HelpName = "fmt.key=value",
        AllowMultipleArgumentsPerToken = false,
    };

    public Option<bool> AutoOrient { get; } = new("--auto-orient") { Description = "Turn the image upright from its EXIF orientation first." };

    public Option<string?> To { get; } = new("--to") { Description = "Convert colors to this profile while reading: srgb, display-p3, adobe-rgb, rec2020, ... or an ICC file.", HelpName = "profile" };

    public Option<bool> Recursive { get; } = new("--recursive", "-r") { Description = "Take every image in folders given as inputs, at any depth." };

    public Option<int> Jobs { get; } = new("--jobs", "-j") { Description = "How many files to work on at once; 0 (the default) for one per processor.", HelpName = "count" };

    public Option<bool> InPlace { get; } = new("--in-place") { Description = "Allow outputs to replace their inputs." };

    public Option<bool> FailFast { get; } = new("--fail-fast") { Description = "Stop at the first file that fails." };

    /// <summary>Adds the options; <paramref name="read"/> adds the reading options and <paramref name="write"/> the writer options.</summary>
    public void AddTo(Command command, bool inputs = true, bool write = true, bool read = true)
    {
        if (inputs)
        {
            command.Arguments.Add(Inputs);
        }

        if (write)
        {
            command.Options.Add(Output);
            command.Options.Add(Format);
            command.Options.Add(Quality);
            command.Options.Add(Lossless);
            command.Options.Add(Effort);
            command.Options.Add(BitDepth);
            command.Options.Add(Progressive);
            command.Options.Add(Arithmetic);
            command.Options.Add(TargetSize);
            command.Options.Add(GainMapQuality);
            command.Options.Add(Denoise);
            command.Options.Add(Cog);
            command.Options.Add(Strip);
            command.Options.Add(Set);
        }

        if (read)
        {
            command.Options.Add(AutoOrient);
            command.Options.Add(To);
        }

        command.Options.Add(Recursive);
        command.Options.Add(Jobs);
        if (write)
        {
            command.Options.Add(InPlace);
        }

        command.Options.Add(FailFast);
    }

    /// <summary>The save the options describe.</summary>
    public SaveSpec Save(ParseResult result, IReadOnlyDictionary<string, string>? extraCommon = null)
    {
        Dictionary<string, string> common = new(StringComparer.Ordinal);
        if (result.GetValue(Quality) is { } quality)
        {
            common["quality"] = quality.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        if (result.GetValue(Lossless) is { } lossless)
        {
            common["lossless"] = lossless ? "true" : "false";
        }

        if (result.GetValue(Effort) is { } effort)
        {
            common["effort"] = effort.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        if (result.GetValue(BitDepth) is { } depth)
        {
            common["bit-depth"] = depth.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        if (result.GetValue(Progressive) is { } progressive)
        {
            common["progressive"] = progressive ? "true" : "false";
        }

        if (result.GetValue(Arithmetic) is { } arithmetic)
        {
            common["arithmetic"] = arithmetic ? "true" : "false";
        }

        if (result.GetValue(TargetSize) is { } target)
        {
            common["target-size"] = target.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        if (result.GetValue(GainMapQuality) is { } gainMap)
        {
            common["gain-map-quality"] = gainMap.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        if (result.GetValue(Denoise) is { } denoise)
        {
            common["film-grain-denoise"] = denoise.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        if (result.GetValue(Cog))
        {
            common["cloud-optimized"] = "true";
        }

        if (result.GetValue(Strip))
        {
            common["strip-metadata"] = "true";
        }

        foreach ((string key, string value) in extraCommon ?? new Dictionary<string, string>())
        {
            common[key] = value;
        }

        return new SaveSpec(null, result.GetValue(Format), SetValues(result.GetValue(Set)), common);
    }

    /// <summary>Parses <c>--set</c> values into a dictionary.</summary>
    public static Dictionary<string, string> SetValues(string[]? values)
    {
        Dictionary<string, string> settings = new(StringComparer.Ordinal);
        foreach (string text in values ?? [])
        {
            int equals = text.IndexOf('=', StringComparison.Ordinal);
            if (equals <= 0)
            {
                throw new UsageException($"--set '{text}' is not key=value, such as png.compression-level=9.");
            }

            settings[text[..equals].Trim().ToLowerInvariant()] = text[(equals + 1)..].Trim();
        }

        return settings;
    }

    /// <summary>The reading options.</summary>
    public ReadSpec Read(ParseResult result, bool firstFrameOnly = false)
    {
        return new ReadSpec(result.GetValue(To) is { } profile ? Steps.ValueParsers.ParseProfile(profile) : null, firstFrameOnly);
    }

    /// <summary>The batch options, and <c>--in-place</c> set on the session.</summary>
    public BatchOptions Batch(CliSession session, ParseResult result)
    {
        bool inPlace = result.GetResult(InPlace) is not null && result.GetValue(InPlace);
        session.InPlace = inPlace;
        int jobs = result.GetValue(Jobs);
        if (jobs < 0)
        {
            throw new UsageException("--jobs must be 0 or more.");
        }

        return new BatchOptions(jobs, result.GetValue(FailFast), inPlace);
    }

    /// <summary>Gets or sets the inputs to use instead of the parsed ones, when a command took a value off their end.</summary>
    public string[]? InputsOverride { get; set; }

    /// <summary>The inputs, expanded.</summary>
    public List<InputFile> ExpandInputs(CliSession session, ParseResult result)
    {
        return Globber.Expand(session, InputsOverride ?? result.GetValue(Inputs) ?? [], result.GetValue(Recursive));
    }

    /// <summary>The output template, checked against the number of inputs; <see langword="null"/> when none was given.</summary>
    public OutputTemplate? OutputTemplate(CliSession session, ParseResult result, IReadOnlyList<InputFile> inputs, bool required = true)
    {
        string? text = result.GetValue(Output);
        if (text is null)
        {
            if (required && !session.InPlace)
            {
                throw new UsageException("No output: give -o with a file, a folder, a template such as out/{name}.webp, or - for standard output.");
            }

            return null;
        }

        OutputTemplate template = Hosting.OutputTemplate.Parse(text);
        if (inputs.Count > 1)
        {
            if (template.IsStdout)
            {
                throw new UsageException("-o - writes one image to standard output; with several inputs give a folder or a template such as out/{name}.png.");
            }

            bool folder = text.EndsWith('/') || text.EndsWith('\\') || (!template.HasPlaceholders && Directory.Exists(session.ResolvePath(text)));
            if (!folder && !template.IsPerInput)
            {
                throw new UsageException($"{inputs.Count} inputs would all be written to '{text}'; give a folder or a template with {{name}}, such as out/{{name}}.png.");
            }
        }

        return template;
    }
}

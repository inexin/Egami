using System.CommandLine;
using System.Globalization;

using Egami.Cli.Hosting;
using Egami.Formats;
using Egami.VectorFormats;

namespace Egami.Cli.Host;

/// <summary>
/// The drawing options every command shares: <c>--page N</c> picks the page of a drawing (OpenDocument .odg, .otg, .fodg, CorelDRAW .cdr, or CMX .cmx) and
/// <c>--dpi</c> the resolution it is drawn at (Egami.VectorFormats' <see cref="VectorDecodeOptions"/>). They change nothing for
/// other inputs.
/// </summary>
internal sealed class VectorOptions
{
    /// <summary>The options' names and whether each takes a value, for <c>run</c>, which parses its own arguments.</summary>
    public static readonly IReadOnlyDictionary<string, bool> Names = new Dictionary<string, bool>(StringComparer.Ordinal)
    {
        ["--page"] = true,
        ["--dpi"] = true,
    };

    private readonly Option<string?> _page = new("--page")
    {
        Description = "The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).",
        HelpName = "n",
        Recursive = true,
    };

    private readonly Option<string?> _dpi = new("--dpi")
    {
        Description = "The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).",
        HelpName = "dpi",
        Recursive = true,
    };

    /// <summary>Adds the options to a command.</summary>
    public void AddTo(Command command)
    {
        command.Options.Add(_page);
        command.Options.Add(_dpi);
    }

    /// <summary>Builds the drawing reader options a parse result gives, or <see langword="null"/> when it gives none.</summary>
    public VectorDecodeOptions? From(ParseResult result)
    {
        return Build(result.GetValue(_page), result.GetValue(_dpi));
    }

    /// <summary>Builds the drawing reader options from the options' values, or <see langword="null"/> when none is given.</summary>
    /// <exception cref="UsageException">A value is not one the option takes.</exception>
    public static VectorDecodeOptions? Build(string? page, string? dpi)
    {
        if (page is null && dpi is null)
        {
            return null;
        }

        VectorDecodeOptions options = new();
        if (page is not null)
        {
            int number = int.TryParse(page, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n >= 1 && n <= 100_000 ? n
                : throw new UsageException($"--page takes a page number from 1, such as 2, not '{page}'.");
            options = options with { Frames = (number - 1)..number };
        }

        if (ParseDpi(dpi) is float value)
        {
            options = options with { Dpi = value };
        }

        return options;
    }

    /// <summary>Parses <c>--dpi</c>, or returns <see langword="null"/> when it is not given.</summary>
    /// <exception cref="UsageException">The value is not a resolution from 1 to 4800.</exception>
    public static float? ParseDpi(string? dpi)
    {
        return dpi is null ? null
            : float.TryParse(dpi, NumberStyles.Float, CultureInfo.InvariantCulture, out float d) && d >= 1 && d <= 4800 ? d
            : throw new UsageException($"--dpi takes a resolution from 1 to 4800, such as 150, not '{dpi}'.");
    }

    /// <summary>Gets the <c>--dpi</c> a parse result gives, or <see langword="null"/>.</summary>
    public float? DpiOf(ParseResult result) => ParseDpi(result.GetValue(_dpi));

    /// <summary>Whether a path names an OpenDocument, CorelDRAW or CMX drawing by its extension.</summary>
    public static bool IsDrawing(string path)
    {
        return path.EndsWith(".odg", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".otg", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".fodg", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".cdr", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".cdt", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".cmx", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Gives a read the drawing options, keeping everything the read itself sets but the page <c>--page</c> picks; with
    /// <paramref name="page"/> false, the read's own frames too.
    /// </summary>
    public static ReaderOptions? Merge(VectorDecodeOptions? vector, ReaderOptions? read, bool page = true)
    {
        if (vector is null)
        {
            return read;
        }

        read ??= new ReaderOptions();
        return vector with
        {
            Recovery = read.Recovery,
            ReadMetadata = read.ReadMetadata,
            ConvertColorTo = read.ConvertColorTo,
            Hdr = read.Hdr,
            Frames = !page || vector.Frames.Equals(Range.All) ? read.Frames : vector.Frames,
            MinimumSize = read.MinimumSize,
            Region = read.Region,
        };
    }
}

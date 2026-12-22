using System.CommandLine;
using System.Globalization;
using System.Numerics;

using Egami.Cli.Hosting;
using Egami.Cli.Steps;
using Egami.Formats;
using Egami.Pixels;
using Egami.Svg;
using Egami.VectorFormats;

namespace Egami.Cli.Host;

/// <summary>
/// The Lottie options every command shares: <c>--animation</c> and <c>--theme</c> choose from a .lottie package and
/// <c>--slot name=value</c> gives a slot a value (Egami.VectorFormats' <see cref="LottieDecodeOptions"/>). Lottie inputs take
/// <c>--animate</c> and <c>--at</c> too. They change nothing for other inputs.
/// </summary>
internal sealed class LottieOptions
{
    /// <summary>The options' names and whether each takes a value, for <c>run</c>, which parses its own arguments; --slot repeats.</summary>
    public static readonly IReadOnlyDictionary<string, bool> Names = new Dictionary<string, bool>(StringComparer.Ordinal)
    {
        ["--animation"] = true,
        ["--theme"] = true,
    };

    private readonly Option<string?> _animation = new("--animation")
    {
        Description = "The animation of a .lottie input to load; 'egami info' lists them.",
        HelpName = "id",
        Recursive = true,
    };

    private readonly Option<string?> _theme = new("--theme")
    {
        Description = "The theme of a .lottie input to apply; an empty one applies none.",
        HelpName = "id",
        Recursive = true,
    };

    private readonly Option<string[]> _slot = new("--slot")
    {
        Description = "A value for a Lottie slot: name=#rrggbb, a number, x,y, @picture or text (text:12). Repeatable.",
        HelpName = "name=value",
        Recursive = true,
    };

    /// <summary>Adds the options to a command.</summary>
    public void AddTo(Command command)
    {
        command.Options.Add(_animation);
        command.Options.Add(_theme);
        command.Options.Add(_slot);
    }

    /// <summary>Builds the Lottie reader options a parse result gives, or <see langword="null"/> when it gives none.</summary>
    public LottieDecodeOptions? From(CliSession session, ParseResult result)
    {
        return Build(session, result.GetValue(_animation), result.GetValue(_theme), result.GetValue(_slot) ?? []);
    }

    /// <summary>Builds the Lottie reader options from the options' values, or <see langword="null"/> when none is given.</summary>
    /// <exception cref="UsageException">A slot is not one the option takes.</exception>
    public static LottieDecodeOptions? Build(CliSession session, string? animation, string? theme, IReadOnlyList<string> slots)
    {
        if (animation is null && theme is null && slots.Count == 0)
        {
            return null;
        }

        Dictionary<string, LottieSlotValue>? values = null;
        foreach (string slot in slots)
        {
            int equals = slot.IndexOf('=', StringComparison.Ordinal);
            if (equals < 1)
            {
                throw new UsageException($"--slot takes name=value, such as color=#ff0000, not '{slot}'.");
            }

            values ??= new(StringComparer.Ordinal);
            values[slot[..equals]] = Value(session, slot[(equals + 1)..]);
        }

        return new LottieDecodeOptions { AnimationId = animation, ThemeId = theme, Slots = values };
    }

    /// <summary>Whether a path names a Lottie animation by its extension.</summary>
    public static bool IsLottie(string path)
    {
        return path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".lottie", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".tgs", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether a file starts as a Lottie animation does, which its name alone does not say for .json.</summary>
    public static bool LooksLikeLottie(string path)
    {
        try
        {
            using FileStream file = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1);
            byte[] head = new byte[VectorFormat.Lottie.SignatureLength];
            return VectorFormat.Lottie.Matches(head.AsSpan(0, file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false)));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Gives a read the Lottie options, with <c>--animate</c>'s frame rate and <c>--at</c>'s moment, keeping everything the read
    /// itself sets.
    /// </summary>
    public static ReaderOptions Merge(LottieDecodeOptions? lottie, SvgDecodeOptions? animate, ReaderOptions? read)
    {
        read ??= new ReaderOptions();
        return (lottie ?? new LottieDecodeOptions()) with
        {
            AnimationFrameRate = animate?.AnimationFrameRate,
            Time = animate?.Time,
            Recovery = read.Recovery,
            ReadMetadata = read.ReadMetadata,
            ConvertColorTo = read.ConvertColorTo,
            Hdr = read.Hdr,
            Frames = read.Frames,
            MinimumSize = read.MinimumSize,
            Region = read.Region,
        };
    }

    private static LottieSlotValue Value(CliSession session, string text)
    {
        if (text.StartsWith("text:", StringComparison.Ordinal))
        {
            return LottieSlotValue.FromText(text[5..]);
        }

        if (text.StartsWith('#'))
        {
            Rgba8 color = ValueParsers.ParseColor(text);
            return LottieSlotValue.FromColor(new RgbaF32(color.R / 255f, color.G / 255f, color.B / 255f, 1));
        }

        if (text.StartsWith('@'))
        {
            FileInfo file = new(session.ResolvePath(text[1..]));
            if (file.Exists && file.Length > session.Limits.MaxTotalBytes)
            {
                throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), session.Limits.MaxTotalBytes, file.Length);
            }

            return LottieSlotValue.FromImage(File.ReadAllBytes(file.FullName));
        }

        string[] parts = text.Split(',');
        float[] numbers = [.. parts.Select(p => float.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out float n) && float.IsFinite(n) ? n : float.NaN)];
        return numbers switch
        {
            [var number] when !float.IsNaN(number) => LottieSlotValue.FromNumber(number),
            [var x, var y] when !float.IsNaN(x) && !float.IsNaN(y) => LottieSlotValue.FromVector(new Vector2(x, y)),
            _ => LottieSlotValue.FromText(text),
        };
    }
}

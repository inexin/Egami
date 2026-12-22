using System.Collections.Concurrent;
using System.Numerics;

using Egami.Fonts;

namespace Egami.VectorFormats.Lottie;

/// <summary>A font a document names: the family and style to look for, and how far its ascent reaches, in percent of the size.</summary>
internal sealed record LottieFont(string Family, string Style, int Weight, float Ascent);

/// <summary>A character whose outline the file holds, at a size of 100.</summary>
internal sealed record LottieGlyph(float Width, ShapeItem[] Shapes);

/// <summary>What a text layer's glyphs are drawn from: the file's own outlines first, then fonts.</summary>
internal sealed class TextSources
{
    public Dictionary<string, LottieFont> Fonts { get; } = new(StringComparer.Ordinal);

    public Dictionary<(string Character, string Family, string Style), LottieGlyph> Glyphs { get; } = [];

    /// <summary>Gets the app's fonts, or <see langword="null"/> for the installed ones.</summary>
    public FontCollection? Collection { get; init; }

    /// <summary>Gets the fonts a package brings, which come before the app's and the installed ones.</summary>
    public FontCollection Packaged { get; } = new();

    /// <summary>Gets the same fonts by their file names, as themes name them.</summary>
    public Dictionary<string, Typeface> PackagedByName { get; } = new(StringComparer.Ordinal);
}

/// <summary>The text of a layer from one moment on, and how it is set.</summary>
internal sealed class TextDocument
{
    public float Time { get; init; }

    public string Text { get; init; } = "";

    public string FontName { get; init; } = "";

    public float Size { get; init; } = 10;

    /// <summary>Gets 0 for left, 1 for right and 2 for center.</summary>
    public int Justify { get; init; }

    public float Tracking { get; init; }

    public float LineHeight { get; init; }

    public float BaselineShift { get; init; }

    public Vector3? Fill { get; init; }

    public Vector3? Stroke { get; init; }

    public float StrokeWidth { get; init; }

    public bool StrokeOverFill { get; init; }

    /// <summary>Gets the box the text wraps in, or <see langword="null"/> for text that starts at the layer's origin.</summary>
    public Vector2? BoxSize { get; init; }

    public Vector2 BoxPosition { get; init; }

    public bool AllCaps { get; init; }

    /// <summary>Gets or sets the letters set in their places, made when first drawn.</summary>
    public TextSetting? Setting { get; set; }
}

/// <summary>Which letters an animator changes, and how much.</summary>
internal sealed class TextSelector
{
    public Animatable Start { get; init; } = new(0f);

    public Animatable? End { get; init; }

    public Animatable Offset { get; init; } = new(0f);

    /// <summary>Gets whether start, end and offset count letters (2) rather than percent.</summary>
    public bool ByIndex { get; init; }

    /// <summary>Gets what counts as one: 1 a character, 2 one that is not a space, 3 a word, 4 a line.</summary>
    public int Based { get; init; } = 1;

    /// <summary>Gets the shape: 1 square, 2 ramp up, 3 ramp down, 4 triangle, 5 round, 6 smooth.</summary>
    public int Shape { get; init; } = 1;

    public Animatable Amount { get; init; } = new(100f);

    public Animatable EaseHigh { get; init; } = new(0f);

    public Animatable EaseLow { get; init; } = new(0f);

    public Animatable Smoothness { get; init; } = new(100f);

    public bool Random { get; init; }
}

/// <summary>What one animator does to the letters its selector picks; a property not named is <see langword="null"/>.</summary>
internal sealed class TextAnimator
{
    public required TextSelector Selector { get; init; }

    public Animatable? Anchor { get; init; }

    public Animatable? Position { get; init; }

    public Animatable? Scale { get; init; }

    public Animatable? Skew { get; init; }

    public Animatable? SkewAxis { get; init; }

    public Animatable? Rotation { get; init; }

    public Animatable? Opacity { get; init; }

    public Animatable? Fill { get; init; }

    public Animatable? Stroke { get; init; }

    public Animatable? StrokeWidth { get; init; }

    public Animatable? Tracking { get; init; }

    public Animatable? Hue { get; init; }

    public Animatable? Saturation { get; init; }

    public Animatable? Brightness { get; init; }
}

/// <summary>A text layer's documents in time and its animators.</summary>
internal sealed class TextData
{
    public required TextDocument[] Documents { get; init; }

    public required TextAnimator[] Animators { get; init; }

    public required TextSources Sources { get; init; }

    /// <summary>Gets what the letters turn and scale about: 1 each letter, 2 its word, 3 its line or 4 all of them.</summary>
    public int Grouping { get; init; } = 1;

    public Animatable Alignment { get; init; } = new(0, 0);

    public TextDocument? At(double frame)
    {
        TextDocument? current = Documents.Length > 0 ? Documents[0] : null;
        foreach (TextDocument document in Documents)
        {
            if (document.Time <= frame)
            {
                current = document;
            }
        }

        return current;
    }
}

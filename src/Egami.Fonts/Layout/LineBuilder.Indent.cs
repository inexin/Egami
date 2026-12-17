using System.Runtime.CompilerServices;

namespace Egami.Fonts.Layout;

/// <summary><see cref="ParagraphStyle.TextIndent"/>: which lines are indented and the room each has.</summary>
internal sealed partial class LineBuilder
{
    /// <summary>
    /// The indent of the line starting at <paramref name="start"/>: a first line is the paragraph's first, or with
    /// <see cref="TextIndent.EachLine"/> one after a hard break, and <see cref="TextIndent.Hanging"/> indents the others
    /// instead. It comes from the position alone, so a <see cref="LineFlow"/> keeps it when it rewinds.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal float IndentAt(int start) => _paragraph.Style.TextIndent.Size == 0 ? 0 : IndentOf(start);

    private float IndentOf(int start)
    {
        TextIndent indent = _paragraph.Style.TextIndent;
        bool first = start == 0 || (indent.EachLine && IsHardBreakAt(start - 1));
        return first != indent.Hanging ? indent.Size : 0;
    }

    /// <summary>The indent of a line that is no first line.</summary>
    private float RestIndent => _paragraph.Style.TextIndent is { Hanging: true } indent ? indent.Size : 0;

    /// <summary>
    /// The room a line starting at <paramref name="start"/> has to fill in a box <paramref name="width"/> wide. An indented
    /// line's room gets one unit in the last place of the width, so a box as wide as a line and its indent added up still holds
    /// the line after the two are taken apart again.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal float Room(float width, int start) => Less(width, IndentAt(start));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Less(float width, float indent) => indent == 0 || !float.IsFinite(width)
        ? width
        : width - indent + (MathF.BitIncrement(MathF.Abs(width)) - MathF.Abs(width));

    /// <summary>The width of the box of <paramref name="drafts"/> laid out without wrapping: the widest indent and line.</summary>
    internal float BoxWidth(List<LineDraft> drafts)
    {
        float widest = float.NegativeInfinity;
        foreach (LineDraft draft in drafts)
        {
            widest = Math.Max(widest, draft.ContentWidth + IndentAt(draft.Start));
        }

        return _paragraph.Style.TextIndent.Size == 0 ? widest : Math.Max(0, widest);
    }
}

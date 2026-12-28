using Egami.Drawing;
using Egami.GdiPlus;

namespace Egami.SystemDrawing.Internal;

/// <summary>What a pen draws along a path: the shared GDI+ pen geometry, and the line stopping short of a custom cap.</summary>
internal static class PenOutlines
{
    public static GdiPlusPenOutline Outline(Path path, GdiPlusPen pen, float width)
    {
        GdiPlusPenOutline whole = GdiPlusPens.Outline(path, pen, width);
        float start = Inset(pen.StartCap, pen.CustomStartCap, width), end = Inset(pen.EndCap, pen.CustomEndCap, width);
        if (start <= 0 && end <= 0)
        {
            return whole;
        }

        // The caps stay at the path's ends; the line between them is shortened by each cap's base inset.
        PathBuilder builder = new();
        foreach (ContourMeasure contour in new PathMeasure(path).Contours)
        {
            if (contour.IsClosed)
            {
                contour.AddSegment(builder, 0, contour.Length);
            }
            else
            {
                contour.AddSegment(builder, start, contour.Length - end);
            }
        }

        GdiPlusPenOutline shortened = GdiPlusPens.Outline(builder.ToPath(path.FillRule), pen, width);
        return new GdiPlusPenOutline(shortened.Outline, shortened.Clip, whole.Caps);
    }

    private static float Inset(int cap, GdiPlusCustomCap? custom, float width)
    {
        float inset = cap == GdiPlusPen.CapCustom && custom is { Arrow: false } ? custom.BaseInset * width * custom.WidthScale : 0;
        return float.IsFinite(inset) ? Math.Max(inset, 0) : 0;
    }
}

using System.Numerics;

using Egami.Drawing;

namespace Egami.VectorFormats.Cdr;

/// <summary>A fill (<c>fild</c>, <c>fill</c>; cdr-format-note.md, 5).</summary>
internal abstract record CdrFill
{
    /// <summary>
    /// Reads a fill record into its id and fill. Kinds this reader does not draw (PostScript, and kinds past texture) come back
    /// as <see cref="CdrOtherFill"/>.
    /// </summary>
    public static (uint Id, CdrFill Fill) Read(ref CdrData data)
    {
        int v = data.Version;
        uint id = data.U32();
        if (v >= 1300)
        {
            data.Skip(8);
        }

        ushort type = data.U16();
        CdrFill fill = type switch
        {
            0 => CdrNoFill.Instance,
            1 => ReadUniform(ref data),
            2 => CdrFountain.Read(ref data),
            7 or 8 => CdrTwoColorPattern.Read(ref data),
            9 or 10 or 11 => CdrImagePattern.Read(ref data, type),
            _ => new CdrOtherFill(type),
        };

        return (id, fill);
    }

    /// <summary>A version 3 fill stored inside the object's <c>lobj</c> (argument 0x14; cdr-v3-v6-note.md, 5.1).</summary>
    public static CdrFill ReadInline(ref CdrData data)
    {
        int type = data.U8();
        switch (type)
        {
            case 0:
                return CdrNoFill.Instance;
            case 1:
                return new CdrSolid(CdrColor.Read(ref data));
            case 2 or 4:
                double angle = data.Angle();
                CdrColor from = CdrColor.Read(ref data), to = CdrColor.Read(ref data);
                data.Skip(7);
                int pad = data.S16(), cx = data.S16(), cy = data.S16();
                return new CdrFountain(type == 2 ? 1 : 2, angle, pad, cx, cy, 50, [(from, 0), (to, 1)]);
            case 7:
                uint pattern = data.U32();
                CdrTile tile = InlineTile(ref data);
                CdrColor foreground = CdrColor.Read(ref data), background = CdrColor.Read(ref data);
                return new CdrTwoColorPattern(pattern, tile, foreground, background);
            case 10:
                uint vector = data.U16();
                return new CdrImagePattern(10, vector, InlineTile(ref data), null);
            default:
                return new CdrOtherFill(type);
        }
    }

    private static CdrTile InlineTile(ref CdrData data)
    {
        double width = data.Coord(), height = data.Coord();
        float ox = data.U16() / 100f, oy = data.U16() / 100f;
        int row = data.U16();
        data.Skip(1);
        return new CdrTile(width, height, false, false, ox, oy, row);
    }

    private static CdrSolid ReadUniform(ref CdrData data)
    {
        data.Skip(data.Version >= 1300 ? 13 : 2);
        return new CdrSolid(CdrColor.Read(ref data));
    }
}

/// <summary>No fill.</summary>
internal sealed record CdrNoFill : CdrFill
{
    public static CdrNoFill Instance { get; } = new();
}

/// <summary>A uniform fill.</summary>
internal sealed record CdrSolid(CdrColor Color) : CdrFill;

/// <summary>A fill kind this reader does not draw, by its number.</summary>
internal sealed record CdrOtherFill(int Type) : CdrFill;

/// <summary>
/// A fountain fill (5.3): kind (1 linear, 2 radial, 3 conical, 4 square), angle in radians, edge pad and centre offsets in
/// percent, the midpoint of a two-colour fill, and the stops with positions from 0 to 1.
/// </summary>
internal sealed record CdrFountain(int Kind, double Angle, int Pad, int CenterX, int CenterY, int Midpoint, (CdrColor Color, float Position)[] Stops) : CdrFill
{
    public static new CdrFountain Read(ref CdrData data)
    {
        int v = data.Version;
        data.Skip(v >= 1300 ? 8 : 2);
        int kind = data.U8();
        int pad;
        if (v >= 1300)
        {
            data.Skip(17);
            pad = data.S16();
        }
        else if (v >= 600)
        {
            data.Skip(19);
            pad = data.S32();
        }
        else
        {
            data.Skip(11);
            pad = data.S16();
        }

        double angle = data.Angle();
        int cx, cy;
        if (v >= 600)
        {
            cx = data.S32();
            cy = data.S32();
            data.Skip(2);
            data.U32();
        }
        else
        {
            cx = data.S16();
            cy = data.S16();
            data.U16();
        }

        int midpoint = data.U8();
        data.Skip(1);
        int count = (int)((v >= 600 ? data.U32() : data.U16()) & 0xFFFF);
        if (v >= 1300)
        {
            data.Skip(3);
        }

        int stopSize = 12 + (v >= 1500 ? 26 : v >= 1300 ? 5 : 0) + (v >= 600 ? 4 : 2) + (v >= 1300 ? 3 : 0);
        count = Math.Min(count, data.Remaining / stopSize);
        (CdrColor, float)[] stops = new (CdrColor, float)[count];
        for (int i = 0; i < count; i++)
        {
            CdrColor color = CdrColor.Read(ref data);
            data.Skip(v >= 1500 ? 26 : v >= 1300 ? 5 : 0);
            uint position = data.Word() & 0xFFFF;
            if (v >= 1300)
            {
                data.Skip(3);
            }

            stops[i] = (color, Math.Clamp(position / 100f, 0, 1));
        }

        return new CdrFountain(kind, angle, pad, cx, cy, midpoint, stops);
    }
}

/// <summary>
/// The tile of a pattern fill (5.4, 5.5): its size in inches (or shares of the object when <see cref="Relative"/>), the offset
/// of its first tile in shares of a tile, the row or column offset in percent, and whether it scales with the object.
/// </summary>
internal readonly record struct CdrTile(double Width, double Height, bool Relative, bool ScaleWithObject, float OffsetX, float OffsetY, int RowOffset)
{
    /// <summary>Reads the tile fields from the tile size to the flags.</summary>
    public static CdrTile Read(ref CdrData data, double width)
    {
        int v = data.Version;
        double height = v >= 600 ? data.S32() / 254000.0 : data.S16() / 1000.0;
        float ox = 0, oy = 0;
        if (v >= 900)
        {
            data.Skip(4);
        }
        else
        {
            ox = data.U16() / 100f;
            oy = data.U16() / 100f;
        }

        int row = data.U16();
        int flags = data.U8();
        bool relative = v < 900 && (flags & 0x04) != 0;
        bool scale = v >= 900 && (flags & 0x04) != 0;
        if (relative)
        {
            // A relative tile's size is a percentage of the object's, stored where the length would be.
            double unit = v >= 600 ? 254000 : 1000;
            (width, height) = (width * unit / 100, height * unit / 100);
        }

        return new CdrTile(width, height, relative, scale, ox, oy, row);
    }
}

/// <summary>A two-colour pattern fill (5.4): the <c>bmpf</c> bits by id, the tile, and the colours of clear and set bits.</summary>
internal sealed record CdrTwoColorPattern(uint Pattern, CdrTile Tile, CdrColor Foreground, CdrColor Background) : CdrFill
{
    public static new CdrTwoColorPattern Read(ref CdrData data)
    {
        int v = data.Version;
        data.Skip(v >= 1300 ? 8 : 2);
        uint id = data.U32();
        double width = v >= 600 ? data.S32() / 254000.0 : data.S16() / 1000.0;
        CdrTile tile = CdrTile.Read(ref data, width);

        data.Skip(v >= 1300 ? 6 : 1);
        CdrColor foreground = CdrColor.Read(ref data);
        if (v >= 1300)
        {
            data.Skip(v >= 1600 ? 31 : 10);
        }

        CdrColor background = CdrColor.Read(ref data);
        return new CdrTwoColorPattern(id, tile, foreground, background);
    }
}

/// <summary>
/// A bitmap pattern or texture (5.5, kinds 9 and 11), or a full-colour vector pattern (5.6, kind 10): the image or pattern id,
/// the tile, and for a vector pattern of CorelDRAW 6 to 12 the tile's rectangle in the pattern's own space.
/// </summary>
internal sealed record CdrImagePattern(int Type, uint Image, CdrTile Tile, (double X0, double Y0, double X1, double Y1)? TileRect) : CdrFill
{
    public static CdrImagePattern Read(ref CdrData data, int type)
    {
        int v = data.Version;
        double width;
        if (v < 600)
        {
            // Versions 3 to 5 (cdr-v3-v6-note.md, 5.2): the id comes first; a texture is one tile over the whole object.
            data.Skip(2);
            if (type == 11)
            {
                return new CdrImagePattern(type, data.U32(), new CdrTile(1, 1, true, false, 0, 0, 0), null);
            }

            uint first = data.U16();
            width = data.U16() / 1000.0;
            CdrTile old = CdrTile.Read(ref data, width);
            return new CdrImagePattern(type, first, old, null);
        }

        if (v >= 1300)
        {
            while (true)
            {
                uint tag = data.U32();
                if (tag == 0x640)
                {
                    data.Skip((int)Math.Min(data.U32(), int.MaxValue));
                }
                else if (tag == 0x514)
                {
                    data.Skip(4);
                }
                else
                {
                    width = tag / 254000.0;
                    break;
                }
            }
        }
        else
        {
            data.Skip(2);
            data.U32();
            width = data.U32() / 254000.0;
        }

        CdrTile tile = CdrTile.Read(ref data, width);

        (double, double, double, double)? rect = null;
        if (v >= 1300)
        {
            data.Skip(17);
        }
        else if (type == 10)
        {
            data.Skip(1);
            rect = (data.Coord(), data.Coord(), data.Coord(), data.Coord());
            data.Skip(4);
        }
        else
        {
            data.Skip(21);
        }

        return new CdrImagePattern(type, data.U32(), tile, rect);
    }
}

/// <summary>An outline (<c>outl</c>, 6.1): line flags, cap, join, width in inches, nib stretch and angle, colour, dashes and arrowheads.</summary>
internal sealed record CdrOutline(int Flags, int Cap, int Join, double Width, double Stretch, double Angle, CdrColor Color, ushort[] Dashes, uint StartArrow, uint EndArrow)
{
    public static (uint Id, CdrOutline Outline) Read(ref CdrData data)
    {
        int v = data.Version;
        uint id = data.U32();
        if (v >= 1300)
        {
            for (int guard = 0; guard < 1000; guard++)
            {
                uint tag = data.U32();
                uint length = data.U32();
                if (tag == 1)
                {
                    break;
                }

                data.Skip((int)Math.Min(length, int.MaxValue));
            }
        }

        int flags = data.U16(), cap = data.U16(), join = data.U16();
        if (v >= 600 && v < 1300)
        {
            data.Skip(2);
        }

        double width = data.Coord();
        double stretch = data.U16() / 100.0;
        if (v >= 600)
        {
            data.Skip(2);
        }

        double angle = data.Angle();
        data.Skip(v >= 1300 ? 46 : v >= 600 ? 52 : 0);
        CdrColor color = CdrColor.Read(ref data);
        data.Skip(v >= 600 ? 16 : 10);
        int start = data.Position;
        int count = data.U16();
        int area = v >= 600 ? 22 : 20;
        count = Math.Min(count, (area - 2) / 2);
        ushort[] dashes = new ushort[count];
        for (int i = 0; i < count; i++)
        {
            dashes[i] = data.U16();
        }

        data.Position = start;
        data.Skip(area);
        uint startArrow = data.U32(), endArrow = data.U32();
        return (id, new CdrOutline(flags, cap, join, width, stretch, angle, color, dashes, startArrow, endArrow));
    }

    /// <summary>
    /// A version 3 outline stored inside the object's <c>lobj</c> (argument 0x0A; cdr-v3-v6-note.md, 6.1): there are no
    /// arrowheads before version 5.
    /// </summary>
    public static CdrOutline ReadInline(ref CdrData data)
    {
        int kind = data.U8();
        double width = data.Coord();
        double stretch = data.U16() / 100.0;
        double angle = data.Angle();
        CdrColor color = CdrColor.Read(ref data);
        data.Skip(7);
        int start = data.Position;
        int count = Math.Min((int)data.U8(), 10);
        ushort[] dashes = new ushort[count];
        for (int i = 0; i < count; i++)
        {
            dashes[i] = data.U8();
        }

        data.Position = start + 11;
        int join = data.U16(), cap = data.U16();
        return new CdrOutline(kind == 0 ? 1 : kind * 2, cap, join, width, stretch, angle, color, dashes, 0, 0);
    }
}

/// <summary>Arrowheads (<c>arrw</c>, 6.3): the shape in its own units, with points stored as (y, x).</summary>
internal static class CdrArrow
{
    public static (uint Id, Path Shape) Read(ref CdrData data)
    {
        uint id = data.U32();
        data.Skip(data.Version >= 600 ? 4 : 2);
        int count = data.U16();
        data.Skip(4);
        int pointSize = data.Wide ? 8 : 4;
        count = Math.Min(count, data.Remaining / (1 + pointSize));
        ReadOnlySpan<byte> types = data.Bytes(count);
        data.Skip(1);
        Vector2[] points = new Vector2[count];
        for (int i = 0; i < count; i++)
        {
            double y = data.Coord(), x = data.Coord();
            points[i] = new Vector2((float)x, (float)y);
        }

        return (id, CdrPaths.FromPoints(points, types, out _));
    }
}

/// <summary>Builds paths from CorelDRAW point lists: the point type bytes of curves, paths, arrowheads and bitmap outlines (4.3).</summary>
internal static class CdrPaths
{
    /// <summary>A path from points and their type bytes; <paramref name="closed"/> tells whether any subpath is closed.</summary>
    public static Path FromPoints(ReadOnlySpan<Vector2> points, ReadOnlySpan<byte> types, out bool closed)
    {
        PathBuilder builder = new();
        closed = false;
        bool open = false;
        Vector2 first = default, last = default;
        Span<Vector2> pending = stackalloc Vector2[2];
        int controls = 0, segments = 0;
        int n = Math.Min(points.Length, types.Length);
        for (int i = 0; i < n; i++)
        {
            Vector2 p = points[i];
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y))
            {
                continue;
            }

            byte type = types[i];
            bool a = (type & 0x40) != 0, b = (type & 0x80) != 0;
            if (!a && !b)
            {
                // A subpath with no segment, such as a lone node, closes nothing.
                if (open && (type & 0x08) != 0)
                {
                    builder.Close();
                    closed |= segments > 0;
                }
                else if (open && segments > 0 && Vector2.DistanceSquared(first, last) < 1e-12f)
                {
                    closed = true;
                }

                builder.MoveTo(p);
                first = last = p;
                open = true;
                controls = segments = 0;
                continue;
            }

            if (!open)
            {
                builder.MoveTo(p);
                first = last = p;
                open = true;
                controls = segments = 0;
                continue;
            }

            if (a && b)
            {
                if (controls < 2)
                {
                    pending[controls] = p;
                }
                else
                {
                    pending[0] = pending[1];
                    pending[1] = p;
                }

                controls = Math.Min(controls + 1, 2);
                continue;
            }

            if (b && controls == 2)
            {
                builder.CubicTo(pending[0], pending[1], p);
            }
            else
            {
                builder.LineTo(p);
            }

            controls = 0;
            segments++;
            last = p;
            if ((type & 0x08) != 0)
            {
                builder.Close();
                closed = true;
                open = false;
                last = first;
            }
        }

        if (open && segments > 0 && Vector2.DistanceSquared(first, last) < 1e-12f)
        {
            closed = true;
        }

        return builder.ToPath(FillRule.EvenOdd);
    }
}

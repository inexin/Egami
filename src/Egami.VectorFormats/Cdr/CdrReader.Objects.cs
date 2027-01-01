using System.Buffers.Binary;
using System.Numerics;

using Egami.Colors;
using Egami.Drawing;
using Egami.Pixels;
using Egami.VectorFormats.Odg;

namespace Egami.VectorFormats.Cdr;

/// <summary>The first pass over the file's resources, and objects with their looks.</summary>
internal sealed partial class CdrReader
{
    /// <summary>The smallest arrowhead unit, in inches (6.3).</summary>
    private const double MinArrowUnit = 0.028;

    /// <summary>The thinnest line drawn at its width, in points (half a hundredth of a millimetre); thinner ones are hairlines.</summary>
    private const float MinLineWidth = 0.014f;

    /// <summary>
    /// Pass 1: the resources scattered over the file, wherever they are: fills, outlines, arrowheads, images, pattern bits,
    /// vector patterns, palette colours, colour profiles, the style table and the thumbnail. The first of an id wins.
    /// </summary>
    private void Collect(CdrNode root, int depth)
    {
        Stack<CdrNode> stack = new();
        stack.Push(root);
        while (stack.Count > 0)
        {
            CdrNode node = stack.Pop();
            if (node.ListType is not null)
            {
                if (node.ListType == "sytr")
                {
                    _report.Warn("Cdr.SymbolSkipped", "Symbols are not drawn: their definitions and instances are left out.");
                    continue;
                }

                if (node.ListType == "stlt")
                {
                    if (_version < 700)
                    {
                        // CorelDRAW 4 to 6 keep one styd record a style (cdr-v3-v6-note.md, 8.2).
                        foreach (CdrNode styd in node.Records("styd"))
                        {
                            Guard("style", styd, n => _styles.ReadStyd(n.Data.Span, _version));
                        }
                    }
                    else
                    {
                        Guard("style table", node, n => _styles = CdrStyles.Read(n.Data.Span, _version));
                    }

                    continue;
                }

                if (node.ListType is "vect" or "clpt" && node.Records("spnd").FirstOrDefault() is { Data.Length: >= 2 } spnd)
                {
                    uint id = spnd.Data.Length >= 4 && _version >= 600 ? BinaryPrimitives.ReadUInt32LittleEndian(spnd.Data.Span) : BinaryPrimitives.ReadUInt16LittleEndian(spnd.Data.Span);
                    _vectors.TryAdd(id, node);
                }

                for (int i = node.Children.Count - 1; i >= 0; i--)
                {
                    stack.Push(node.Children[i]);
                }

                continue;
            }

            switch (node.Id)
            {
                case "fild" or "fill":
                    Guard("fill", node, n =>
                    {
                        CdrData data = new(n.Data.Span, _version);
                        (uint id, CdrFill fill) = CdrFill.Read(ref data);
                        _fills.TryAdd(id, fill);
                    });
                    break;
                case "outl":
                    Guard("outline", node, n =>
                    {
                        CdrData data = new(n.Data.Span, _version);
                        (uint id, CdrOutline outline) = CdrOutline.Read(ref data);
                        _outlines.TryAdd(id, outline);
                    });
                    break;
                case "arrw":
                    Guard("arrowhead", node, n =>
                    {
                        CdrData data = new(n.Data.Span, _version);
                        _budget.Charge(n.Data.Length);
                        (uint id, Path shape) = CdrArrow.Read(ref data);
                        _arrows.TryAdd(id, shape);
                    });
                    break;
                case "bmp ":
                    Guard("image", node, n =>
                    {
                        CdrData data = new(n.Data.Span, _version);
                        (uint id, CdrImage image) = CdrImage.Read(ref data, _colors, _context, _budget);
                        _images.TryAdd(id, image);
                    });
                    break;
                case "bmpf":
                    Guard("pattern", node, n =>
                    {
                        CdrData data = new(n.Data.Span, _version);
                        (uint id, int w, int h, byte[] bits) = CdrImage.ReadPattern(ref data);
                        _budget.Charge(bits.Length);
                        _patterns.TryAdd(id, (w, h, bits));
                    });
                    break;
                case "uidr":
                    Guard("palette colour", node, n =>
                    {
                        CdrData data = new(n.Data.Span, _version);
                        uint index = data.U32();
                        data.Skip(40);
                        _colors.Palette.TryAdd(index & 0xFFFF, CdrColor.Read(ref data));
                    });
                    break;
                case "font":
                    Guard("font", node, n =>
                    {
                        CdrData data = new(n.Data.Span, _version);
                        (ushort id, CdrFont font) = CdrText.ReadFont(ref data);
                        _fonts.TryAdd(id, font);
                    });
                    break;
                case "txsm":
                    Guard("text", node, ReadTextBody);
                    break;
                case "DISP" when _thumbnail is null:
                    _thumbnail = Thumbnail(node.Data.Span);
                    break;
            }
        }

        _ = depth;
    }

    /// <summary>Reads one record, turning a record that ends early or holds what this reader does not decode into a warning.</summary>
    private void Guard(string what, CdrNode node, Action<CdrNode> read)
    {
        try
        {
            read(node);
        }
        catch (CdrTruncatedException e)
        {
            _report.Warn("Cdr.RecordSkipped", $"A {what} record could not be read ({e.Message}); it is left out.");
        }
        catch (NotSupportedException e)
        {
            _report.Warn("Cdr.RecordSkipped", $"A {what} record is left out: {e.Message}.");
        }
        catch (LimitExceededException e) when (!_budget.IsSpent)
        {
            _report.Warn("Cdr.RecordSkipped", $"A {what} record is left out: {e.Message}");
        }
    }

    /// <summary>The thumbnail of a <c>DISP</c> record (1.6): a Windows DIB after 4 bytes, made a BMP file and read.</summary>
    internal Raster<Rgba8>? Thumbnail(ReadOnlySpan<byte> record)
    {
        if (record.Length < 4 + 40)
        {
            return null;
        }

        ReadOnlySpan<byte> dib = record[4..];
        uint imageSize = BinaryPrimitives.ReadUInt32LittleEndian(dib[20..]);
        int headerSize = BinaryPrimitives.ReadInt32LittleEndian(dib);
        int bpp = BinaryPrimitives.ReadUInt16LittleEndian(dib[14..]);
        uint colours = BinaryPrimitives.ReadUInt32LittleEndian(dib[32..]);
        long offset = imageSize > 0 && imageSize < dib.Length
            ? 14 + dib.Length - imageSize
            : 14 + headerSize + ((colours != 0 ? colours : bpp <= 8 ? 1u << bpp : 0) * 4);
        byte[] bmp = new byte[14 + dib.Length];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(2), bmp.Length);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(10), (int)Math.Clamp(offset, 14, bmp.Length));
        dib.CopyTo(bmp.AsSpan(14));
        try
        {
            return Raster.Load<Rgba8>(bmp, _context with { Diagnostics = null });
        }
        catch (EgamiException e)
        {
            _report.Warn("Cdr.ThumbnailSkipped", "The thumbnail could not be read: " + e.Message);
            return null;
        }
    }

    /// <summary>An object (<c>obj </c>): its <c>loda</c> record's geometry and looks, placed by its transform; null when it draws nothing.</summary>
    private OdgItem? ReadObject(CdrNode obj, Matrix3x2 place)
    {
        CdrNode? loda = Own(obj, "loda").FirstOrDefault() ?? Own(obj, "lobj").FirstOrDefault();
        if (loda is null)
        {
            return null;
        }

        // Many objects may point at the same bytes, so each is counted.
        _budget.Charge(CdrBudget.ObjectBytes + loda.Data.Length);
        ReadOnlySpan<byte> record = loda.Data.Span;
        List<(uint Type, int Offset, int Length)> arguments = Arguments(record);
        uint objectType;
        try
        {
            CdrData head = new(record, _version);
            head.Skip((head.Wide ? 4 : 2) * 4);
            objectType = head.Word();
        }
        catch (CdrTruncatedException)
        {
            return null;
        }

        if (_version < 400 && objectType <= 5)
        {
            // Version 3's object kinds are one lower (cdr-v3-v6-note.md, 3).
            objectType++;
        }

        Matrix3x2 matrix = InlineTransform(arguments, record) * Transform(obj);
        Matrix3x2 full = matrix * place;
        if (!Finite(full))
        {
            _report.Warn("Cdr.RecordSkipped", "An object's transform is out of range; the object is left out.");
            return null;
        }
        int geometry = arguments.FindIndex(a => a.Type == 0x1E);
        try
        {
            Path? path = null;
            bool closed = true;
            if (geometry >= 0 || objectType == 0x26)
            {
                CdrData data = new(geometry >= 0 ? record[arguments[geometry].Offset..] : [], _version);
                switch (objectType)
                {
                    case 0x01:
                        path = CdrGeometry.Rectangle(ref data);
                        break;
                    case 0x02:
                        path = CdrGeometry.Ellipse(ref data, out closed);
                        break;
                    case 0x03:
                        path = CdrGeometry.Curve(ref data, out closed);
                        break;
                    case 0x25:
                        path = CdrGeometry.NewPath(ref data, out closed);
                        break;
                    case 0x14:
                        int parameters = arguments.FindIndex(a => a.Type == 0x2AF8);
                        if (parameters < 0)
                        {
                            path = CdrGeometry.Curve(ref data, out closed);
                            break;
                        }

                        CdrData polygon = new(record[arguments[parameters].Offset..], _version);
                        path = CdrGeometry.Polygon(ref data, ref polygon, out int built);
                        _budget.Charge(16L * built);
                        break;
                    case 0x26:
                        if (Own(obj, "ppdt").FirstOrDefault() is not { } ppdt)
                        {
                            return null;
                        }

                        _budget.Charge(ppdt.Data.Length);
                        CdrData spline = new(ppdt.Data.Span, _version);
                        path = CdrGeometry.Spline(ref spline);
                        closed = false;
                        break;
                    case 0x05:
                        return Bitmap(ref data, arguments, record, obj, matrix, place);
                    case 0x04 or 0x06:
                        return TextObject(objectType, ref data, arguments, record, obj, full);
                    case 0x0A:
                        _report.Warn("Cdr.OleSkipped", "Embedded OLE objects are not drawn; they are left out.");
                        return null;
                    default:
                        _report.Warn("Cdr.ObjectSkipped", $"Objects of the unknown kind 0x{objectType:X2} are left out.");
                        return null;
                }
            }

            if (path is null)
            {
                return null;
            }

            Path placed = path.Transform(full);
            OdgShape shape = new() { Box = placed.Bounds };
            shape.Outlines.Add(new OdgOutline(placed, Fill: closed, Stroke: true));
            shape.Open = !closed;
            (CdrFill? fill, CdrOutline? outline) = Looks(arguments, record);
            float opacity = Opacity(arguments, record);
            if (closed && fill is not null)
            {
                shape.Fill = FillLook(fill, obj, matrix, placed.Bounds, opacity);
            }

            shape.Stroke = Stroke(outline, matrix);
            return shape.Fill is null && shape.Stroke is null ? null : shape;
        }
        catch (CdrTruncatedException e)
        {
            _report.Warn("Cdr.RecordSkipped", $"An object's record could not be read ({e.Message}); it is left out.");
            return null;
        }
    }

    /// <summary>
    /// A version 3 object's own transform, inside its <c>lobj</c> (argument 0x64; cdr-v3-v6-note.md, 4.2), or the identity.
    /// </summary>
    private Matrix3x2 InlineTransform(List<(uint Type, int Offset, int Length)> arguments, ReadOnlySpan<byte> record)
    {
        int index = _version < 400 ? arguments.FindIndex(a => a.Type == 0x64) : -1;
        if (index < 0)
        {
            return Matrix3x2.Identity;
        }

        try
        {
            int start = arguments[index].Offset;
            CdrData data = new(record[start..], _version);
            data.Skip(10);
            data.Position = data.U16();
            double a = data.Fixed(), b = data.Fixed(), tx = data.S32() / 1000.0, c = data.Fixed(), d = data.Fixed(), ty = data.S32() / 1000.0;
            return new Matrix3x2((float)a, (float)c, (float)b, (float)d, (float)tx, (float)ty);
        }
        catch (CdrTruncatedException)
        {
            _report.Warn("Cdr.RecordSkipped", "A transform record ends early; its matrix is left out.");
            return Matrix3x2.Identity;
        }
    }

    /// <summary>The fill and outline an object's arguments give, or its style gives (2.4); null where there is none.</summary>
    private (CdrFill? Fill, CdrOutline? Outline) Looks(List<(uint Type, int Offset, int Length)> arguments, ReadOnlySpan<byte> record)
    {
        if (_version < 400)
        {
            return (Inline(arguments, record, 0x14, static (ref CdrData d) => CdrFill.ReadInline(ref d)),
                Inline(arguments, record, 0x0A, static (ref CdrData d) => CdrOutline.ReadInline(ref d)));
        }

        uint? fillId = null, outlineId = null, style = null;
        foreach ((uint type, int offset, int length) in arguments)
        {
            if (length < 2)
            {
                continue;
            }

            ReadOnlySpan<byte> value = record[offset..];
            uint word = length >= 4 ? BinaryPrimitives.ReadUInt32LittleEndian(value) : BinaryPrimitives.ReadUInt16LittleEndian(value);
            switch (type)
            {
                case 0x14:
                    fillId = word;
                    break;
                case 0x0A:
                    outlineId = word;
                    break;
                case 0xC8:
                    style = _version >= 600 || length < 4 ? word : BinaryPrimitives.ReadUInt16LittleEndian(value);
                    break;
            }
        }

        if (fillId is null or 0 && style is uint s1)
        {
            fillId = _styles.FillOf(s1);
        }

        if (outlineId is null or 0 && style is uint s2)
        {
            outlineId = _styles.OutlineOf(s2);
        }

        CdrFill? fill = fillId is uint f && f != 0 && _fills.TryGetValue(f, out CdrFill? found) ? found : null;
        CdrOutline? outline = outlineId is uint o && o != 0 && _outlines.TryGetValue(o, out CdrOutline? line) ? line : null;
        return (fill, outline);
    }

    private delegate T InlineReader<T>(ref CdrData data);

    /// <summary>A version 3 look stored in the argument of a type, or null when there is none or it ends early.</summary>
    private T? Inline<T>(List<(uint Type, int Offset, int Length)> arguments, ReadOnlySpan<byte> record, uint type, InlineReader<T> read)
        where T : class
    {
        int index = arguments.FindIndex(a => a.Type == type);
        if (index < 0)
        {
            return null;
        }

        try
        {
            CdrData data = new(record[arguments[index].Offset..], _version);
            return read(ref data);
        }
        catch (CdrTruncatedException)
        {
            _report.Warn("Cdr.RecordSkipped", "An object's fill or outline ends early; it is left out.");
            return null;
        }
    }

    /// <summary>The object's uniform transparency (argument 0x1F40, 5.7), as the fill's opacity.</summary>
    private float Opacity(List<(uint Type, int Offset, int Length)> arguments, ReadOnlySpan<byte> record)
    {
        int index = arguments.FindIndex(a => a.Type == 0x1F40);
        if (index < 0)
        {
            return 1;
        }

        try
        {
            CdrData data = new(record[arguments[index].Offset..], _version);
            data.Skip(_version >= 1300 ? 14 : 10);
            return Math.Clamp(data.U16() / 1000f, 0, 1);
        }
        catch (CdrTruncatedException)
        {
            return 1;
        }
    }

    /// <summary>Returns whether a transform keeps drawings within a range floats hold: no part past a million times a point.</summary>
    private static bool Finite(Matrix3x2 m) =>
        Math.Abs(m.M11) < 1e6f && Math.Abs(m.M12) < 1e6f && Math.Abs(m.M21) < 1e6f && Math.Abs(m.M22) < 1e6f && Math.Abs(m.M31) < 1e9f && Math.Abs(m.M32) < 1e9f;

    /// <summary>The scale an object's transform gives its x and y axes.</summary>
    private static (float X, float Y) Scale(Matrix3x2 m) =>
        (MathF.Sqrt((m.M11 * m.M11) + (m.M12 * m.M12)), MathF.Sqrt((m.M21 * m.M21) + (m.M22 * m.M22)));

    /// <summary>An outline as a stroke in points (6.2), or null for none.</summary>
    internal OdgStroke? Stroke(CdrOutline? outline, Matrix3x2 matrix)
    {
        if (outline is null || (outline.Flags & 0x01) != 0)
        {
            return null;
        }

        if ((outline.Flags & 0x06) == 0)
        {
            return new OdgStroke(new RgbaF32(0, 0, 0, 1), 0, LineCap.Butt, LineJoin.Miter, null, null, null);
        }

        (float sx, float sy) = Scale(matrix);
        double width = outline.Width;
        if ((outline.Flags & 0x20) != 0)
        {
            width *= Math.Max(sx, sy);
        }

        if (outline.Stretch > 0)
        {
            width *= outline.Stretch;
        }

        // A width read from a broken file may be negative or past what a float holds; a stroke wider than a mile is drawn as one.
        float points = double.IsFinite(width) ? (float)Math.Min(Math.Abs(width) * 72, 100_000) : 0;

        // Lines thinner than half a hundredth of a millimetre (laser cutters' cut lines, often 0.001 pt) show as hairlines, one
        // device pixel wide, as CorelDRAW's own thumbnails show them; drawn at their width they would vanish. A 0.01 mm line
        // keeps its width, as LibreOffice draws it.
        if (points < MinLineWidth)
        {
            points = 0;
        }
        DashPattern? dash = null;
        if ((outline.Flags & 0x04) != 0 && outline.Dashes.Length > 0)
        {
            dash = Dashes(outline.Dashes, Math.Max(points, 1));
        }

        LineCap cap = outline.Cap switch { 1 => LineCap.Round, 2 => LineCap.Square, _ => LineCap.Butt };
        LineJoin join = outline.Join switch { 1 => LineJoin.Round, 2 => LineJoin.Bevel, _ => LineJoin.Miter };
        double arrowUnit = Math.Max(2 * points, MinArrowUnit * 72);
        return new OdgStroke(_colors.ToRgb(outline.Color), points, cap, join, dash, Arrow(outline.StartArrow, arrowUnit), Arrow(outline.EndArrow, arrowUnit));
    }

    /// <summary>A dash list in units of <paramref name="unit"/> points, or null when every length is zero.</summary>
    private DashPattern? Dashes(ushort[] dashes, float unit)
    {
        if (!_dashPatterns.TryGetValue((dashes, unit), out DashPattern? pattern))
        {
            // An odd list is taken twice.
            int length = dashes.Length % 2 == 0 ? dashes.Length : dashes.Length * 2;
            _budget.Charge(CacheEntryBytes + (sizeof(float) * (long)length));
            if (dashes.Any(d => d > 0))
            {
                float[] intervals = new float[length];
                for (int i = 0; i < length; i++)
                {
                    intervals[i] = dashes[i % dashes.Length] * unit;
                }

                pattern = new DashPattern(intervals);
            }

            _dashPatterns[(dashes, unit)] = pattern;
        }

        return pattern;
    }

    /// <summary>
    /// An arrowhead as a line end: its shape in arrowhead units, scaled to points, turned so its axis (the x axis, pointing
    /// out of the line) points to negative y with the tip at (0, 0) and the body at positive y, as line ends are drawn.
    /// </summary>
    private OdgMarker? Arrow(uint id, double unit)
    {
        if (id == 0 || !_arrows.TryGetValue(id, out Path? shape) || shape.IsEmpty)
        {
            return null;
        }

        if (_markers.TryGetValue((id, unit), out OdgMarker? made))
        {
            return made;
        }

        _budget.Charge(CacheEntryBytes + (12L * shape.Points.Length));

        // The arrowhead's y axis is up and its tip at its largest x; turned without mirroring, the tip goes to (0, 0).
        RectF bounds = shape.Bounds;
        Matrix3x2 turn = Matrix3x2.CreateTranslation(-bounds.Right, 0) * new Matrix3x2(0, -1, -1, 0, 0, 0) * Matrix3x2.CreateScale((float)unit);
        Path marker = shape.Transform(turn);
        RectF size = marker.Bounds;
        return _markers[(id, unit)] = new OdgMarker(marker, size.Width, size.Height, Center: false);
    }

    /// <summary>A fill as an ODF-like fill look over the object's bounds on the page (points).</summary>
    internal OdgFillLook? FillLook(CdrFill fill, CdrNode? obj, Matrix3x2 matrix, RectF box, float opacity)
    {
        OdgFill? result = fill switch
        {
            CdrNoFill => null,
            CdrSolid solid => new OdgSolidFill(_colors.ToRgb(solid.Color)),
            CdrFountain fountain => Fountain(fountain, matrix),
            CdrTwoColorPattern pattern => TwoColor(pattern, obj, matrix, box),
            CdrImagePattern image => ImagePattern(image, obj, matrix, box),
            CdrOtherFill other => Other(other),
            _ => null,
        };

        return result is null ? null : new OdgFillLook(result, opacity, null);
    }

    private OdgFill? Other(CdrOtherFill fill)
    {
        _report.Warn("Cdr.FillSkipped", fill.Type == 6
            ? "PostScript fills are not drawn; such objects are left unfilled."
            : $"Fills of the unknown kind {fill.Type} are not drawn; such objects are left unfilled.");
        return null;
    }

    /// <summary>
    /// A fountain fill (5.3) as an ODF gradient over the object's bounds: the angle turned with the object, the edge pad as a
    /// border (twice for radial and square fills), the centre offset from the middle, and the midpoint as an extra stop.
    /// </summary>
    private OdgGradientFill? Fountain(CdrFountain fountain, Matrix3x2 matrix)
    {
        if (fountain.Stops.Length == 0)
        {
            return null;
        }

        GradientStop[] stops = Stops(fountain);

        // From CorelDRAW 6 the angle is in the object's own space (5.3): turned with the object onto the page.
        double angle = fountain.Angle;
        if (_version >= 600)
        {
            Vector2 direction = Vector2.TransformNormal(new Vector2((float)Math.Cos(angle), (float)Math.Sin(angle)), matrix);
            if (direction.LengthSquared() > 0)
            {
                angle = Math.Atan2(direction.Y, direction.X);
            }
        }

        float degrees = (float)(angle * 180 / Math.PI);
        float pad = Math.Clamp(fountain.Pad, 0, 100) / 100f;
        float cx = 0.5f + (fountain.CenterX / 200f), cy = 0.5f - (fountain.CenterY / 200f);
        OdgGradient gradient = fountain.Kind switch
        {
            2 => new OdgGradient("radial", stops, 0, Math.Min(pad * 2, 1), cx, cy, 0),
            3 => new OdgGradient("conical", stops, degrees, 0, cx, cy, 0),
            4 => new OdgGradient("square", stops, degrees, Math.Min(pad * 2, 1), cx, cy, 0),
            _ => new OdgGradient("linear", stops, degrees + 90, pad, 0.5f, 0.5f, 0),
        };

        return new OdgGradientFill(gradient);
    }

    /// <summary>A fountain's colour stops in order, with its midpoint as an extra one: the same array for every object it fills.</summary>
    private GradientStop[] Stops(CdrFountain fountain)
    {
        if (_fountainStops.TryGetValue(fountain, out GradientStop[]? made))
        {
            return made;
        }

        _budget.Charge(CacheEntryBytes + (24L * (fountain.Stops.Length + 1)));
        List<GradientStop> stops = [.. fountain.Stops.Select(s => new GradientStop(s.Position, _colors.ToRgb(s.Color)))];
        stops.Sort((a, b) => a.Offset.CompareTo(b.Offset));
        if (stops.Count == 2 && fountain.Midpoint is > 0 and < 100 and not 50)
        {
            RgbaF32 a = stops[0].Color, b = stops[1].Color;
            float at = stops[0].Offset + ((stops[1].Offset - stops[0].Offset) * fountain.Midpoint / 100f);
            stops.Insert(1, new GradientStop(at, new RgbaF32((a.R + b.R) / 2, (a.G + b.G) / 2, (a.B + b.B) / 2, (a.A + b.A) / 2)));
        }

        if (stops.Count == 1)
        {
            stops.Add(new GradientStop(1, stops[0].Color));
        }

        return _fountainStops[fountain] = [.. stops];
    }

    /// <summary>The tile's size in points on the page, and where tiles start.</summary>
    private static (Vector2 Size, Vector2 Offset)? Tile(CdrTile tile, CdrNode? obj, Matrix3x2 matrix, RectF box)
    {
        Vector2 size = tile.Relative
            ? new Vector2((float)(tile.Width * box.Width), (float)(tile.Height * box.Height))
            : new Vector2((float)(tile.Width * 72), (float)(tile.Height * 72));
        if (tile.ScaleWithObject)
        {
            (float sx, float sy) = Scale(matrix);
            size *= new Vector2(sx, sy);
        }

        size = Vector2.Abs(size);
        if (!(size.X > 0.05f && size.Y > 0.05f) || !float.IsFinite(size.X) || !float.IsFinite(size.Y))
        {
            return null;
        }

        Vector2 offset = new(tile.OffsetX, -tile.OffsetY);
        if (obj is not null && Own(obj, "ftil").FirstOrDefault() is { Data.Length: >= 48 } ftil)
        {
            ReadOnlySpan<byte> m = ftil.Data.Span;
            double tx = BinaryPrimitives.ReadDoubleLittleEndian(m[16..]) / 254000 * 72;
            double ty = BinaryPrimitives.ReadDoubleLittleEndian(m[40..]) / 254000 * 72;
            if (double.IsFinite(tx) && double.IsFinite(ty))
            {
                offset = new Vector2((float)Fraction(tx / size.X), (float)Fraction(-ty / size.Y));
            }
        }

        return (size, offset);
    }

    private static double Fraction(double value) => value - Math.Floor(value);

    /// <summary>A two-colour pattern (5.4): the bits tiled, clear bits in the first colour and set bits in the second.</summary>
    private OdgFill? TwoColor(CdrTwoColorPattern pattern, CdrNode? obj, Matrix3x2 matrix, RectF box)
    {
        RgbaF32 foreground = _colors.ToRgb(pattern.Foreground), background = _colors.ToRgb(pattern.Background);
        if (!_patterns.TryGetValue(pattern.Pattern, out (int Width, int Height, byte[] Bits) bits))
        {
            return new OdgSolidFill(background);
        }

        if (Tile(pattern.Tile, obj, matrix, box) is not { } tile)
        {
            return new OdgSolidFill(background);
        }

        Rgba8 fore = Rgba8.FromScaled(foreground.ToScaled()), back = Rgba8.FromScaled(background.ToScaled());
        if (_patternPictures.TryGetValue((pattern.Pattern, fore, back), out OdgPicture? shared))
        {
            return Tiled(shared, tile, pattern.Tile.RowOffset);
        }

        _budget.Charge(4L * bits.Width * bits.Height);
        Raster<Rgba8> raster = Raster.Create<Rgba8>(bits.Width, bits.Height, _context);
        for (int y = 0; y < bits.Height; y++)
        {
            Span<Rgba8> row = raster.Row(y);
            for (int x = 0; x < bits.Width; x++)
            {
                row[x] = bits.Bits[(y * bits.Width) + x] != 0 ? back : fore;
            }
        }

        OdgPicture made = OdgPicture.FromRaster(raster);
        _patternPictures[(pattern.Pattern, fore, back)] = made;
        return Tiled(made, tile, pattern.Tile.RowOffset);
    }

    private OdgBitmapFill Tiled(OdgPicture picture, (Vector2 Size, Vector2 Offset) tile, int rowOffset)
    {
        if (rowOffset is not 0 and not 100)
        {
            _report.Warn("Cdr.TileOffset", "Pattern fills with offset rows or columns are tiled in a plain grid.");
        }

        return new OdgBitmapFill(picture, OdgBitmapMode.Repeat, tile.Size, false, new Vector2(0, 1), tile.Offset, Vector2.Zero);
    }

    /// <summary>A bitmap pattern, texture (5.5) or vector pattern (5.6), tiled.</summary>
    private OdgBitmapFill? ImagePattern(CdrImagePattern pattern, CdrNode? obj, Matrix3x2 matrix, RectF box)
    {
        if (Tile(pattern.Tile, obj, matrix, box) is not { } tile)
        {
            return null;
        }

        // Before CorelDRAW 6, bitmap patterns and textures name a vector pattern too (cdr-v3-v6-note.md, 5.2).
        if (_version < 600 && pattern.Type != 10 && VectorPattern(pattern) is { } old)
        {
            return Tiled(old, tile, pattern.Tile.RowOffset);
        }

        if (pattern.Type == 10)
        {
            if (VectorPattern(pattern) is { } drawing)
            {
                return Tiled(drawing, tile, pattern.Tile.RowOffset);
            }

            _report.Warn("Cdr.PatternSkipped", "A full-colour pattern whose drawing is not in the file, or is an embedded CMX drawing, is left out.");
            return null;
        }

        if (!_images.TryGetValue(pattern.Image, out CdrImage? image) || image.IsEmpty)
        {
            _report.Warn("Cdr.PatternSkipped", "A bitmap pattern or texture whose image is missing is left out.");
            return null;
        }

        return Tiled(OdgPicture.FromRaster(image.Colored(new RgbaF32(0, 0, 0, 1), new RgbaF32(1, 1, 1, 1), _context, _budget)), tile, pattern.Tile.RowOffset);
    }

    /// <summary>
    /// A vector pattern's drawing (a <c>vect</c> list) as a picture of its tile, made once. A pattern may use others only so deep,
    /// and only while one tile of it stays within <see cref="MaxNestedShapes"/>, since each level draws the next once a fill.
    /// </summary>
    private OdgPicture? VectorPattern(CdrImagePattern pattern)
    {
        // A pattern read before is as many levels as it uses; drawing it here nests them all.
        int height = _vectorHeights.GetValueOrDefault(pattern.Image, 1);
        if (_patternDepth + height > MaxPatternDepth)
        {
            _report.Warn("Cdr.PatternSkipped", $"Patterns nested deeper than {MaxPatternDepth} levels are left out.");
            return null;
        }

        if (_vectorPictures.TryGetValue(pattern.Image, out OdgPicture? made))
        {
            if (made is not null && !Nest(_vectorCosts.GetValueOrDefault(pattern.Image), height))
            {
                return null;
            }

            return made;
        }

        _vectorPictures[pattern.Image] = null;
        if (!_vectors.TryGetValue(pattern.Image, out CdrNode? list))
        {
            return null;
        }

        (double X0, double Y0, double X1, double Y1)? rect = pattern.TileRect;
        if (rect is null && list.Records("bbox").FirstOrDefault() is { } bbox)
        {
            try
            {
                CdrData data = new(bbox.Data.Span, _version);
                rect = (data.Coord(), data.Coord(), data.Coord(), data.Coord());
            }
            catch (CdrTruncatedException)
            {
            }
        }

        if (rect is not { } r)
        {
            return null;
        }

        double left = Math.Min(r.X0, r.X1), right = Math.Max(r.X0, r.X1), bottom = Math.Min(r.Y0, r.Y1), top = Math.Max(r.Y0, r.Y1);
        if (!(right - left > 1e-4 && top - bottom > 1e-4))
        {
            return null;
        }

        // The pattern's own space, inches with y up, into points with y down from the tile's top left.
        Matrix3x2 place = Matrix3x2.CreateTranslation((float)-left, (float)-top) * Matrix3x2.CreateScale(72, -72);
        List<OdgItem> items = [];
        long outer = _nestedShapes;
        int outerHeight = _nestedHeight;
        (_nestedShapes, _nestedHeight) = (0, 0);
        _patternDepth++;
        ReadItems(list, place, items, 1);
        _patternDepth--;
        long cost = Math.Min(CountShapes(items) + _nestedShapes, int.MaxValue);
        height = 1 + _nestedHeight;
        (_nestedShapes, _nestedHeight) = (outer, outerHeight);
        _vectorCosts[pattern.Image] = cost;
        _vectorHeights[pattern.Image] = height;
        OdgPicture picture = OdgPicture.FromItems(items, new RectF(0, 0, (float)((right - left) * 72), (float)((top - bottom) * 72)));
        _vectorPictures[pattern.Image] = picture;
        return Nest(cost, height) ? picture : null;
    }

    /// <summary>Adds a pattern's shapes to the pattern that uses it; false, with a warning, when they are too many.</summary>
    private bool Nest(long cost, int height)
    {
        if (_patternDepth == 0)
        {
            return true;
        }

        if (_nestedShapes + cost > MaxNestedShapes)
        {
            _report.Warn("Cdr.PatternSkipped", $"A pattern that would draw more than {MaxNestedShapes} shapes of other patterns in one tile leaves them out.");
            return false;
        }

        _nestedShapes += cost;
        _nestedHeight = Math.Max(_nestedHeight, height);
        return true;
    }

    private static long CountShapes(List<OdgItem> items)
    {
        long count = 0;
        foreach (OdgItem item in items)
        {
            count += item is OdgGroup group ? CountShapes(group.Items) : 1;
        }

        return count;
    }

    /// <summary>
    /// A bitmap object (4.9): the image stretched over its rectangle and placed by the object's transform, clipped to its
    /// outline when that is closed; a black-and-white image takes the outline's colour for black and the fill's for white.
    /// </summary>
    private OdgGroup? Bitmap(ref CdrData data, List<(uint Type, int Offset, int Length)> arguments, ReadOnlySpan<byte> record, CdrNode obj, Matrix3x2 matrix, Matrix3x2 place)
    {
        double x1 = 0, y1 = 0, x2, y2;
        uint id;
        Path outline = Path.Empty;
        bool closed = false;
        if (_version < 600)
        {
            // Versions 3 to 5 (cdr-v3-v6-note.md, 9): the far corner only, the image id as a word and no clip path.
            x2 = data.Coord();
            y2 = data.Coord();
            data.Skip(_version < 400 ? 10 : 8);
            id = data.U16();
            PathBuilder box = new();
            box.MoveTo(Vector2.Zero);
            box.LineTo(new Vector2(0, (float)y2));
            box.LineTo(new Vector2((float)x2, (float)y2));
            box.LineTo(new Vector2((float)x2, 0));
            box.Close();
            outline = box.ToPath(FillRule.NonZero);
        }
        else
        {
            x1 = data.Coord();
            y1 = data.Coord();
            x2 = data.Coord();
            y2 = data.Coord();
            data.Skip(32);
            id = data.U32();
            data.Skip(_version >= 900 ? 20 : _version >= 800 ? 12 : 8);
            if (data.Remaining >= 4)
            {
                outline = CdrGeometry.Curve(ref data, out closed);
            }
        }

        if (!_images.TryGetValue(id, out CdrImage? image))
        {
            _report.Warn("Cdr.ImageMissing", "A bitmap object whose image is not in the file is left out.");
            return null;
        }

        if (image.IsEmpty)
        {
            return null;
        }

        (CdrFill? fill, CdrOutline? line) = Looks(arguments, record);
        float opacity = Opacity(arguments, record);
        Matrix3x2 full = matrix * place;
        OdgGroup group = new();
        Path placedOutline = outline.Transform(full);
        if (closed && !placedOutline.IsEmpty)
        {
            group.Clip = placedOutline;
        }

        Raster<Rgba8> raster;
        if (image.Raster is null)
        {
            RgbaF32 black = line is { } l && (l.Flags & 0x01) == 0 ? _colors.ToRgb(l.Color) : new RgbaF32(0, 0, 0, 1);
            RgbaF32 white = fill is CdrSolid s ? _colors.ToRgb(s.Color) : new RgbaF32(0, 0, 0, 0);
            raster = image.Colored(black, white, _context, _budget);
        }
        else
        {
            raster = image.Raster;
            if (closed && fill is not null && fill is not CdrNoFill && FillLook(fill, obj, matrix, placedOutline.Bounds, opacity) is { } look)
            {
                OdgShape back = new() { Box = placedOutline.Bounds, Fill = look };
                back.Outlines.Add(new OdgOutline(placedOutline, Fill: true, Stroke: false));
                group.Items.Add(back);
            }
        }

        RectF destination = RectF.FromEdges((float)Math.Min(x1, x2), (float)Math.Min(y1, y2), (float)Math.Max(x1, x2), (float)Math.Max(y1, y2));
        OdgShape picture = new()
        {
            Transform = full,
            Box = destination,
            Picture = new OdgPictureLook(OdgPicture.FromRaster(raster), destination, null, opacity, MirrorX: false, MirrorY: true, OdgColorMode.Standard),
        };

        group.Items.Add(picture);
        if (Stroke(line, matrix) is { } stroke && !placedOutline.IsEmpty)
        {
            // The outline is drawn whole, outside the clip.
            OdgShape edge = new() { Box = placedOutline.Bounds, Stroke = stroke, Open = !closed };
            edge.Outlines.Add(new OdgOutline(placedOutline, Fill: false, Stroke: true));
            return new OdgGroup { Items = { group, edge } };
        }

        return group;
    }
}

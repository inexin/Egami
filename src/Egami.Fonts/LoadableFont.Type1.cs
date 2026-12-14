using Egami.Fonts.Subsetting;
using Egami.Fonts.Tables;
using Egami.Fonts.TeX;
using Egami.Fonts.Type1;

namespace Egami.Fonts;

// A Type 1 font has a CFF program only: the sfnt tables around it, with characters from its glyph names.
public static partial class LoadableFont
{
    private static LoadableFontResult FromType1(Typeface face)
    {
        int count = face.GlyphCount, units = face.UnitsPerEm;
        var characters = new SortedDictionary<int, int>();
        float minX = 0, minY = 0, maxX = 0, maxY = 0;
        int widest = 0;
        var hmtx = new ByteWriter(4 * count);
        for (int g = 0; g < count; g++)
        {
            var glyph = (ushort)g;
            int code = g > 0 && face.GetGlyphName(glyph) is { } name ? AdobeGlyphNames.ToCodePoint(name) : -1;
            if (IsCharacter(code))
            {
                characters.TryAdd(code, g);
            }

            GlyphExtents box = face.GetGlyphExtents(glyph);
            if (!box.IsEmpty)
            {
                (minX, minY) = (Math.Min(minX, box.XMin), Math.Min(minY, box.YMin));
                (maxX, maxY) = (Math.Max(maxX, box.XMax), Math.Max(maxY, box.YMax));
            }

            int advance = Math.Clamp((int)face.GetAdvance(glyph), 0, ushort.MaxValue);
            widest = Math.Max(widest, advance);
            hmtx.U16(advance);
            hmtx.U16(box.IsEmpty ? 0 : Short(box.XMin));
        }

        if (characters.TryGetValue(' ', out int space))
        {
            characters.TryAdd(0xA0, space);
        }

        // The font's own encoding, where symbol fonts are read: U+F000 plus the code.
        if (face.BuiltInEncoding is { } encoding)
        {
            for (int code = 0; code < 256; code++)
            {
                if (encoding.GetGlyph(code) is var g and not 0)
                {
                    characters[0xF000 + code] = g;
                }
            }
        }

        bool bold = face.Style.Weight >= 600, italic = face.Style.Slant != FontSlant.Upright;
        int ascent = Short(Math.Ceiling(maxY)), descent = Short(Math.Floor(minY));

        var head = new ByteWriter(54);
        head.U32(0x00010000);
        head.U32(0x00010000);
        head.U32(0);
        head.U32(0x5F0F3CF5);
        head.U16(0x000B);
        head.U16(units);
        head.U32(0);
        head.U32(0);
        head.U32(0);
        head.U32(0);
        head.U16(Short(Math.Floor(minX)));
        head.U16(descent);
        head.U16(Short(Math.Ceiling(maxX)));
        head.U16(ascent);
        head.U16((bold ? 1 : 0) | (italic ? 2 : 0));
        head.U16(8);
        head.U16(2);
        head.U16(0);
        head.U16(0);

        var hhea = new ByteWriter(36);
        hhea.U32(0x00010000);
        hhea.U16(ascent);
        hhea.U16(descent);
        hhea.U16(Math.Clamp((units * 6 / 5) - ascent + descent, 0, short.MaxValue));
        hhea.U16(widest);
        hhea.U16(Short(Math.Floor(minX)));
        hhea.U16(0);
        hhea.U16(Short(Math.Ceiling(maxX)));
        hhea.U16(italic ? 1000 : 1);
        double angle = face.Extents.ItalicAngle;
        hhea.U16(italic && Math.Abs(angle) < 80 ? Short(Math.Round(-Math.Tan(angle * Math.PI / 180) * 1000)) : 0);
        hhea.U16(0);
        hhea.U32(0);
        hhea.U32(0);
        hhea.U16(0);
        hhea.U16(count);

        var maxp = new ByteWriter(6);
        maxp.U32(0x00005000);
        maxp.U16(count);

        var ranges = new CmapRangeList();
        foreach ((int character, int glyph) in characters)
        {
            ranges.Add(character, character, glyph, constant: false);
        }

        var tables = new SortedDictionary<uint, byte[]>
        {
            [Tags.Head.Value] = head.ToArray(),
            [Tags.Hhea.Value] = hhea.ToArray(),
            [Tags.Hmtx.Value] = hmtx.ToArray(),
            [new FontTag("maxp").Value] = maxp.ToArray(),
            [Tags.Cmap.Value] = CmapWriter.Write(ranges.Items),
            [Tags.Name.Value] = TexTypefaceBuilder.Names(face.FamilyName, bold, italic, face.PostScriptName),
            [new FontTag("CFF ").Value] = face.FileData.ToArray(),
        };

        // OS/2 and post come from those, as for any font that lacks them.
        // What it lacks until then is no news to the caller.
        var quiet = new FontLoadOptions { Context = face.Options.EffectiveContext with { Diagnostics = null } };
        LoadableFontResult made = Make(Typeface.FromMemory(SfntWriter.Write(0x4F54544F, tables), 0, quiet));
        return new LoadableFontResult(made.Data.ToArray(), ["sfnt tables (from Type 1)", "cmap (3,1)", "name (Windows)", .. made.Added]);

        static int Short(double value) => (int)Math.Clamp(value, short.MinValue, short.MaxValue);
    }
}

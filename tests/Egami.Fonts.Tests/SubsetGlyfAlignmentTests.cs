using System.Buffers.Binary;
using System.Text;

using Egami.Fonts.Subsetting;

namespace Egami.Fonts.Tests;

/// <summary>Subset glyf alignment (2-byte with a short loca, 4-byte with a long one) and shared name strings.</summary>
public class SubsetGlyfAlignmentTests
{
    private const string Text = "The quick brown fox jumps over the lazy dog. AVATAR Wave Toyota 0123456789";

    public static TheoryData<string, bool, float?> SmallSubsets => new()
    {
        { "NotoSans-Regular.ttf", false, null },
        { "derived/NotoSerif-VF-subset.ttf", true, null },
        { "derived/NotoSerif-VF-subset.ttf", false, 700f },
        { "derived/NotoSans-VF-subset.ttf", true, 700f },
    };

    [Theory]
    [MemberData(nameof(SmallSubsets))]
    public void ShortLocaGlyphsAreTwoByteAlignedAndDrawAsTheFont(string file, bool keep, float? weight)
    {
        Typeface face = TestFonts.Load(file);
        int[] characters = [.. Text.Distinct().Select(c => (int)c)];
        var options = new SubsetOptions
        {
            Characters = characters,
            LayoutClosure = true,
            KeepVariations = keep,
            Variations = weight is float w && keep ? [FontVariation.Weight(w)] : null,
        };
        Typeface source = weight is float at && !keep ? face.WithVariations(FontVariation.Weight(at)) : face;
        FontSubset subset = FontSubsetter.Subset(source, FontSubsetter.GlyphsFor(source, characters), options);
        Typeface cut = Typeface.FromMemory(subset.Data.ToArray());

        uint[] offsets = Offsets(cut, out bool longLoca);
        Assert.False(longLoca);
        Assert.All(offsets, o => Assert.Equal(0u, o % 2));
        Assert.True(cut.TryGetTable(new FontTag("glyf"), out ReadOnlyMemory<byte> glyf));
        Assert.Equal((uint)glyf.Length, offsets[^1]);

        Typeface reference = keep && weight is float pin ? face.WithVariations(FontVariation.Weight(pin)) : source;
        Typeface drawn = keep && weight is float pinned ? cut.WithVariations(FontVariation.Weight(pinned)) : cut;
        // An instance's points are rounded to whole units.
        float tolerance = weight is null ? 0 : 0.5f + 1e-3f;
        foreach ((ushort old, ushort now) in subset.GlyphMap)
        {
            Same(Outline(reference, old), Outline(drawn, now), tolerance);
        }
    }

    [Fact]
    public void LongLocaGlyphsStayFourByteAlignedAndDrawAsTheFont()
    {
        Typeface face = TestFonts.Load("DejaVuSans.ttf");
        ushort[] glyphs = [.. Enumerable.Range(0, face.GlyphCount).Select(g => (ushort)g)];
        FontSubset subset = FontSubsetter.Subset(face, glyphs);
        Typeface cut = Typeface.FromMemory(subset.Data.ToArray());

        uint[] offsets = Offsets(cut, out bool longLoca);
        Assert.True(longLoca);
        Assert.All(offsets, o => Assert.Equal(0u, o % 4));
        foreach ((ushort old, ushort now) in subset.GlyphMap.Where(p => p.Key % 37 == 0))
        {
            Same(Outline(face, old), Outline(cut, now), 0);
        }
    }

    [Fact]
    public void NameRecordsWithTheSameStringShareIt()
    {
        Typeface face = TestFonts.Load("derived/NotoSerif-VF-subset.ttf");
        int[] characters = [.. Text.Distinct().Select(c => (int)c)];
        FontSubset subset = FontSubsetter.Subset(face, FontSubsetter.GlyphsFor(face, characters), new SubsetOptions { Characters = characters, KeepVariations = true });
        Typeface cut = Typeface.FromMemory(subset.Data.ToArray());
        Assert.True(cut.TryGetTable(new FontTag("name"), out ReadOnlyMemory<byte> name));
        ReadOnlySpan<byte> d = name.Span;
        int count = BinaryPrimitives.ReadUInt16BigEndian(d[2..]), storage = BinaryPrimitives.ReadUInt16BigEndian(d[4..]);
        var strings = new Dictionary<string, (int Offset, int Records)>();
        var stored = new HashSet<int>();
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> record = d.Slice(6 + (i * 12), 12);
            int length = BinaryPrimitives.ReadUInt16BigEndian(record[8..]), offset = BinaryPrimitives.ReadUInt16BigEndian(record[10..]);
            string text = Encoding.BigEndianUnicode.GetString(d.Slice(storage + offset, length));
            if (strings.TryGetValue(text, out (int Offset, int Records) seen))
            {
                Assert.Equal(seen.Offset, offset);
                strings[text] = (seen.Offset, seen.Records + 1);
            }
            else
            {
                strings[text] = (offset, 1);
            }

            stored.Add(offset);
        }

        Assert.Contains(strings.Values, s => s.Records > 1);
        Assert.Equal(d.Length - storage, strings.Keys.Sum(s => s.Length * 2));
        Assert.Equal(strings.Count, stored.Count);
    }

    private static uint[] Offsets(Typeface face, out bool longLoca)
    {
        Assert.True(face.TryGetTable(new FontTag("head"), out ReadOnlyMemory<byte> head));
        Assert.True(face.TryGetTable(new FontTag("loca"), out ReadOnlyMemory<byte> loca));
        longLoca = BinaryPrimitives.ReadInt16BigEndian(head.Span[50..]) == 1;
        var offsets = new uint[face.GlyphCount + 1];
        for (int i = 0; i < offsets.Length; i++)
        {
            offsets[i] = longLoca ? BinaryPrimitives.ReadUInt32BigEndian(loca.Span[(i * 4)..]) : 2u * BinaryPrimitives.ReadUInt16BigEndian(loca.Span[(i * 2)..]);
        }

        return offsets;
    }

    private static void Same((string Commands, List<float> Values) expected, (string Commands, List<float> Values) actual, float tolerance)
    {
        Assert.Equal(expected.Commands, actual.Commands);
        Assert.Equal(expected.Values.Count, actual.Values.Count);
        for (int i = 0; i < expected.Values.Count; i++)
        {
            Assert.InRange(actual.Values[i], expected.Values[i] - tolerance, expected.Values[i] + tolerance);
        }
    }

    // A glyph's commands, and its advance then every coordinate.
    private static (string Commands, List<float> Values) Outline(Typeface face, ushort glyph)
    {
        var sink = new Sink();
        sink.Values.Add(face.GetAdvance(glyph));
        face.GetGlyphOutline(glyph, sink);
        return (sink.Commands.ToString(), sink.Values);
    }

    private sealed class Sink : IGlyphOutlineSink
    {
        public StringBuilder Commands { get; } = new();

        public List<float> Values { get; } = [];

        public void MoveTo(float x, float y) => Add('M', x, y);

        public void LineTo(float x, float y) => Add('L', x, y);

        public void QuadTo(float cx, float cy, float x, float y) => Add('Q', cx, cy, x, y);

        public void CubicTo(float c1x, float c1y, float c2x, float c2y, float x, float y) => Add('C', c1x, c1y, c2x, c2y, x, y);

        public void Close() => Commands.Append('Z');

        private void Add(char command, params float[] values)
        {
            Commands.Append(command);
            Values.AddRange(values);
        }
    }
}

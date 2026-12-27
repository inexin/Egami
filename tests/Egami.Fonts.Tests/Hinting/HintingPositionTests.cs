using Egami.Fonts.Hinting;
using Egami.Fonts.Variations;

using static Egami.Fonts.Tests.SubsetTestFonts;

namespace Egami.Fonts.Tests.Hinting;

/// <summary>Where hinted components land, which sizes and positions the hinting values are for, and large axis counts.</summary>
public class HintingPositionTests
{
    [Fact]
    public void AScaledComponentOffsetIsScaledWhenHinted()
    {
        // Half size with SCALED_COMPONENT_OFFSET: the offset of 400 units is 200, 20 px at 100 ppem of a 1000 unit em.
        byte[] composite = Join(U16(0xFFFF), U16(0), U16(0), U16(1000), U16(700), U16(0x0001 | 0x0002 | 0x0008 | 0x0800), U16(1), U16(400), U16(0), U16(0x2000));
        HintedGlyph hinted = Hint(Load(TrueType([Box(), Box(), composite])), 2);
        Assert.Equal(20, hinted.X.Min(), 0.05f);
    }

    [Fact]
    public void TheMetricsComponentStaysWhereItsOffsetPutsIt()
    {
        byte[] composite = Join(U16(0xFFFF), U16(100), U16(0), U16(600), U16(700), U16(0x0001 | 0x0002 | 0x0200), U16(1), U16(100), U16(0));
        HintedGlyph hinted = Hint(Load(TrueType([Box(), Box(), composite])), 2);
        Assert.Equal(10, hinted.X.Min(), 0.05f);
    }

    [Fact]
    public void LightHintingTakesTheXHeightOfThePosition()
    {
        Dictionary<string, byte[]> tables = Boxes(2);
        byte[] os2 = new byte[96];
        os2[1] = 2;
        U16(500).CopyTo(os2, 86);
        tables["OS/2"] = os2;
        tables["fvar"] = Fvar(1);
        byte[] store = Store(1, [[0, 0x4000, 0x4000]], ([0], 1, [60]));
        tables["MVAR"] = Join(U16(1), U16(0), U16(0), U16(8), U16(1), U16(20), Tag("xhgt"), U16(0), U16(0), store);
        Typeface face = Load(tables);

        Assert.Equal(500, face.XHeightForHinting);
        Assert.Equal(560, face.WithVariations(FontVariation.Weight(900)).XHeightForHinting);
    }

    [Fact]
    public void SizesThatShareAPpemHintToTheirOwnScale()
    {
        byte[] font = TestFonts.Bytes("DejaVuSans.ttf");

        // head.flags bit 3 (integer ppem) cleared: the size itself scales the outline.
        for (int i = 0; i < (font[4] << 8 | font[5]); i++)
        {
            if (font.AsSpan(12 + (16 * i), 4).SequenceEqual("head"u8))
            {
                int head = font[20 + (16 * i)] << 24 | font[21 + (16 * i)] << 16 | font[22 + (16 * i)] << 8 | font[23 + (16 * i)];
                font[head + 17] &= 0xF7;
            }
        }

        Typeface used = Typeface.FromMemory(font), fresh = Typeface.FromMemory(font);
        ushort glyph = used.GetGlyph('H');
        HintedGlyph first = used.GetHintedGlyph(glyph, 12.6f, TrueTypeTarget.GdiPlus)!;
        HintedGlyph second = used.GetHintedGlyph(glyph, 13.4f, TrueTypeTarget.GdiPlus)!;
        HintedGlyph expected = fresh.GetHintedGlyph(glyph, 13.4f, TrueTypeTarget.GdiPlus)!;
        Assert.Equal(expected.X, second.X);
        Assert.Equal(expected.Advance, second.Advance);
        Assert.NotEqual(first.X, second.X);
    }

    [Fact]
    public void DeltasOfVeryManyAxesDoNotUseTheStack()
    {
        const int Axes = 65535;

        // One glyph with one tuple over the shared peak, every point moved by no delta.
        byte[] glyph = Join(U16(1), U16(8), U16(3), U16(0x2000), [0, 0x80 | 4, 0x80 | 4, 0]);
        byte[] gvar = Join(
            U16(1), U16(0), U16(Axes), U16(1), U32(28), U16(1), U16(1), U32(28 + (2 * Axes)), U32(0), U32(glyph.Length),
            new byte[2 * Axes], glyph);
        GvarTable table = GvarTable.Read(gvar, 0, Axes, 1);
        float[] coords = new float[Axes], x = new float[5], y = new float[5], dx = new float[5], dy = new float[5];
        long allocated = 0;
        Exception? failure = null;
        var thread = new Thread(
            () =>
            {
                try
                {
                    allocated = Allocated(() => table.AddDeltas(0, coords, x, y, [0], dx, dy));
                }
                catch (Exception e)
                {
                    failure = e;
                }
            },
            16 * 1024 * 1024);
        thread.Start();
        thread.Join();

        Assert.Null(failure);
        Assert.True(allocated >= 3L * Axes * sizeof(float), $"allocated {allocated}");
    }

    private static HintedGlyph Hint(Typeface face, ushort glyph) =>
        new GlyphHinter(face, face.Glyf!, face.HintingData, InterpreterTarget.GdiPlus).Hint(glyph, 100, (100L * 64 << 16) / 1000)!;
}

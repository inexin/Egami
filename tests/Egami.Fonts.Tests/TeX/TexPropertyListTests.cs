using Egami.Fonts.TeX;

namespace Egami.Fonts.Tests.TeX;

/// <summary>The property list of built fonts, compared with what TeX Live 2026's <c>tftopl</c> wrote for the same bytes.</summary>
public class TexPropertyListTests
{
    private const int One = TfmBuilder.One;

    // tftopl.web: 34, 35, 36, 38, 39, 40, 42, 43
    // tftopl.web: 48, 49, 51, 54, 55, 56, 57, 71, 72, 73, 75, 78, 83, 86
    [Fact]
    public void ATextFontIsWrittenAsTftoplWritesIt() => Same(
        TexSamples.Text(),
        """
            (FAMILY TEST)
            (FACE F BRR)
            (CODINGSCHEME TEX TEXT)
            (DESIGNSIZE R 10.0)
            (COMMENT DESIGNSIZE IS IN POINTS)
            (COMMENT OTHER SIZES ARE MULTIPLES OF DESIGNSIZE)
            (CHECKSUM O 2215125715)
            (SEVENBITSAFEFLAG TRUE)
            (FONTDIMEN
               (SLANT R 0.25)
               (SPACE R 0.333333)
               (STRETCH R 0.166666)
               (SHRINK R 0.111111)
               (XHEIGHT R 0.429999)
               (QUAD R 1.0)
               (EXTRASPACE R 0.111111)
               )
            (LIGTABLE
               (LABEL C f)
               (LIG C f C x)
               (LIG C i C b)
               (STOP)
               (LABEL C a)
               (KRN C b R -0.099999)
               (STOP)
               (LABEL C x)
               (LIG C i C b)
               (STOP)
               )
            (CHARACTER O 50
               (CHARWD R 0.5)
               (NEXTLARGER O 51)
               )
            (CHARACTER O 51
               (CHARWD R 0.5)
               )
            (CHARACTER O 133
               (CHARWD R 0.5)
               (VARCHAR
                  (TOP O 133)
                  (BOT O 133)
                  (REP C x)
                  )
               )
            (CHARACTER C a
               (CHARWD R 0.5)
               (COMMENT
                  (KRN C b R -0.099999)
                  )
               )
            (CHARACTER C b
               (CHARWD R -0.125)
               (CHARHT R 0.666666)
               (CHARDP R 0.2)
               (CHARIC R 0.009999)
               )
            (CHARACTER C f
               (CHARWD R 0.5)
               (COMMENT
                  (LIG C f C x)
                  (LIG C i C b)
                  )
               )
            (CHARACTER C i
               (CHARWD R 0.5)
               )
            (CHARACTER C x
               (CHARWD R 0.5)
               (COMMENT
                  (LIG C i C b)
                  )
               )
            """);

    // tftopl.web: 71, 72, 73
    [Fact]
    public void BoundaryCharactersAndProgramsAreWritten() => Same(
        TexSamples.Boundaries(),
        """
            (FAMILY TEST)
            (FACE F MRR)
            (CODINGSCHEME TEX TEXT)
            (DESIGNSIZE R 10.0)
            (COMMENT DESIGNSIZE IS IN POINTS)
            (COMMENT OTHER SIZES ARE MULTIPLES OF DESIGNSIZE)
            (CHECKSUM O 2215125715)
            (BOUNDARYCHAR O 174)
            (LIGTABLE
               (LABEL C a)
               (LIG O 174 C h)
               (STOP)
               (LABEL C b)
               (KRN O 174 R 0.000095)
               (STOP)
               (LABEL C c)
               (/LIG O 174 C h)
               (STOP)
               (LABEL C d)
               (/LIG/ O 174 C h)
               (STOP)
               (LABEL BOUNDARYCHAR)
               (KRN C e R 0.000007)
               (LIG C f C g)
               (LIG/ C g C h)
               (STOP)
               )
            (CHARACTER C a
               (CHARWD R 0.5)
               (COMMENT
                  (LIG O 174 C h)
                  )
               )
            (CHARACTER C b
               (CHARWD R 0.5)
               (COMMENT
                  (KRN O 174 R 0.000095)
                  )
               )
            (CHARACTER C c
               (CHARWD R 0.5)
               (COMMENT
                  (/LIG O 174 C h)
                  )
               )
            (CHARACTER C d
               (CHARWD R 0.5)
               (COMMENT
                  (/LIG/ O 174 C h)
                  )
               )
            (CHARACTER C e
               (CHARWD R 0.5)
               )
            (CHARACTER C f
               (CHARWD R 0.5)
               )
            (CHARACTER C g
               (CHARWD R 0.5)
               )
            (CHARACTER C h
               (CHARWD R 0.5)
               )
            """);

    // tftopl.web: 71, 72, 73, 75
    [Fact]
    public void SkipsStopsAndUnusedStepsAreWritten()
    {
        var font = new TfmBuilder();
        font.Characters("abc");
        font.Label('a').Ligature('a', 0, 'b', skip: 2).Ligature('b', 0, 'c', skip: 128).Ligature('c', 0, 'a')
            .Ligature('c', 0, 'a', skip: 128);
        font.Label('b').Ligature('a', 0, 'b', skip: 128);
        font.Ligature('a', 0, 'b', skip: 128);

        Same(
            font,
            """
            (FAMILY TEST)
            (FACE F MRR)
            (CODINGSCHEME TEX TEXT)
            (DESIGNSIZE R 10.0)
            (COMMENT DESIGNSIZE IS IN POINTS)
            (COMMENT OTHER SIZES ARE MULTIPLES OF DESIGNSIZE)
            (CHECKSUM O 2215125715)
            (LIGTABLE
               (LABEL C a)
               (LIG C a C b)
               (SKIP D 0)
               (COMMENT THIS PART OF THE PROGRAM IS NEVER USED!
                  (LIG C b C c)
                  (LIG C c C a)
                  )
               (LIG C c C a)
               (STOP)
               (LABEL C b)
               (LIG C a C b)
               (STOP)
               (COMMENT THIS PART OF THE PROGRAM IS NEVER USED!
                  (LIG C a C b)
                  )
               )
            (CHARACTER C a
               (CHARWD R 0.5)
               (COMMENT
                  (LIG C a C b)
                  (LIG C c C a)
                  )
               )
            (CHARACTER C b
               (CHARWD R 0.5)
               (COMMENT
                  (LIG C a C b)
                  )
               )
            (CHARACTER C c
               (CHARWD R 0.5)
               )
            """);
    }

    // tftopl.web: 36, 39, 40, 48, 49, 58, 61
    [Fact]
    public void MathSymbolParametersAndExtraHeaderWordsAreWritten()
    {
        var font = new TfmBuilder { Scheme = "TeX math symbols", Face = 200, HeaderWords = 18 };
        font.ExtraHeader.Add(0x12345678);
        font.Characters("a");
        font.Character(1);
        font.Parameters.AddRange(Enumerable.Range(1, 23).Select(i => (i * 65537) - 3));

        Same(
            font,
            """
            (FAMILY TEST)
            (FACE O 310)
            (HEADER D 18 O 2215053170)
            (CODINGSCHEME TEX MATH SYMBOLS)
            (DESIGNSIZE R 10.0)
            (COMMENT DESIGNSIZE IS IN POINTS)
            (COMMENT OTHER SIZES ARE MULTIPLES OF DESIGNSIZE)
            (CHECKSUM O 2215125715)
            (FONTDIMEN
               (SLANT R 0.062498)
               (SPACE R 0.124999)
               (STRETCH R 0.1875)
               (SHRINK R 0.250001)
               (XHEIGHT R 0.312502)
               (QUAD R 0.375003)
               (EXTRASPACE R 0.437504)
               (NUM1 R 0.500005)
               (NUM2 R 0.562506)
               (NUM3 R 0.625007)
               (DENOM1 R 0.687508)
               (DENOM2 R 0.750009)
               (SUP1 R 0.81251)
               (SUP2 R 0.8750105)
               (SUP3 R 0.937511)
               (SUB1 R 1.000012)
               (SUB2 R 1.062513)
               (SUPDROP R 1.125014)
               (SUBDROP R 1.187515)
               (DELIM1 R 1.250016)
               (DELIM2 R 1.312517)
               (AXISHEIGHT R 1.375018)
               (PARAMETER D 23 R 1.437519)
               )
            (CHARACTER O 1
               (CHARWD R 0.5)
               )
            (CHARACTER O 141
               (CHARWD R 0.5)
               )
            """);
    }

    // tftopl.web: 40, 42, 43, 58, 61
    [Fact]
    public void MathExtensionParametersAndNegativeNumbersAreWritten()
    {
        var font = new TfmBuilder { Scheme = "TeX math extension" };
        font.Characters("a");
        font.Parameters.AddRange(Enumerable.Range(1, 14).Select(i => -i * 4099));

        Same(
            font,
            """
            (FAMILY TEST)
            (FACE F MRR)
            (CODINGSCHEME TEX MATH EXTENSION)
            (DESIGNSIZE R 10.0)
            (COMMENT DESIGNSIZE IS IN POINTS)
            (COMMENT OTHER SIZES ARE MULTIPLES OF DESIGNSIZE)
            (CHECKSUM O 2215125715)
            (FONTDIMEN
               (SLANT R -0.003909)
               (SPACE R -0.007818)
               (STRETCH R -0.011727)
               (SHRINK R -0.015636)
               (XHEIGHT R -0.019546)
               (QUAD R -0.023455)
               (EXTRASPACE R -0.027364)
               (DEFAULTRULETHICKNESS R -0.031273)
               (BIGOPSPACING1 R -0.035182)
               (BIGOPSPACING2 R -0.039091)
               (BIGOPSPACING3 R -0.043)
               (BIGOPSPACING4 R -0.046909)
               (BIGOPSPACING5 R -0.050818)
               (PARAMETER D 14 R -0.054728)
               )
            (CHARACTER O 141
               (CHARWD R 0.5)
               )
            """);
    }

    private static void Same(TfmBuilder font, string expected) =>
        Assert.Equal(expected.ReplaceLineEndings("\n") + "\n", TexFontMetrics.Load(font.Build()).ToPropertyList());
}

using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;

using Egami.Fonts.Cff;
using Egami.Fonts.Matching;
using Egami.Fonts.Parsing;
using Egami.Fonts.Shaping;
using Egami.Fonts.Unicode;
using Egami.Fonts.Variations;

using static Egami.Fonts.Tests.SubsetTestFonts;

namespace Egami.Fonts.Tests;

/// <summary>Reading font files, finding fonts and what a subset keeps for the shaper.</summary>
public class FontFileReadingTests
{
    [Fact]
    public void AnIndexOfMostlyEmptyItemsIsRead()
    {
        byte[] index = Join(U16(3000), [1], Repeat(3001, 1));
        Assert.Equal(3000, CffIndex.Read(index, 0).Count);
    }

    [Fact]
    public void EveryFontconfigElementOnOneLineIsRead()
    {
        InTempDirectory(dir =>
        {
            File.WriteAllText(Path.Combine(dir, "fonts.conf"), "<fontconfig><dir>/a</dir><dir>/b</dir><include>c.conf</include><dir>/d</dir></fontconfig>");
            File.WriteAllText(Path.Combine(dir, "c.conf"), "<fontconfig><dir>/c</dir></fontconfig>");
            var dirs = new List<string>();
            FontCollection.ReadFontconfig(Path.Combine(dir, "fonts.conf"), dirs, "/home/u", 0);
            Assert.Equal(["/a", "/b", "/c", "/d"], dirs);
        });
    }

    [Fact]
    public void TheXdgPrefixOfAnIncludeIsTheConfigurationHome()
    {
        InTempDirectory(dir =>
        {
            Directory.CreateDirectory(Path.Combine(dir, "config"));
            File.WriteAllText(Path.Combine(dir, "config", "user.conf"), "<fontconfig><dir prefix=\"xdg\">fonts</dir></fontconfig>");
            File.WriteAllText(Path.Combine(dir, "fonts.conf"), "<fontconfig><include prefix=\"xdg\">user.conf</include></fontconfig>");
            var dirs = new List<string>();
            FontCollection.ReadFontconfig(Path.Combine(dir, "fonts.conf"), dirs, "/home/u", 0,
                name => name == "XDG_CONFIG_HOME" ? Path.Combine(dir, "config") : name == "XDG_DATA_HOME" ? "/data" : null);
            Assert.Equal([Path.Combine("/data", "fonts")], dirs);
        });
    }

    [Fact]
    public void ALinkBackToItsOwnDirectoryAddsNothingTwice()
    {
        InTempDirectory(dir =>
        {
            File.Copy(TestFonts.FontPath("NotoSans-Regular.ttf"), Path.Combine(dir, "a.ttf"));
            string loop = Path.Combine(dir, "loop");
            LinkDirectory(loop, dir);
            try
            {
                var collection = new FontCollection();
                Assert.Equal(1, collection.AddDirectory(dir));
            }
            finally
            {
                Directory.Delete(loop);
            }
        });
    }

    [Fact]
    public void ALinkToADirectoryThatIsGoneIsPassedOver()
    {
        InTempDirectory(dir =>
        {
            File.Copy(TestFonts.FontPath("NotoSans-Regular.ttf"), Path.Combine(dir, "a.ttf"));
            string target = Path.Combine(dir, "target"), link = Path.Combine(dir, "link");
            Directory.CreateDirectory(target);
            LinkDirectory(link, target);
            Directory.Delete(target);
            try
            {
                var collection = new FontCollection();
                Assert.Equal(1, collection.AddDirectory(dir));
                Assert.Throws<DirectoryNotFoundException>(() => collection.AddDirectory(target));
            }
            finally
            {
                // A link that points nowhere is a directory to Windows and a file elsewhere.
                if (OperatingSystem.IsWindows())
                {
                    Directory.Delete(link);
                }
                else
                {
                    File.Delete(link);
                }
            }
        });
    }

    [Fact]
    public void HangulJamoBringTheSyllablesTheyMake()
    {
        Typeface face = Mapped(0x1100, 0x1161, 0x11A8, 0xAC00, 0xAC01, 0xAC1C);
        IReadOnlyList<ushort> glyphs = FontSubsetter.GlyphsFor(face, [0x1100, 0x1161, 0x11A8]);
        Assert.Contains(face.GetGlyph(0xAC00), glyphs);
        Assert.Contains(face.GetGlyph(0xAC01), glyphs);
        Assert.DoesNotContain(face.GetGlyph(0xAC1C), glyphs);
    }

    [Fact]
    public void ASyllableTheFaceLacksBringsItsJamo()
    {
        Typeface face = Mapped(0x1100, 0x1161, 0x11A8, 0xAC00);
        IReadOnlyList<ushort> glyphs = FontSubsetter.GlyphsFor(face, [0xAC01]);
        Assert.Contains(face.GetGlyph(0x1100), glyphs);
        Assert.Contains(face.GetGlyph(0x1161), glyphs);
        Assert.Contains(face.GetGlyph(0x11A8), glyphs);
    }

    [Fact]
    public void BengaliYaAndNuktaBringYya()
    {
        Typeface face = Mapped(0x09AF, 0x09BC, 0x09DF);
        Assert.Contains(face.GetGlyph(0x09DF), FontSubsetter.GlyphsFor(face, [0x09AF, 0x09BC]));
    }

    [Fact]
    public void HebrewPresentationFormsAreKeptWhereThereIsNoMarkPositioning()
    {
        Typeface face = Mapped(0x05BC, 0x05C1, 0x05D1, 0x05E9, 0xFB2A, 0xFB31);
        IReadOnlyList<ushort> glyphs = FontSubsetter.GlyphsFor(face, [0x05D1, 0x05BC, 0x05E9, 0x05C1]);
        Assert.Contains(face.GetGlyph(0xFB31), glyphs);
        Assert.Contains(face.GetGlyph(0xFB2A), glyphs);
    }

    [Fact]
    public void AVerticalRunAdvancesDownItsColumn()
    {
        var font = new Font(TestFonts.Load("NotoSans-Regular.ttf"), 20);
        var vertical = new ShapingOptions { Direction = TextDirection.TopToBottom };
        float one = font.Shape("a", vertical).Advance;
        Assert.True(one > 0);
        Assert.Equal(3 * one, font.Shape("aaa", vertical).Advance, 0.01f);
        Assert.Equal(3 * one, font.MeasureText("aaa\na", vertical).Advance, 0.01f);
    }

    [Fact]
    public void AnOpenTypeCffFontWithBitmapsKeepsItsVersion()
    {
        List<(string Tag, byte[] Data)> tables = Tables(TestFonts.Bytes("SourceSans3-Regular.otf"));
        tables.Add(("EBDT", [0, 2, 0, 0]));
        tables.Add(("EBLC", [0, 2, 0, 0, 0, 0, 0, 0]));
        LoadableFontResult result = LoadableFont.Make(Typeface.FromMemory(MadeFonts.Sfnt(0x4F54544F, [.. tables])));
        Assert.DoesNotContain("sfnt version", result.Added);
        Assert.Equal("OTTO"u8.ToArray(), result.Data[..4].ToArray());
    }

    [Fact]
    public void AddingAWindowsCharacterMapKeepsTheVariationSequences()
    {
        Typeface noto = TestFonts.Load("NotoSans-Regular.ttf");
        ushort a = noto.GetGlyph('A');

        // (0,4) format 12 for "A", and (0,5) format 14 with one selector whose sequences are all in the default table.
        byte[] characters = Join(U16(12), U16(0), U32(28), U32(0), U32(1), U32('A'), U32('A'), U32(a));
        byte[] sequences = Join(U16(14), U32(29), U32(1), U24(0xFE00), U32(21), U32(0), U32(1), U24('A'), [0]);
        byte[] cmap = Join(U16(0), U16(2), U16(0), U16(4), U32(20), U16(0), U16(5), U32(20 + characters.Length), characters, sequences);
        LoadableFontResult result = LoadableFont.Make(Typeface.FromMemory(Replace(TestFonts.Bytes("NotoSans-Regular.ttf"), "cmap", cmap)));

        Assert.True(Typeface.FromMemory(result.Data).TryGetTable(new FontTag("cmap"), out ReadOnlyMemory<byte> written));
        ReadOnlySpan<byte> made = written.Span;
        var records = new Dictionary<(int, int), int>();
        for (int i = 0; i < BinaryPrimitives.ReadUInt16BigEndian(made[2..]); i++)
        {
            ReadOnlySpan<byte> record = made[(4 + (8 * i))..];
            records[(BinaryPrimitives.ReadUInt16BigEndian(record), BinaryPrimitives.ReadUInt16BigEndian(record[2..]))] = BinaryPrimitives.ReadInt32BigEndian(record[4..]);
        }

        Assert.Equal(12, BinaryPrimitives.ReadUInt16BigEndian(made[records[(0, 4)]..]));
        Assert.Equal(14, BinaryPrimitives.ReadUInt16BigEndian(made[records[(0, 5)]..]));
        Assert.Equal(a, Typeface.FromMemory(result.Data).CharacterMaps.Single(m => m is { PlatformId: 3, EncodingId: 1 }).GetGlyph('A'));
    }

    [Fact]
    public void ACompleteEnglishNameSetNeedsNoNames()
    {
        var records = new List<(int, int, int, int, string)> { (3, 1, 0x0403, 2, "Normal") };
        for (int id = 1; id <= 6; id++)
        {
            records.Add((3, 1, 0x0409, id, id == 2 ? "Regular" : "Name"));
        }

        LoadableFontResult result = LoadableFont.Make(Typeface.FromMemory(Replace(TestFonts.Bytes("NotoSans-Regular.ttf"), "name", Names([.. records]))));
        Assert.DoesNotContain("name (Windows)", result.Added);
    }

    [Fact]
    public void WindowsNamesComeFirstWhereNotEveryStringFits()
    {
        (int, int, int, int, string)[] records =
        [
            (1, 0, 0, 0, new string('a', 40000)), (1, 0, 0, 1, "Mac Test"), (1, 0, 0, 2, "Regular"), (1, 0, 0, 4, "Mac Test"), (1, 0, 0, 6, "MacTest"),
            (1, 0, 0, 13, new string('b', 40000)),
        ];
        LoadableFontResult result = LoadableFont.Make(Typeface.FromMemory(Replace(TestFonts.Bytes("NotoSans-Regular.ttf"), "name", Names(records))));
        Typeface made = Typeface.FromMemory(result.Data);
        for (int id = 1; id <= 6; id++)
        {
            Assert.Contains(made.GetNames(), n => n is { PlatformId: 3, LanguageId: 0x409 } && n.NameId == id && n.Value.Length > 0);
        }
    }

    [Fact]
    public void AnObliqueDefaultDesignIsFitAsItIs()
    {
        VariableRange range = VariableRange.Of(Space(("slnt", -12, -12, 0)), new FontStyle(400, 5, FontSlant.Oblique));
        (FontStyle style, FontVariation[] variations) = range.Fit(new FontStyle(400, 5, FontSlant.Oblique));
        Assert.Equal(FontSlant.Oblique, style.Slant);
        Assert.Equal(FontVariation.Slant(-12), Assert.Single(variations));
    }

    [Fact]
    public void AnItalicDefaultDesignWithAnUprightEndIsUprightThere()
    {
        VariationSpace space = Space(("ital", 0, 1, 1));
        var italic = new FontStyle(400, 5, FontSlant.Italic);
        (FontStyle style, FontVariation[] variations) = VariableRange.Of(space, italic).Fit(new FontStyle(400, 5));
        Assert.Equal(FontSlant.Upright, style.Slant);
        Assert.Equal(FontVariation.Italic(0), Assert.Single(variations));
        Assert.Equal(FontSlant.Upright, VariableRange.StyleAt(space, [0], italic).Slant);
    }

    [Fact]
    public void AnOutlineBeyondAnyGlyphIsRefused()
    {
        OutlineRecorder recorder = OutlineRecorder.Take();
        try
        {
            recorder.MoveTo(0, 0);
            Assert.Throws<CorruptDataException>(() =>
            {
                for (int i = 0; i < 5_000_000; i++)
                {
                    recorder.LineTo(i & 1, 1);
                }
            });
        }
        finally
        {
            recorder.Release();
        }
    }

    [Theory]
    [InlineData(int.MaxValue)]
    [InlineData(1_000_000_000)]
    public void APaletteOverridePastThePaletteIsIgnored(int index)
    {
        Typeface face = TestFonts.Load("test_glyphs-glyf_colr_1.ttf");
        ushort glyph = Enumerable.Range(1, face.GlyphCount - 1).Select(g => (ushort)g).First(g => face.TryGetColorGlyph(g, FontPalette.Default, out _));
        var palette = new FontPalette(0, new FontPaletteEntry(index, default));
        long allocated = SubsetTestFonts.Allocated(() => Assert.True(face.TryGetColorGlyph(glyph, palette, out _)));
        Assert.True(allocated < 16 * 1024 * 1024, $"allocated {allocated}");
    }

    // A variation space of the axes given as (tag, minimum, default, maximum).
    private static VariationSpace Space(params (string Tag, int Min, int Default, int Max)[] axes)
    {
        byte[] fvar = Join(
            U32(0x00010000), U16(16), U16(2), U16(axes.Length), U16(20), U16(0), U16(4 + (4 * axes.Length)),
            Join([.. axes.Select(a => Join(Tag(a.Tag), U32((long)a.Min << 16), U32((long)a.Default << 16), U32((long)a.Max << 16), U16(0), U16(256)))]));
        return VariationSpace.Read(fvar, 0, default, 0, (_, _, _) => { });
    }

    // A TrueType face that maps each code to a square glyph of its own, with no layout tables.
    private static Typeface Mapped(params int[] codes)
    {
        Dictionary<string, byte[]> tables = Boxes(codes.Length + 1);
        byte[] groups = Join([.. codes.Order().Select((c, i) => Join(U32(c), U32(c), U32(i + 1)))]);
        tables["cmap"] = Join(U16(0), U16(1), U16(3), U16(10), U32(12), U16(12), U16(0), U32(16 + groups.Length), U32(0), U32(codes.Length), groups);
        return Load(tables);
    }

    private static List<(string Tag, byte[] Data)> Tables(byte[] font)
    {
        var tables = new List<(string Tag, byte[] Data)>();
        for (int i = 0; i < BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4)); i++)
        {
            int at = 12 + (16 * i);
            tables.Add((Encoding.Latin1.GetString(font, at, 4), font.AsSpan(BinaryPrimitives.ReadInt32BigEndian(font.AsSpan(at + 8)), BinaryPrimitives.ReadInt32BigEndian(font.AsSpan(at + 12))).ToArray()));
        }

        return tables;
    }

    private static byte[] Replace(byte[] font, string tag, byte[] data) =>
        MadeFonts.Sfnt([.. Tables(font).Where(t => t.Tag != tag), (tag, data)]);

    // A name table of (platform, encoding, language, name id, text) records, Windows text as UTF-16.
    private static byte[] Names(params (int Platform, int Encoding, int Language, int Id, string Text)[] records)
    {
        var storage = new MemoryStream();
        var header = new MemoryStream();
        header.Write(Join(U16(0), U16(records.Length), U16(6 + (12 * records.Length))));
        foreach ((int platform, int encoding, int language, int id, string text) in records)
        {
            byte[] bytes = platform == 3 ? System.Text.Encoding.BigEndianUnicode.GetBytes(text) : System.Text.Encoding.Latin1.GetBytes(text);
            header.Write(Join(U16(platform), U16(encoding), U16(language), U16(id), U16(bytes.Length), U16((int)storage.Length)));
            storage.Write(bytes);
        }

        return Join(header.ToArray(), storage.ToArray());
    }

    private static void InTempDirectory(Action<string> test)
    {
        string dir = Directory.CreateTempSubdirectory("egami-fonts").FullName;
        try
        {
            test(dir);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    // A symbolic link, or where Windows does not let a test make one, a junction.
    private static void LinkDirectory(string link, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(link, target);
        }
        catch (Exception e) when (OperatingSystem.IsWindows() && e is IOException or UnauthorizedAccessException)
        {
            using Process junction = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true })!;
            junction.WaitForExit();
            Assert.Equal(0, junction.ExitCode);
        }
    }
}

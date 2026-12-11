using System.Buffers.Binary;

namespace Egami.Fonts.Tests;

/// <summary>
/// Macintosh fonts: .dfont files and suitcases (resource forks holding 'sfnt' resources), found by content through the usual
/// loaders and by extension in a <see cref="FontCollection"/>, and Apple's bitmap-only sfnts (bhed, bloc and bdat). The forks are
/// built here from the open test fonts; Apple's own fonts are never committed.
/// </summary>
public class MacFontTests
{
    private const uint Sfnt = 0x73666E74;
    private const uint Fond = 0x464F4E44;
    private const uint Nfnt = 0x4E464E54;

    [Fact]
    public void AFontSuitcaseLoadsEveryFaceThroughTheUsualLoaders()
    {
        byte[] regular = TestFonts.Bytes("NotoSans-Regular.ttf"), bold = TestFonts.Bytes("NotoSans-Bold.ttf");
        byte[] dfont = Fork((Fond, 128, new byte[60]), (Sfnt, 128, regular), (Nfnt, 128, new byte[26]), (Sfnt, 129, bold));

        Assert.Equal(new FontProbe(FontFileKind.ResourceFork, 2, FontOutlines.TrueType), FontLoader.Probe(dfont));
        IReadOnlyList<Typeface> faces = FontLoader.LoadAll(dfont);
        Assert.Equal(2, faces.Count);
        Assert.Equal(["Noto Sans", "Noto Sans"], faces.Select(f => f.FamilyName));
        Assert.Equal(["Regular", "Bold"], faces.Select(f => f.SubfamilyName));
        Assert.All(faces, f => Assert.Equal(FontFileKind.ResourceFork, f.Container));
        Assert.Equal([0, 0], faces.Select(f => f.FaceIndex));

        // The face is the font itself: the same glyphs, advances and outlines.
        Typeface direct = Typeface.FromMemory(bold), viaFork = Typeface.FromMemory(dfont, 1);
        Assert.Equal(direct.GlyphCount, viaFork.GlyphCount);
        ushort glyph = direct.GetGlyph('g');
        Assert.Equal(glyph, viaFork.GetGlyph('g'));
        Assert.Equal(direct.GetAdvance(glyph), viaFork.GetAdvance(glyph));
        Assert.Equal(Outline(direct, glyph), Outline(viaFork, glyph));

        Assert.Throws<ArgumentOutOfRangeException>(() => Typeface.FromMemory(dfont, 2));
    }

    [Fact]
    public void FilesAndStreamsLoadToo()
    {
        byte[] dfont = Fork((Sfnt, 1, TestFonts.Bytes("NotoSerif-Regular.ttf")));
        string path = Path.Combine(Path.GetTempPath(), $"egami-mac-{Guid.NewGuid():N}.dfont");
        File.WriteAllBytes(path, dfont);
        try
        {
            Assert.Equal("Noto Serif", Typeface.FromFile(path).FamilyName);
            Assert.Equal("Noto Serif", FontLoader.LoadAll(path).Single().FamilyName);
            using var stream = new MemoryStream(dfont);
            Assert.Equal("Noto Serif", Typeface.FromStream(stream).FamilyName);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void OnlySfntResourcesThatAreFontsCount()
    {
        byte[] regular = TestFonts.Bytes("NotoSans-Regular.ttf");
        byte[] junk = new byte[100];
        byte[] type1 = "typ1\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0"u8.ToArray();
        byte[] dfont = Fork((Sfnt, 1, junk), (Sfnt, 2, regular), (Sfnt, 3, type1), (Sfnt, 4, regular[..8]));

        Assert.Equal(1, FontLoader.Probe(dfont).FaceCount);
        Assert.Equal("Noto Sans", Typeface.FromMemory(dfont).FamilyName);

        // A fork with no font in it is no font file.
        byte[] none = Fork((Fond, 1, new byte[60]), (Nfnt, 1, new byte[26]));
        Assert.Equal(FontFileKind.Unknown, FontLoader.Probe(none).Kind);
        Assert.Throws<UnsupportedFormatException>(() => Typeface.FromMemory(none));
    }

    [Fact]
    public void TrueTypeAndOpenTypeFontsAreNotTakenForForks()
    {
        Assert.Equal(FontFileKind.Sfnt, FontLoader.Probe(TestFonts.Bytes("NotoSans-Regular.ttf")).Kind);
        Assert.Equal(FontFileKind.Sfnt, FontLoader.Probe(TestFonts.Bytes("SourceSans3-Regular.otf")).Kind);
        Assert.Equal(FontFileKind.Collection, FontLoader.Probe(TestFonts.Bytes("derived/NotoSansSerif.ttc")).Kind);
        Assert.Equal(FontFileKind.Cff, FontLoader.Probe(TestFonts.Bytes("derived/SourceSans3.cff")).Kind);
    }

    [Fact]
    public void DamagedForksNeverThrowAnythingButEgamiExceptions()
    {
        byte[] original = Fork((Fond, 128, new byte[60]), (Sfnt, 128, TestFonts.Bytes("DejaVuSansMono.ttf")), (Sfnt, 129, TestFonts.Bytes("Roboto-Regular.ttf")));
        var random = new Random(2026);
        for (int round = 0; round < 400; round++)
        {
            byte[] data = round % 4 == 0 ? original[..random.Next(original.Length)] : [.. original];
            int flips = random.Next(1, 12);
            for (int i = 0; i < flips && data.Length > 0; i++)
            {
                // Aim at the header and the map as often as at the fonts.
                int at = random.Next(3) == 0 ? random.Next(data.Length) : random.Next(Math.Min(data.Length, 300));
                if (random.Next(2) == 0)
                {
                    at = Math.Max(0, data.Length - 1 - random.Next(Math.Min(data.Length, 200)));
                }

                data[at] = (byte)random.Next(256);
            }

            try
            {
                FontProbe probe = FontLoader.Probe(data);
                for (int face = 0; face < probe.FaceCount; face++)
                {
                    _ = Typeface.FromMemory(data, face).FamilyName;
                }
            }
            catch (Exception e) when (e is EgamiException or ArgumentOutOfRangeException)
            {
                // A damaged font may be refused; nothing else may be thrown.
            }
        }
    }

    [Fact]
    public void ACollectionIndexesDfontFilesAndLoadsTheMatch()
    {
        string folder = Path.Combine(Path.GetTempPath(), $"egami-mac-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllBytes(Path.Combine(folder, "Sans.dfont"), Fork((Sfnt, 1, TestFonts.Bytes("NotoSans-Regular.ttf")), (Sfnt, 2, TestFonts.Bytes("NotoSans-Bold.ttf"))));
            File.WriteAllBytes(Path.Combine(folder, "Mono.dfont"), Fork((Fond, 1, new byte[60]), (Sfnt, 1, TestFonts.Bytes("DejaVuSansMono.ttf"))));
            var fonts = new FontCollection();
            Assert.Equal(3, fonts.AddDirectory(folder));
            Assert.Equal("NotoSans-Bold", fonts.Match("Noto Sans", FontStyle.Bold)!.Value.Typeface.PostScriptName);
            Assert.Equal("DejaVuSansMono", fonts.MatchTypeface("DejaVu Sans Mono", FontStyle.Normal)!.PostScriptName);

            var single = new FontCollection();
            Assert.Equal(2, single.AddFile(Path.Combine(folder, "Sans.dfont")));
            Assert.Equal(FontFileKind.ResourceFork, single.MatchTypeface("Noto Sans", FontStyle.Normal)!.Container);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void AppleBitmapSfntsReadThroughTheEmbeddedBitmapPath()
    {
        byte[] strikes = EmbeddedStrikes.WithStrikes(TestFonts.Bytes("DejaVuSans.ttf"));
        Typeface reference = Typeface.FromMemory(strikes);

        // Apple's form: bhed for head, bloc and bdat for EBLC and EBDT, and no outlines.
        byte[] bitmapOnly = Rename(Rename(Rename(Rename(Rename(strikes, "head", "bhed"), "EBLC", "bloc"), "EBDT", "bdat"), "glyf", "xglf"), "loca", "xloc");
        var seen = new List<EgamiDiagnostic>();
        var options = new FontLoadOptions { Context = EgamiContext.Default with { Diagnostics = seen.Add } };
        Typeface face = Typeface.FromMemory(bitmapOnly, 0, options);

        Assert.Equal(FontOutlines.None, face.Outlines);
        Assert.Equal(reference.UnitsPerEm, face.UnitsPerEm);
        Assert.Equal(reference.GlyphCount, face.GlyphCount);
        ushort a = face.GetGlyph('A'), b = face.GetGlyph('B');
        Assert.Equal(reference.GetEmbeddedBitmap(a, 13)!.Coverage, face.GetEmbeddedBitmap(a, 13)!.Coverage);
        Assert.Equal(reference.GetEmbeddedBitmap(b, 13)!.Coverage, face.GetEmbeddedBitmap(b, 13)!.Coverage);
        Assert.Equal(reference.GetEmbeddedBitmap(a, 14)!.Coverage, face.GetEmbeddedBitmap(a, 14)!.Coverage);
        Assert.Null(face.GetEmbeddedBitmap(a, 12));

        // A bitmap-only font is no damaged font: nothing reports a missing head or missing glyph data.
        Assert.DoesNotContain(seen, d => d.Id == "Font.MissingTable");
    }

    [Fact]
    public void AppleBitmapSfntsInASuitcaseAreIndexedAndLoaded()
    {
        byte[] strikes = EmbeddedStrikes.WithStrikes(TestFonts.Bytes("DejaVuSans.ttf"));
        byte[] bitmapOnly = Rename(Rename(Rename(Rename(Rename(strikes, "head", "bhed"), "EBLC", "bloc"), "EBDT", "bdat"), "glyf", "xglf"), "loca", "xloc");
        string folder = Path.Combine(Path.GetTempPath(), $"egami-mac-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllBytes(Path.Combine(folder, "Bitmap.dfont"), Fork((Sfnt, 1, bitmapOnly)));
            var fonts = new FontCollection();
            Assert.Equal(1, fonts.AddDirectory(folder));
            Typeface face = fonts.MatchTypeface("DejaVu Sans", FontStyle.Normal)!;
            Assert.NotNull(face.GetEmbeddedBitmap(face.GetGlyph('A'), 13));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void FuzzSeedsLoad()
    {
        // The dfont fuzz target's seeds, from the small fuzz fonts. EGAMI_DFONT_SEEDS names a folder to write them to again.
        string fonts = Path.Combine(TestFonts.Root, "tests", "images", "fuzz", "font-seeds");
        byte[] noto = File.ReadAllBytes(Path.Combine(fonts, "noto.ttf")), kern = File.ReadAllBytes(Path.Combine(fonts, "kern.ttf"));
        var seeds = new Dictionary<string, byte[]>
        {
            ["noto.dfont"] = Fork((Sfnt, 128, noto)),
            ["suitcase.dfont"] = Fork((Fond, 128, new byte[60]), (Sfnt, 128, noto), (Nfnt, 128, new byte[26]), (Sfnt, 129, kern)),
        };
        string? write = Environment.GetEnvironmentVariable("EGAMI_DFONT_SEEDS");
        string folder = write ?? Path.Combine(TestFonts.Root, "tests", "images", "fuzz", "dfont-seeds");
        foreach ((string name, byte[] data) in seeds)
        {
            if (write is not null)
            {
                File.WriteAllBytes(Path.Combine(write, name), data);
            }

            Assert.Equal(data, File.ReadAllBytes(Path.Combine(folder, name)));
            Assert.Equal(FontFileKind.ResourceFork, Typeface.FromMemory(data).Container);
        }
    }

    private static string Outline(Typeface face, ushort glyph)
    {
        var sink = new PathText();
        Assert.True(face.GetGlyphOutline(glyph, sink));
        return sink.Text;
    }

    private sealed class PathText : IGlyphOutlineSink
    {
        private readonly System.Text.StringBuilder _text = new();

        public string Text => _text.ToString();

        public void MoveTo(float x, float y) => _text.Append(System.FormattableString.Invariant($"M{x},{y} "));

        public void LineTo(float x, float y) => _text.Append(System.FormattableString.Invariant($"L{x},{y} "));

        public void QuadTo(float cx, float cy, float x, float y) => _text.Append(System.FormattableString.Invariant($"Q{cx},{cy},{x},{y} "));

        public void CubicTo(float c1x, float c1y, float c2x, float c2y, float x, float y) => _text.Append(System.FormattableString.Invariant($"C{c1x},{c1y},{c2x},{c2y},{x},{y} "));

        public void Close() => _text.Append("Z ");
    }

    /// <summary>
    /// A resource fork as a .dfont file stores it: the 16-byte header, 240 reserved bytes, the length-prefixed resource data, and a map
    /// with a type list, one reference list per type, and no names.
    /// </summary>
    internal static byte[] Fork(params (uint Type, short Id, byte[] Data)[] resources)
    {
        var data = new List<byte>();
        var offsets = new List<int>();
        foreach ((_, _, byte[] bytes) in resources)
        {
            offsets.Add(data.Count);
            data.AddRange([(byte)(bytes.Length >> 24), (byte)(bytes.Length >> 16), (byte)(bytes.Length >> 8), (byte)bytes.Length]);
            data.AddRange(bytes);
        }

        // The types in the order they first appear, each with its resources.
        var types = new List<uint>();
        foreach ((uint type, _, _) in resources)
        {
            if (!types.Contains(type))
            {
                types.Add(type);
            }
        }

        var map = new byte[28 + 2 + (8 * types.Count) + (12 * resources.Length)];
        BinaryPrimitives.WriteUInt16BigEndian(map.AsSpan(24), 28);
        BinaryPrimitives.WriteUInt16BigEndian(map.AsSpan(26), (ushort)map.Length);
        BinaryPrimitives.WriteUInt16BigEndian(map.AsSpan(28), (ushort)(types.Count - 1));
        int references = 2 + (8 * types.Count);
        for (int t = 0; t < types.Count; t++)
        {
            int entry = 28 + 2 + (8 * t);
            int count = resources.Count(r => r.Type == types[t]);
            BinaryPrimitives.WriteUInt32BigEndian(map.AsSpan(entry), types[t]);
            BinaryPrimitives.WriteUInt16BigEndian(map.AsSpan(entry + 4), (ushort)(count - 1));
            BinaryPrimitives.WriteUInt16BigEndian(map.AsSpan(entry + 6), (ushort)references);
            for (int r = 0; r < resources.Length; r++)
            {
                if (resources[r].Type != types[t])
                {
                    continue;
                }

                int at = 28 + references;
                BinaryPrimitives.WriteInt16BigEndian(map.AsSpan(at), resources[r].Id);
                BinaryPrimitives.WriteUInt16BigEndian(map.AsSpan(at + 2), 0xFFFF);
                map[at + 5] = (byte)(offsets[r] >> 16);
                map[at + 6] = (byte)(offsets[r] >> 8);
                map[at + 7] = (byte)offsets[r];
                references += 12;
            }
        }

        const int dataOffset = 256;
        var file = new byte[dataOffset + data.Count + map.Length];
        BinaryPrimitives.WriteUInt32BigEndian(file, dataOffset);
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(4), (uint)(dataOffset + data.Count));
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(8), (uint)data.Count);
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(12), (uint)map.Length);
        data.CopyTo(file, dataOffset);
        file.AsSpan(0, 16).CopyTo(map);
        map.CopyTo(file, dataOffset + data.Count);
        return file;
    }

    // Renames a table in the directory in place; its data and the other records stay.
    private static byte[] Rename(byte[] font, string from, string to)
    {
        byte[] copy = [.. font];
        int count = BinaryPrimitives.ReadUInt16BigEndian(copy.AsSpan(4));
        for (int i = 0; i < count; i++)
        {
            int at = 12 + (i * 16);
            if (System.Text.Encoding.Latin1.GetString(copy, at, 4) == from)
            {
                System.Text.Encoding.Latin1.GetBytes(to, copy.AsSpan(at, 4));
                return copy;
            }
        }

        throw new InvalidOperationException($"No {from} table.");
    }
}

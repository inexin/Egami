using System.Diagnostics;
using System.IO.Compression;
using System.Text;

using Egami.Colors;
using Egami.Formats;
using Egami.Formats.Avif;
using Egami.Formats.Heif;
using Egami.Formats.Iso;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Tests.Formats.Heif;

/// <summary>
/// What the HEIF item model says of items, checked on files built item by item: alpha by cell, items with properties Egami does
/// not understand, the transforms and alpha of a derived image's inputs, compressed XMP, and what a metadata edit writes.
/// </summary>
public class HeifItemModelTests
{
    private const string AlphaUrn = "urn:mpeg:mpegB:cicp:systems:auxiliary:alpha";

    private const string Rdf = "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\"/></x:xmpmeta>";

    [Fact]
    [Trait("Category", "Timing")]
    public void AlphaByCellIsFoundInOnePassOverTheItems()
    {
        (byte[] data, byte[][] coded) = TestHeif.Coded(64, 64);
        const int Rows = 256, Columns = 255;
        int[] own = [.. Enumerable.Range(1, coded.Length)];
        byte[][] properties = [.. coded, HeifWriter.AuxiliaryType(AlphaUrn), TestHeif.Size(Columns * 64, Rows * 64)];
        List<(string, int, int[])> references = [("dimg", 1, [.. Enumerable.Repeat(2, Rows * Columns)]), ("auxl", 4, [2])];
        references.AddRange(Enumerable.Repeat(("free", 3, Array.Empty<int>()), 15_000));
        byte[] file = TestHeif.Build(
            [
                new(1, "grid", TestHeif.Grid(Rows, Columns, Columns * 64, Rows * 64), [coded.Length + 2]),
                new(2, "av01", data, own),
                new(3, "Exif", [], []),
                new(4, "av01", data, [.. own, coded.Length + 1]),
            ],
            properties, 1, references);

        Stopwatch watch = Stopwatch.StartNew();
        RasterInfo info = Raster.Probe(file);
        watch.Stop();

        Assert.Equal(GrayAlpha8.Layout, info.Layout);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"Probe took {watch.Elapsed}.");
    }

    [Theory]
    [InlineData(16384, 16384)]
    [InlineData(1 << 20, 1 << 20)]
    public void AGridOfCellsStaysWithinWhatItsReferencesCount(int width, int height)
    {
        (int cellWidth, int cellHeight) = AvifWriter.GridCells(width, height, ChromaFormat.Yuv420, new Size(64, 64));
        long columns = (width + cellWidth - 1L) / cellWidth, rows = (height + cellHeight - 1L) / cellHeight;
        Assert.InRange(columns, 1, 256);
        Assert.InRange(rows, 1, 256);
        Assert.InRange(columns * rows, 1, ushort.MaxValue);
        Assert.Equal(0, cellWidth % 2);
        Assert.Equal(0, cellHeight % 2);
    }

    [Fact]
    public void AnItemWithAnUnknownEssentialPropertyIsNotReadOnItsOwn()
    {
        (byte[] data, byte[][] coded) = TestHeif.Coded(64, 64);
        int[] own = [.. Enumerable.Range(1, coded.Length)];
        byte[] file = TestHeif.Build([new(1, "av01", data, own), new(2, "av01", data, [.. own, coded.Length + 1])],
            [.. coded, HeifWriter.Box("zzzz", new byte[4])], 1);

        using (Raster primary = AvifImage.ReadItem(new MemoryStream(file), 1))
        {
            Assert.Equal(64, primary.Width);
        }

        UnsupportedFormatException e = Assert.Throws<UnsupportedFormatException>(() => AvifImage.ReadItem(new MemoryStream(file), 2).Dispose());
        Assert.Contains("zzzz", e.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(0, 0, true)]
    [InlineData(0, 1, false)]
    [InlineData(1, 0, false)]
    [InlineData(1, 1, true)]
    [InlineData(2, 3, true)]
    public void AToneMapsGainMapLiesOverTheStoredBase(int baseTurns, int mapTurns, bool clap)
    {
        byte[] toneMap;
        {
            HeifFile source = HeifFile.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "images", "avif", "gainmap-sdr-base.avif")), "AVIF");
            toneMap = source.ItemData(source.Items.Single(i => i.Type == HeifImage.Tmap)).ToArray();
        }

        Plane map = Pattern(16, 8, 3);
        (byte[] baseData, byte[][] baseProperties) = Encode(Pattern(16, 8, 5));
        (byte[] mapData, byte[][] mapProperties) = Encode(map);
        List<byte[]> properties = [.. baseProperties, .. mapProperties];
        List<int> baseOwn = [.. Enumerable.Range(1, baseProperties.Length)];
        List<int> mapOwn = [.. Enumerable.Range(baseProperties.Length + 1, mapProperties.Length)];
        if (clap)
        {
            properties.Add(HeifImageLayout.CleanAperture(16, 8, 12, 6));
            mapOwn.Add(properties.Count);
        }

        foreach ((int turns, List<int> own) in ((int, List<int>)[])[(baseTurns, baseOwn), (mapTurns, mapOwn)])
        {
            if (turns != 0)
            {
                properties.Add(HeifWriter.Rotation(turns));
                own.Add(properties.Count);
            }
        }

        byte[] file = TestHeif.Build(
            [new(1, "av01", baseData, [.. baseOwn]), new(2, "tmap", toneMap, [1]), new(3, "av01", mapData, [.. mapOwn])],
            properties, 1, [("dimg", 2, [1, 3])], alternatives: [[2, 1]], extraBrands: "tmap");

        using Raster raster = Raster.Load(file);
        GainMap gainMap = Assert.IsType<GainMap>(raster.Metadata.GainMap);

        // The map's output image (clap, then irot), turned back by the base's irot: the base is stored, not turned.
        Plane expected = clap ? map.Crop(12, 6) : map;
        expected = expected.TurnLeft(mapTurns).TurnLeft(4 - baseTurns);
        Assert.Equal((expected.Width, expected.Height), (gainMap.Width, gainMap.Height));
        Assert.Equal(expected.Samples, gainMap.Pixels);
    }

    [Theory]
    [InlineData(1, -1, false, false, 0xFFFF)]
    [InlineData(0, -1, true, false, 0xFFFF)]
    [InlineData(2, 1, false, false, 0xFFFF)]
    [InlineData(3, 0, true, false, 0xFFFF)]
    [InlineData(0, -1, false, true, 0xFFFF)]
    [InlineData(1, -1, true, true, 0xFFFF)]
    [InlineData(1, 0, false, true, 0x8000)]
    public void AnOverlayDrawsEachLayersOutputImage(int turns, int mirror, bool clap, bool alpha, int canvasAlpha)
    {
        Plane layer = Pattern(8, 4, 7);
        Plane cover = new(8, 4, [.. Enumerable.Range(0, 32).Select(i => (byte)((i % 3) switch { 0 => 0, 1 => 100, _ => 255 }))]);
        (byte[] data, byte[][] coded) = Encode(layer);
        (byte[] alphaData, byte[][] alphaCoded) = Encode(cover);
        List<byte[]> properties = [.. coded, .. alphaCoded];
        List<int> own = [.. Enumerable.Range(1, coded.Length)];
        List<int> alphaOwn = [.. Enumerable.Range(coded.Length + 1, alphaCoded.Length)];
        List<byte[]> transforms = [];
        if (clap)
        {
            transforms.Add(HeifImageLayout.CleanAperture(8, 4, 6, 2));
        }

        if (turns != 0)
        {
            transforms.Add(HeifWriter.Rotation(turns));
        }

        if (mirror >= 0)
        {
            transforms.Add(HeifWriter.Mirror(mirror));
        }

        foreach (byte[] transform in transforms)
        {
            properties.Add(transform);
            own.Add(properties.Count);
            alphaOwn.Add(properties.Count);
        }

        properties.Add(HeifWriter.AuxiliaryType(AlphaUrn));
        alphaOwn.Add(properties.Count);
        properties.Add(TestHeif.Size(16, 12));

        // Two layers of the one item: the second partly off the canvas at the top and left.
        (int X, int Y)[] offsets = [(3, 2), (-1, -1)];
        byte[] overlay =
        [
            0, 0, .. TestHeif.U16(0x4040), .. TestHeif.U16(0x4040), .. TestHeif.U16(0x4040), .. TestHeif.U16(canvasAlpha), .. TestHeif.U16(16), .. TestHeif.U16(12),
            .. offsets.SelectMany(o => (byte[])[.. TestHeif.U16(o.X), .. TestHeif.U16(o.Y)]),
        ];
        List<TestHeif.Item> items = [new(1, "iovl", overlay, [properties.Count]), new(2, "av01", data, [.. own])];
        List<(string, int, int[])> references = [("dimg", 1, [2, 2])];
        if (alpha)
        {
            items.Add(new(3, "av01", alphaData, [.. alphaOwn]));
            references.Add(("auxl", 3, [2]));
        }

        using Raster raster = Raster.Load(TestHeif.Build(items, properties, 1, references));

        Plane shown = layer, opacity = alpha ? cover : new(8, 4, [.. Enumerable.Repeat((byte)255, 32)]);
        if (clap)
        {
            (shown, opacity) = (shown.Crop(6, 2), opacity.Crop(6, 2));
        }

        (shown, opacity) = (shown.TurnLeft(turns), opacity.TurnLeft(turns));
        if (mirror >= 0)
        {
            (shown, opacity) = (shown.Flip(mirror), opacity.Flip(mirror));
        }

        int fillAlpha = ((canvasAlpha * 255) + 32767) / 65535;
        (double Gray, double Alpha)[] canvas = [.. Enumerable.Repeat((64.0, (double)fillAlpha), 16 * 12)];
        foreach ((int ox, int oy) in offsets)
        {
            for (int y = 0; y < shown.Height; y++)
            {
                for (int x = 0; x < shown.Width; x++)
                {
                    if (ox + x is < 0 or >= 16 || oy + y is < 0 or >= 12)
                    {
                        continue;
                    }

                    // Source over, straight alpha.
                    ref (double Gray, double Alpha) at = ref canvas[((oy + y) * 16) + ox + x];
                    double a = opacity.Samples[(y * shown.Width) + x] / 255.0, below = at.Alpha / 255 * (1 - a), total = a + below;
                    if (total > 0)
                    {
                        at = (Math.Round(((shown.Samples[(y * shown.Width) + x] * a) + (at.Gray * below)) / total, MidpointRounding.AwayFromZero),
                            Math.Round(total * 255, MidpointRounding.AwayFromZero));
                    }
                }
            }
        }

        using Raster<GrayAlpha8> actual = raster.As<GrayAlpha8>();
        for (int y = 0; y < 12; y++)
        {
            for (int x = 0; x < 16; x++)
            {
                (double gray, double a) = canvas[(y * 16) + x];
                GrayAlpha8 pixel = actual.Row(y)[x];
                Assert.True(Math.Abs(pixel.L - gray) <= 1 && Math.Abs(pixel.A - a) <= 1, $"({x}, {y}): {pixel.L}, {pixel.A}; expected {gray}, {a}");
            }
        }
    }

    [Theory]
    [InlineData("deflate", "zlib")]
    [InlineData("deflate", "raw")]
    [InlineData("gzip", "gzip")]
    [InlineData("br", "br")]
    public void CompressedXmpLoadsAsItsPacket(string encoding, string format)
    {
        using Raster raster = Raster.Load(WithXmp(Compress(Encoding.UTF8.GetBytes(Rdf), format), encoding));
        Assert.Equal(Rdf, Encoding.UTF8.GetString(raster.Metadata.Xmp.Span));
        Assert.Empty(raster.Metadata.Warnings);
    }

    [Theory]
    [InlineData("compress")]
    [InlineData("gzip")]
    public void XmpThatCannotBeInflatedIsLeftOutWithAWarning(string encoding)
    {
        using Raster raster = Raster.Load(WithXmp(Encoding.UTF8.GetBytes(Rdf), encoding));
        Assert.True(raster.Metadata.Xmp.IsEmpty);
        Assert.Contains(raster.Metadata.Warnings, w => w.Id == "Avif.XmpDamaged");
    }

    [Theory]
    [InlineData("compress")]
    [InlineData("gzip")]
    public void AnEditRemovesOrReplacesXmpThatCannotBeInflatedAndOtherwiseKeepsIt(string encoding)
    {
        byte[] packet = Encoding.UTF8.GetBytes(Rdf);
        byte[] file = WithXmp(packet, encoding);

        byte[] untouched = Edit(file, m => m.IccProfile = new byte[] { 1, 2, 3, 4 });
        byte[] removed = Edit(file, m => m.Xmp = default);
        byte[] replaced = Edit(file, m => m.Xmp = "<new/>"u8.ToArray());

        HeifFile kept = HeifFile.Parse(untouched, "AVIF");
        HeifItem item = Assert.Single(kept.Items, i => i.Type == IsoTypes.Mime);
        Assert.Equal(encoding, item.ContentEncoding);
        Assert.Equal(packet, kept.ItemData(item).ToArray());
        Assert.DoesNotContain(HeifFile.Parse(removed, "AVIF").Items, i => i.Type == IsoTypes.Mime);
        Assert.Equal(-1, removed.AsSpan().IndexOf(packet));
        Assert.Equal("<new/>"u8.ToArray(), Raster.ReadMetadata(replaced).Xmp.ToArray());
        Assert.Equal(-1, replaced.AsSpan().IndexOf(packet));
    }

    [Fact]
    public void CompressedXmpIsHeldToTheMetadataLimit()
    {
        byte[] file = WithXmp(Compress(new byte[200_000], "zlib"), "deflate");
        EgamiContext small = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxMetadataBytes = 100_000 } };
        LimitExceededException e = Assert.Throws<LimitExceededException>(() => Raster.Load(file, context: small).Dispose());
        Assert.Equal(nameof(SafetyLimits.MaxMetadataBytes), e.LimitName);
    }

    [Fact]
    public void ANewProfileIsStoredOnceWhateverTheOldAssociations()
    {
        (byte[] data, byte[][] coded) = TestHeif.Coded(64, 64);
        int[] own = [.. Enumerable.Range(1, coded.Length)];
        byte[][] old = [.. Enumerable.Range(0, 20).Select(i => HeifWriter.ColorIcc([(byte)i, 1, 2, 3]))];
        int[] profiles = [.. Enumerable.Range(coded.Length + 1, old.Length)];

        // The second image is none of the primary's: it shares one of the old profiles and keeps it.
        byte[] file = TestHeif.Build([new(1, "av01", data, [.. own, .. profiles]), new(2, "av01", data, [.. own, profiles[3]])], [.. coded, .. old], 1);
        byte[] profile = new byte[100_000];
        new Random(1).NextBytes(profile);

        byte[] output = Edit(file, m => m.IccProfile = profile);

        Assert.InRange(output.Length, profile.Length, file.Length + profile.Length + 2000);
        Assert.Equal(profile, Raster.ReadMetadata(output).IccProfile.ToArray());
        HeifFile after = HeifFile.Parse(output, "AVIF");
        HeifProperty kept = Assert.Single(after.PropertiesOf(after.Item(2)!), p => p.Property.Type == AvifProperties.Colr
            && after.Content(p.Property).StartsWith("prof"u8)).Property;
        Assert.Equal([3, 1, 2, 3], after.Content(kept)[4..].ToArray());
        Assert.Single(after.PropertiesOf(after.Item(1)!), p => p.Property.Type == AvifProperties.Colr && after.Content(p.Property).StartsWith("prof"u8));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ANewProfileGoesWhereTheReaderLooksWhenOnlyALaterInputHadOne(bool nclx)
    {
        (byte[] data, byte[][] coded) = TestHeif.Coded(64, 64);
        int colr = Array.FindIndex(coded, p => p.AsSpan(4, 4).SequenceEqual("colr"u8)) + 1;
        Assert.NotEqual(0, colr);
        List<int> first = [.. Enumerable.Range(1, coded.Length).Where(i => nclx || i != colr)];
        List<byte[]> properties = [.. coded, HeifWriter.ColorIcc([9, 9, 9, 9]), TestHeif.Size(128, 64)];
        byte[] file = TestHeif.Build(
            [
                new(1, "grid", TestHeif.Grid(1, 2, 128, 64), [properties.Count]),
                new(2, "av01", data, [.. first]),
                new(3, "av01", data, [.. first, coded.Length + 1]),
            ],
            properties, 1, [("dimg", 1, [2, 3])]);
        Assert.True(Raster.ReadMetadata(file).IccProfile.IsEmpty);
        byte[] profile = [1, 2, 3, 4, 5, 6, 7, 8];

        byte[] output = Edit(file, m => m.IccProfile = profile);

        Assert.Equal(profile, Raster.ReadMetadata(output).IccProfile.ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnOrientationEditTurnsASampleTransformAndItsInputs(bool alpha)
    {
        using MemoryStream saved = new();
        using (Raster source = alpha ? Raster.Create<Rgba16>(16, 16, new Rgba16(1000, 2000, 3000, 40000)) : Raster.Create<Rgb16>(16, 16, new Rgb16(1000, 2000, 3000)))
        {
            source.Save(saved, AvifFormat.Info, new AvifWriterOptions { BitDepth = 16, Lossless = true });
        }

        byte[] output = Edit(saved.ToArray(), m => m.SetOrientation(ImageOrientation.Rotate90));

        AvifFile file = AvifFile.Open(HeifFile.Parse(output, "AVIF"));
        HeifSampleTransform transform = Assert.IsType<HeifSampleTransform>(file.SampleTransform);
        List<HeifItem> items = [transform.Item];
        foreach (HeifSampleInput input in transform.Inputs)
        {
            items.Add(input.Item);
            Assert.Equal(alpha, input.AlphaCells.Count > 0);
            items.AddRange(input.AlphaCells);
        }

        Assert.All(items, item => Assert.Equal(ImageOrientation.Rotate90, file.OrientationOf(item)));
    }

    [Theory]
    [InlineData(1, ImageOrientation.Rotate180)]
    [InlineData(1, ImageOrientation.Rotate90)]
    [InlineData(3, ImageOrientation.FlipHorizontal)]
    public void AnOrientationEditKeepsAGainMapStoredTurnedOverTheImage(byte turns, ImageOrientation orientation)
    {
        byte[] file = WithTurnedGainMap(turns);
        using Raster before = Raster.Load(file);
        byte[] output = Edit(file, m => m.SetOrientation(orientation));
        using Raster after = Raster.Load(output);

        Assert.Equal(orientation, after.Metadata.Exif!.Orientation);
        GainMap expected = before.Metadata.GainMap!, actual = after.Metadata.GainMap!;
        Assert.Equal((expected.Width, expected.Height), (actual.Width, actual.Height));
        Assert.Equal(expected.Pixels.ToArray(), actual.Pixels.ToArray());
    }

    [Fact]
    public void AnOrientationEditLeavesAToneMapStoredOtherwiseAsItIs()
    {
        byte[] file = WithTurnedGainMap(1, toneMap: true);

        byte[] output = Edit(file, m => m.SetOrientation(ImageOrientation.Rotate180));

        Assert.Equal(ToneMapOrientation(file), ToneMapOrientation(output));

        static ImageOrientation ToneMapOrientation(byte[] data)
        {
            HeifFile heif = HeifFile.Parse(data, "AVIF");
            return AvifFile.Open(heif).OrientationOf(heif.Items.Single(i => i.Type == HeifImage.Tmap));
        }
    }

    /// <summary>An AVIF that Egami saves with a gain map, its map item (or tone map item) given an irot of its own.</summary>
    private static byte[] WithTurnedGainMap(byte turns, bool toneMap = false)
    {
        using Raster<Rgb8> map = Raster.Create<Rgb8>(16, 8);
        for (int y = 0; y < map.Height; y++)
        {
            for (int x = 0; x < map.Width; x++)
            {
                map.Row(y)[x] = new Rgb8((byte)(x * 16), (byte)(y * 32), 7);
            }
        }

        using Raster<Rgb8> picture = Raster.Create<Rgb8>(16, 8, new Rgb8(90, 90, 90));
        picture.Metadata.GainMap = new GainMap(new GainMapInfo(), map);
        using MemoryStream saved = new();
        picture.Save(saved, AvifFormat.Info, new AvifWriterOptions { Lossless = true });

        HeifFile heif = HeifFile.Parse(saved.ToArray(), "AVIF");
        HeifItem tmap = heif.Items.Single(i => i.Type == HeifImage.Tmap);
        uint gain = tmap.ReferencesOf(HeifImage.Dimg)![1];
        List<byte[]> properties = [.. heif.Properties.Select(p => heif.Bytes.Span[p.Box.StartIndex..p.Box.EndIndex].ToArray())];
        properties.Add([0, 0, 0, 9, (byte)'i', (byte)'r', (byte)'o', (byte)'t', turns]);
        List<TestHeif.Item> items = [.. heif.Items.Select(i => new TestHeif.Item(
            (int)i.Id,
            IsoTypes.ToString(i.Type),
            heif.ItemData(i).ToArray(),
            [.. i.Associations.Select(a => (int)a.Index), .. i.Id == (toneMap ? tmap.Id : gain) ? [properties.Count] : Array.Empty<int>()]))];
        uint primary = heif.PrimaryItemId;
        return TestHeif.Build(items, properties, (int)primary, [("dimg", (int)tmap.Id, [.. tmap.ReferencesOf(HeifImage.Dimg)!.Select(id => (int)id)])],
            [[(int)tmap.Id, (int)primary]], "tmap");
    }

    [Theory]
    [InlineData(10, 8)]
    [InlineData(8, 10)]
    public void PremultipliedColorIsDividedByAlphaAtTheAlphasOwnDepth(int colorDepth, int alphaDepth)
    {
        ushort gray = (ushort)(1 << (colorDepth - 2)), opaque = (ushort)((1 << alphaDepth) - 1), half = (ushort)(1 << (alphaDepth - 1));
        HeifPlanes color = new(2, 1, colorDepth, 1, 1, true, [[gray, gray]], [2]);
        HeifPlanes alpha = new(2, 1, alphaDepth, 1, 1, true, [[opaque, half]], [2]);
        HeifRgbConverter converter = new(color, alpha, premultiplied: true, new ColorCodePoints(1, 13, 6, true));
        int[] row = new int[4];

        converter.Row(0, 0, 2, row);

        int max = (1 << converter.OutputDepth) - 1;
        double stored = gray / (double)((1 << colorDepth) - 1), a = half / (double)opaque;
        Assert.InRange(row[0], (stored * max) - 1, (stored * max) + 1);
        Assert.Equal(max, row[1]);
        Assert.InRange(row[2], (stored / a * max) - 1, (stored / a * max) + 1);
    }

    [Fact]
    public void AnAudioTracksSampleEntryIsNotReadAsAVisualOne()
    {
        // An mp4a entry: 28 bytes of audio fields, then an esds box of 54 bytes and a btrt box of 20.
        byte[] entry = HeifWriter.Box("mp4a", new byte[28], HeifWriter.Box("esds", [.. Enumerable.Repeat((byte)0xF0, 46)]), HeifWriter.Box("btrt", new byte[12]));
        byte[] stbl = HeifWriter.Box("stbl", HeifWriter.Box("stsd", [0, 0, 0, 0, .. TestHeif.U32(1)], entry));
        byte[] audio = HeifWriter.Box("trak", HeifWriter.Box("mdia",
            HeifWriter.Box("hdlr", [0, 0, 0, 0, 0, 0, 0, 0, .. "soun"u8, .. new byte[13]]), HeifWriter.Box("minf", stbl)));
        byte[] picture = TestHeif.Track(1, "av01", HeifWriter.Box("av1C", new byte[4]));
        byte[] file = TestHeif.Sequence("avis", picture, audio);

        List<HeifTrack> tracks = HeifTracks.Read(HeifFile.Parse(file, "AVIF"));

        Assert.Equal(2, tracks.Count);
        Assert.Single(tracks[0].EntryBoxes);
        Assert.Empty(tracks[1].EntryBoxes);
    }

    private static byte[] Edit(byte[] file, Action<RasterMetadata> edit)
    {
        using MemoryStream destination = new();
        Raster.EditMetadata(new MemoryStream(file, false), destination, edit);
        return destination.ToArray();
    }

    private static byte[] WithXmp(byte[] packet, string encoding)
    {
        (byte[] data, byte[][] coded) = TestHeif.Coded(16, 16);
        return TestHeif.Build(
            [
                new(1, "av01", data, [.. Enumerable.Range(1, coded.Length)]),
                new(2, "mime", packet, []) { ContentType = "application/rdf+xml", ContentEncoding = encoding },
            ],
            coded, 1, [("cdsc", 2, [1])]);
    }

    private static byte[] Compress(byte[] data, string format)
    {
        MemoryStream output = new();
        using (Stream compressor = format switch
        {
            "zlib" => new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true),
            "raw" => new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true),
            "gzip" => new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true),
            _ => new BrotliStream(output, CompressionLevel.Optimal, leaveOpen: true),
        })
        {
            compressor.Write(data);
        }

        return output.ToArray();
    }

    /// <summary>A lossless gray AVIF of the samples: its primary item's data and properties.</summary>
    private static (byte[] Data, byte[][] Properties) Encode(Plane plane)
    {
        using Raster<Gray8> raster = Raster.Create<Gray8>(plane.Width, plane.Height);
        for (int y = 0; y < plane.Height; y++)
        {
            for (int x = 0; x < plane.Width; x++)
            {
                raster.Row(y)[x] = new Gray8(plane.Samples[(y * plane.Width) + x]);
            }
        }

        using MemoryStream file = new();
        raster.Save(file, AvifFormat.Info, new AvifWriterOptions { Lossless = true });
        return TestHeif.Primary(file.ToArray());
    }

    private static Plane Pattern(int width, int height, int seed) =>
        new(width, height, [.. Enumerable.Range(0, width * height).Select(i => (byte)(((i % width) * 13) + (i / width * 31) + seed))]);

    /// <summary>Gray samples, with the transforms the item properties name, written out on their own.</summary>
    private sealed record Plane(int Width, int Height, byte[] Samples)
    {
        internal Plane Crop(int width, int height) => From(width, height, (x, y) => Samples[(y * Width) + x]);

        /// <summary>Quarter turns anticlockwise, as irot counts them.</summary>
        internal Plane TurnLeft(int turns)
        {
            Plane plane = this;
            for (int i = 0; i < turns % 4; i++)
            {
                Plane p = plane;
                plane = From(p.Height, p.Width, (x, y) => p.Samples[(x * p.Width) + p.Width - 1 - y]);
            }

            return plane;
        }

        /// <summary>imir: axis 0 swaps top and bottom, 1 left and right.</summary>
        internal Plane Flip(int axis) => From(Width, Height, (x, y) => Samples[axis == 0 ? ((Height - 1 - y) * Width) + x : (y * Width) + Width - 1 - x]);

        private static Plane From(int width, int height, Func<int, int, byte> sample) =>
            new(width, height, [.. Enumerable.Range(0, width * height).Select(i => sample(i % width, i / width))]);
    }
}

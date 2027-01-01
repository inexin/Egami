using System.Buffers.Binary;
using System.Text;

using Egami.Colors;
using Egami.Formats;
using Egami.Formats.Png;
using Egami.Metadata;
using Egami.Pixels;
using Egami.Tests.Colors;

namespace Egami.Tests.Formats.Png;

/// <summary>What a PNG load, probe, save and metadata edit keep, drop and check.</summary>
public class PngLoadSaveTests
{
    [Fact]
    public void ProbeChecksTheDimensionLimits()
    {
        byte[] file = Header(int.MaxValue, int.MaxValue);

        Assert.Throws<LimitExceededException>(() => Raster.Probe(file));
    }

    [Fact]
    public void ProbeEstimateDoesNotWrapWhenTheLimitsAreRaised()
    {
        EgamiContext context = new() { Limits = SafetyLimits.Default with { MaxWidth = int.MaxValue, MaxHeight = int.MaxValue } };

        RasterInfo info = Raster.Probe(Header(int.MaxValue, int.MaxValue), context);

        Assert.Equal(long.MaxValue, info.EstimatedBytes);
    }

    [Theory]
    [InlineData(PngColorType.Gray, 8, 5)]
    [InlineData(PngColorType.Gray, 4, 5)]
    [InlineData(PngColorType.Rgb, 8, 5)]
    public void TransparencyKeyUsesOnlyTheBitsOfTheDepth(PngColorType type, int depth, int sample)
    {
        PngBuilder builder = new(2, 1, type, depth);
        for (int i = 0; i < builder.Samples.Length; i++)
        {
            builder.Samples[i] = i < builder.Channels ? sample : 0;
        }

        // Bits above the depth are set in the key.
        builder.Transparency = [.. Enumerable.Range(0, builder.Channels).SelectMany(_ => new byte[] { 0x01, (byte)sample })];
        if (depth < 8)
        {
            builder.Transparency = [0x01, (byte)(0xF0 | sample)];
        }

        using Raster<Rgba8> raster = Raster.Load<Rgba8>(builder.Build());

        Assert.Equal(0, raster.GetPixel(0, 0).A);
        Assert.Equal(255, raster.GetPixel(1, 0).A);
    }

    [Theory]
    [InlineData("exif")]
    [InlineData("APP1")]
    public void RemovingExifDropsEveryRawProfileOfIt(string kind)
    {
        byte[] file = TwoProfiles(kind);
        using MemoryStream edited = new();

        Raster.EditMetadata(new MemoryStream(file), edited, m => m.Exif = null);

        Assert.Null(Raster.ReadMetadata(edited.ToArray()).Exif);
    }

    [Fact]
    public void RemovingExifAndChangingTextDoesNotWriteTheSecondProfileBack()
    {
        using MemoryStream edited = new();

        Raster.EditMetadata(new MemoryStream(TwoProfiles("exif")), edited, m =>
        {
            m.Exif = null;
            m.Text.Add(new TextEntry("Title", "t"));
        });

        RasterMetadata read = Raster.ReadMetadata(edited.ToArray());
        Assert.Null(read.Exif);
        Assert.Contains(read.Text, t => t.Key == "Title");
    }

    [Fact]
    public void RemovingIptcDropsEveryRawProfileOfIt()
    {
        string profile = RawProfiles.Encode("iptc", [0x1C, 2, 25, 0, 1, (byte)'a']);
        PngBuilder builder = new(1, 1, PngColorType.Gray, 8);
        builder.ChunksBeforeImageData.Add(("tEXt", PngBuilder.Latin1("Raw profile type iptc", profile)));
        builder.ChunksBeforeImageData.Add(("tEXt", PngBuilder.Latin1("Raw profile type iptc", profile)));
        using MemoryStream edited = new();

        Raster.EditMetadata(new MemoryStream(builder.Build()), edited, m => m.Iptc = null);

        Assert.False(Raster.ReadMetadata(edited.ToArray()).HasIptc);
    }

    [Fact]
    public void SavingWithoutExifDoesNotWriteTheSecondProfile()
    {
        using Raster raster = Raster.Load(TwoProfiles("exif"));
        raster.Metadata.Exif = null;
        using MemoryStream saved = new();

        raster.Save(saved, PngFormat.Info);

        Assert.Null(Raster.ReadMetadata(saved.ToArray()).Exif);
    }

    [Theory]
    [InlineData("Title ", "Title")]
    [InlineData("My  Key", "My Key")]
    [InlineData("A\u0001B\u00A0", "A B")]
    public void SavesAFileWhoseKeywordsBreakTheSpecification(string key, string written)
    {
        PngBuilder builder = new(1, 1, PngColorType.Gray, 8);
        builder.ChunksBeforeImageData.Add(("tEXt", PngBuilder.Latin1(key, "value")));
        using Raster raster = Raster.Load(builder.Build());
        using MemoryStream saved = new();

        raster.Save(saved, PngFormat.Info);

        Assert.Equal(new TextEntry(written, "value"), Assert.Single(Raster.ReadMetadata(saved.ToArray()).Text));
    }

    [Fact]
    public void StillRefusesAKeywordTheCallerAdds()
    {
        using Raster<Gray8> raster = Raster.Create<Gray8>(1, 1);
        raster.Metadata.Text.Add(new TextEntry("Title ", "value"));

        Assert.Throws<ArgumentException>(() => raster.Save(Stream.Null, PngFormat.Info));
    }

    [Fact]
    public void LeavesAColorProfileOutOfAGrayFile()
    {
        List<string> warnings = [];
        using Raster<Gray8> raster = Raster.Create<Gray8>(1, 1, new EgamiContext { Diagnostics = d => warnings.Add(d.Id) });
        raster.Metadata.IccProfile = IccBuilder.Build("mntr", "RGB ", "XYZ ", 0x04400000,
            [.. IccBuilder.SrgbTags().Select(t => t.Item1.EndsWith("TRC", StringComparison.Ordinal) ? (t.Item1, IccBuilder.Gamma(1.8)) : t)]);
        using MemoryStream saved = new();

        raster.Save(saved, PngFormat.Info);

        Assert.Equal(-1, saved.ToArray().AsSpan().IndexOf("iCCP"u8));
        Assert.Equal(-1, saved.ToArray().AsSpan().IndexOf("sRGB"u8));
        Assert.Contains("Save.MetadataDropped", warnings);
    }

    [Fact]
    public void SaysAnSrgbProfileByAChunkInAGrayFile()
    {
        using Raster<Gray8> raster = Raster.Create<Gray8>(1, 1);
        raster.Metadata.IccProfile = ColorProfile.Srgb.ToIcc();
        using MemoryStream saved = new();

        raster.Save(saved, PngFormat.Info);

        Assert.Equal(-1, saved.ToArray().AsSpan().IndexOf("iCCP"u8));
        Assert.NotEqual(-1, saved.ToArray().AsSpan().IndexOf("sRGB"u8));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DoesNotWriteBackLightLevelsThatWereRemoved(bool mastering)
    {
        PngBuilder builder = new(1, 1, PngColorType.Gray, 8);
        builder.ChunksBeforePalette.Add(mastering ? ("mDCV", new byte[24]) : ("cLLI", [0, 1, 0, 0, 0, 1, 0, 0]));
        using Raster raster = Raster.Load(builder.Build());
        Assert.NotNull(raster.Metadata.Hdr);
        raster.Metadata.Hdr = null;
        using MemoryStream saved = new();

        raster.Save(saved, PngFormat.Info);

        Assert.Null(Raster.ReadMetadata(saved.ToArray()).Hdr);
    }

    [Fact]
    public void RemovedXmpStaysRemovedWhenTheFileHadTwoRawProfiles()
    {
        byte[] file = TwoXmpProfiles();
        using Raster loaded = Raster.Load(file);
        Assert.False(loaded.Metadata.Xmp.IsEmpty);
        loaded.Metadata.Xmp = default;
        using MemoryStream saved = new();
        loaded.Save(saved, PngFormat.Info);
        Assert.True(Raster.ReadMetadata(saved.ToArray()).Xmp.IsEmpty);

        using MemoryStream edited = new();
        Raster.EditMetadata(new MemoryStream(file), edited, m => m.Xmp = default);
        Assert.True(Raster.ReadMetadata(edited.ToArray()).Xmp.IsEmpty);
    }

    [Fact]
    public void RemovingXmpAndChangingTextInPlaceLeavesNoPacket()
    {
        byte[] packet = new XmpData { Rights = "Ada" }.ToBytes().ToArray();
        byte[] chunk = [.. Encoding.ASCII.GetBytes("XML:com.adobe.xmp"), 0, 0, 0, 0, 0, .. packet];
        PngBuilder builder = new(1, 1, PngColorType.Gray, 8);
        builder.ChunksBeforeImageData.Add(("iTXt", chunk));
        builder.ChunksBeforeImageData.Add(("iTXt", chunk));

        using MemoryStream edited = new();
        Raster.EditMetadata(new MemoryStream(builder.Build()), edited, m =>
        {
            m.Xmp = default;
            m.Text.Add(new TextEntry("Title", "new"));
        });

        RasterMetadata back = Raster.ReadMetadata(edited.ToArray());
        Assert.True(back.Xmp.IsEmpty);
        Assert.Contains(back.Text, t => t.Key == "Title");
    }

    [Fact]
    public void ReducingKeepsColorPixelsUnderAnRgbProfileThatIsNotSrgb()
    {
        // More grays than a small palette holds, so the smallest form would be a gray PNG.
        using Raster<Rgb8> image = Raster.Create<Rgb8>(64, 1);
        for (int x = 0; x < image.Width; x++)
        {
            image.Row(0)[x] = new Rgb8((byte)(x * 3), (byte)(x * 3), (byte)(x * 3));
        }

        image.Metadata.IccProfile = ColorProfile.ProPhotoRgb.ToIcc();
        using MemoryStream saved = new();

        image.Save(saved, PngFormat.Info, new PngWriterOptions { Reduce = true });

        using Raster back = Raster.Load(saved.ToArray());
        Assert.Equal(image.Metadata.IccProfile.ToArray(), back.Metadata.IccProfile.ToArray());
    }

    [Fact]
    public void PrimariesOutsideTheVisibleColorsSurviveASave()
    {
        ColorPrimaries ap0 = new(new(0.7347, 0.2653), new(0, 1), new(0.0001, -0.077), new(0.32168, 0.33767));
        using Raster<Rgb16> image = Raster.Create<Rgb16>(4, 4, new Rgb16(40000, 10000, 10000));
        image.Metadata.ColorSpace = ColorSpaceHint.Linear;
        image.Metadata.Primaries = ap0;
        using MemoryStream saved = new();

        image.Save(saved, PngFormat.Info);

        using Raster<Rgb16> back = Raster.Load<Rgb16>(saved.ToArray());
        using Raster<RgbF32> expected = image.ConvertColor<RgbF32>(ColorProfile.LinearSrgb);
        using Raster<RgbF32> actual = back.ConvertColor<RgbF32>(ColorProfile.LinearSrgb);
        Assert.InRange(actual.GetPixel(0, 0).R, expected.GetPixel(0, 0).R - 0.01f, expected.GetPixel(0, 0).R + 0.01f);
        Assert.InRange(actual.GetPixel(0, 0).G, expected.GetPixel(0, 0).G - 0.01f, expected.GetPixel(0, 0).G + 0.01f);
    }

    private static byte[] TwoXmpProfiles()
    {
        string profile = RawProfiles.Encode("xmp", new XmpData { Rights = "Ada" }.ToBytes().Span);
        PngBuilder builder = new(1, 1, PngColorType.Gray, 8);
        builder.ChunksBeforeImageData.Add(("tEXt", PngBuilder.Latin1("Raw profile type xmp", profile)));
        builder.ChunksBeforeImageData.Add(("tEXt", PngBuilder.Latin1("Raw profile type xmp", profile)));
        return builder.Build();
    }

    // Two "Raw profile type" chunks for one EXIF block, as some tools leave them.
    private static byte[] TwoProfiles(string kind)
    {
        ExifData exif = new();
        exif.Set(ExifKey.Artist, "a");
        string profile = RawProfiles.Encode(kind, exif.ToBytes().Span);
        PngBuilder builder = new(1, 1, PngColorType.Gray, 8);
        builder.ChunksBeforeImageData.Add(("tEXt", PngBuilder.Latin1("Raw profile type " + kind, profile)));
        builder.ChunksBeforeImageData.Add(("tEXt", PngBuilder.Latin1("Raw profile type " + kind, profile)));
        return builder.Build();
    }

    private static void Chunk(Stream file, string type, byte[] data)
    {
        byte[] head = new byte[8];
        BinaryPrimitives.WriteInt32BigEndian(head, data.Length);
        Encoding.ASCII.GetBytes(type, head.AsSpan(4));
        file.Write(head);
        file.Write(data);
        uint crc = Egami.Formats.Crc32.Compute([.. head[4..], .. data]);
        byte[] tail = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(tail, crc);
        file.Write(tail);
    }

    // The signature, IHDR and the start of the image data, which is all a probe reads.
    private static byte[] Header(int width, int height)
    {
        byte[] ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), height);
        ihdr[8] = 16;
        ihdr[9] = 6;
        using MemoryStream file = new();
        file.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        Chunk(file, "IHDR", ihdr);
        Chunk(file, "IDAT", [0x78, 0x9C]);
        return file.ToArray();
    }
}

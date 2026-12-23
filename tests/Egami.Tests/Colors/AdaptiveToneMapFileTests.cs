using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;

using Egami.Colors;
using Egami.Formats;
using Egami.Formats.Avif;
using Egami.Formats.Jpeg;
using Egami.Formats.Jxl;
using Egami.Formats.Png;
using Egami.Formats.Tiff;
using Egami.Formats.Webp;
using Egami.Pixels;

namespace Egami.Tests.Colors;

/// <summary>
/// ST 2094-50 curves in image files: the HAGC tag of the ICC.1 amendment, and PNG's haTM, hRWL and signed cHRM chunks. Offsets
/// and fields are worked out from those texts.
/// </summary>
public class AdaptiveToneMapFileTests
{
    private const string OneAlternate = "0040" + "4E20" + "10" + "0000" + "00" + "08" + "03E8" + "0FA0" + "0000" + "4E20" + "4650" + "2328";

    private static readonly AdaptiveToneMap Curve = Parse(OneAlternate);

    public static TheoryData<string> Formats => ["JPEG", "PNG", "TIFF", "WEBP", "AVIF", "JXL", "JXL lossy"];

    private static AdaptiveToneMap Parse(string hex)
    {
        Assert.True(AdaptiveToneMap.TryParse(Convert.FromHexString(hex), out AdaptiveToneMap? toneMap));
        return toneMap;
    }

    private static Raster<Rgb8> Picture()
    {
        Raster<Rgb8> raster = Raster.Create<Rgb8>(32, 24);
        for (int y = 0; y < raster.Height; y++)
        {
            Span<Rgb8> row = raster.Row(y);
            for (int x = 0; x < row.Length; x++)
            {
                row[x] = new Rgb8((byte)(x * 7), (byte)(y * 9), 128);
            }
        }

        return raster;
    }

    private static byte[] Save(Raster raster, string format)
    {
        MemoryStream stream = new();
        switch (format)
        {
            case "JPEG":
                raster.Save(stream, "jpg", new JpegWriterOptions());
                break;
            case "PNG":
                raster.Save(stream, "png", new PngWriterOptions());
                break;
            case "TIFF":
                raster.Save(stream, "tif", new TiffWriterOptions());
                break;
            case "WEBP":
                raster.Save(stream, "webp", new WebpWriterOptions());
                break;
            case "AVIF":
                raster.Save(stream, "avif", new AvifWriterOptions());
                break;
            case "JXL":
                raster.Save(stream, "jxl", new JxlWriterOptions { Lossless = true });
                break;
            default:
                raster.Save(stream, "jxl", new JxlWriterOptions { Lossless = false });
                break;
        }

        return stream.ToArray();
    }

    private static Raster Load(byte[] file) => Raster.Load(new MemoryStream(file));

    private static Raster<Rgb8> Tagged()
    {
        Raster<Rgb8> raster = Picture();
        raster.Metadata.Hdr = new HdrMetadata { AdaptiveToneMap = Curve };
        return raster;
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public void SavesReadsAndRemovesACurve(string format)
    {
        using Raster<Rgb8> raster = Tagged();
        using Raster back = Load(Save(raster, format));
        Assert.Equal(Curve, back.Metadata.Hdr?.AdaptiveToneMap);
        Assert.Equal(Curve, IccToneMap.Read(back.Metadata.IccProfile.Span));

        // Saved again as it was read, the profile is the same.
        using Raster again = Load(Save(back, format));
        Assert.Equal(back.Metadata.IccProfile.ToArray(), again.Metadata.IccProfile.ToArray());

        back.Metadata.Hdr = back.Metadata.Hdr! with { AdaptiveToneMap = null };
        using Raster removed = Load(Save(back, format));
        Assert.Null(removed.Metadata.Hdr?.AdaptiveToneMap);
        Assert.Null(IccToneMap.Read(removed.Metadata.IccProfile.Span));
    }

    [Fact]
    public void GrayPicturesGetNoProfileForACurve()
    {
        using Raster<Gray8> raster = Raster.Create<Gray8>(8, 8);
        byte[] plain = Save(raster, "PNG");
        raster.Metadata.Hdr = new HdrMetadata { AdaptiveToneMap = Curve };
        Assert.Equal(plain, Save(raster, "PNG"));
    }

    [Fact]
    public void WritesTheTagAsTheAmendmentLaysItOut()
    {
        byte[] plain = ColorProfile.DisplayP3.ToIcc().ToArray();
        byte[] tagged = IccToneMap.With(plain, Curve).ToArray();
        Assert.Equal(tagged.Length, BinaryPrimitives.ReadInt32BigEndian(tagged));
        Assert.Equal(0, tagged.Length % 4);
        Assert.Equal(3, tagged[47] & 3);
        int count = BinaryPrimitives.ReadInt32BigEndian(tagged.AsSpan(128));
        Assert.Equal(BinaryPrimitives.ReadInt32BigEndian(plain.AsSpan(128)) + 1, count);
        ReadOnlySpan<byte> entry = tagged.AsSpan(132 + ((count - 1) * 12), 12);
        Assert.True(entry[..4].SequenceEqual("HAGC"u8));
        int offset = BinaryPrimitives.ReadInt32BigEndian(entry[4..]), size = BinaryPrimitives.ReadInt32BigEndian(entry[8..]);
        byte[] metadata = Curve.ToBytes().ToArray();
        Assert.Equal((12 + metadata.Length + 3) & ~3, size);
        ReadOnlySpan<byte> tag = tagged.AsSpan(offset, size);
        Assert.True(tag[..8].SequenceEqual("hagc\0\0\0\0"u8));
        Assert.Equal(metadata.Length, BinaryPrimitives.ReadInt32BigEndian(tag[8..]));
        Assert.True(tag.Slice(12, metadata.Length).SequenceEqual(metadata));

        // Taking it out again gives a profile that says the same colors.
        byte[] stripped = IccToneMap.With(tagged, null).ToArray();
        Assert.Null(IccToneMap.Read(stripped));
        Assert.True(ColorProfile.FromIcc(stripped).IsEquivalentTo(ColorProfile.DisplayP3));
    }

    [Fact]
    public void ComputesTheProfileIdAgain()
    {
        byte[] profile = ColorProfile.DisplayP3.ToIcc().ToArray();
        profile[84] = 1; // any ID
        byte[] tagged = IccToneMap.With(profile, Curve).ToArray();
        byte[] copy = [.. tagged];
        copy.AsSpan(44, 4).Clear();
        copy.AsSpan(64, 4).Clear();
        copy.AsSpan(84, 16).Clear();
#pragma warning disable CA5351 // ICC.1 names MD5 for the profile ID.
        Assert.Equal(MD5.HashData(copy), tagged.AsSpan(84, 16).ToArray());
#pragma warning restore CA5351
    }

    [Theory]
    [InlineData(16, "GRAY")] // data space
    [InlineData(12, "prtr")] // class
    public void OnlyRgbInputDisplayAndSpaceProfilesHoldIt(int at, string value)
    {
        byte[] tagged = IccToneMap.With(ColorProfile.DisplayP3.ToIcc(), Curve).ToArray();
        System.Text.Encoding.ASCII.GetBytes(value, tagged.AsSpan(at));
        Assert.Null(IccToneMap.Read(tagged));
        Assert.Equal(tagged, IccToneMap.With(tagged, null).ToArray());
    }

    [Theory]
    [InlineData(0, 0xFF)] // the tag type
    [InlineData(8, 0x7F)] // a size past the tag
    [InlineData(12, 0x1C)] // minimum_application_version 7
    public void IgnoresABrokenOrNewerCurve(int at, byte value)
    {
        byte[] tagged = IccToneMap.With(ColorProfile.DisplayP3.ToIcc(), Curve).ToArray();
        int count = BinaryPrimitives.ReadInt32BigEndian(tagged.AsSpan(128));
        int offset = BinaryPrimitives.ReadInt32BigEndian(tagged.AsSpan(132 + ((count - 1) * 12) + 4));
        tagged[offset + at] = value;
        Assert.Null(IccToneMap.Read(tagged));

        using Raster<Rgb8> raster = Picture();
        raster.Metadata.IccProfile = tagged;
        using Raster back = Load(Save(raster, "PNG"));
        Assert.Null(back.Metadata.Hdr);
        Assert.Equal(tagged, back.Metadata.IccProfile.ToArray()); // kept as it was
    }

    [Fact]
    public void DamagedProfilesAreLeftAlone()
    {
        byte[] tagged = IccToneMap.With(ColorProfile.DisplayP3.ToIcc(), Curve).ToArray();
        for (int length = 0; length < tagged.Length; length++)
        {
            ReadOnlyMemory<byte> cut = tagged.AsMemory(0, length);
            IccToneMap.Read(cut.Span);
            IccToneMap.With(cut, null);
            IccToneMap.With(cut, Curve);
        }

        byte[] many = [.. tagged];
        many.AsSpan(128, 4).Fill(0xFF);
        Assert.Null(IccToneMap.Read(many));
        Assert.Equal(many, IccToneMap.With(many, Curve).ToArray());
    }

    [Fact]
    public void OverlappingTagsAreNotWrittenOutOneByOne()
    {
        // 1000 tags, each a different slice of nearly the whole profile.
        byte[] profile = new byte[132 + (1000 * 12) + 4000];
        BinaryPrimitives.WriteInt32BigEndian(profile, profile.Length);
        "mntr"u8.CopyTo(profile.AsSpan(12));
        "RGB "u8.CopyTo(profile.AsSpan(16));
        "acsp"u8.CopyTo(profile.AsSpan(36));
        BinaryPrimitives.WriteInt32BigEndian(profile.AsSpan(128), 1000);
        for (int i = 0; i < 1000; i++)
        {
            Span<byte> entry = profile.AsSpan(132 + (i * 12), 12);
            "text"u8.CopyTo(entry);
            BinaryPrimitives.WriteInt32BigEndian(entry[4..], i);
            BinaryPrimitives.WriteInt32BigEndian(entry[8..], profile.Length - 1000);
        }

        Assert.Equal(profile, IccToneMap.With(profile, Curve).ToArray());
    }

    [Fact]
    public void CropAndResizeKeepTheCurve()
    {
        using Raster<Rgb8> raster = Tagged();
        using Raster<Rgb8> small = raster.Derive(x => x.Crop(new Rect(0, 0, 16, 16)).Resize(8, 8), TestContext.Current.CancellationToken);
        Assert.Equal(Curve, small.Metadata.Hdr?.AdaptiveToneMap);
    }

    [Fact]
    public void AConversionKeepsTheCurveExceptFromHdrToSdr()
    {
        using Raster<Rgb8> raster = Tagged();
        using Raster<Rgb8> p3 = raster.Derive(x => x.ConvertColor(ColorProfile.DisplayP3), TestContext.Current.CancellationToken);
        Assert.Equal(Curve, p3.Metadata.Hdr?.AdaptiveToneMap);
        using Raster back = Load(Save(p3, "PNG"));
        Assert.Equal(Curve, back.Metadata.Hdr?.AdaptiveToneMap);
        Assert.True(back.Metadata.GetColorProfile().IsEquivalentTo(ColorProfile.DisplayP3));

        using Raster<Rgb8> pq = Tagged();
        pq.Metadata.CodePoints = new ColorCodePoints(9, 16, 0, true);
        using Raster<Rgb8> sdr = pq.Derive(x => x.ConvertColor(ColorProfile.Srgb), TestContext.Current.CancellationToken);
        Assert.Null(sdr.Metadata.Hdr);
    }

    [Theory]
    [InlineData("PNG")]
    [InlineData("JPEG")]
    [InlineData("WEBP")]
    [InlineData("TIFF")]
    public void TheMetadataEditorAddsAndRemovesIt(string format)
    {
        using Raster<Rgb8> raster = Picture();
        raster.Metadata.IccProfile = ColorProfile.DisplayP3.ToIcc();
        byte[] plain = Save(raster, format);

        byte[] tagged = Edit(plain, metadata => metadata.Hdr = new HdrMetadata { AdaptiveToneMap = Curve });
        using (Raster back = Load(tagged))
        {
            Assert.Equal(Curve, back.Metadata.Hdr?.AdaptiveToneMap);
        }

        byte[] removed = Edit(tagged, metadata => metadata.Hdr = null);
        using Raster last = Load(removed);
        Assert.Null(last.Metadata.Hdr?.AdaptiveToneMap);

        static byte[] Edit(byte[] file, Action<Egami.Metadata.RasterMetadata> change)
        {
            MemoryStream edited = new();
            Raster.EditMetadata(new MemoryStream(file), edited, change);
            return edited.ToArray();
        }
    }

    [Fact]
    public void ReadsPngChunks()
    {
        using Raster<Rgb8> raster = Picture();
        byte[] plain = Save(raster, "PNG");
        byte[] level = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(level, 2_030_000); // 203 cd/m²
        byte[] chromaticities = new byte[32];
        int[] values = [31270, 32900, 70800, 29200, 17000, 79700, 13100, -4600];
        for (int i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteInt32BigEndian(chromaticities.AsSpan(i * 4), values[i]);
        }

        byte[] file = Insert(plain, ("haTM", Curve.ToBytes().ToArray()), ("hRWL", level), ("cHRM", chromaticities));
        using Raster back = Load(file);
        Assert.Equal(Curve, back.Metadata.Hdr?.AdaptiveToneMap);
        Assert.Equal(203, back.Metadata.Hdr?.ReferenceWhiteLevel);
        Assert.Equal(-0.046, back.Metadata.Primaries?.Blue.Y ?? 0, 6);
        Assert.Empty(back.Metadata.Warnings);

        // Neither of the new chunks is written: the curve goes to the ICC profile. The file's own cHRM is kept as it was.
        byte[] saved = Save(back, "PNG");
        Assert.Equal(-1, saved.AsSpan().IndexOf("haTM"u8));
        Assert.Equal(-1, saved.AsSpan().IndexOf("hRWL"u8));
        Assert.NotEqual(-1, saved.AsSpan().IndexOf(chromaticities));
        using Raster again = Load(saved);
        Assert.Equal(Curve, again.Metadata.Hdr?.AdaptiveToneMap);
    }

    [Fact]
    public void IgnoresABrokenHaTm()
    {
        using Raster<Rgb8> raster = Picture();
        using Raster back = Load(Insert(Save(raster, "PNG"), ("haTM", [0x1C, 0x00])));
        Assert.Null(back.Metadata.Hdr);
    }

    // Puts chunks right after IHDR.
    private static byte[] Insert(byte[] png, params (string Type, byte[] Data)[] chunks)
    {
        MemoryStream stream = new();
        stream.Write(png.AsSpan(0, 33));
        Span<byte> four = stackalloc byte[4];
        foreach ((string type, byte[] data) in chunks)
        {
            byte[] body = [.. System.Text.Encoding.ASCII.GetBytes(type), .. data];
            BinaryPrimitives.WriteInt32BigEndian(four, data.Length);
            stream.Write(four);
            stream.Write(body);
            BinaryPrimitives.WriteUInt32BigEndian(four, Crc32(body));
            stream.Write(four);
        }

        stream.Write(png.AsSpan(33));
        return stream.ToArray();
    }

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint crc = uint.MaxValue;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++)
            {
                crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
            }
        }

        return ~crc;
    }
}

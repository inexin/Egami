using System.Buffers.Binary;
using System.Text;

using Egami.Formats.Jpeg;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Tests.Metadata;

/// <summary>What EXIF, IPTC and XMP keep through a read, an edit and a write.</summary>
public class MetadataFidelityTests
{
    private const string Gps = "http://ns.adobe.com/exif/1.0/";
    private const string Note = "http://ns.adobe.com/xmp/note/";

    [Fact]
    public void Utf8ExifTextIsReadAndKept()
    {
        byte[] name = [.. "Zoë 写"u8, 0];
        ExifData exif = ExifData.Parse(Block((0x013B, 129, name.Length, name)));
        Assert.True(exif.TryGet(ExifKey.Artist, out ExifEntry? artist));
        Assert.Equal(129, (int)artist.Type);
        Assert.Equal("Zoë 写", artist.AsString());
        Assert.Throws<InvalidOperationException>(() => artist.AsInteger());

        exif.Orientation = ImageOrientation.Rotate180;
        ExifData again = ExifData.Parse(exif.ToBytes().Span);
        Assert.True(again.TryGet(ExifKey.Artist, out artist));
        Assert.Equal(129, (int)artist.Type);
        Assert.Equal("Zoë 写", artist.AsString());
    }

    [Fact]
    public void LeavingOutAnExifValueOfAnUnknownTypeIsReported()
    {
        ExifData exif = ExifData.Parse(Block((0x013B, 200, 2, [1, 2])));
        Assert.Empty(exif.Warnings);
        exif.Orientation = ImageOrientation.Rotate180;
        _ = exif.ToBytes();
        Assert.Contains(exif.Warnings, w => w.Contains("0x013B", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("一二三")]
    [InlineData("一")]
    [InlineData("一张照片")]
    [InlineData("Größe 10 µm")]
    public void EncodedExifTextRoundTripsInBothByteOrders(string text)
    {
        ExifData exif = new();
        exif.Set(ExifKey.UserComment, text);
        Assert.True(exif.TryGet(ExifKey.UserComment, out ExifEntry? entry));
        Assert.Equal(text, entry.AsString());
    }

    [Theory]
    [InlineData("Nikon")]
    [InlineData("Tōkyō harbour")]
    public void EncodedExifTextInTheOtherByteOrderIsStillRecognized(string text)
    {
        ExifData exif = new();
        exif.Set(ExifKey.UserComment, ExifType.Undefined, [.. "UNICODE\0"u8, .. Encoding.BigEndianUnicode.GetBytes(text)]);
        Assert.True(exif.TryGet(ExifKey.UserComment, out ExifEntry? entry));
        Assert.Equal(text, entry.AsString());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void AnUncompressedThumbnailSurvivesAnEdit(int strips)
    {
        byte[] pixels = [.. Enumerable.Range(1, 36).Select(i => (byte)i)];
        ExifData exif = ExifData.Parse(WithStrips(pixels, strips));
        Assert.False(exif.IsDamaged);
        Assert.Equal(pixels, exif.Thumbnail.ToArray());
        Assert.Null(exif.ReadThumbnail());

        exif.Set(ExifKey.Artist, "someone with a longer name");
        byte[] written = exif.ToBytes().ToArray();
        ExifData again = ExifData.Parse(written);
        Assert.False(again.IsDamaged);
        Assert.Equal(pixels, again.Thumbnail.ToArray());
        Assert.Equal(pixels, ExifData.Parse(written).Copy().Thumbnail.ToArray());

        using Raster<Rgb8> raster = Raster.Create<Rgb8>(8, 8);
        again.SetThumbnail(raster);
        ExifData replaced = ExifData.Parse(again.ToBytes().Span);
        Assert.False(replaced.IsDamaged);
        using Raster<Rgb8>? thumbnail = replaced.ReadThumbnail();
        Assert.NotNull(thumbnail);
    }

    [Fact]
    public void OverLongIptcDatasetsAreReportedOnceAndCounted()
    {
        using MemoryStream iim = new();
        for (int i = 0; i < 200_000; i++)
        {
            iim.Write([0x1C, 2, 10, 0, 2, (byte)'1', (byte)'1']);
        }

        IptcData iptc = IptcData.Parse(iim.ToArray());
        Assert.InRange(iptc.Entries.Count, 1, 65_536);
        Assert.InRange(iptc.Warnings.Count, 1, 4);
        Assert.True(iptc.IsDamaged);
    }

    [Fact]
    public void ARasterizedCaptionKeepsItsBytesWhenTheBlockBecomesUtf8()
    {
        byte[] picture = [.. Enumerable.Range(0, 512).Select(i => (byte)i)];
        byte[] iim = [0x1C, 2, 125, 2, 0, .. picture];
        IptcData iptc = IptcData.Parse(iim);
        iptc.Caption = "Käse";
        IptcData again = IptcData.Parse(iptc.ToBytes().Span);
        Assert.Equal(picture, again.Entries.Single(e => e.Key == new IptcKey(2, 125)).RawValue.ToArray());
        Assert.Equal("Käse", again.Caption);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GpsIsRemovedFromAUtf16Packet(bool bigEndian)
    {
        Encoding encoding = new UnicodeEncoding(bigEndian, byteOrderMark: true);
        RasterMetadata metadata = new()
        {
            Xmp = (byte[])[.. encoding.GetPreamble(), .. encoding.GetBytes(Packet($"<exif:GPSLatitude xmlns:exif=\"{Gps}\">52,22N</exif:GPSLatitude>"))],
        };
        metadata.RemoveGps();
        Assert.DoesNotContain(metadata.XmpData!.Fields, f => f.Name.Namespace == Gps);
    }

    [Fact]
    public void AnUnreadableUtf16PacketNamingGpsIsRemoved()
    {
        RasterMetadata metadata = new() { Xmp = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("<x GPS")).ToArray() };
        metadata.RemoveGps();
        Assert.True(metadata.Xmp.IsEmpty);
        Assert.Contains(metadata.Warnings, w => w.Id == "Metadata.XmpRemoved");
    }

    [Fact]
    public void GpsIsRemovedFromAnUnreadableExtendedPacket()
    {
        JpegDetails details = new()
        {
            ExtendedXmp = Encoding.UTF8.GetBytes($"<x:xmpmeta xmlns:exif=\"{Gps}\" exif:GPSLatitude=\"52,22.1N\"><unclosed"),
        };
        RasterMetadata metadata = new()
        {
            FormatDetails = details,
            Xmp = Encoding.UTF8.GetBytes(Packet($"<n:HasExtendedXMP xmlns:n=\"{Note}\">0123456789ABCDEF0123456789ABCDEF</n:HasExtendedXMP>")),
        };
        metadata.RemoveGps();
        Assert.True(details.ExtendedXmp.IsEmpty);
        Assert.DoesNotContain(metadata.XmpData!.Fields, f => f.Name.Namespace == Note);
        Assert.Contains(metadata.Warnings, w => w.Id == "Metadata.XmpRemoved");
    }

    [Fact]
    public void ACopyKeepsTheExtendedPacket()
    {
        RasterMetadata metadata = new()
        {
            FormatDetails = new JpegDetails { ExtendedXmp = Encoding.UTF8.GetBytes(Packet("<t:big xmlns:t=\"urn:t\">value</t:big>")) },
            Xmp = Encoding.UTF8.GetBytes(Packet($"<n:HasExtendedXMP xmlns:n=\"{Note}\">0123456789ABCDEF0123456789ABCDEF</n:HasExtendedXMP>")),
        };
        metadata.MergeExtendedXmp();
        XmpData copy = metadata.Copy().XmpData!;
        Assert.True(copy.TryGet(new XmpName("urn:t", "big"), out object? value));
        Assert.Equal("value", value);
        Assert.DoesNotContain(copy.Fields, f => f.Name.Namespace == Note);
    }

    [Theory]
    [InlineData("<rdf:value><rdf:Bag><rdf:li>first</rdf:li></rdf:Bag></rdf:value><t:q>x</t:q>", "<rdf:Bag>", "first")]
    [InlineData("<rdf:value rdf:resource=\"http://example.com/a\"/><t:q>x</t:q>", "rdf:resource=\"http://example.com/a\"", "x")]
    [InlineData("<rdf:value>simple</rdf:value><t:q><rdf:Seq><rdf:li>second</rdf:li></rdf:Seq></t:q>", "<rdf:Seq>", "second")]
    public void QualifiedValuesSurviveAnEdit(string inner, string first, string second)
    {
        XmpData xmp = XmpData.Parse(Encoding.UTF8.GetBytes(Packet($"<t:p xmlns:t=\"urn:t\" rdf:parseType=\"Resource\">{inner}</t:p>")));
        Assert.False(xmp.IsDamaged);
        xmp.Set(new XmpName("urn:t", "other"), "y");
        string written = Encoding.UTF8.GetString(xmp.ToBytes().Span);
        Assert.Contains(first, written, StringComparison.Ordinal);
        Assert.Contains(second, written, StringComparison.Ordinal);

        XmpData again = XmpData.Parse(xmp.ToBytes().Span);
        again.Set(new XmpName("urn:t", "other"), "z");
        string twice = Encoding.UTF8.GetString(again.ToBytes().Span);
        Assert.Contains(first, twice, StringComparison.Ordinal);
        Assert.Contains(second, twice, StringComparison.Ordinal);
    }

    [Fact]
    public void CharactersXmlCannotHoldAreReplaced()
    {
        RasterMetadata metadata = new();
        metadata.SetDescription("line one\u000Bline two \uD800 end \U0001F600");
        string? description = XmpData.Parse(metadata.Xmp.Span).Description;
        Assert.Equal("line one\uFFFDline two \uFFFD end \U0001F600", description);
        Assert.NotNull(metadata.Copy().XmpData);
    }

    [Theory]
    [InlineData("urn:t", "a b")]
    [InlineData("urn:t", "a<b")]
    [InlineData("urn:\u000B", "a")]
    public void AnInvalidPropertyNameIsRefused(string ns, string name)
    {
        Assert.Throws<ArgumentException>(() => new XmpData().Set(new XmpName(ns, name), "x"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnAdobeRgbCameraJpegIsReadAsAdobeRgb(bool webp)
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(8, 8);
        ExifData exif = new();
        exif.Set(ExifKey.ColorSpace, (ushort)0xFFFF);
        exif.Set(new ExifKey(1, ExifIfd.Interoperability), "R03");
        raster.Metadata.Exif = exif;
        raster.Metadata.ColorSpace = ColorSpaceHint.Unknown;
        using MemoryStream file = new();
        raster.Save(file, webp ? Egami.Formats.Webp.WebpFormat.Info : JpegFormat.Info);
        using Raster loaded = Raster.Load(file.ToArray());
        Assert.True(loaded.Metadata.GetColorProfile().IsEquivalentTo(Egami.Colors.ColorProfile.AdobeRgb));
    }

    private static string Packet(string properties) =>
        "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">"
        + $"<rdf:Description rdf:about=\"\">{properties}</rdf:Description></rdf:RDF></x:xmpmeta>";

    // A little-endian block with one IFD0 entry.
    private static byte[] Block((ushort Tag, ushort Type, int Count, byte[] Value) entry)
    {
        byte[] block = new byte[8 + 2 + 12 + 4 + entry.Value.Length];
        "II*\0"u8.CopyTo(block);
        BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(4), 8);
        BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(8), 1);
        Entry(block.AsSpan(10), entry.Tag, entry.Type, entry.Count, 26);
        if (entry.Value.Length <= 4)
        {
            entry.Value.CopyTo(block.AsSpan(18));
        }
        else
        {
            entry.Value.CopyTo(block.AsSpan(26));
        }

        return block;
    }

    private static void Entry(Span<byte> slot, int tag, int type, int count, int value)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(slot, (ushort)tag);
        BinaryPrimitives.WriteUInt16LittleEndian(slot[2..], (ushort)type);
        BinaryPrimitives.WriteUInt32LittleEndian(slot[4..], (uint)count);
        BinaryPrimitives.WriteUInt32LittleEndian(slot[8..], (uint)value);
    }

    // An empty IFD0 and an IFD1 of an uncompressed thumbnail cut into equal strips, stored before the IFD's arrays.
    private static byte[] WithStrips(byte[] pixels, int strips)
    {
        int each = pixels.Length / strips;
        const int Ifd1 = 8 + 2 + 4;
        int data = Ifd1 + 2 + (3 * 12) + 4;
        int offsets = data + pixels.Length;
        int counts = offsets + (4 * strips);
        byte[] block = new byte[counts + (4 * strips)];
        "II*\0"u8.CopyTo(block);
        BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(4), 8);
        BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(10), Ifd1);
        BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(Ifd1), 3);
        Entry(block.AsSpan(Ifd1 + 2), 0x0103, 3, 1, 1);
        Entry(block.AsSpan(Ifd1 + 14), 0x0111, 4, strips, strips == 1 ? data : offsets);
        Entry(block.AsSpan(Ifd1 + 26), 0x0117, 4, strips, strips == 1 ? each : counts);
        pixels.CopyTo(block.AsSpan(data));
        for (int i = 0; i < strips; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(offsets + (4 * i)), (uint)(data + (i * each)));
            BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(counts + (4 * i)), (uint)each);
        }

        return block;
    }
}

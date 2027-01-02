using Egami.Metadata;

namespace Egami.Tests.Metadata;

/// <summary>EXIF, IPTC and XMP values at the edges of what their specifications allow.</summary>
public class MetadataValueTests
{
    private static ExifData Gps(ExifFraction altitude, byte? reference)
    {
        ExifData exif = new();
        exif.Set(ExifKey.GpsLatitude, new ExifFraction(1, 1), new ExifFraction(0, 1), new ExifFraction(0, 1));
        exif.Set(ExifKey.GpsLongitude, new ExifFraction(2, 1), new ExifFraction(0, 1), new ExifFraction(0, 1));
        exif.Set(ExifKey.GpsAltitude, altitude);
        if (reference is byte value)
        {
            exif.Set(ExifKey.GpsAltitudeRef, ExifType.Byte, [value]);
        }

        return ExifData.Parse(exif.ToBytes().Span);
    }

    [Fact]
    public void AnAltitudeOfZeroOverZeroIsNone()
    {
        Assert.Null(Gps(new ExifFraction(0, 0), null).Location!.Value.Altitude);
    }

    [Theory]
    [InlineData(0, 100)]
    [InlineData(1, -100)]
    [InlineData(2, 100)]
    [InlineData(3, -100)]
    public void TheAltitudeReferenceSaysTheSign(byte reference, double expected)
    {
        Assert.Equal(expected, Gps(new ExifFraction(100, 1), reference).Location!.Value.Altitude);
    }

    [Fact]
    public void ANewThumbnailDoesNotKeepTheTagsOfTheOldOne()
    {
        ExifData exif = new();
        exif.Set(new ExifKey(0x0103, ExifIfd.Thumbnail), (ushort)1);
        exif.Set(new ExifKey(0x0100, ExifIfd.Thumbnail), 4u);
        exif.Set(new ExifKey(0x0101, ExifIfd.Thumbnail), 4u);
        using Raster<Egami.Pixels.Rgb8> raster = Raster.Create<Egami.Pixels.Rgb8>(8, 8);

        exif.SetThumbnail(raster);

        ExifData back = ExifData.Parse(exif.ToBytes().Span);
        Assert.True(back.TryGet(new ExifKey(0x0103, ExifIfd.Thumbnail), out ExifEntry? compression));
        Assert.Equal(6, compression.AsInteger());
        Assert.False(back.TryGet(new ExifKey(0x0100, ExifIfd.Thumbnail), out _));
        Assert.False(back.TryGet(new ExifKey(0x0101, ExifIfd.Thumbnail), out _));
    }

    [Theory]
    [InlineData("Hello world", "Hello world")]
    [InlineData("ASCII___Hello", "Hello")]
    [InlineData("________Hello", "Hello")]
    [InlineData("Ascii___Hello", "Hello")]
    [InlineData("ascii___Hello", "Hello")]
    [InlineData("ASCII   Hello", "Hello")]
    [InlineData("ASCII_  Hello", "Hello")]
    [InlineData("Jis_____Hello", "Hello")]
    [InlineData("ASCII art, mostly", "ASCII art, mostly")]
    [InlineData("Unicodes are fine", "Unicodes are fine")]
    public void AUserCommentWithoutACharacterCodeIsReadWhole(string stored, string expected)
    {
        ExifData exif = new();
        exif.Set(ExifKey.UserComment, ExifType.Undefined, System.Text.Encoding.ASCII.GetBytes(stored.Replace('_', '\0')));
        Assert.True(exif.TryGet(ExifKey.UserComment, out ExifEntry? entry));
        Assert.Equal(expected, entry.AsString());
    }

    [Theory]
    [InlineData("Unicode_")]
    [InlineData("unicode_")]
    [InlineData("UNICODE ")]
    public void AUnicodeCommentWithALooselyWrittenCodeIsRead(string code)
    {
        ExifData exif = new();
        byte[] value = [.. System.Text.Encoding.ASCII.GetBytes(code.Replace('_', '\0')), .. System.Text.Encoding.Unicode.GetBytes("Hello")];
        exif.Set(ExifKey.UserComment, ExifType.Undefined, value);
        Assert.True(exif.TryGet(ExifKey.UserComment, out ExifEntry? entry));
        Assert.Equal("Hello", entry.AsString());
    }

    [Theory]
    [InlineData(4026)]
    [InlineData(4087)]
    [InlineData(4390)]
    [InlineData(4547)]
    [InlineData(4647)]
    [InlineData(4880)]
    public void ProjectedCodesAmongTheGeographicOnesAreProjected(int epsg)
    {
        Assert.Equal(GeoCrs.Projected(epsg), GeoCrs.FromEpsg(epsg));
    }

    [Theory]
    [InlineData(4167)]
    [InlineData(4258)]
    [InlineData(4326)]
    [InlineData(4674)]
    public void TheOtherCodesFrom4001To4999StayGeographic(int epsg)
    {
        Assert.Equal(GeoCrs.Geographic(epsg), GeoCrs.FromEpsg(epsg));
    }

    [Fact]
    public void TheRangeHoldsTheProjectedCodesTheRegistryLists()
    {
        Assert.Equal(243, Enumerable.Range(4001, 999).Count(code => GeoCrs.FromEpsg(code).ModelType == GeoModelType.Projected));
    }

    [Theory]
    [InlineData(5)]
    [InlineData(50)]
    public void TheEnvelopesDestinationAndProductIdRepeat(int dataset)
    {
        IptcKey key = new(1, (byte)dataset);
        IptcData iptc = new();
        iptc.Add(key, "one");
        iptc.Add(key, "two");
        Assert.True(key.IsRepeatable);
    }

    private const string Packet = """
        <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
        <rdf:Description rdf:about="" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:exif="http://ns.adobe.com/exif/1.0/">
        BODY
        </rdf:Description></rdf:RDF></x:xmpmeta>
        """;

    private static RasterMetadata WithPacket(string body) =>
        new() { Xmp = System.Text.Encoding.UTF8.GetBytes(Packet.Replace("BODY", body, StringComparison.Ordinal)) };

    [Theory]
    [InlineData("""<dc:subject><rdf:Bag><rdf:li rdf:parseType="Resource"><rdf:value>Berlin</rdf:value><exif:GPSLatitude>52,31N</exif:GPSLatitude></rdf:li></rdf:Bag></dc:subject>""")]
    [InlineData("""<dc:source rdf:parseType="Resource"><rdf:value>Berlin</rdf:value><exif:GPSLatitude>52,31N</exif:GPSLatitude></dc:source>""")]
    [InlineData("""<dc:source rdf:parseType="Resource"><rdf:value>Berlin</rdf:value><dc:type rdf:parseType="Resource"><exif:GPSLatitude>52,31N</exif:GPSLatitude></dc:type></dc:source>""")]
    public void RemoveGpsRemovesPositionsGivenAsQualifiers(string body)
    {
        RasterMetadata metadata = WithPacket(body);
        RasterMetadata copy = metadata.Copy();
        Assert.NotNull(copy.XmpData);
        RasterMetadata shared = new() { Xmp = metadata.Xmp };
        Assert.NotNull(shared.XmpData);

        metadata.RemoveGps();

        string written = System.Text.Encoding.UTF8.GetString(metadata.Xmp.Span);
        Assert.DoesNotContain("GPSLatitude", written, StringComparison.Ordinal);
        Assert.Contains("Berlin", written, StringComparison.Ordinal);
    }

    [Fact]
    public void XmpOverTheDefaultLimitParsesOnceLoaded()
    {
        // A raster holds a packet only as far as its load's limits allowed, so reading it applies none.
        string large = new('a', (int)SafetyLimits.Default.MaxMetadataBytes);
        RasterMetadata metadata = WithPacket($"<dc:source>{large}</dc:source>");
        Assert.NotNull(metadata.XmpData);
        Assert.Empty(metadata.Warnings);
    }

    [Theory]
    [InlineData(XmpNamespaces.Xml)]
    [InlineData("http://www.w3.org/2000/xmlns/")]
    public void XmlsOwnNamespacesHoldNoProperties(string ns)
    {
        XmpData xmp = new();
        Assert.Throws<ArgumentException>(() => xmp.Set(new XmpName(ns, "lang"), "en"));
    }

    [Theory]
    [InlineData("<xml:lang>en</xml:lang>")]
    [InlineData("<xml:foo>bar</xml:foo>")]
    public void APacketWithAnElementInTheXmlNamespaceCanBeRewritten(string element)
    {
        RasterMetadata metadata = WithPacket(element + "<dc:source>here</dc:source>");
        metadata.XmpData!.Set(new XmpName(XmpNamespaces.DublinCore, "source"), "there");
        Assert.Contains("there", System.Text.Encoding.UTF8.GetString(metadata.Xmp.Span), StringComparison.Ordinal);
    }

    [Fact]
    public void ALanguageElementBesideAValueIsStillItsLanguage()
    {
        RasterMetadata metadata = WithPacket("""<dc:source rdf:parseType="Resource"><rdf:value>Hallo</rdf:value><xml:lang>de</xml:lang></dc:source><dc:type>x</dc:type>""");
        metadata.XmpData!.Set(new XmpName(XmpNamespaces.DublinCore, "type"), "y");
        Assert.Contains("xml:lang=\"de\"", System.Text.Encoding.UTF8.GetString(metadata.Xmp.Span), StringComparison.Ordinal);
    }
}

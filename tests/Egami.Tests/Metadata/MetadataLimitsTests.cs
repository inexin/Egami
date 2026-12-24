using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;

using Egami.Metadata;

namespace Egami.Tests.Metadata;

/// <summary>What the metadata readers hold to when a block is larger, deeper or stranger than a writer would make it.</summary>
public class MetadataLimitsTests
{
    [Fact]
    public void OnlyTheFirstPointerToASubDirectoryIsFollowed()
    {
        // IFD0 has two Exif pointers (tag 0x8769), to IFDs holding ISO (0x8827) 100 and FocalLengthIn35mmFilm (0xA405) 50.
        byte[] tiff = new byte[8 + 30 + 18 + 18];
        "II*\0"u8.CopyTo(tiff);
        BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(4), 8);
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(8), 2);
        Entry(tiff.AsSpan(10), 0x8769, ExifType.Long, 38);
        Entry(tiff.AsSpan(22), 0x8769, ExifType.Long, 56);
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(38), 1);
        Entry(tiff.AsSpan(40), 0x8827, ExifType.Short, 100);
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(56), 1);
        Entry(tiff.AsSpan(58), 0xA405, ExifType.Short, 50);

        ExifData exif = ExifData.Parse(tiff);
        Assert.True(exif.IsDamaged);
        Assert.Equal((ushort)0x8827, Assert.Single(exif.Entries).Key.Tag);

        static void Entry(Span<byte> at, ushort tag, ExifType type, uint value)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(at, tag);
            BinaryPrimitives.WriteUInt16LittleEndian(at[2..], (ushort)type);
            BinaryPrimitives.WriteUInt32LittleEndian(at[4..], 1);
            BinaryPrimitives.WriteUInt32LittleEndian(at[8..], value);
        }
    }

    [Theory]
    [InlineData("20240101", "120000+1430", "2024-01-01T12:00:00+00:00")]
    [InlineData("20240101", "120000+1401", "2024-01-01T12:00:00+00:00")]
    [InlineData("00010101", "000000+0100", "0001-01-01T00:00:00+00:00")]
    [InlineData("99991231", "235959-0100", "9999-12-31T00:00:00+00:00")]
    [InlineData("20240101", "120000+1400", "2024-01-01T12:00:00+14:00")]
    public void IptcDatesOutOfRangeDoNotThrow(string date, string time, string expected)
    {
        IptcData iptc = new();
        iptc.Set(IptcKey.DateCreated, date);
        iptc.Set(IptcKey.TimeCreated, time);
        Assert.Equal(DateTimeOffset.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), iptc.DateCreated);
    }

    [Theory]
    [InlineData("0001-01-01T00:00:00+01:00")]
    [InlineData("9999-12-31T23:59:59-05:00")]
    [InlineData("9999-12-31T23:59:59.9999999-00:01")]
    [InlineData("2024-01-01T10:00:00+14:30")]
    public void XmpDatesOutOfRangeAreNotDates(string text)
    {
        XmpData xmp = new();
        xmp.Set(new XmpName(XmpNamespaces.XmpBasic, "CreateDate"), text);
        Assert.Null(xmp.CreateDate);
        Assert.False(XmpDates.TryParse(text, out _));
    }

    [Fact]
    public void RawProfileTextShorterThanItsCountIsRefusedBeforeAllocating()
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        byte[]? bytes = RawProfiles.Decode("\nexif\n16777216\n", 16 << 20, out string? problem);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Null(bytes);
        Assert.NotNull(problem);
        Assert.InRange(allocated, 0, 64 * 1024);
    }

    [Fact]
    public void XmpStructuresNestedTooDeepAreDamagedNotThrown()
    {
        XmpData xmp = XmpData.Parse(Packet(
            string.Concat(Enumerable.Repeat("<a:p rdf:parseType='Resource'>", 70)) + string.Concat(Enumerable.Repeat("</a:p>", 70))));
        Assert.True(xmp.IsDamaged);
        Assert.Equal(0, xmp.Count);
    }

    [Fact]
    public void RepeatedXmpPropertiesKeepTheLast()
    {
        string many = string.Concat(Enumerable.Range(0, 100).Select(i => $"<a:p{i}>first</a:p{i}>"));
        XmpData xmp = XmpData.Parse(Packet(many + "<a:p3>last</a:p3><a:p99>last</a:p99>"));
        Assert.Equal(100, xmp.Count);
        Assert.Equal("last", xmp.GetText(new XmpName("urn:a", "p3")));
        Assert.Equal("last", xmp.GetText(new XmpName("urn:a", "p99")));

        Assert.True(xmp.Remove(new XmpName("urn:a", "p3")));
        xmp.Set(new XmpName("urn:a", "p99"), "set");
        xmp.Set(new XmpName("urn:a", "p3"), "back");
        Assert.Equal(100, xmp.Count);
        Assert.Equal("set", xmp.GetText(new XmpName("urn:a", "p99")));
        Assert.Equal("back", xmp.GetText(new XmpName("urn:a", "p3")));
        Assert.Equal(100, xmp.Copy().Count);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ManyXmpPropertiesParseInTimeProportionalToTheirNumber()
    {
        byte[] packet = Packet(string.Concat(Enumerable.Range(0, 200_000).Select(i => $"<a:p{i}/>")));
        Stopwatch watch = Stopwatch.StartNew();
        XmpData xmp = XmpData.Parse(packet);
        Assert.Equal(200_000, xmp.Count);
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 20);
    }

    private static byte[] Packet(string properties) => Encoding.UTF8.GetBytes(
        "<x:xmpmeta xmlns:x='adobe:ns:meta/'><rdf:RDF xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#'>"
        + "<rdf:Description rdf:about='' xmlns:a='urn:a'>" + properties + "</rdf:Description></rdf:RDF></x:xmpmeta>");
}

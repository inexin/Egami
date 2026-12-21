using Egami.ContentCredentials;

namespace Egami.Tests.Credentials;

/// <summary>The CBOR writer: RFC 8949 Appendix A's examples and the core deterministic encoding of 4.2.1.</summary>
public class CborWriterTests
{
    private static string Hex(object? value) => Convert.ToHexString(CborWriter.Encode(value)).ToLowerInvariant();

    [Theory]
    [InlineData(0, "00")]
    [InlineData(1, "01")]
    [InlineData(10, "0a")]
    [InlineData(23, "17")]
    [InlineData(24, "1818")]
    [InlineData(25, "1819")]
    [InlineData(100, "1864")]
    [InlineData(1000, "1903e8")]
    [InlineData(1000000, "1a000f4240")]
    [InlineData(-1, "20")]
    [InlineData(-10, "29")]
    [InlineData(-100, "3863")]
    [InlineData(-1000, "3903e7")]
    public void IntegersAreWrittenInTheirShortestForm(int value, string expected) => Assert.Equal(expected, Hex(value));

    [Fact]
    public void LargeIntegersAreWrittenInTheirShortestForm()
    {
        Assert.Equal("1b000000e8d4a51000", Hex(1_000_000_000_000L));
        Assert.Equal("1bffffffffffffffff", Hex(ulong.MaxValue));

        // Bignums (tags 2 and 3) have no use in a manifest: what does not fit 64 bits is refused.
        Assert.Throws<ArgumentOutOfRangeException>(() => Hex(Int128.Parse("18446744073709551616", System.Globalization.CultureInfo.InvariantCulture)));
        Assert.Equal("3bffffffffffffffff", Hex(Int128.Parse("-18446744073709551616", System.Globalization.CultureInfo.InvariantCulture)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Hex(Int128.Parse("-18446744073709551617", System.Globalization.CultureInfo.InvariantCulture)));
    }

    [Theory]
    [InlineData(0.0, "f90000")]
    [InlineData(1.0, "f93c00")]
    [InlineData(1.1, "fb3ff199999999999a")]
    [InlineData(1.5, "f93e00")]
    [InlineData(65504.0, "f97bff")]
    [InlineData(100000.0, "fa47c35000")]
    [InlineData(3.4028234663852886e+38, "fa7f7fffff")]
    [InlineData(1.0e+300, "fb7e37e43c8800759c")]
    [InlineData(5.960464477539063e-8, "f90001")]
    [InlineData(0.00006103515625, "f90400")]
    [InlineData(-4.0, "f9c400")]
    [InlineData(-4.1, "fbc010666666666666")]
    [InlineData(double.PositiveInfinity, "f97c00")]
    [InlineData(double.NegativeInfinity, "f9fc00")]
    [InlineData(double.NaN, "f97e00")]
    public void FloatsAreWrittenInTheirShortestExactForm(double value, string expected) => Assert.Equal(expected, Hex(value));

    [Fact]
    public void NegativeZeroKeepsItsSign() => Assert.Equal("f98000", Hex(-0.0));

    [Fact]
    public void SimpleValues()
    {
        Assert.Equal("f4", Hex(false));
        Assert.Equal("f5", Hex(true));
        Assert.Equal("f6", Hex(null));
    }

    [Fact]
    public void TextAndBytes()
    {
        Assert.Equal("60", Hex(""));
        Assert.Equal("6161", Hex("a"));
        Assert.Equal("6449455446", Hex("IETF"));
        Assert.Equal("62225c", Hex("\"\\"));
        Assert.Equal("62c3bc", Hex("\u00FC"));
        Assert.Equal("63e6b0b4", Hex("\u6C34"));
        Assert.Equal("64f0908591", Hex("\U00010151"));
        Assert.Equal("40", Hex(Array.Empty<byte>()));
        Assert.Equal("4401020304", Hex(new byte[] { 1, 2, 3, 4 }));
        Assert.Equal("4401020304", Hex((ReadOnlyMemory<byte>)new byte[] { 1, 2, 3, 4 }));
    }

    [Fact]
    public void ArraysAndMaps()
    {
        Assert.Equal("80", Hex(Array.Empty<object>()));
        Assert.Equal("83010203", Hex(new object[] { 1, 2, 3 }));
        Assert.Equal("8301820203820405", Hex(new object[] { 1, new object[] { 2, 3 }, new object[] { 4, 5 } }));
        Assert.Equal("98190102030405060708090a0b0c0d0e0f101112131415161718181819", Hex(Enumerable.Range(1, 25).ToArray()));
        Assert.Equal("a0", Hex(new Dictionary<string, object?>()));
        Assert.Equal("a26161016162820203", Hex(new Dictionary<string, object?> { ["a"] = 1, ["b"] = new object[] { 2, 3 } }));
        Assert.Equal("826161a161626163", Hex(new object[] { "a", new Dictionary<string, object?> { ["b"] = "c" } }));
        Assert.Equal(
            "a56161614161626142616361436164614461656145",
            Hex(new Dictionary<string, object?> { ["a"] = "A", ["b"] = "B", ["c"] = "C", ["d"] = "D", ["e"] = "E" }));
        Assert.Equal("a201020304", Hex(new CborMap().Add(3, 4).Add(1, 2)));
    }

    [Fact]
    public void TagsAndDates()
    {
        Assert.Equal("d74401020304", Hex(new CborTagged(23, new byte[] { 1, 2, 3, 4 })));
        Assert.Equal("d818456449455446", Hex(new CborTagged(24, new byte[] { 0x64, 0x49, 0x45, 0x54, 0x46 })));
        Assert.Equal("d82076687474703a2f2f7777772e6578616d706c652e636f6d", Hex(new CborTagged(32, "http://www.example.com")));
        Assert.Equal("c074323031332d30332d32315432303a30343a30305a", Hex(new DateTimeOffset(2013, 3, 21, 20, 4, 0, TimeSpan.Zero)));
    }

    // 4.2.1: keys sort by their encodings, so a shorter key comes before a longer one whatever the letters.
    [Fact]
    public void MapKeysSortByTheirEncodedBytes()
    {
        Assert.Equal("a2616202626161" + "01", Hex(new Dictionary<string, object?> { ["aa"] = 1, ["b"] = 2 }));
        Assert.Equal("a30a0b18640c61610e", Hex(new CborMap().Add("a", 14).Add(100, 12).Add(10, 11)));
    }

    [Fact]
    public void AMapWithTheSameKeyTwiceIsRefused()
    {
        Assert.Throws<ArgumentException>(() => CborWriter.Encode(new CborMap().Add("a", 1).Add("a", 2)));
        Assert.Throws<ArgumentException>(() => CborWriter.Encode(new CborMap().Add(1, 1).Add(1L, 2)));
    }

    [Fact]
    public void AValueWithNoCborFormIsRefused() => Assert.Throws<ArgumentException>(() => CborWriter.Encode(new object()));

    [Fact]
    public void WhatTheWriterWritesIsWellFormed()
    {
        byte[] bytes = CborWriter.Encode(new Dictionary<string, object?>
        {
            ["list"] = new object?[] { 1, "two", 3.5, null, true, new byte[] { 4 } },
            ["nested"] = new Dictionary<string, object?> { ["when"] = new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero) },
        });
        Assert.True(Cbor.IsWellFormed(bytes));
    }

    [Theory]
    [InlineData(0UL, 1)]
    [InlineData(23UL, 1)]
    [InlineData(24UL, 2)]
    [InlineData(255UL, 2)]
    [InlineData(256UL, 3)]
    [InlineData(65535UL, 3)]
    [InlineData(65536UL, 5)]
    [InlineData(4294967295UL, 5)]
    [InlineData(4294967296UL, 9)]
    public void HeadSizeIsTheLengthOfTheShortestHead(ulong argument, int size)
    {
        Assert.Equal(size, CborWriter.HeadSize(argument));
        CborWriter writer = new();
        writer.WriteUnsigned(argument);
        Assert.Equal(size, writer.Written.Length);
    }

    [Fact]
    public void WideNumbersKeepTheirWidthAndStillReadBack()
    {
        Assert.Equal("1a00000005", Hex(new WideNumber(5, 4)));
        Assert.Equal("1b0000000000000005", Hex(new WideNumber(5, 8)));
        Assert.True(Cbor.IsWellFormed(CborWriter.Encode(new WideNumber(5, 4))));
    }

    // 11.7.2 and 11.7.4: a gap in the sizes one byte string can make is filled with the second one.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(24)]
    [InlineData(25)]
    [InlineData(26)]
    [InlineData(257)]
    [InlineData(258)]
    [InlineData(259)]
    [InlineData(65540)]
    public void FillFindsAByteStringOfTheExactSizeOrSaysThereIsNone(int size)
    {
        int length = CoseWriter.Fill(size);
        if (length >= 0)
        {
            Assert.Equal(size, CborWriter.BytesSize(length));
        }
        else
        {
            Assert.True(size is 25 or 258 or 65540);
        }
    }
}

using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;

using Egami.Fonts.Tables;
using Egami.Fonts.Tests.Type1;

namespace Egami.Fonts.Tests;

/// <summary>Name tables whose records share bytes, and Type 1 programs with many strings or encodings that do not end.</summary>
public class NameAndType1LimitTests
{
    // A name table of Windows records, record i naming the length bytes at offsetOf(i) of the storage.
    private static byte[] NameBytes(int count, int storageLength, Func<int, int> offsetOf, int length)
    {
        int storage = 6 + (12 * count);
        var data = new byte[storage + storageLength];
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(2), (ushort)count);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(4), (ushort)storage);
        for (int i = 0; i < count; i++)
        {
            Span<byte> record = data.AsSpan(6 + (12 * i), 12);
            BinaryPrimitives.WriteUInt16BigEndian(record, 3);
            BinaryPrimitives.WriteUInt16BigEndian(record[2..], 1);
            BinaryPrimitives.WriteUInt16BigEndian(record[4..], 0x409);
            BinaryPrimitives.WriteUInt16BigEndian(record[6..], (ushort)(256 + i));
            BinaryPrimitives.WriteUInt16BigEndian(record[8..], (ushort)length);
            BinaryPrimitives.WriteUInt16BigEndian(record[10..], (ushort)offsetOf(i));
        }

        return data;
    }

    [Fact]
    public void OverlappingNameRecordsDecodeToNoMoreThanAFewTablesOfText()
    {
        byte[] data = NameBytes(2000, 24000, i => i * 2, 20000);
        long before = GC.GetAllocatedBytesForCurrentThread();
        NameTable table = NameTable.Read(data, 0);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 4_000_000);
        Assert.InRange(table.Records.Length, 1, 1999);
    }

    [Fact]
    public void RecordsOfTheSameBytesShareOneString()
    {
        NameTable table = NameTable.Read(NameBytes(500, 20000, _ => 0, 20000), 0);
        Assert.Equal(500, table.Records.Length);
        Assert.Same(table.Records[^2].Value, table.Records[^1].Value);
    }

    [Fact]
    public void StringsAfterOnesThatDoNotEndStillRead()
    {
        var builder = new Type1Builder
        {
            Hex = true,
            FontInfo = "/Notice ( ( \\( ( /FullName (Test \\) (Roman)) readonly def /FamilyName (Test) readonly def",
        };
        Type1Font font = Type1Font.Load(builder.ToPfa());
        Assert.Equal("Test \\) (Roman)", font.FullName);
        Assert.Equal("Test", font.FamilyName);
    }

    [Fact]
    public void AnEncodingAfterOneThatNamesNothingIsRead()
    {
        var builder = new Type1Builder { Encoding = "/Encoding /Encoding def /Encoding 256 array dup 65 /A put readonly def" };
        Assert.Equal("A", Type1Font.Load(builder.ToPfb()).Encoding[65]);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ManyStringsThatDoNotEndAreScannedOnce() =>
        AssertRejectedSoon("%!PS-AdobeFont-1.0: x\n" + new string('(', 60_000));

    [Fact]
    [Trait("Category", "Timing")]
    public void ManyEncodingsThatNameNothingAreScannedOnce() =>
        AssertRejectedSoon("%!PS-AdobeFont-1.0: x\n" + string.Concat(Enumerable.Repeat("/Encoding", 8_000)));

    private static void AssertRejectedSoon(string program)
    {
        byte[] data = Encoding.ASCII.GetBytes(program);
        var watch = Stopwatch.StartNew();
        Assert.Throws<CorruptDataException>(() => Type1Font.Load(data));
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 2);
    }
}

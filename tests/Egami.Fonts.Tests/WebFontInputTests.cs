using System.Buffers.Binary;
using System.Diagnostics;

using Egami.Fonts.Woff;

using static Egami.Fonts.Tests.SubsetTestFonts;

namespace Egami.Fonts.Tests;

/// <summary>What the web font decoders and writers make of unusual and damaged input.</summary>
public class WebFontInputTests
{
    [Fact]
    [Trait("Category", "Timing")]
    public void CompactDeviceMetricsOfManyRatiosDecodeQuickly()
    {
        // 65,535 groups and ratios: the groups read from the start of the table on, and no ratio's offset names one.
        byte[] vdmx = new Be().U16(0).U16(65535).U16(65535).Zeros(4 * 65535).U16(0).ToArray();
        vdmx = Join(vdmx, Repeat(65534, 0, 1), new byte[1 << 20]);
        var watch = Stopwatch.StartNew();
        MtxDecoder.DecodeVdmx(vdmx, 1 << 30);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"{watch.Elapsed}");
    }

    [Fact]
    public void CompactGlyphsWithMorePointsThanGlyfHoldsAreRefused()
    {
        var ctf = new List<byte> { 0, 3 };
        foreach (int value in (int[])[29_999, 30_000, 30_000])
        {
            MtxTestEncoder.Write255UShort(ctf, value);
        }

        ctf.AddRange(new byte[200_000]);
        Assert.Throws<CorruptDataException>(() => MtxDecoder.DecodeGlyf([.. ctf], [], [], 1, true, 1 << 30));
    }

    [Theory]
    [InlineData(WebFontFormat.Woff, 24)]
    [InlineData(WebFontFormat.Woff2, 28)]
    public void ADamagedMetadataBlockIsLeftOut(WebFontFormat format, int metaOffsetAt)
    {
        byte[] web = WebFontWriter.Write(MadeFonts.TrueType([[], MadeFonts.Triangle()]), new WebFontOptions { Format = format });
        BinaryPrimitives.WriteUInt32BigEndian(web.AsSpan(metaOffsetAt), 4);
        BinaryPrimitives.WriteUInt32BigEndian(web.AsSpan(metaOffsetAt + 4), 4);
        BinaryPrimitives.WriteUInt32BigEndian(web.AsSpan(metaOffsetAt + 8), 40);

        var seen = new List<EgamiDiagnostic>();
        var face = Typeface.FromMemory(web, 0, new FontLoadOptions { Context = EgamiContext.Default with { Diagnostics = seen.Add } });
        Assert.Equal(2, face.GlyphCount);
        Assert.Null(face.GetWoffMetadata());
        Assert.Contains(seen, d => d.Id == "Font.BadContainer");
        Assert.Throws<CorruptDataException>(() => Typeface.FromMemory(web, 0, new FontLoadOptions { Strict = true }));
    }

    [Fact]
    public void AnUnwrappedHeadHasTheChecksumOfItsZeroedAdjustment()
    {
        byte[] sfnt = TestFonts.Bytes("NotoSans-Regular.ttf");
        byte[] made = WebFontReader.ToSfnt(WebFontWriter.Write(sfnt, new WebFontOptions { Format = WebFontFormat.Woff }));
        Assert.Equal(HeadChecksum(sfnt).Stored, HeadChecksum(made).Stored);
        Assert.Equal(HeadChecksum(made).Computed, HeadChecksum(made).Stored);
    }

    [Fact]
    public void AContourOfMorePointsThanTheTransformCountsStaysAsItIs()
    {
        byte[] large = Join(U16(1), U16(0), U16(0), U16(0), U16(0), U16(0xFFFF), U16(0), Repeat(256, 0x39, 255));
        byte[] sfnt = MadeFonts.TrueType([large, MadeFonts.Triangle()]);
        byte[] made = WebFontReader.ToSfnt(WebFontWriter.Write(sfnt, new WebFontOptions { Format = WebFontFormat.Woff2 }));
        Typeface before = Typeface.FromMemory(sfnt), after = Typeface.FromMemory(made);
        Assert.True(before.TryGetTable(new FontTag("glyf"), out ReadOnlyMemory<byte> expected));
        Assert.True(after.TryGetTable(new FontTag("glyf"), out ReadOnlyMemory<byte> glyf));
        Assert.Equal(expected.ToArray(), glyf.ToArray());
    }

    private static (uint Stored, uint Computed) HeadChecksum(byte[] font)
    {
        for (int i = 0; i < BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4)); i++)
        {
            int record = 12 + (16 * i);
            if (font.AsSpan(record, 4).SequenceEqual("head"u8))
            {
                int at = BinaryPrimitives.ReadInt32BigEndian(font.AsSpan(record + 8)), length = BinaryPrimitives.ReadInt32BigEndian(font.AsSpan(record + 12));
                uint sum = 0;
                for (int word = 0; word < (length + 3) / 4; word++)
                {
                    byte[] four = new byte[4];
                    font.AsSpan(at + (4 * word), Math.Min(4, length - (4 * word))).CopyTo(four);
                    sum += word == 2 ? 0 : BinaryPrimitives.ReadUInt32BigEndian(four);
                }

                return (BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(record + 4)), sum);
            }
        }

        throw new InvalidOperationException("No head table.");
    }
}

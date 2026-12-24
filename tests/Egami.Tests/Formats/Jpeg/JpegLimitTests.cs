using System.Buffers.Binary;
using System.Text;

using Egami.Colors;
using Egami.Formats;
using Egami.Formats.Jpeg;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Tests.Formats.Jpeg;

/// <summary>Multi-picture indexes, gain maps and markers that say more than the file holds.</summary>
public class JpegLimitTests
{
    private static readonly string GainMaps = Path.Combine(AppContext.BaseDirectory, "images", "gainmap");

    private const string HdrgmXmp = """
        <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#"><rdf:Description xmlns:hdrgm="http://ns.adobe.com/hdr-gain-map/1.0/" hdrgm:Version="1.0" hdrgm:GainMapMax="2" hdrgm:HDRCapacityMax="2"/></rdf:RDF></x:xmpmeta>
        """;

    [Fact]
    public void EntriesThatShareBytesAreNotReadOverAndOver()
    {
        byte[] small = Encode(8, 8);
        byte[] file = MultiPicture(small, [.. small, .. new byte[1 << 20]], 100, (start, end) => (start, end - start));

        long before = GC.GetAllocatedBytesForCurrentThread();
        using Raster raster = Raster.Load(file);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 16 << 20);
        Assert.Contains(raster.Metadata.Warnings, w => w.Id == "Jpeg.GainMapDropped");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnEntryLongerThanTheFileIsNotAllocated(bool seekable)
    {
        byte[] small = Encode(8, 8);
        byte[] file = MultiPicture(small, new byte[1 << 20], 1, (start, _) => (start + (1 << 19), 64 << 20));
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxTotalBytes = 16 << 20 } };

        long before = GC.GetAllocatedBytesForCurrentThread();
        using Raster raster = seekable ? Raster.Load(file, context) : Raster.Load(new ForwardOnly(file), context);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 16 << 20);
        Assert.Contains(raster.Metadata.Warnings, w => w.Id == "Jpeg.GainMapDropped");
    }

    [Fact]
    public void AGainMapTooLargeForTheLimitsIsDropped()
    {
        byte[] small = Encode(8, 8);
        byte[] map = WithSegment(Encode(8, 8), 0xE1, [.. "http://ns.adobe.com/xap/1.0/\0"u8, .. Encoding.UTF8.GetBytes(HdrgmXmp)]);
        int frame = map.AsSpan().IndexOf([(byte)0xFF, (byte)0xC0]);
        BinaryPrimitives.WriteUInt16BigEndian(map.AsSpan(frame + 5), 50_000);
        BinaryPrimitives.WriteUInt16BigEndian(map.AsSpan(frame + 7), 50_000);
        byte[] file = MultiPicture(small, map, 1, (start, end) => (start, end - start));

        using Raster raster = Raster.Load(file);
        Assert.Null(raster.Metadata.GainMap);
        Assert.Contains(raster.Metadata.Warnings, w => w.Id == "Jpeg.GainMapDropped");
    }

    [Theory]
    [InlineData(0xFFFFFFF8u)]
    [InlineData(0xFFFFFFFFu)]
    public void AMakerNoteValueOutsideTheNoteIsIgnored(uint offset)
    {
        // One entry: tag 33, a signed rational, whose value lies far outside.
        byte[] note = [.. "Apple iOS\0\0\u0001MM"u8, 0, 1, 0, 33, 0, 10, 0, 0, 0, 1, 0, 0, 0, 0];
        BinaryPrimitives.WriteUInt32BigEndian(note.AsSpan(note.Length - 4), offset);
        ExifData exif = new();
        exif.Set(ExifKey.MakerNote, ExifType.Undefined, note);

        Assert.Null(JpegGainMap.AppleStops(exif));
    }

    [Fact]
    public async Task ASecondStartOfImageIsNotGivenALength()
    {
        byte[] data = [0xFF, 0xD8, 0xFF, 0xD8, 0x00, 0x04, 0xFF, 0xE1, 0xFF, 0xD9, .. new byte[4086]];

        Assert.ThrowsAny<EgamiException>(() =>
        {
            using RasterDecoder decoder = RasterDecoder.OpenIncremental();
            decoder.Append(data);
            decoder.EndOfInput();
        });
        await Assert.ThrowsAnyAsync<EgamiException>(() => RasterDecoder.OpenAsync(new ForwardOnly(data), cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AsyncLoadsOfAGainMapJpegGiveWhatLoadGives()
    {
        string path = Path.Combine(GainMaps, "uhdr-default.jpg");
        byte[] file = File.ReadAllBytes(path);
        ReaderOptions options = new() { Hdr = new HdrDecode { Headroom = 4 } };

        using Raster plain = await Raster.LoadAsync(new ForwardOnly(file), cancellationToken: TestContext.Current.CancellationToken);
        Assert.NotNull(plain.Metadata.GainMap);

        using Raster<RgbaF16> expected = Raster.Load<RgbaF16>(file, options: options);
        using Raster<RgbaF16> typed = await Raster.LoadAsync<RgbaF16>(new ForwardOnly(file), options: options, cancellationToken: TestContext.Current.CancellationToken);
        using Raster natural = await Raster.LoadAsync(new ForwardOnly(file), options: options, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(expected.GetPixel(10, 10), typed.GetPixel(10, 10));
        Assert.Equal(expected.GetPixel(10, 10), Assert.IsType<Raster<RgbaF16>>(natural).GetPixel(10, 10));
    }

    [Fact]
    public void LeavingOutMetadataKeepsTheColors()
    {
        // Red as three components the file says are not converted: Adobe's segment with transform 0.
        byte[] file = WithSegment(Encode(8, 8), 0xEE, [.. "Adobe"u8, 0, 100, 0, 0, 0, 0, 0]);

        using Raster<Rgb8> with = Raster.Load<Rgb8>(file);
        using Raster<Rgb8> without = Raster.Load<Rgb8>(file, options: new ReaderOptions { ReadMetadata = false });
        Assert.Equal(with.GetPixel(4, 4), without.GetPixel(4, 4));
    }

    private static byte[] Encode(int width, int height)
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(width, height);
        for (int y = 0; y < height; y++)
        {
            raster.Row(y).Fill(new Rgb8(200, 40, 60));
        }

        using MemoryStream stream = new();
        raster.Save(stream, JpegFormat.Info);
        return stream.ToArray();
    }

    /// <summary>Returns <paramref name="jpeg"/> with a segment after its start-of-image marker.</summary>
    private static byte[] WithSegment(byte[] jpeg, byte marker, byte[] payload)
    {
        int length = payload.Length + 2;
        return [0xFF, 0xD8, 0xFF, marker, (byte)(length >> 8), (byte)length, .. payload, .. jpeg.AsSpan(2)];
    }

    /// <summary>
    /// A primary JPEG with a Multi-Picture index of <paramref name="count"/> more entries, then <paramref name="second"/>; every
    /// entry is what <paramref name="entry"/> makes of where the second starts and the file ends.
    /// </summary>
    private static byte[] MultiPicture(byte[] primary, byte[] second, int count, Func<int, int, (int Offset, int Length)> entry)
    {
        int images = count + 1;
        byte[] payload = new byte[4 + 8 + 2 + (3 * 12) + 4 + (images * 16)];
        "MPF\0MM\0*"u8.CopyTo(payload);
        Span<byte> tiff = payload.AsSpan(4);
        BinaryPrimitives.WriteUInt32BigEndian(tiff[4..], 8);
        BinaryPrimitives.WriteUInt16BigEndian(tiff[8..], 3);
        Tag(tiff[10..], 0xB000, 7, 4, 0x30313030);
        Tag(tiff[22..], 0xB001, 4, 1, (uint)images);
        Tag(tiff[34..], 0xB002, 7, (uint)(images * 16), 50);

        // SOI, the APP2 marker and length, then "MPF\0": the offsets count from the TIFF header after them.
        const int header = 10;
        int start = primary.Length + payload.Length + 4;
        (int offset, int length) = entry(start, start + second.Length);
        for (int i = 1; i < images; i++)
        {
            Span<byte> at = tiff[(50 + (i * 16))..];
            BinaryPrimitives.WriteUInt32BigEndian(at[4..], (uint)length);
            BinaryPrimitives.WriteUInt32BigEndian(at[8..], (uint)(offset - header));
        }

        return [.. WithSegment(primary, 0xE2, payload), .. second];

        static void Tag(Span<byte> at, ushort tag, ushort type, uint count, uint value)
        {
            BinaryPrimitives.WriteUInt16BigEndian(at, tag);
            BinaryPrimitives.WriteUInt16BigEndian(at[2..], type);
            BinaryPrimitives.WriteUInt32BigEndian(at[4..], count);
            BinaryPrimitives.WriteUInt32BigEndian(at[8..], value);
        }
    }

    private sealed class ForwardOnly(byte[] data) : MemoryStream(data, writable: false)
    {
        public override bool CanSeek => false;
    }
}

using System.Buffers.Binary;
using System.Text;

using Egami.Formats;
using Egami.Formats.Jpeg2000;
using Egami.Pixels;

namespace Egami.Tests.Formats.Jpeg2000;

/// <summary>Size and memory bounds of the decoder, and other edges of it.</summary>
public class Jpeg2000LimitTests
{
    [Fact]
    public void PrecinctsTheDataNeverReachesHoldNoMemory()
    {
        byte[] data = new Stream(1024, 1024) { Components = [(1, 1), (1, 1), (1, 1), (1, 1)], Precincts = [0x00], Data = new byte[8] }.Build();

        (J2kTier2 tier2, long allocated) = ReadPackets(data);

        Assert.True(tier2.Truncated);
        Assert.True(allocated < 4 << 20, $"{allocated} bytes");
    }

    [Fact]
    public void EmptyPacketsBuildNoPrecincts()
    {
        // Precincts of two samples a side: 16384 at resolution 0 and 65536 at resolution 1, each with an empty one-byte packet.
        byte[] data = new Stream(512, 512) { Levels = 1, Precincts = [0x11, 0x11], Data = new byte[81920] }.Build();

        (J2kTier2 tier2, long allocated) = ReadPackets(data);

        Assert.False(tier2.Truncated);
        Assert.Equal(81920, tier2.PacketCount);
        Assert.True(allocated < 8 << 20, $"{allocated} bytes");
    }

    [Fact]
    public void CodeBlocksAPacketLeavesOutAreNotBuilt()
    {
        // 65536 code-blocks of 4 by 4 in one precinct: a packet that is not empty, but includes none of them.
        byte[] data = new Stream(1024, 1024) { BlockExponent = 2, Data = [0x80] }.Build();

        (J2kTier2 tier2, long allocated) = ReadPackets(data);

        Assert.Equal(1, tier2.PacketCount);
        Assert.True(allocated < 6 << 20, $"{allocated} bytes");
    }

    [Fact]
    public void ProgressionChangesWithNothingToReadCostNothing()
    {
        // 200 changes of no layers, in resolution-position-component-layer order, over 4096 precincts.
        byte[] entry = [0, 0, 0, 0, 1, 1, 2];
        byte[] changes = Marker(0x5F, [.. Enumerable.Range(0, 200).SelectMany(_ => entry)]);
        byte[] data = new Stream(64, 64) { Precincts = [0x00], Main = changes, Data = new byte[4096] }.Build();

        (J2kTier2 tier2, long allocated) = ReadPackets(data);

        Assert.Equal(4096, tier2.PacketCount);
        Assert.True(allocated < 4 << 20, $"{allocated} bytes");
    }

    [Fact]
    public void PositionOrdersWalkPrecinctsNotEveryPositionPair()
    {
        // One component has a column of precincts per sample, the other a row per sample: 4096 precincts, but their starts
        // cross at four million positions.
        byte[] styles =
        [
            .. Marker(0x53, [0, 1, 0, 4, 4, 0, 1, 0xF0]),
            .. Marker(0x53, [1, 1, 0, 4, 4, 0, 1, 0x0F]),
        ];
        byte[] data = new Stream(2048, 2048) { Order = 3, Components = [(1, 1), (1, 1)], Main = styles, Data = new byte[4096] }.Build();

        (J2kTier2 tier2, long allocated) = ReadPackets(data);

        Assert.False(tier2.Truncated);
        Assert.Equal(4096, tier2.PacketCount);
        Assert.True(allocated < 16 << 20, $"{allocated} bytes");
    }

    [Fact]
    public void PackedHeadersAreHandedToTheTilesOnce()
    {
        byte[] data = new Stream(16, 16) { Main = Marker(0x60, [0, 0, 0, 0, 1, 0]), Data = [] }.Build();
        J2kCodestream stream = J2kCodestream.Parse(data, SafetyLimits.Default);

        stream.SplitPackedHeaders();
        stream.SplitPackedHeaders();

        Assert.Single(stream.Tiles[0]!.PacketHeaders);
    }

    [Fact]
    public void ATileOverridingOneComponentDoesNotHoldThemAll()
    {
        byte[] tileHeader =
        [
            .. Marker(0x53, [0, 0, 0, 0, 2, 2, 0, 1]),
            .. Marker(0x5D, [0, 0, 0x40, 8 << 3]),
            .. Marker(0x5E, [0, 0, 0, 3]),
        ];
        byte[] data = new Stream(32, 32) { TileSize = 1, Components = [.. Enumerable.Repeat((1, 1), 4096)], TileHeader = tileHeader, Data = [0] }.Build();

        long before = GC.GetAllocatedBytesForCurrentThread();
        J2kCodestream stream = J2kCodestream.Parse(data, SafetyLimits.Default);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(allocated < 16 << 20, $"{allocated} bytes");
        J2kTileData tile = stream.Tiles[5]!;
        Assert.Equal(4, stream.CodingStyle(tile, 0).BlockWidth);
        Assert.Equal(6, stream.CodingStyle(tile, 1).BlockWidth);
        Assert.Equal(2, stream.Quantization(tile, 0).GuardBits);
        Assert.Equal(3, stream.RoiShift(tile, 0));
        Assert.Equal(0, stream.RoiShift(tile, 1));
    }

    [Fact]
    public void StoredSamplesAreCheckedBeforeComponentMapsAreBuilt()
    {
        byte[] data = new Stream(16384, 1) { Components = [.. Enumerable.Repeat((1, 1), 1024)], Data = [0] }.Build();
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxTotalBytes = 8 << 20 } };

        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<LimitExceededException>(() => SampleImage.Load(data, context));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(allocated < 16 << 20, $"{allocated} bytes");
    }

    [Fact]
    public void WorkingMemoryIsCountedForAnImageFarFromTheGridOrigin()
    {
        const int Far = int.MaxValue - 16384;
        byte[] data = new Stream(int.MaxValue, int.MaxValue) { Offset = Far, TileSize = int.MaxValue, Components = [(1, 1), (1, 1), (1, 1)], Data = [0] }.Build();
        J2kCodestream stream = J2kCodestream.Parse(data, SafetyLimits.Default, headerOnly: true);

        Assert.Equal(16384L * 16384 * 3 * 2 * 4, Jpeg2000Reader.WorkingBytes(stream, 0));
        Assert.Equal(16384L * 16384 * 3 * 2 * 4, Raster.Probe(data).WorkingBytes);
    }

    [Fact]
    public void ReducedStreamingTakesATileRowWithNoRowsOfASubsampledComponent()
    {
        // Tiles of two rows and a component subsampled by two: at half size every second tile row has none of its rows.
        byte[] data = new Stream(200, 8) { TileWidth = 200, TileSize = 2, Levels = 1, Components = [(1, 1), (1, 2), (1, 1)], Data = new byte[64] }.Build();

        using Raster<Rgb8> half = Raster.Load<Rgb8>(data, options: new ReaderOptions { MinimumSize = new Size(100, 4) });

        Assert.Equal((100, 4), (half.Width, half.Height));
        for (int y = 0; y < half.Height; y++)
        {
            Assert.All(half.Row(y).ToArray(), p => Assert.Equal(new Rgb8(128, 128, 128), p));
        }
    }

    [Fact]
    public void NeutralChromaOfFullSizeSyccIsGray()
    {
        byte[] codestream = new Stream(16, 16) { Components = [(1, 1), (1, 1), (1, 1)], Data = new byte[64] }.Build();
        byte[] file =
        [
            .. Signature,
            .. Box("jp2h", [.. Box("ihdr", [0, 0, 0, 16, 0, 0, 0, 16, 0, 3, 7, 7, 0, 0]), .. Box("colr", [1, 0, 0, 0, 0, 0, 18])]),
            .. Box("jp2c", codestream),
        ];

        using Raster<Rgb8> raster = Raster.Load<Rgb8>(file);

        Assert.Equal(new Rgb8(128, 128, 128), raster.GetPixel(0, 0));
    }

    [Theory]
    [InlineData(8, 1)]
    [InlineData(8, 2)]
    [InlineData(16, 1)]
    [InlineData(16, 2)]
    public void CmykWithAlphaLoadsTheStoredInksAndWarns(int precision, int type)
    {
        // Four inks, then a channel the definitions call opacity (type 1) or premultiplied opacity (type 2).
        byte[] codestream = new Stream(16, 16) { Precision = precision, Components = [.. Enumerable.Repeat((1, 1), 5)], Data = new byte[64] }.Build();
        byte[] definitions = [0, 5, 0, 0, 0, 0, 0, 1, 0, 1, 0, 0, 0, 2, 0, 2, 0, 0, 0, 3, 0, 3, 0, 0, 0, 4, 0, 4, 0, (byte)type, 0, 0];
        byte[] file =
        [
            .. Signature,
            .. Box("jp2h",
            [
                .. Box("ihdr", [0, 0, 0, 16, 0, 0, 0, 16, 0, 5, (byte)(precision - 1), 7, 0, 0]),
                .. Box("colr", [1, 0, 0, 0, 0, 0, 12]),
                .. Box("cdef", definitions),
            ]),
            .. Box("jp2c", codestream),
        ];

        using Raster raster = Raster.Load(file);

        if (precision == 8)
        {
            Assert.Equal(new Cmyk8(128, 128, 128, 128), Assert.IsType<Raster<Cmyk8>>(raster).GetPixel(15, 15));
        }
        else
        {
            Assert.Equal(new Cmyk16(32768, 32768, 32768, 32768), Assert.IsType<Raster<Cmyk16>>(raster).GetPixel(15, 15));
        }

        Assert.Contains(raster.Metadata.Warnings, w => w.Id == "Jpeg2000.ChannelsDropped");
    }

    [Fact]
    public void ABoxLengthNear64BitsEndsAtTheData()
    {
        byte[] file = [.. Signature, 0, 0, 0, 1, .. "free"u8, 255, 255, 255, 255, 255, 255, 255, 255, .. new byte[16]];

        Assert.Throws<CorruptDataException>(() => Raster.Load(file));
        Assert.Throws<CorruptDataException>(() => Raster.Probe(file));
    }

    [Theory]
    [InlineData(1, false, true)]
    [InlineData(7281, false, false)]
    [InlineData(7281, true, false)]
    public void ProgressionOrderChangesAreLimited(int count, bool inTileHeader, bool loads)
    {
        // Each change spans all 512 components and 33 resolutions and reads no packet.
        byte[] change = [0, 0, 0, 0, 0, 33, 2, 0, 0];
        byte[] poc = Marker(0x5F, [.. Enumerable.Range(0, count).SelectMany(_ => change)]);
        byte[] data = new Stream(1, 1)
        {
            Components = [.. Enumerable.Repeat((1, 1), 512)],
            Levels = 32,
            Main = inTileHeader ? [] : poc,
            TileHeader = inTileHeader ? poc : [],
        }.Build();

        if (loads)
        {
            Raster.Load(data).Dispose();
        }
        else
        {
            CorruptDataException e = Assert.Throws<CorruptDataException>(() => Raster.Load(data));
            Assert.Contains("progression order changes", e.Message);
        }
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(7000, false)]
    public void ProgressionOrderChangesAreLimitedAcrossRowsOfTiles(int count, bool loads)
    {
        // 24 rows of tiles, each decoded on its own as the rows are read; the changes of all of them count together.
        byte[] change = [0, 0, 0, 0, 33, 8, 0];
        byte[] poc = Marker(0x5F, [.. Enumerable.Range(0, count).SelectMany(_ => change)]);
        byte[] data = new Stream(1, 24) { Components = [.. Enumerable.Repeat((1, 1), 8)], Levels = 30, TileSize = 1, Main = poc }.Build();

        void ReadRows()
        {
            using RasterDecoder decoder = RasterDecoder.Open(new MemoryStream(data));
            using Raster<Rgb8> row = Raster.Create<Rgb8>(1, 1);
            int rows = 0;
            while (decoder.ReadRows(row) > 0)
            {
                rows++;
            }

            Assert.Equal(24, rows);
        }

        if (loads)
        {
            ReadRows();
            ReadRows();
        }
        else
        {
            CorruptDataException e = Assert.Throws<CorruptDataException>(ReadRows);
            Assert.Contains("progression order changes", e.Message);
        }
    }

    [Theory]
    [InlineData(2, 2)]
    [InlineData(2, 1)]
    public void ARegionOfSubsampledColorThatEndsOnATileBorderMatchesTheWholeImage(int dx, int dy)
    {
        // Empty packets: every tile is the same gray.
        byte[] data = new Stream(128, 128) { Components = [(1, 1), (dx, dy), (dx, dy)], TileSize = 64, Data = new byte[3] }.Build();

        using Raster<Rgb8> whole = Raster.Load<Rgb8>(data);
        using Raster<Rgb8> region = Raster.Load<Rgb8>(data, null, new ReaderOptions { Region = new Rect(0, 0, 64, 64) });

        for (int y = 0; y < 64; y++)
        {
            Assert.True(whole.Row(y)[..64].SequenceEqual(region.Row(y)), $"Row {y} differs.");
        }
    }

    private static byte[] Signature => [.. Box("jP  ", [0x0D, 0x0A, 0x87, 0x0A]), .. Box("ftyp", [.. "jp2 "u8, 0, 0, 0, 0, .. "jp2 "u8])];

    private static (J2kTier2 Tier2, long Allocated) ReadPackets(byte[] data)
    {
        J2kCodestream stream = J2kCodestream.Parse(data, SafetyLimits.Default);
        long before = GC.GetAllocatedBytesForCurrentThread();
        J2kTier2 tier2 = new(stream, stream.Tiles[0]!, int.MaxValue);
        tier2.ReadPackets(TestContext.Current.CancellationToken);
        return (tier2, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    private static byte[] Box(string type, byte[] body) => [.. BigEndian(body.Length + 8), .. Encoding.ASCII.GetBytes(type), .. body];

    private static byte[] Marker(int marker, byte[] body) => [0xFF, (byte)marker, (byte)((body.Length + 2) >> 8), (byte)(body.Length + 2), .. body];

    private static byte[] BigEndian(int value)
    {
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        return bytes;
    }

    /// <summary>A lossless codestream of one quality layer, every tile with the same header markers and data.</summary>
    private sealed class Stream(int width, int height)
    {
        internal (int Dx, int Dy)[] Components { get; init; } = [(1, 1)];

        internal int Offset { get; init; }

        internal int Precision { get; init; } = 8;

        /// <summary>Gets the tile height, and the width unless <see cref="TileWidth"/> is given; 0 for one tile.</summary>
        internal int TileSize { get; init; }

        internal int TileWidth { get; init; }

        internal int Levels { get; init; }

        internal int Order { get; init; }

        internal int BlockExponent { get; init; } = 6;

        /// <summary>Gets the precinct size byte of each resolution, or none for the default.</summary>
        internal byte[] Precincts { get; init; } = [];

        /// <summary>Gets the main header's markers after COD and QCD.</summary>
        internal byte[] Main { get; init; } = [];

        internal byte[] TileHeader { get; init; } = [];

        internal byte[] Data { get; init; } = [];

        internal byte[] Build()
        {
            int tileHeight = TileSize == 0 ? height : TileSize;
            int tileWidth = TileWidth != 0 ? TileWidth : TileSize == 0 ? width : TileSize;
            byte block = (byte)(BlockExponent - 2);
            List<byte> bytes = [0xFF, 0x4F];
            bytes.AddRange(Marker(0x51,
            [
                0, 0, .. BigEndian(width), .. BigEndian(height), .. BigEndian(Offset), .. BigEndian(Offset),
                .. BigEndian(tileWidth), .. BigEndian(tileHeight), 0, 0, 0, 0, 0, 0, 0, 0,
                (byte)(Components.Length >> 8), (byte)Components.Length,
                .. Components.SelectMany(c => new byte[] { (byte)(Precision - 1), (byte)c.Dx, (byte)c.Dy }),
            ]));
            bytes.AddRange(Marker(0x52, [(byte)(Precincts.Length > 0 ? 1 : 0), (byte)Order, 0, 1, 0, (byte)Levels, block, block, 0, 1, .. Precincts]));
            bytes.AddRange(Marker(0x5C, [0x40, .. Enumerable.Repeat((byte)(Precision << 3), 1 + (3 * Levels))]));
            bytes.AddRange(Main);
            long tiles = width == int.MaxValue ? 1 : (((long)width + tileWidth - 1) / tileWidth) * ((height + tileHeight - 1) / tileHeight);
            for (int t = 0; t < tiles; t++)
            {
                bytes.AddRange([0xFF, 0x90, 0, 10, (byte)(t >> 8), (byte)t, .. BigEndian(14 + TileHeader.Length + Data.Length), 0, 1, .. TileHeader, 0xFF, 0x93]);
                bytes.AddRange(Data);
            }

            bytes.AddRange([0xFF, 0xD9]);
            return [.. bytes];
        }
    }
}

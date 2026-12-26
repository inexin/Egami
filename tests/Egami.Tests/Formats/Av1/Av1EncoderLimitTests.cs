using Egami.Colors;
using Egami.Formats.Av1;
using Egami.Pixels;

namespace Egami.Tests.Formats.Av1;

/// <summary>
/// The AV1 encoder's and decoder's bounds: at most 64 tile columns and rows, a block hash that keeps only the places a search
/// can ask for, and a superblock row that fails releases the rows waiting for it.
/// </summary>
public class Av1EncoderLimitTests
{
    [Theory]
    [InlineData(4096, 64, 64, 1, false)]
    [InlineData(4352, 64, 68, 1, true)]
    [InlineData(64, 4352, 1, 68, true)]
    public void AFrameHasAtMost64TileColumnsAndRows(int width, int height, int columns, int rows, bool refused)
    {
        Av1SequenceHeader sequence = new Av1SequenceOptions { Width = width, Height = height }.Build().Header;
        Av1FrameParameters parameters = new()
        {
            FrameType = Av1FrameType.Key,
            Width = width,
            Height = height,
            BaseQIdx = 100,
            UniformTileSpacing = false,
            TileColWidthsSb = [.. Enumerable.Repeat(1, columns)],
            TileRowHeightsSb = [.. Enumerable.Repeat(1, rows)],
            TileSizeBytes = 1,
        };
        Av1BitWriter bits = new();
        Av1ObuWriter.FrameHeader(bits, sequence, parameters);
        byte[] header = bits.ToArray();

        if (refused)
        {
            CorruptDataException e = Assert.Throws<CorruptDataException>(() => Av1FrameHeader.Parse(header, sequence, 0, 0, "AV1", null));
            Assert.Contains("64", e.Message);
        }
        else
        {
            Av1FrameHeader parsed = Av1FrameHeader.Parse(header, sequence, 0, 0, "AV1", null);
            Assert.Equal((columns, rows), (parsed.TileCols, parsed.TileRows));
        }
    }

    [Theory]
    [InlineData(false, 8)]
    [InlineData(true, 48)]
    public void TheBlockHashTakesFewBytesAPixel(bool repeating, int bytesAPixel)
    {
        const int Width = 512, Height = 256;
        Random random = new(7);
        ushort[] luma = new ushort[Width * Height];
        for (int i = 0; i < luma.Length; i++)
        {
            // A one pixel checkerboard repeats at every place; noise repeats nowhere.
            luma[i] = (ushort)(repeating ? (((i % Width) + (i / Width)) & 1) * 255 : random.Next(256));
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        Av1BlockHash hash = new(luma, Width, Width, Height);
        long used = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(used < (long)Width * Height * bytesAPixel, $"{used / (double)(Width * Height):F1} bytes a pixel.");
        GC.KeepAlive(hash);
    }

    [Fact]
    public void TheBlockHashFindsEveryPlaceAnAlignedBlockRepeatsAt()
    {
        // A pattern that repeats every 24 samples, flat in one part.
        const int Width = 160, Height = 96;
        ushort[] luma = new ushort[Width * Height];
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                luma[(y * Width) + x] = (ushort)(x >= 128 ? 9 : ((x % 24) * 7) + ((y % 24) * (y % 24)));
            }
        }

        Av1BlockHash hash = new(luma, Width, Width, Height);
        for (int level = 0; level < 4; level++)
        {
            int size = 8 << level;
            for (int y0 = 0; y0 + size <= Height; y0 += size)
            {
                for (int x0 = 0; x0 + size <= Width; x0 += size)
                {
                    List<(int X, int Y)> expected = [];
                    bool flat = x0 >= 128;
                    for (int y = 0; y + size <= Height && !flat; y++)
                    {
                        for (int x = 0; x + size <= Width; x++)
                        {
                            if (hash.Same(level, x, y, x0, y0))
                            {
                                expected.Add((x, y));
                            }
                        }
                    }

                    List<(int X, int Y)> found = [];
                    foreach (ulong entry in hash.Find(level, hash.Hash(level, x0, y0)))
                    {
                        (int x, int y) = ((int)(entry & 0xFFFF), (int)((uint)entry >> 16));
                        if (hash.Same(level, x, y, x0, y0))
                        {
                            found.Add((x, y));
                        }
                    }

                    Assert.Equal(expected, found);
                }
            }
        }
    }

    [Theory]
    [InlineData(ChromaFormat.Yuv420, true, true)]
    [InlineData(ChromaFormat.Yuv422, true, true)]
    [InlineData(ChromaFormat.Yuv444, false, true)]
    [InlineData(ChromaFormat.Yuv444, true, false)]
    [InlineData(ChromaFormat.Yuv400, false, false)]
    public void TheSrgbIdentityCodePointsNeedFullRange444(ChromaFormat chroma, bool fullRange, bool refused)
    {
        Av1SequenceOptions options = new() { Width = 64, Height = 48, Chroma = chroma, CodePoints = new ColorCodePoints(1, 13, 0, fullRange) };

        if (refused)
        {
            ArgumentException e = Assert.Throws<ArgumentException>(() => new Av1StreamEncoder(options));
            Assert.Contains("4:4:4", e.Message);
        }
        else
        {
            using Av1StreamEncoder encoder = new(options);
            Av1SequenceHeader header = encoder.Sequence;
            Assert.Equal((chroma, fullRange), (header.Chroma, header.FullRange));
        }
    }

    [Fact]
    public void AFailedSuperblockRowReleasesTheRowsWaitingForIt()
    {
        const int Size = 192;
        Av1EncoderInput input = new()
        {
            Width = Size,
            Height = Size,
            BitDepth = 8,
            Chroma = ChromaFormat.Yuv400,
            Planes = [new ushort[Size * Size]],
        };
        Av1EncoderSettings settings = new() { Stream = true, Parallelism = 2 };
        Av1SequenceHeader sequence = Av1Encoder.SequenceFor(input);
        Av1BitWriter bits = new();
        Av1ObuWriter.FrameHeader(bits, sequence, Av1Encoder.ParametersFor(input, sequence, settings));
        Av1FrameHeader header = Av1FrameHeader.Parse(bits.ToArray(), sequence, 0, 0, "AV1", null);
        Av1Frame frame = new(header, "AV1", reconstruct: true, compact: false);

        // A table of superblock quantizers with no entries fails the row at its first superblock.
        Av1EncoderSource source = new(input, frame) { SuperblockQIndices = [], SuperblockColumns = 1 };
        Av1TileRows rows = new(frame, 0, 0);
        Av1TileEncoder encoder = new(frame, 0, 0, source, new Av1FrameDecisions(frame), settings);
        Assert.Throws<IndexOutOfRangeException>(() => encoder.EncodeRow(rows, 0));

        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(2));
        rows.WaitFor(0, rows.Columns, timeout.Token);
    }
}

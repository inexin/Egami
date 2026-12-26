using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

using Egami.Formats;
using Egami.Formats.Exr;
using Egami.Pixels;

namespace Egami.Tests.Formats.Exr;

/// <summary>Headers, chunk tables and block sizes the OpenEXR reader checks, on small hand-built files.</summary>
public class ExrLimitTests
{
    private const int UInt = 0, Half16 = 1, Float32 = 2;

    [Fact]
    public void RejectsWindowCoordinatesOutOfRange()
    {
        Builder file = new() { MinX = 0, MaxX = 0, MinY = int.MaxValue, MaxY = int.MaxValue, Channels = [("R", Half16, 1, 1)] };
        file.Chunks.Add(Builder.Line(int.MaxValue, new byte[2]));

        Assert.Throws<CorruptDataException>(() => Raster.Load(file.Build()).Dispose());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(100)]
    public void RejectsAChunkCountThatIsNotThePicturesOwn(int count)
    {
        Builder file = Lines(4);
        file.Attributes.Add(("chunkCount", "int", BitConverter.GetBytes(count)));
        byte[][] four = [.. file.Chunks];
        file.Chunks.Clear();
        for (int i = 0; i < count; i++)
        {
            file.Chunks.Add(four[i % 4]);
        }

        Assert.Throws<CorruptDataException>(() => Raster.Load(file.Build()).Dispose());
    }

    [Fact]
    public void ReportsAndClearsLinesNoChunkEntryCovers()
    {
        Builder file = Lines(4);
        file.RepeatFirstOffset = true;
        byte[] bytes = file.Build();

        using Raster<GrayF32> raster = Raster.Load<GrayF32>(bytes);

        Assert.Contains(raster.Metadata.Warnings, w => w.Id == "Exr.BlocksDamaged");
        Assert.Equal(1f, raster.GetPixel(0, 0).L);
        for (int y = 1; y < 4; y++)
        {
            Assert.Equal(0f, raster.GetPixel(0, y).L);
        }

        Assert.Throws<CorruptDataException>(() => Raster.Load(bytes, options: new ReaderOptions { Recovery = RecoveryMode.Strict }).Dispose());
    }

    [Fact]
    public void ChecksTheDataWindowWhicheverWindowIsShown()
    {
        Builder file = Lines(32, width: 32);
        file.DisplayMaxX = 0;
        file.DisplayMaxY = 0;
        EgamiContext context = new() { Limits = SafetyLimits.Default with { MaxPixels = 100 } };

        Assert.Throws<LimitExceededException>(() => Raster.Load(file.Build(), context, new ExrReaderOptions { Window = ExrWindow.Display }).Dispose());
    }

    [Fact]
    public void SizesBlockBuffersFromTheDataWindowNotTheTileHeight()
    {
        Builder file = new() { MaxX = 3, MaxY = 3, Channels = [("Y", Half16, 1, 1)], TileWidth = 4, TileHeight = 1 << 22 };
        byte[] chunk = new byte[20 + 32];
        BinaryPrimitives.WriteInt32LittleEndian(chunk.AsSpan(16), 32);
        file.Chunks.Add(chunk);
        byte[] bytes = file.Build();
        EgamiContext context = new() { MaxParallelism = 1 };

        long before = GC.GetAllocatedBytesForCurrentThread();
        Raster.Load(bytes, context).Dispose();

        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 8 << 20);
    }

    [Fact]
    public void CountsBlockBuffersAgainstTheMemoryBudget()
    {
        Builder file = new() { MaxX = 999, MaxY = 15, Compression = ExrCompression.Zip, Channels = [.. Enumerable.Range(0, 40).Select(i => ($"c{i:00}", Float32, 1, 1))] };
        file.Chunks.Add(Builder.Line(0, new byte[4]));
        EgamiContext context = new() { Limits = SafetyLimits.Default with { MaxTotalBytes = 1 << 20 } };

        Assert.Throws<LimitExceededException>(() => Raster.Load(file.Build(), context).Dispose());
    }

    [Fact]
    public void RejectsABlockTooLargeForABuffer()
    {
        Builder file = new()
        {
            MaxX = 65_534,
            MaxY = 255,
            Compression = ExrCompression.Dwab,
            Channels = [.. Enumerable.Range(0, 36).Select(i => ($"c{i:00}", Float32, 1, 1))],
        };
        file.Chunks.Add(Builder.Line(0, new byte[10]));
        EgamiContext context = new() { Limits = SafetyLimits.Default with { MaxTotalBytes = 1 << 20 } };

        LimitExceededException error = Assert.Throws<LimitExceededException>(() => Raster.Load(file.Build(), context).Dispose());

        Assert.Equal(int.MaxValue - 1024, error.Allowed);
    }

    [Fact]
    public void ConvertsLuminanceChromaWithoutWholePictureBuffers()
    {
        byte[] bytes = LumaChroma(512, 512).Build();
        EgamiContext context = new() { MaxParallelism = 1 };
        Raster.Load<RgbaF16>(bytes, context).Dispose();

        long before = GC.GetAllocatedBytesForCurrentThread();
        Raster.Load<RgbaF16>(bytes, context).Dispose();

        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 1 << 20);
    }

    [Fact]
    public void ConvertsLuminanceChromaFromAnyFirstRow()
    {
        Builder file = LumaChroma(32, 64);
        using Raster<RgbaF16> whole = Raster.Load<RgbaF16>(file.Build());
        file.DisplayMinX = 2;
        file.DisplayMaxX = 9;
        file.DisplayMinY = 33;
        file.DisplayMaxY = 52;

        using Raster<RgbaF16> part = Raster.Load<RgbaF16>(file.Build(), options: new ExrReaderOptions { Window = ExrWindow.Display });

        for (int y = 0; y < part.Height; y++)
        {
            Assert.True(MemoryMarshal.AsBytes(part.Row(y)).SequenceEqual(MemoryMarshal.AsBytes(whole.Row(y + 33).Slice(2, 8))), $"row {y}");
        }
    }

    [Fact]
    public void RejectsHuffmanCodesLongerThanTheBitBuffer()
    {
        // Lengths 1 to 56 and two of 57: a complete code. The data's one bits are the symbol with the 1-bit code.
        List<int> lengths = [.. Enumerable.Range(1, 57), 57];
        byte[] table = new byte[(lengths.Count * 6 / 8) + 1];
        for (int i = 0; i < lengths.Count * 6; i++)
        {
            if ((lengths[i / 6] >> (5 - (i % 6)) & 1) != 0)
            {
                table[i / 8] |= (byte)(0x80 >> (i % 8));
            }
        }

        byte[] block = [.. new byte[20], .. table, 0xFF];
        BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(4), (uint)lengths.Count - 1);
        BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(12), 8);

        Assert.False(ExrHuffman.Decode(block, new ushort[4]));
    }

    [Fact]
    public void RoundTripsPizWithAChannelThatHasNoLineInTheBlock()
    {
        ExrPartHeader part = new()
        {
            Info = new ExrPart { Compression = ExrCompression.Piz },
            Channels = [new ExrChannelInfo("R", ExrPixelType.Half, 1, 1, false), new ExrChannelInfo("Z", ExrPixelType.Float, 1, 64, false)],
            MaxX = 63,
            MaxY = 63,
        };
        ExrBlock block = new(part, 0, 32, 63, 63);
        byte[] raw = new byte[block.UnpackedBytes];
        for (int i = 0; i < raw.Length; i++)
        {
            raw[i] = (byte)(i % 3);
        }

        byte[] packed = new byte[raw.Length + 65536];
        int length = ExrPiz.Compress(block, raw, packed);
        byte[] decoded = new byte[raw.Length];

        Assert.True(length > 0);
        Assert.True(ExrPiz.Decompress(block, packed.AsSpan(0, length), decoded));
        Assert.Equal(raw, decoded);
    }

    /// <summary>A half Y picture, <paramref name="height"/> lines, each line's value its number plus one.</summary>
    private static Builder Lines(int height, int width = 2)
    {
        Builder file = new() { MaxX = width - 1, MaxY = height - 1, Channels = [("Y", Half16, 1, 1)] };
        for (int y = 0; y < height; y++)
        {
            byte[] line = new byte[width * 2];
            for (int x = 0; x < width; x++)
            {
                BinaryPrimitives.WriteHalfLittleEndian(line.AsSpan(x * 2), (Half)(y + 1));
            }

            file.Chunks.Add(Builder.Line(y, line));
        }

        return file;
    }

    private static Builder LumaChroma(int width, int height)
    {
        Builder file = new() { MaxX = width - 1, MaxY = height - 1, Channels = [("BY", Half16, 2, 2), ("RY", Half16, 2, 2), ("Y", Half16, 1, 1)] };
        for (int y = 0; y < height; y++)
        {
            List<byte> line = [];
            void Add(int count, Func<int, float> value)
            {
                for (int x = 0; x < count; x++)
                {
                    line.AddRange(BitConverter.GetBytes((Half)value(x)));
                }
            }

            if (y % 2 == 0)
            {
                Add(width / 2, x => ((x + y) % 7) * 0.1f);
                Add(width / 2, x => ((x * 3) + y) % 5 * -0.1f);
            }

            Add(width, x => 0.1f + (((x * 5) + (y * 3)) % 11 * 0.05f));
            file.Chunks.Add(Builder.Line(y, [.. line]));
        }

        return file;
    }

    /// <summary>A single-part OpenEXR file from its header fields and ready-made chunks.</summary>
    [Fact]
    public void StopsReadingADamagedHeaderThatMoreBytesCannotMend()
    {
        Builder file = Lines(4);
        byte[] bytes = [.. file.Build(), .. new byte[8 << 20]];
        "xhannels"u8.CopyTo(bytes.AsSpan(8));
        using CountingStream stream = new(bytes);

        Assert.Throws<CorruptDataException>(() => Raster.Load(stream).Dispose());

        Assert.True(stream.BytesRead < 1 << 20, $"{stream.BytesRead} bytes read");
    }

    [Fact]
    public void ReadsAHeaderLongerThanTheFirstReadFromAStream()
    {
        Builder file = Lines(4);
        file.Attributes.Add(("comments", "string", new byte[600_000]));
        using CountingStream stream = new(file.Build());

        using Raster raster = Raster.Load(stream);

        Assert.Equal(4, raster.Height);
    }

    [Fact]
    public void CountsAChunkTableAgainstTheMemoryBudget()
    {
        Builder file = Lines(4);
        file.MaxY = 1 << 20;
        byte[] bytes = [.. file.Build(), .. new byte[9 << 20]];
        using CountingStream stream = new(bytes);
        EgamiContext context = new() { Limits = SafetyLimits.Default with { MaxTotalBytes = 1 << 20 } };

        Assert.Throws<LimitExceededException>(() => Raster.Load(stream, context).Dispose());

        Assert.True(stream.BytesRead < 1 << 20, $"{stream.BytesRead} bytes read");
    }

    // A seekable stream that is not memory, so the reader reads the start of it, and counts what was asked for.
    private sealed class CountingStream(byte[] data) : Stream
    {
        private readonly MemoryStream _inner = new(data);

        public long BytesRead { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => true;

        public override bool CanWrite => false;

        public override long Length => _inner.Length;

        public override long Position { get => _inner.Position; set => _inner.Position = value; }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            int n = _inner.Read(buffer);
            BytesRead += n;
            return n;
        }

        public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);

        public override void Flush()
        {
        }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    internal sealed class Builder
    {
        public int MinX, MinY, MaxX, MaxY;
        public int? DisplayMinX, DisplayMinY, DisplayMaxX, DisplayMaxY;
        public int TileWidth, TileHeight;
        public bool RepeatFirstOffset;
        public ExrCompression Compression = ExrCompression.None;
        public (string Name, int Type, int XSampling, int YSampling)[] Channels = [];
        public readonly List<(string Name, string Type, byte[] Value)> Attributes = [];
        public readonly List<byte[]> Chunks = [];

        /// <summary>A scanline chunk: its line, its size and its bytes.</summary>
        public static byte[] Line(int y, byte[] data) => [.. Ints(y, data.Length), .. data];

        public byte[] Build()
        {
            MemoryStream file = new();
            file.Write(Ints(20000630, TileHeight > 0 ? 0x202 : 2));
            void Attribute(string name, string type, byte[] value)
            {
                file.Write([.. Encoding.ASCII.GetBytes(name), 0, .. Encoding.ASCII.GetBytes(type), 0, .. Ints(value.Length), .. value]);
            }

            Attribute("channels", "chlist", [.. Channels.SelectMany(c => (byte[])[.. Encoding.ASCII.GetBytes(c.Name), 0, .. Ints(c.Type, 0, c.XSampling, c.YSampling)]), 0]);
            Attribute("compression", "compression", [(byte)Compression]);
            Attribute("dataWindow", "box2i", Ints(MinX, MinY, MaxX, MaxY));
            Attribute("displayWindow", "box2i", Ints(DisplayMinX ?? MinX, DisplayMinY ?? MinY, DisplayMaxX ?? MaxX, DisplayMaxY ?? MaxY));
            if (TileHeight > 0)
            {
                Attribute("tiles", "tiledesc", [.. Ints(TileWidth, TileHeight), 0]);
            }

            foreach ((string name, string type, byte[] value) in Attributes)
            {
                Attribute(name, type, value);
            }

            file.WriteByte(0);
            long first = file.Length + (8L * Chunks.Count), offset = first;
            foreach (byte[] chunk in Chunks)
            {
                file.Write(BitConverter.GetBytes(RepeatFirstOffset ? first : offset));
                offset += chunk.Length;
            }

            foreach (byte[] chunk in Chunks)
            {
                file.Write(chunk);
            }

            return file.ToArray();
        }

        private static byte[] Ints(params int[] values)
        {
            byte[] bytes = new byte[values.Length * 4];
            for (int i = 0; i < values.Length; i++)
            {
                BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(i * 4), values[i]);
            }

            return bytes;
        }
    }
}

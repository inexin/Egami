using System.Buffers.Binary;

using Egami.Formats;
using Egami.Formats.Tiff;
using Egami.Pixels;

namespace Egami.Tests.Formats.Tiff;

/// <summary>What a TIFF's directories, strips and pointers may cost, and what a reduced 1-bit page saves as.</summary>
public class TiffBoundsTests
{
    private const int Short = 3;
    private const int Long = 4;
    private const int Ifd = 13;

    [Fact]
    public void AStripBufferPastTheMemoryBudgetIsRefused()
    {
        byte[] data = Separated(width: 500, height: 500, samples: 1024, rowsPerStrip: 500, compression: 8, packed: []);
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxTotalBytes = 100 << 20 } };

        LimitExceededException e = Assert.Throws<LimitExceededException>(() => InkRaster.Load(new MemoryStream(data), context: context));
        Assert.Equal(nameof(SafetyLimits.MaxTotalBytes), e.LimitName);
    }

    [Fact]
    public void AStripIsNotReadPastWhatItsRowsCanTake()
    {
        byte[] packed = new byte[1 << 20];
        packed.AsSpan().Fill(0x80);
        byte[] data = Separated(width: 1, height: 500, samples: 4, rowsPerStrip: 1, compression: 32773, packed);
        CountingStream stream = new(data);

        long before = GC.GetAllocatedBytesForCurrentThread();
        using InkRaster ink = InkRaster.Load(stream);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(500, ink.Height);
        Assert.True(allocated < 32 << 20, $"{allocated:N0} bytes allocated");
        Assert.True(stream.BytesRead < 8 << 20, $"{stream.BytesRead:N0} bytes read");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(32773)]
    public void APageStripIsNotReadPastWhatItsRowsCanTake(int compression)
    {
        const int Strips = 200;
        byte[] data = Build(file =>
        {
            uint block = file.Data(new byte[1 << 20]);
            uint[] offsets = [.. Enumerable.Repeat(block, Strips)];
            uint[] counts = [.. Enumerable.Repeat(1u << 20, Strips)];
            return file.Directory(0, [(256, Long, [1]), (257, Long, [Strips]), (258, Short, [8]), (259, Short, [(uint)compression]),
                (262, Short, [1]), (266, Short, [2]), (273, Long, offsets), (277, Short, [1]), (278, Long, [1]), (279, Long, counts)]);
        });
        CountingStream stream = new(data);

        using Raster raster = Raster.Load(stream);

        Assert.Equal(Strips, raster.Height);
        Assert.True(stream.BytesRead < 8 << 20, $"{stream.BytesRead:N0} bytes read");
    }

    [Fact]
    public void OverlappingDirectoriesAreNotAllKept()
    {
        const int Count = 200, Entries = 4096, Step = 12;
        int link = 2 + (Entries * 12);
        byte[] data = new byte[8 + (Count * Step) + link + 4];
        "II*\0"u8.CopyTo(data);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), 8);
        for (int i = 0; i < Count; i++)
        {
            int at = 8 + (i * Step);
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(at), Entries);
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(at + link), i + 1 < Count ? at + Step : 0);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        Exception? e = Record.Exception(() => Raster.Probe(data));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(e is null or CorruptDataException, e?.ToString());
        Assert.True(allocated < 4 << 20, $"{allocated:N0} bytes allocated");
    }

    [Fact]
    public void ASharedPointerArrayIsWalkedOnce()
    {
        byte[] data = Edited(file =>
        {
            uint pointers = file.Data(new byte[65536 * 4]);
            uint table = file.Table([.. Enumerable.Range(0, 200).Select(i => (40000 + i, Ifd, 65536u, pointers))]);
            return [(34665, Long, [table])];
        });

        long before = GC.GetAllocatedBytesForCurrentThread();
        Edit(data);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(allocated < 32 << 20, $"{allocated:N0} bytes allocated");
    }

    [Fact]
    public void ASharedStripArrayIsWalkedOnce()
    {
        const int Strips = 1 << 20;
        byte[] data = Edited(file =>
        {
            uint offsets = file.Data(new byte[Strips * 2]);
            uint[] subs = [.. Enumerable.Range(0, 100).Select(_ => file.Table([(273, Short, (uint)Strips, offsets)]))];
            return [(330, Long, subs)];
        });
        CountingStream stream = new(data);

        using MemoryStream destination = new();
        Raster.EditMetadata(stream, destination, m => m.SetCopyright("Ada"));

        Assert.True(stream.BytesRead < 4L * data.Length, $"{stream.BytesRead:N0} bytes read");
    }

    [Fact]
    public void ArraysThatOverlapPastTheFilesSizeAreRefused()
    {
        const int Strips = 1 << 18;
        byte[] data = Edited(file =>
        {
            uint offsets = file.Data(new byte[(Strips * 2) + 200]);
            uint[] subs = [.. Enumerable.Range(0, 100).Select(i => file.Table([(273, Short, (uint)Strips, offsets + (uint)(i * 2))]))];
            return [(330, Long, subs)];
        });

        Assert.Throws<CorruptDataException>(() => Edit(data));
    }

    [Fact]
    public void AReducedFaxPageSavesItsGrays()
    {
        using Raster<Gray8> page = Raster.Create<Gray8>(32, 32);
        for (int y = 0; y < 32; y++)
        {
            for (int x = 0; x < 32; x++)
            {
                page.Row(y)[x] = new Gray8((byte)(((x + y) & 1) * 255));
            }
        }

        byte[] fax = Saved(page, new TiffWriterOptions { Compression = TiffCompression.CcittGroup4 });
        using Raster<Gray8> small = Raster.Load<Gray8>(fax, options: new ReaderOptions { MinimumSize = new Size(16, 16) });
        Assert.InRange(small.Row(0)[0].L, 100, 155);

        using Raster<Gray8> back = Raster.Load<Gray8>(Saved(small, null));

        Assert.Equal(small.Row(0).ToArray(), back.Row(0).ToArray());
    }

    [Fact]
    public void AFaxPageDrawnOnSavesItsGrays()
    {
        using Raster<Gray8> page = Raster.Create<Gray8>(16, 16);
        byte[] fax = Saved(page, new TiffWriterOptions { Compression = TiffCompression.CcittGroup4 });
        using Raster<Gray8> loaded = Raster.Load<Gray8>(fax);
        loaded.Row(0)[0] = new Gray8(90);

        using Raster<Gray8> back = Raster.Load<Gray8>(Saved(loaded, null));

        Assert.Equal(90, back.Row(0)[0].L);
    }

    [Fact]
    public void AnUntouchedFaxPageStaysFaxCompressed()
    {
        using Raster<Gray8> page = Raster.Create<Gray8>(16, 16);
        byte[] fax = Saved(page, new TiffWriterOptions { Compression = TiffCompression.CcittGroup4 });
        using Raster<Gray8> loaded = Raster.Load<Gray8>(fax);

        using Raster back = Raster.Load(Saved(loaded, null));

        Assert.Equal(TiffCompression.CcittGroup4, Assert.IsType<TiffDetails>(back.Metadata.FormatDetails).Compression);
    }

    private static byte[] Saved(Raster raster, TiffWriterOptions? options)
    {
        using MemoryStream stream = new();
        raster.Save(stream, TiffFormat.Info, options);
        return stream.ToArray();
    }

    private static void Edit(byte[] data)
    {
        using MemoryStream destination = new();
        Raster.EditMetadata(new MemoryStream(data), destination, m => m.SetCopyright("Ada"));
    }

    /// <summary>A separated TIFF whose strips all share one run of packed bytes.</summary>
    private static byte[] Separated(int width, int height, int samples, int rowsPerStrip, int compression, byte[] packed)
    {
        return Build(file =>
        {
            uint block = file.Data(packed);
            int strips = (height + rowsPerStrip - 1) / rowsPerStrip;
            uint[] offsets = [.. Enumerable.Repeat(block, strips)];
            uint[] counts = [.. Enumerable.Repeat((uint)packed.Length, strips)];
            return file.Directory(0, [(256, Long, [(uint)width]), (257, Long, [(uint)height]), (258, Short, [8]), (259, Short, [(uint)compression]),
                (262, Short, [5]), (273, Long, offsets), (277, Short, [(uint)samples]), (278, Long, [(uint)rowsPerStrip]), (279, Long, counts), (334, Short, [4])]);
        });
    }

    /// <summary>A 1×1 gray page with the tags <paramref name="extra"/> adds, for a metadata edit.</summary>
    private static byte[] Edited(Func<Writer, (int, int, uint[])[]> extra)
    {
        return Build(file =>
        {
            uint pixel = file.Data([0]);
            (int, int, uint[])[] more = extra(file);
            (int, int, uint[])[] tags = [(256, Long, [1]), (257, Long, [1]), (258, Short, [8]), (259, Short, [1]),
                (262, Short, [1]), (273, Long, [pixel]), (277, Short, [1]), (278, Long, [1]), (279, Long, [1]), .. more];
            return file.Directory(0, [.. tags.OrderBy(t => t.Item1)]);
        });
    }

    private static byte[] Build(Func<Writer, uint> directory)
    {
        using Writer writer = new();
        uint first = directory(writer);
        byte[] data = writer.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), first);
        return data;
    }

    /// <summary>A little-endian classic TIFF written front to back.</summary>
    private sealed class Writer : IDisposable
    {
        private readonly MemoryStream _stream = new();

        public Writer() => _stream.Write([(byte)'I', (byte)'I', 42, 0, 0, 0, 0, 0]);

        public byte[] ToArray() => _stream.ToArray();

        public void Dispose() => _stream.Dispose();

        public uint Data(byte[] data)
        {
            if ((_stream.Length & 1) != 0)
            {
                _stream.WriteByte(0);
            }

            uint at = (uint)_stream.Length;
            _stream.Write(data);
            return at;
        }

        /// <summary>A directory of entries that give their count and their value or offset as they stand.</summary>
        public uint Table((int Tag, int Type, uint Count, uint Field)[] entries, uint next = 0)
        {
            byte[] table = new byte[2 + (entries.Length * 12) + 4];
            BinaryPrimitives.WriteUInt16LittleEndian(table, (ushort)entries.Length);
            for (int i = 0; i < entries.Length; i++)
            {
                Span<byte> entry = table.AsSpan(2 + (i * 12), 12);
                BinaryPrimitives.WriteUInt16LittleEndian(entry, (ushort)entries[i].Tag);
                BinaryPrimitives.WriteUInt16LittleEndian(entry[2..], (ushort)entries[i].Type);
                BinaryPrimitives.WriteUInt32LittleEndian(entry[4..], entries[i].Count);
                BinaryPrimitives.WriteUInt32LittleEndian(entry[8..], entries[i].Field);
            }

            BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(table.Length - 4), next);
            return Data(table);
        }

        public uint Directory(uint next, (int Tag, int Type, uint[] Values)[] tags)
        {
            var entries = new (int, int, uint, uint)[tags.Length];
            for (int i = 0; i < tags.Length; i++)
            {
                (int tag, int type, uint[] values) = tags[i];
                int size = type == Short ? 2 : 4;
                byte[] bytes = new byte[Math.Max(4, values.Length * size)];
                for (int v = 0; v < values.Length; v++)
                {
                    if (size == 2)
                    {
                        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(v * 2), (ushort)values[v]);
                    }
                    else
                    {
                        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(v * 4), values[v]);
                    }
                }

                entries[i] = (tag, type, (uint)values.Length, values.Length * size <= 4 ? BinaryPrimitives.ReadUInt32LittleEndian(bytes) : Data(bytes));
            }

            return Table(entries, next);
        }
    }
}

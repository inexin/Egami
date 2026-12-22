using System.Buffers;
using System.Collections.Concurrent;

using Egami.Formats.Avif;
using Egami.Pixels;

namespace Egami.Tests.Formats.Avif;

public class AvifMemoryTests
{
    [Fact]
    public void FilterScratchBuffersComeFromTheContextsMemory()
    {
        using MemoryStream file = new();
        using (Raster<Rgb8> image = Raster.Create<Rgb8>(256, 192))
        {
            Random random = new(1);
            for (int y = 0; y < image.Height; y++)
            {
                Span<Rgb8> row = image.Row(y);
                for (int x = 0; x < row.Length; x++)
                {
                    row[x] = new Rgb8((byte)(x + random.Next(32)), (byte)(y + random.Next(32)), (byte)(x * y));
                }
            }

            image.Save(file, AvifFormat.Info, new AvifWriterOptions { Quality = 40 });
        }

        Recording source = new();
        file.Position = 0;
        using (Raster.Load(file, context: new EgamiContext { Memory = source }))
        {
        }

        // The CDEF's copy of the 16-bit luma plane, and the deblocking filter's 4 bytes for each luma 4x4 unit.
        Assert.Contains(256 * 192 * 2, source.Sizes);
        Assert.Contains(64 * 48 * 4, source.Sizes);
        Assert.Equal(0, source.Live);
    }

    private sealed class Recording : IPixelMemorySource
    {
        private int _live;

        public int MaxBlockBytes => PooledPixelMemorySource.Shared.MaxBlockBytes;

        public ConcurrentBag<int> Sizes { get; } = [];

        public int Live => _live;

        public IMemoryOwner<byte> Allocate(int byteLength, ClearMode clear)
        {
            Sizes.Add(byteLength);
            Interlocked.Increment(ref _live);
            return new Block(this, PooledPixelMemorySource.Shared.Allocate(byteLength, clear));
        }

        private sealed class Block(Recording owner, IMemoryOwner<byte> inner) : IMemoryOwner<byte>
        {
            private int _disposed;

            public Memory<byte> Memory => inner.Memory;

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0)
                {
                    inner.Dispose();
                    Interlocked.Decrement(ref owner._live);
                }
            }
        }
    }
}

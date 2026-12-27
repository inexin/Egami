using System.Buffers;
using System.Text;

using Egami.Pixels;

namespace Egami.Formats.Extended.Tests;

/// <summary>XPM under lowered limits, and what a refused file leaves behind.</summary>
public class XpmLimitTests
{
    private static readonly EgamiContext Context = new EgamiContext().WithXpm();

    [Fact]
    public void AFileWithAColorForEveryPixelLoadsAtItsPixelLimit()
    {
        const int Width = 400;
        const int Height = 250;
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(Width, Height);
        for (int y = 0; y < Height; y++)
        {
            Span<Rgb8> row = raster.Row(y);
            for (int x = 0; x < Width; x++)
            {
                int n = (y * Width) + x;
                row[x] = new Rgb8((byte)(n >> 16), (byte)(n >> 8), (byte)n);
            }
        }

        using MemoryStream stream = new();
        raster.Save(stream, Xpm.XpmFormat.Info);
        EgamiContext limited = Context with { Limits = SafetyLimits.Default with { MaxPixels = Width * Height } };
        using Raster<Rgb8> loaded = Raster.Load<Rgb8>(stream.ToArray(), limited);
        for (int y = 0; y < Height; y++)
        {
            Assert.True(raster.Row(y).SequenceEqual(loaded.Row(y)), $"Row {y}.");
        }
    }

    [Theory]
    [InlineData("\"4 4 3 1\",\n\". c black\",\n\"# c white\",\n};", RecoveryMode.Lenient)]
    [InlineData("\"1 1 1 1\",\n\". c no-such-color\",\n\".\"\n};", RecoveryMode.Strict)]
    public void ARefusedColorTableReturnsItsMemory(string body, RecoveryMode recovery)
    {
        CountingSource source = new();
        EgamiContext context = Context with { Memory = source };
        byte[] data = Encoding.ASCII.GetBytes("/* XPM */\nstatic char *x[] = {\n" + body);

        Assert.Throws<CorruptDataException>(() => Raster.Load(data, context, new ReaderOptions { Recovery = recovery }));
        Assert.Equal(source.Allocated, source.Returned);
    }

    private sealed class CountingSource : IPixelMemorySource
    {
        public int Allocated { get; private set; }

        public int Returned { get; private set; }

        public int MaxBlockBytes => PooledPixelMemorySource.Shared.MaxBlockBytes;

        public IMemoryOwner<byte> Allocate(int byteLength, ClearMode clear)
        {
            Allocated++;
            return new Block(this, PooledPixelMemorySource.Shared.Allocate(byteLength, clear));
        }

        private sealed class Block(CountingSource owner, IMemoryOwner<byte> inner) : IMemoryOwner<byte>
        {
            private bool _disposed;

            public Memory<byte> Memory => inner.Memory;

            public void Dispose()
            {
                if (!_disposed)
                {
                    _disposed = true;
                    owner.Returned++;
                    inner.Dispose();
                }
            }
        }
    }
}

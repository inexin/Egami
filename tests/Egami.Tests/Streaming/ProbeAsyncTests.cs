using Egami.Formats;
using Egami.Formats.Gif;
using Egami.Formats.Tiff;
using Egami.Pixels;

namespace Egami.Tests.Streaming;

/// <summary>ProbeAsync says of a file longer than its first read what Probe says of it.</summary>
public class ProbeAsyncTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ADirectoryAfterThePixelsIsFound()
    {
        byte[] data = Tiff(1);
        RasterInfo expected = Raster.Probe(data);

        using AsyncOnlyStream seekable = new(data);
        RasterInfo info = await Raster.ProbeAsync(seekable, cancellationToken: Ct);
        Assert.Equal((expected.Width, expected.Height, expected.FrameCount), (info.Width, info.Height, info.FrameCount));
        Assert.InRange(seekable.Position, 0, data.Length);

        info = await Raster.ProbeAsync(new AsyncTests.TrickleStream(data, 4096), cancellationToken: Ct);
        Assert.Equal((expected.Width, expected.Height), (info.Width, info.Height));
    }

    [Fact]
    public async Task ImagesPastTheFirstReadAreCounted()
    {
        byte[] data = Tiff(4);
        RasterInfo info = await Raster.ProbeAsync(new MemoryStream(data), cancellationToken: Ct);
        Assert.Equal(Raster.Probe(data).ImageCount, info.ImageCount);
        Assert.Equal(4, info.ImageCount);
    }

    [Fact]
    public async Task ScatteredDirectoriesCostWhatTheyHold()
    {
        // Twelve pages of 400 KB, each directory behind its pixels, probed with a budget of one megabyte.
        Raster[] pages = [.. Enumerable.Range(0, 12).Select(_ => Raster.Create(640, 640, new Gray8(7)))];
        using MemoryStream file = new();
        Raster.SaveAll(pages, file, TiffFormat.Info, new TiffWriterOptions { Compression = TiffCompression.None });
        foreach (Raster page in pages)
        {
            page.Dispose();
        }

        byte[] data = file.ToArray();
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxTotalBytes = 1 << 20 } };

        RasterInfo info = await Raster.ProbeAsync(new MemoryStream(data), context, cancellationToken: Ct);

        Assert.Equal(12, info.ImageCount);
        Assert.Equal(Raster.Probe(data, context).ImageCount, info.ImageCount);
    }

    [Fact]
    public async Task ManyPagesDoNotTakeAReadEach()
    {
        // 100 pages of 360 KB, each directory behind its pixels.
        using Raster<Gray8> page = Raster.Create(600, 600, new Gray8(7));
        using MemoryStream file = new();
        Raster.SaveAll(Enumerable.Repeat<Raster>(page, 100).ToArray(), file, TiffFormat.Info, new TiffWriterOptions { Compression = TiffCompression.None });
        using AsyncOnlyStream stream = new(file.ToArray());

        RasterInfo info = await Raster.ProbeAsync(stream, cancellationToken: Ct);

        Assert.Equal(100, info.ImageCount);
        Assert.InRange(stream.Reads, 1, 60);
    }

    [Fact]
    public async Task ReadingAheadLeavesRoomForWhatLiesFurtherOn()
    {
        // Sixty pages of 100 KB, each directory behind its pixels, probed with nine tenths of the file's length to spend.
        using Raster<Gray8> page = Raster.Create(320, 320, new Gray8(7));
        using MemoryStream file = new();
        Raster.SaveAll(Enumerable.Repeat<Raster>(page, 60).ToArray(), file, TiffFormat.Info, new TiffWriterOptions { Compression = TiffCompression.None });
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxTotalBytes = file.Length * 9 / 10 } };

        RasterInfo info = await Raster.ProbeAsync(new MemoryStream(file.ToArray()), context, cancellationToken: Ct);

        Assert.Equal(60, info.ImageCount);
    }

    [Theory]
    [InlineData(1.02, true)]
    [InlineData(0.9, false)]
    public async Task AFileReadInOrderNearTheLimitTakesFewReads(double room, bool fits)
    {
        // A GIF of noise, whose frames are counted by reading it to its end.
        using Raster<Rgba8> noise = Raster.Create<Rgba8>(1000, 1000);
        Random random = new(1);
        for (int i = 0; i < 4; i++)
        {
            Frame<Rgba8> frame = i == 0 ? noise.Frames[0] : noise.Frames.Add(noise.Frames[0]);
            for (int y = 0; y < noise.Height; y++)
            {
                random.NextBytes(System.Runtime.InteropServices.MemoryMarshal.AsBytes(frame.Row(y)));
            }
        }

        using MemoryStream file = new();
        noise.Save(file, GifFormat.Info);
        using AsyncOnlyStream stream = new(file.ToArray());
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxTotalBytes = (long)(file.Length * room) } };

        if (fits)
        {
            Assert.Equal(4, (await Raster.ProbeAsync(stream, context, cancellationToken: Ct)).FrameCount);
        }
        else
        {
            await Assert.ThrowsAsync<LimitExceededException>(() => Raster.ProbeAsync(stream, context, cancellationToken: Ct));
        }

        Assert.InRange(stream.Reads, 1, 20);
    }

    [Fact]
    public async Task AFooterAtTheEndIsRead()
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(300, 300);
        Random random = new(1);
        for (int y = 0; y < raster.Height; y++)
        {
            random.NextBytes(System.Runtime.InteropServices.MemoryMarshal.AsBytes(raster.Row(y)));
        }

        raster.Metadata.Exif = new Egami.Metadata.ExifData();
        raster.Metadata.Exif.Set(Egami.Metadata.ExifKey.Artist, "someone");
        using MemoryStream file = new();
        raster.Save(file, "tga");
        byte[] data = file.ToArray();
        Assert.True(data.Length > 100_000);

        RasterInfo info = await Raster.ProbeAsync(new MemoryStream(data), cancellationToken: Ct);
        Assert.True(Raster.Probe(data).HasMetadata);
        Assert.True(info.HasMetadata);
    }

    [Fact]
    public async Task ADamagedLongFileStillThrows()
    {
        byte[] data = Tiff(1);
        BitConverter.GetBytes(data.Length + 10).CopyTo(data, 4);
        await Assert.ThrowsAsync<CorruptDataException>(() => Raster.ProbeAsync(new MemoryStream(data), cancellationToken: Ct));
    }

    private static byte[] Tiff(int images)
    {
        Raster[] rasters = [.. Enumerable.Range(0, images).Select(_ => Raster.Create(300, 300, new Rgb8(1, 2, 3)))];
        using MemoryStream file = new();
        Raster.SaveAll(rasters, file, TiffFormat.Info, new TiffWriterOptions { Compression = TiffCompression.None });
        foreach (Raster raster in rasters)
        {
            raster.Dispose();
        }

        return file.ToArray();
    }

    // Seekable, and readable only asynchronously.
    private sealed class AsyncOnlyStream : MemoryStream
    {
        private readonly byte[] _data;

        public AsyncOnlyStream(byte[] data)
            : base(data, writable: false)
        {
            _data = data;
        }

        public int Reads { get; private set; }

        public override int Read(byte[] buffer, int offset, int count) => throw new InvalidOperationException();

        public override int Read(Span<byte> buffer) => throw new InvalidOperationException();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Reads++;
            int n = (int)Math.Min(buffer.Length, Length - Position);
            _data.AsSpan((int)Position, n).CopyTo(buffer.Span);
            Position += n;
            return ValueTask.FromResult(n);
        }
    }
}

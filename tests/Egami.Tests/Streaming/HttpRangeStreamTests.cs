using System.Net;
using System.Net.Http.Headers;

using Egami.Formats;
using Egami.Formats.Png;
using Egami.Formats.Tiff;
using Egami.Pixels;
using Egami.Streaming;

namespace Egami.Tests.Streaming;

/// <summary>
/// COG stage C: <see cref="HttpRangeStream"/> reads a file over HTTP range requests, and a Cloud Optimized GeoTIFF's header, one
/// window or one overview come in a few requests, served here by a fake handler that counts them.
/// </summary>
public sealed class HttpRangeStreamTests
{
    private static readonly Uri Address = new("https://maps.example/dem-cog.tif");

    private static readonly Lazy<byte[]> Cog = new(() => MakeCog(6000, 5000));

    [Fact]
    public void ProbeTakesOneRequest()
    {
        Server server = new(Cog.Value);
        using HttpRangeStream stream = server.Open();
        RasterInfo info = Raster.Probe(stream);
        Assert.Equal((6000, 5000), (info.Width, info.Height));
        Assert.Equal(1, stream.RequestCount);
        Assert.Equal(1, server.Requests);
    }

    [Theory]
    [InlineData(1024, 1536, 2)]
    [InlineData(1000, 1400, 3)]
    public void AWindowTakesAtMostThreeRequests(int x, int y, int requests)
    {
        Server server = new(Cog.Value);
        ReaderOptions window = new() { Region = new Rect(x, y, 512, 512) };
        using HttpRangeStream stream = server.Open();
        using Raster<Gray8> remote = Raster.Load<Gray8>(stream, null, window);
        Assert.Equal(requests, stream.RequestCount);
        Assert.True(stream.BytesReceived < Cog.Value.Length / 20, $"{stream.BytesReceived} of {Cog.Value.Length} bytes");

        using Raster<Gray8> local = Raster.Load<Gray8>(new MemoryStream(Cog.Value), null, window);
        AssertSame(local, remote);
    }

    [Fact]
    public void AnOverviewComesInItsOwnRequests()
    {
        Server server = new(Cog.Value);
        ReaderOptions small = new() { MinimumSize = new Size(300, 250) };
        using HttpRangeStream stream = server.Open();
        using Raster<Gray8> remote = Raster.Load<Gray8>(stream, null, small);
        using Raster<Gray8> local = Raster.Load<Gray8>(new MemoryStream(Cog.Value), null, small);
        AssertSame(local, remote);

        // The 375 × 313 overview is one tile, the first data after the IFDs: the first request may hold it, else a second does.
        Assert.Equal((375, 313), (remote.Width, remote.Height));
        Assert.InRange(stream.RequestCount, 1, 2);
    }

    [Fact]
    public async Task AsyncLoadsReadOnlyWhatTheyNeed()
    {
        Server server = new(Cog.Value);
        ReaderOptions window = new() { Region = new Rect(2048, 2048, 512, 512) };
        await using HttpRangeStream stream = await HttpRangeStream.OpenAsync(Address, server.Client, TestContext.Current.CancellationToken);
        Assert.Equal(1, stream.RequestCount);
        Assert.Equal(Cog.Value.Length, stream.Length);
        using Raster<Gray8> remote = await Raster.LoadAsync<Gray8>(stream, null, window, TestContext.Current.CancellationToken);
        Assert.Equal(2, stream.RequestCount);

        RasterInfo info = await Raster.ProbeAsync(stream, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(6000, info.Width);
        Assert.Equal(2, stream.RequestCount);

        using RasterDecoder decoder = await RasterDecoder.OpenAsync(stream, null, window, TestContext.Current.CancellationToken);
        using Raster<Gray8> rows = Raster.Create<Gray8>(512, 512);
        Assert.NotNull(await decoder.ReadFrameAsync(rows, TestContext.Current.CancellationToken));
        AssertSame(remote, rows);
        Assert.Equal(2, stream.RequestCount);
    }

    [Fact]
    public void ReadsSeeksAndEnds()
    {
        byte[] file = [.. Enumerable.Range(0, 100_000).Select(i => (byte)(i * 7))];
        Server server = new(file);
        using HttpRangeStream stream = server.Open();
        Assert.True(stream.CanRead && stream.CanSeek && !stream.CanWrite);
        stream.Position = 50_000;
        byte[] part = new byte[10];
        Assert.Equal(10, stream.Read(part));
        Assert.Equal(file.AsSpan(50_000, 10).ToArray(), part);
        Assert.Equal(99_990, stream.Seek(-10, SeekOrigin.End));
        Assert.Equal(10, stream.Read(new byte[20]));
        Assert.Equal(0, stream.Read(new byte[20]));

        // Read from start to end, the requests grow: 16, 32, 64 KB and so on.
        stream.Position = 0;
        using MemoryStream copy = new();
        stream.CopyTo(copy);
        Assert.Equal(file, copy.ToArray());
        Assert.True(stream.RequestCount <= 5, $"{stream.RequestCount} requests");
        Assert.Throws<NotSupportedException>(() => stream.Write([1], 0, 1));
        Assert.Throws<NotSupportedException>(() => stream.SetLength(1));
    }

    [Fact]
    public void APngReadsFromStartToEnd()
    {
        using Raster<Rgb8> image = Raster.Create<Rgb8>(700, 500);
        for (int y = 0; y < image.Height; y++)
        {
            Span<Rgb8> row = image.Row(y);
            for (int x = 0; x < row.Length; x++)
            {
                row[x] = new Rgb8((byte)(x * 13), (byte)(y * 7), (byte)(x ^ y));
            }
        }

        using MemoryStream png = new();
        image.Save(png, PngFormat.Info);
        Server server = new(png.ToArray());
        using HttpRangeStream stream = server.Open();
        using Raster<Rgb8> loaded = Raster.Load<Rgb8>(stream);
        AssertSame(image, loaded);
        Assert.True(stream.RequestCount < 10, $"{stream.RequestCount} requests for {png.Length} bytes");
    }

    [Fact]
    public void AServerThatIgnoresRangeServesASmallFileWhole()
    {
        byte[] file = [.. Enumerable.Range(0, 40_000).Select(i => (byte)i)];
        Server server = new(file) { IgnoreRange = true };
        using HttpRangeStream stream = server.Open();
        Assert.Equal(40_000, stream.Length);
        stream.Position = 30_000;
        byte[] part = new byte[100];
        Assert.Equal(100, stream.Read(part));
        Assert.Equal(file.AsSpan(30_000, 100).ToArray(), part);
        Assert.Equal(1, stream.RequestCount);
    }

    [Fact]
    public void AServerThatIgnoresRangeRefusesALargeFile()
    {
        Server server = new(new byte[(int)HttpRangeStream.WholeFileLimit + 1]) { IgnoreRange = true };
        using HttpRangeStream stream = server.Open();
        NotSupportedException e = Assert.Throws<NotSupportedException>(() => stream.Read(new byte[10]));
        Assert.Contains("does not answer range requests", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AFileChangedOnTheServerIsAnError()
    {
        byte[] file = new byte[200_000];
        Server server = new(file) { ETag = "\"v1\"" };
        using HttpRangeStream stream = server.Open();
        Assert.Equal(1, stream.Read(new byte[1]));
        server.ETag = "\"v2\"";
        stream.Position = 150_000;
        IOException e = Assert.Throws<IOException>(() => stream.Read(new byte[10]));
        Assert.Contains("changed on the server", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FailuresAreIOExceptions()
    {
        Server missing = new([]) { Status = HttpStatusCode.NotFound };
        using HttpRangeStream stream = missing.Open();
        IOException e = Assert.Throws<IOException>(() => stream.Read(new byte[10]));
        Assert.Contains("404", e.Message, StringComparison.Ordinal);

        // A server that gives no length cannot be read at offsets.
        Server unknown = new(new byte[100]) { HideLength = true };
        using HttpRangeStream noLength = unknown.Open();
        Assert.Throws<IOException>(() => noLength.Length);

        // A response with other bytes than those asked for.
        Server wrong = new(new byte[100_000]) { ShiftRanges = 5 };
        using HttpRangeStream shifted = wrong.Open();
        shifted.Position = 80_000;
        Assert.Throws<IOException>(() => shifted.Read(new byte[10]));

        // More bytes than the first request asked for.
        Server more = new(new byte[100_000]) { AnswerToTheEnd = true };
        using HttpRangeStream longer = more.Open();
        Assert.Throws<IOException>(() => longer.Read(new byte[10]));

        // A body cut short.
        Server cut = new(new byte[100_000]) { CutBodies = true };
        using HttpRangeStream cutShort = cut.Open();
        Assert.Throws<IOException>(() => cutShort.Read(new byte[10]));

        Assert.Throws<ArgumentException>(() => new HttpRangeStream(new Uri("ftp://example/x.tif")));
        Assert.Throws<ArgumentException>(() => new HttpRangeStream(new Uri("x.tif", UriKind.Relative)));
    }

    [Fact]
    public async Task ReadsHonourCancellation()
    {
        Server server = new(new byte[100_000]);
        await using HttpRangeStream stream = server.Open();
        using CancellationTokenSource cancel = new();
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await stream.ReadAtLeastAsync(new byte[10], 10, cancellationToken: cancel.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Raster.LoadAsync(stream, cancellationToken: cancel.Token));
        Assert.Equal(0, stream.RequestCount);
    }

    [Fact]
    public void AnEmptyFileHasNoBytes()
    {
        Server server = new([]);
        using HttpRangeStream stream = server.Open();
        Assert.Equal(0, stream.Length);
        Assert.Equal(0, stream.Read(new byte[10]));
    }

    private static void AssertSame<TPixel>(Raster<TPixel> expected, Raster<TPixel> actual)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        Assert.Equal((expected.Width, expected.Height), (actual.Width, actual.Height));
        for (int y = 0; y < expected.Height; y++)
        {
            Assert.True(expected.Row(y).SequenceEqual(actual.Row(y)), $"row {y}");
        }
    }

    private static byte[] MakeCog(int width, int height)
    {
        using Raster<Gray8> image = Raster.Create<Gray8>(width, height);
        uint state = 12345;
        for (int y = 0; y < height; y++)
        {
            Span<Gray8> row = image.Row(y);
            for (int x = 0; x < width; x++)
            {
                state = (state * 1664525) + 1013904223;
                row[x] = new Gray8((byte)((x / 7) + (y / 5) + (state >> 29)));
            }
        }

        using MemoryStream file = new();
        image.Save(file, TiffFormat.Info, new TiffWriterOptions { CloudOptimized = true, Compression = TiffCompression.Deflate });
        return file.ToArray();
    }

    [Fact]
    public async Task MovingToTheNextFrameOfARemoteImageTakesTheToken()
    {
        using Raster<Rgb8> animation = Raster.Create<Rgb8>(4, 4);
        animation.Frames.Add(animation.Frames[0]);
        using MemoryStream gif = new();
        animation.Save(gif, Egami.Formats.Gif.GifFormat.Info);
        Server server = new(gif.ToArray());
        using HttpRangeStream stream = server.Open();
        using RasterDecoder decoder = await RasterDecoder.OpenAsync(stream, cancellationToken: TestContext.Current.CancellationToken);
        using CancellationTokenSource cancel = new();
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await decoder.NextFrameAsync(cancel.Token));
    }

    /// <summary>A web server in a handler: it answers range requests on one file and counts them.</summary>
    private sealed class Server(byte[] file) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        public bool IgnoreRange { get; init; }

        public bool HideLength { get; init; }

        public bool CutBodies { get; init; }

        public int ShiftRanges { get; init; }

        public bool AnswerToTheEnd { get; init; }

        public HttpStatusCode? Status { get; init; }

        public string? ETag { get; set; }

        public HttpClient Client => new(this, disposeHandler: false);

        public HttpRangeStream Open() => new(Address, Client);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests++;
            HttpResponseMessage response = new(Status ?? HttpStatusCode.OK);
            if (Status is not null)
            {
                response.Content = new ByteArrayContent([]);
                return Task.FromResult(response);
            }

            if (ETag is not null)
            {
                if (request.Headers.IfMatch.Count > 0 && request.Headers.IfMatch.All(t => t.Tag != ETag))
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PreconditionFailed) { Content = new ByteArrayContent([]) });
                }

                response.Headers.ETag = new EntityTagHeaderValue(ETag);
            }

            RangeItemHeaderValue? range = request.Headers.Range?.Ranges.SingleOrDefault();
            if (IgnoreRange || range is null)
            {
                response.Content = new ByteArrayContent(file);
                return Task.FromResult(response);
            }

            long from = range.From!.Value;
            if (from >= file.Length)
            {
                response.StatusCode = HttpStatusCode.RequestedRangeNotSatisfiable;
                response.Content = new ByteArrayContent([]);
                response.Content.Headers.ContentRange = new ContentRangeHeaderValue(file.Length);
                return Task.FromResult(response);
            }

            long to = Math.Min((AnswerToTheEnd ? null : range.To) ?? file.Length - 1, file.Length - 1);
            byte[] body = file.AsSpan((int)from, (int)(to - from + 1)).ToArray();
            response.StatusCode = HttpStatusCode.PartialContent;
            response.Content = new ByteArrayContent(CutBodies ? body[..(body.Length / 2)] : body);
            response.Content.Headers.ContentLength = null;
            response.Content.Headers.ContentRange = HideLength
                ? new ContentRangeHeaderValue(from, to)
                : new ContentRangeHeaderValue(from + (from > 0 ? ShiftRanges : 0), to + (from > 0 ? ShiftRanges : 0), file.Length);
            return Task.FromResult(response);
        }
    }
}

using System.Net;
using System.Net.Http.Headers;

using Egami.Colors;
using Egami.Formats;
using Egami.Formats.Jpeg;
using Egami.Formats.Png;
using Egami.Formats.Tiff;
using Egami.Metadata;
using Egami.Pixels;
using Egami.Streaming;

namespace Egami.Tests.Streaming;

/// <summary>Reductions, previews, HDR rows, encoder failures and HTTP reads in the streaming paths.</summary>
public sealed class StreamingEdgeTests
{
    private static readonly Uri Address = new("https://example.test/file");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void APrefetchAsksInPartsAndStopsAtTheCacheSize()
    {
        Ranges server = new(new byte[96 * 1024 * 1024]);
        using HttpRangeStream stream = new(Address, new HttpClient(server));
        ((IRangeSource)stream).Prefetch([(0, 96L * 1024 * 1024)], Ct);
        Assert.InRange(server.Longest, 1, HttpRangeStream.LargestRequest);
        Assert.InRange(server.Total, 1, HttpRangeStream.CacheLimit + HttpRangeStream.LargestRequest);
    }

    [Fact]
    public async Task ABodyThatStopsArrivingFailsAfterTheClientTimeout()
    {
        using HttpClient client = new(new Ranges(new byte[100]) { Stalls = true }) { Timeout = TimeSpan.FromMilliseconds(500) };
        using CancellationTokenSource guard = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        guard.CancelAfter(TimeSpan.FromSeconds(20));
        IOException failure = await Assert.ThrowsAsync<IOException>(() => HttpRangeStream.OpenAsync(Address, client, guard.Token));
        Assert.Contains("time", failure.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ARegionMovesTheSubjectAndTheGainMap()
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(64, 32);
        using Raster<Rgb8> map = Raster.Create<Rgb8>(64, 32);
        ExifData exif = new();
        exif.Set(new ExifKey(0xA214, ExifIfd.Exif), ExifType.Short, [48, 0, 16, 0]);
        raster.Metadata.Exif = exif;
        raster.Metadata.GainMap = new GainMap(new GainMapInfo(), map);
        using MemoryStream file = new();
        raster.Save(file, Egami.Formats.Avif.AvifFormat.Info);

        using Raster loaded = Raster.Load(file.ToArray(), options: new ReaderOptions { Region = new Rect(32, 0, 32, 32) });
        Assert.True(loaded.Metadata.Exif!.TryGet(new ExifKey(0xA214, ExifIfd.Exif), out ExifEntry? location));
        Assert.Equal(16, location.AsInteger());
        Assert.Equal(32, loaded.Metadata.GainMap!.Width);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AReductionTheReaderDoesItselfUpdatesTheMetadata(bool typed)
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(64, 64);
        ExifData exif = new();
        exif.Set(ExifKey.PixelXDimension, 64u);
        exif.Set(ExifKey.PixelYDimension, 64u);
        raster.Metadata.Exif = exif;
        using MemoryStream file = new();
        raster.Save(file, JpegFormat.Info);

        ReaderOptions half = new() { MinimumSize = new Size(32, 32) };
        using Raster loaded = typed ? Raster.Load<Rgb8>(file.ToArray(), options: half) : Raster.Load(file.ToArray(), options: half);
        Assert.Equal(32, loaded.Width);
        Assert.True(loaded.Metadata.Exif!.TryGet(ExifKey.PixelXDimension, out ExifEntry? width));
        Assert.Equal(32, width.AsInteger());
    }

    [Fact]
    public void APreviewIsInTheColorSpaceAskedFor()
    {
        using Raster<Rgb8> raster = Raster.Create(16, 16, new Rgb8(200, 60, 40));
        raster.Metadata.IccProfile = ColorProfile.DisplayP3.ToIcc();
        using MemoryStream file = new();
        raster.Save(file, PngFormat.Info, new PngWriterOptions { Interlace = true });

        using RasterDecoder decoder = RasterDecoder.OpenIncremental(options: new ReaderOptions { ConvertColorTo = ColorProfile.Srgb });
        decoder.Append(file.ToArray());
        decoder.EndOfInput();
        using Raster<Rgb8> preview = Raster.Create<Rgb8>(16, 16);
        Assert.True(decoder.RenderPreview(preview));
        using Raster<Rgb8> loaded = Raster.Load<Rgb8>(file.ToArray(), options: new ReaderOptions { ConvertColorTo = ColorProfile.Srgb });
        Assert.NotEqual(raster.GetPixel(0, 0), loaded.GetPixel(0, 0));
        Assert.Equal(loaded.GetPixel(0, 0), preview.GetPixel(0, 0));
    }

    [Fact]
    public void SkippingAfterAHalfReadBlockStartsTheNextBlockAfresh()
    {
        using Rows source = new();
        RowStage stage = new(source, new ReadPlan(1, new Size(4, 40), new Rect(0, 0, 4, 40), 4));
        Gray8[] row = new Gray8[1];
        Assert.Throws<NeedsInputException>(() => stage.Read<Gray8>(row));
        stage.Skip(5);
        stage.Read<Gray8>(row);
        Assert.Equal(129, row[0].L);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AReductionOfCmykAveragesTheInks(bool wide)
    {
        using MemoryStream file = new();
        using (Raster<Cmyk8> raster = Raster.Create<Cmyk8>(2, 2))
        {
            for (int y = 0; y < 2; y++)
            {
                raster.Row(y)[0] = new Cmyk8(255, 0, 0, 0);
                raster.Row(y)[1] = new Cmyk8(0, 0, 0, 255);
            }

            if (wide)
            {
                using Raster<Cmyk16> deep = raster.As<Cmyk16>();
                deep.Save(file, TiffFormat.Info);
            }
            else
            {
                raster.Save(file, TiffFormat.Info);
            }
        }

        using Raster<Cmyk8> reduced = Raster.Load<Cmyk8>(file.ToArray(), options: new ReaderOptions { MinimumSize = new Size(1, 1) });
        Cmyk8 pixel = reduced.GetPixel(0, 0);
        Assert.InRange(pixel.C, 127, 128);
        Assert.InRange(pixel.K, 127, 128);
        Assert.Equal((0, 0), (pixel.M, pixel.Y));
    }

    [Fact]
    public void ADecoderGivesTheHdrRowsThatALoadGives()
    {
        using Raster<Rgb8> raster = Raster.Create(32, 32, new Rgb8(180, 180, 180));
        using Raster<Rgb8> map = Raster.Create(32, 32, new Rgb8(255, 255, 255));
        raster.Metadata.GainMap = new GainMap(new GainMapInfo(), map);
        using MemoryStream file = new();
        raster.Save(file, JpegFormat.Info);
        ReaderOptions hdr = new() { Hdr = new HdrDecode { Headroom = 2 } };
        using Raster<RgbaF16> loaded = Raster.Load<RgbaF16>(file.ToArray(), options: hdr);

        using RasterDecoder decoder = RasterDecoder.Open(file.ToArray(), options: hdr);
        Assert.Equal(loaded.Layout, decoder.Info.Layout);
        using Raster<RgbaF16>? frame = decoder.ReadFrame<RgbaF16>();
        Assert.Equal(loaded.GetPixel(0, 0), frame!.GetPixel(0, 0));

        using Raster<RgbaF16> piped = Raster.Load<RgbaF16>(new OneWay(file.ToArray()), options: hdr);
        Assert.Equal(loaded.GetPixel(0, 0), piped.GetPixel(0, 0));

        using RasterDecoder incremental = RasterDecoder.OpenIncremental(options: hdr);
        incremental.Append(file.ToArray());
        incremental.EndOfInput();
        using Raster<RgbaF16>? last = incremental.ReadFrame<RgbaF16>();
        Assert.Equal(loaded.Layout, incremental.Info.Layout);
        Assert.Equal(loaded.GetPixel(0, 0), last!.GetPixel(0, 0));
    }

    [Fact]
    public void AFileWhoseLastFlushFailsIsNotKept()
    {
        string path = Path.GetTempFileName();
        try
        {
            RasterEncoder<Rgb8> encoder = new(new FailsToFlush(), PngFormat.Info, 2, 2, WriterOptions.Default, null, EgamiContext.Default, path);
            using (Raster<Rgb8> rows = Raster.Create<Rgb8>(2, 2))
            {
                encoder.WriteRows(rows);
            }

            Assert.Throws<IOException>(encoder.Complete);
            encoder.Dispose();
            Assert.False(File.Exists(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("jpg", "region")]
    [InlineData("jpg", "reduced")]
    [InlineData("jpg", "converted")]
    [InlineData("tif", "region")]
    [InlineData("tif-fax", "region")]
    public void WarningsFromTheRowsReachTheMetadataOfAReshapedDecode(string kind, string shape)
    {
        byte[] file = Damaged(kind);
        ReaderOptions options = shape switch
        {
            "region" => new() { Region = new Rect(0, 0, 16, 64) },
            "reduced" => new() { MinimumSize = new Size(16, 16) },
            _ => new() { ConvertColorTo = ColorProfile.DisplayP3 },
        };
        using Raster whole = Raster.Load(file);
        string[] expected = [.. whole.Metadata.Warnings.Select(w => w.Id).Distinct().Order(StringComparer.Ordinal)];

        using Raster loaded = Raster.Load(file, options: options);
        Assert.Equal(expected, loaded.Metadata.Warnings.Select(w => w.Id).Distinct().Order(StringComparer.Ordinal));

        using RasterDecoder decoder = RasterDecoder.Open(file, options: options);
        RasterMetadata held = decoder.Metadata;
        using Raster? frame = decoder.ReadFrame<Rgb8>();
        Assert.Equal(expected, held.Warnings.Select(w => w.Id).Distinct().Order(StringComparer.Ordinal));
    }

    // A 64 x 64 picture with the last quarter of its file cut off.
    private static byte[] Damaged(string kind)
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(64, 64);
        for (int y = 0; y < 64; y++)
        {
            Span<Rgb8> row = raster.Row(y);
            for (int x = 0; x < 64; x++)
            {
                row[x] = new Rgb8((byte)((x * 37) + (y * 11)), (byte)((y * 53) ^ x), (byte)(x * y));
            }
        }

        using MemoryStream file = new();
        if (kind == "jpg")
        {
            raster.Save(file, JpegFormat.Info);
            return file.ToArray()[..(int)(file.Length * 3 / 4)];
        }

        // A TIFF keeps its directory at the end, so bytes inside the strips are overwritten instead.
        using Raster<Gray8> bits = raster.As<Gray8>();
        foreach (ref Gray8 pixel in bits.Row(0))
        {
            pixel = new Gray8(0);
        }

        for (int y = 0; y < 64; y++)
        {
            foreach (ref Gray8 pixel in bits.Row(y))
            {
                pixel = new Gray8(pixel.L < 128 ? (byte)0 : (byte)255);
            }
        }

        bits.Save(file, TiffFormat.Info, new TiffWriterOptions { Compression = kind == "tif-fax" ? TiffCompression.CcittGroup4 : TiffCompression.Deflate });
        byte[] data = file.ToArray();
        data.AsSpan(data.Length / 4, data.Length / 4).Fill(0x55);
        return data;
    }

    // Four columns of 40 gray rows, row y holding 6y; row 2 is not there the first time it is asked for.
    private sealed class Rows : RowSource
    {
        private bool _ran;

        public override int StoredWidth => 4;

        public override int StoredHeight => 40;

        public override int NativeScale => 1;

        public override int MaxNativeScale => 1;

        public override PixelLayoutInfo Layout => Gray8Layout();

        public override RasterMetadata Metadata { get; } = new();

        public override int? FrameCount => 1;

        public override RasterAccess Access => RasterAccess.Streamed;

        public override long WorkingBytes => 0;

        public override TResult WithNaturalType<TResult>(INaturalTypeVisitor<TResult> visitor) => visitor.Visit<Gray8>();

        public override FrameMetadata? NextFrame() => new();

        public override void ReadRow<TPixel>(int y, int x, Span<TPixel> destination)
        {
            if (y == 2 && !_ran)
            {
                _ran = true;
                throw new NeedsInputException();
            }

            Gray8[] row = new Gray8[destination.Length];
            row.AsSpan().Fill(new Gray8((byte)(6 * y)));
            PixelConvert.Convert<Gray8, TPixel>(row, destination);
        }

        protected override void Dispose(bool disposing)
        {
        }

        private static PixelLayoutInfo Gray8Layout()
        {
            using Raster<Gray8> one = Raster.Create<Gray8>(1, 1);
            return one.Layout;
        }
    }

    private sealed class OneWay(byte[] data) : MemoryStream(data)
    {
        public override bool CanSeek => false;
    }

    private sealed class FailsToFlush : MemoryStream
    {
        public override void Flush() => throw new IOException("The disk is full.");
    }

    // Answers range requests from a buffer; with Stalls, a body that never arrives.
    private sealed class Ranges(byte[] file) : HttpMessageHandler
    {
        public bool Stalls { get; init; }

        public long Longest { get; private set; }

        public long Total { get; private set; }

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) =>
            SendAsync(request, cancellationToken).GetAwaiter().GetResult();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RangeItemHeaderValue range = request.Headers.Range!.Ranges.Single();
            long from = range.From!.Value;
            long to = Math.Min(range.To!.Value, file.Length - 1);
            Longest = Math.Max(Longest, to - from + 1);
            Total += to - from + 1;
            HttpContent content = Stalls ? new Never() : new ByteArrayContent(file.AsSpan((int)from, (int)(to - from + 1)).ToArray());
            content.Headers.ContentRange = new ContentRangeHeaderValue(from, to, file.Length);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content });
        }
    }

    private sealed class Never : HttpContent
    {
        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult<Stream>(new Silent());

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => Task.Delay(Timeout.Infinite);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private sealed class Silent : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
    }
}

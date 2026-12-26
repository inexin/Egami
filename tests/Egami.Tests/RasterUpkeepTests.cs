using Egami.Colors;
using Egami.ContentCredentials;
using Egami.Formats;
using Egami.Metadata;
using Egami.Operations;
using Egami.Operations.Animation;
using Egami.Pixels;
using Egami.Tests.Credentials;

namespace Egami.Tests;

/// <summary>What the metadata, the profiles and the frames say after a raster is halved, split, combined, loaded or signed.</summary>
public class RasterUpkeepTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void MipLevelsMoveTheGeoReference()
    {
        using Raster<Rgba8> source = Raster.Create(256, 256, Rgba8.Red);
        source.Metadata.GeoReference = new GeoReference { Transform = new GeoTransform(0, 0, 1, -1) };
        using MipChain chain = MipChain.Build(source);
        Assert.Equal(new GeoTransform(0, 0, 2, -2), chain.Levels[1].Metadata.GeoReference!.Transform);
        using Raster fromChain = chain.Resize(25, 25);
        using Raster<Rgba8> direct = source.Derive(ops => ops.Resize(25, 25), Ct);
        GeoTransform expected = direct.Metadata.GeoReference!.Transform!.Value;
        GeoTransform actual = fromChain.Metadata.GeoReference!.Transform!.Value;
        Assert.Equal(expected.PixelWidth, actual.PixelWidth, 9);
        Assert.Equal(expected.PixelHeight, actual.PixelHeight, 9);
    }

    [Fact]
    public void ResizeFromTheChainOfAnOddSizeKeepsTheLastColumnItsSize()
    {
        using Raster<Rgba8> source = Raster.Create(1025, 1025, Rgba8.White);
        for (int y = 0; y < source.Height; y++)
        {
            source.Row(y)[^1] = new Rgba8(0, 0, 0, 255);
        }

        using MipChain chain = MipChain.Build(source);
        using Raster<Rgba8> fromChain = (Raster<Rgba8>)chain.Resize(16, 16);
        using Raster<Rgba8> direct = source.Derive(ops => ops.Resize(16, 16), Ct);
        for (int x = 0; x < 16; x++)
        {
            Assert.InRange(fromChain.GetPixel(x, 8).R, direct.GetPixel(x, 8).R - 8, direct.GetPixel(x, 8).R + 8);
        }
    }

    [Fact]
    public void AnImageOnePixelWideStillResizesFromItsChain()
    {
        using Raster<Rgba8> source = Raster.Create(1, 1025, Rgba8.Red);
        using MipChain chain = MipChain.Build(source);
        using Raster<Rgba8> small = (Raster<Rgba8>)chain.Resize(1, 16, ResampleFilter.Box);
        Assert.Equal(Rgba8.Red, small.GetPixel(0, 0));
        Assert.Equal(Rgba8.Red, small.GetPixel(0, 15));
    }

    [Fact]
    public void AChannelOfA10BitRasterKeepsItsDepth()
    {
        using Raster<Rgb10A2> source = Raster.Create<Rgb10A2>(1, 1);
        source.Row(0)[0] = new Rgb10A2(1, 0, 0, 3);
        using Raster red = source.ExtractChannel(ColorChannel.Red);
        Raster<Gray16> wide = Assert.IsType<Raster<Gray16>>(red);
        Assert.Equal(64, wide.GetPixel(0, 0).L);
    }

    [Fact]
    public void ChannelsDropWhatDescribesTheColorsAndTheStoredPixels()
    {
        using Raster<Rgba8> source = Raster.Create(4, 4, Rgba8.Red);
        using Raster<Rgb8> map = Raster.Create<Rgb8>(2, 2);
        Tracked details = new();
        source.Metadata.CodePoints = ColorCodePoints.Rec2100Pq;
        source.Metadata.ColorSpace = ColorSpaceHint.Linear;
        source.Metadata.Primaries = ColorPrimaries.Rec2020;
        source.Metadata.GainMap = new GainMap(new GainMapInfo(), map);
        source.Metadata.FormatDetails = details;

        using Raster<Gray8> red = source.ExtractChannel<Gray8>(ColorChannel.Red);
        AssertPlain(red.Metadata);
        Assert.True(details.Changed);

        details.Changed = false;
        using Raster<Rgba8> combined = Raster.CombineChannels<Rgba8>(source, source, source);
        AssertPlain(combined.Metadata);
        Assert.True(details.Changed);

        static void AssertPlain(RasterMetadata metadata)
        {
            Assert.Null(metadata.GainMap);
            Assert.Null(metadata.CodePoints);
            Assert.Null(metadata.Primaries);
            Assert.True(metadata.GetColorProfile().IsEquivalentTo(ColorProfile.Srgb));
        }
    }

    [Fact]
    public void AppendConvertsAProfileOfTheSameNameButOtherPrimaries()
    {
        using Raster<Rgba8> first = Raster.Create(2, 2, new Rgba8(200, 100, 50, 255));
        first.Metadata.ColorSpace = ColorSpaceHint.Gamma;
        first.Metadata.Gamma = 2.2;
        using Raster<Rgba8> second = first.Copy();
        second.Metadata.Primaries = ColorProfile.AdobeRgb.Primaries;
        Assert.Equal(first.Metadata.GetColorProfile().Name, second.Metadata.GetColorProfile().Name);

        using Raster<Rgba8> strip = (Raster<Rgba8>)Raster.Append([first, second]);
        Assert.Equal(first.GetPixel(0, 0), strip.GetPixel(0, 0));
        Assert.NotEqual(second.GetPixel(0, 0), strip.GetPixel(2, 0));
    }

    [Fact]
    public void AStackDropsTheGainMapAndTheStoredPixelDetails()
    {
        using Raster<Rgba8> first = Raster.Create(4, 4, Rgba8.Red);
        using Raster<Rgb8> map = Raster.Create<Rgb8>(2, 2);
        Tracked details = new();
        first.Metadata.GainMap = new GainMap(new GainMapInfo(), map);
        first.Metadata.FormatDetails = details;

        using Raster stack = Raster.Stack([first, first], StackMode.Median);
        Assert.Null(stack.Metadata.GainMap);
        Assert.True(details.Changed);
    }

    [Fact]
    public void ConvertingToAnotherProfileDropsTheGainMap()
    {
        using Raster<Rgba8> source = Raster.Create(4, 4, Rgba8.Red);
        using Raster<Rgb8> map = Raster.Create<Rgb8>(2, 2);
        Tracked details = new();
        source.Metadata.GainMap = new GainMap(new GainMapInfo(), map);
        source.Metadata.FormatDetails = details;

        using Raster<Rgb8> same = source.ConvertColor<Rgb8>(ColorProfile.Srgb);
        Assert.NotNull(same.Metadata.GainMap);
        Assert.True(details.Changed);

        using Raster<Rgb8> other = source.ConvertColor<Rgb8>(ColorProfile.Rec2020);
        Assert.Null(other.Metadata.GainMap);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AWorldFileFollowsTheRegionAndTheReduction(bool async)
    {
        string folder = Directory.CreateTempSubdirectory("egami-world").FullName;
        try
        {
            string png = Path.Combine(folder, "map.png");
            using (Raster<Rgb8> raster = Raster.Create<Rgb8>(16, 16))
            {
                raster.Save(png);
            }

            new WorldFile(1, 0, 0, -1, 1000.5, 1999.5).Write(Path.Combine(folder, "map.pgw"));
            ReaderOptions region = new() { ReadWorldFile = true, Region = new Rect(4, 2, 8, 8) };
            using Raster part = async ? await Raster.LoadAsync(png, options: region, cancellationToken: Ct) : Raster.Load(png, options: region);
            Assert.Equal(new GeoTransform(1004, 1998, 1, -1), part.Metadata.GeoReference!.Transform);

            ReaderOptions reduced = new() { ReadWorldFile = true, MinimumSize = new Size(8, 8) };
            using Raster small = async ? await Raster.LoadAsync(png, options: reduced, cancellationToken: Ct) : Raster.Load(png, options: reduced);
            Assert.Equal(new GeoTransform(1000, 2000, 2, -2), small.Metadata.GeoReference!.Transform);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFrameChainThatFailsLeavesARasterThatStillWorks(bool failsOnASecondFrame)
    {
        CountingSource memory = new();
        using (Raster<Rgba8> raster = Animation(new EgamiContext { Memory = memory, MaxParallelism = 1 }))
        {
            Assert.ThrowsAny<Exception>(() => raster.Apply(
                ops =>
                {
                    if (failsOnASecondFrame)
                    {
                        ops.Resize(50, 80).Add(new Fails(2)).Reverse();
                    }
                    else
                    {
                        ops.Resize(50, 50).Reverse().AutoLevel().Crop(new Rect(60, 0, 10, 10));
                    }
                },
                Ct));

            foreach (Frame<Rgba8> frame in raster.Frames)
            {
                for (int y = 0; y < raster.Height; y++)
                {
                    Assert.Equal(raster.Width, frame.Row(y).Length);
                }
            }

            Assert.Equal(3, raster.Frames.Count);
            if (failsOnASecondFrame)
            {
                // Every frame is at the old size, those the step had not reached with their own pixels.
                Assert.Equal((100, 100), (raster.Width, raster.Height));
                Assert.Equal(new Rgba8(80, 0, 0, 255), raster.Frames[2].Row(99)[99]);
            }
        }

        Assert.Equal(0, memory.Live);
    }

    [Fact]
    public void AFrameChainThatResizesHoldsOnlyOneFrameMoreThanTheRaster()
    {
        CountingSource memory = new();
        using Raster<Rgba8> raster = Animation(new EgamiContext { Memory = memory, MaxParallelism = 1 });
        raster.Apply(ops => ops.Resize(120, 120).Reverse(), Ct);
        Assert.Equal(4, memory.Peak);
    }

    [Fact]
    public void ADerivedFrameChainThatFailsReturnsItsPlanes()
    {
        CountingSource memory = new();
        using (Raster<Rgba8> raster = Animation(new EgamiContext { Memory = memory, MaxParallelism = 1 }))
        {
            using Raster<Rgba8> sticker = Raster.Create(4, 4, Rgba8.Blue);
            Assert.Throws<InvalidOperationException>(() => raster.Derive(ops => ops.DrawAnimation(sticker, default).Add(new Fails(1)), Ct));
        }

        Assert.Equal(0, memory.Live);
    }

    [Fact]
    public void SigningAgainWithASidecarKeepsTheEarlierManifest()
    {
        string folder = Directory.CreateTempSubdirectory("egami-sidecar").FullName;
        try
        {
            string png = Path.Combine(folder, "a.png");
            File.WriteAllBytes(png, C2paSigningTests.Image(jpeg: false));
            C2paSigningOptions options = new() { Time = TestPki.Now, Sidecar = true };
            Raster.SignContentCredentials(png, C2paSigningTests.EcSigner(), options: options);
            Raster.SignContentCredentials(png, C2paSigningTests.EcSigner(), options: options);
            Assert.Equal(2, Raster.ReadContentCredentials(png)!.Manifests.Count);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void SigningWithAParentKeepsTheNewFilesInstanceId()
    {
        const string instance = "xmp:iid:4b2f7a10-0000-4000-8000-000000000001";
        string folder = Directory.CreateTempSubdirectory("egami-parent").FullName;
        try
        {
            string parent = Path.Combine(folder, "parent.jpg");
            string signed = Path.Combine(folder, "out.jpg");
            File.WriteAllBytes(parent, C2paSigningTests.Image(jpeg: true));
            using Raster<Rgb8> raster = Raster.Create<Rgb8>(32, 32);
            raster.Metadata.XmpData = new XmpData();
            raster.Metadata.XmpData.Set(new XmpName(XmpNamespaces.XmpMediaManagement, "InstanceID"), instance);
            raster.Save(signed, new Egami.Formats.Jpeg.JpegWriterOptions
            {
                ContentCredentials = new C2paSaveSigning(C2paSigningTests.EcSigner(), parent) { Options = new C2paSigningOptions { Time = TestPki.Now } },
            });

            Assert.Equal(instance, Raster.ReadContentCredentials(signed)!.ActiveManifest!.Claim!.InstanceId);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static Raster<Rgba8> Animation(EgamiContext context)
    {
        Raster<Rgba8> raster = Raster.Create<Rgba8>(100, 100, context);
        for (int i = 1; i < 3; i++)
        {
            using Raster<Rgba8> next = Raster.Create(100, 100, new Rgba8((byte)(i * 40), 0, 0, 255));
            raster.Frames.Add(next.Frames[0]);
        }

        return raster;
    }

    private sealed class Fails(int run) : IRasterOperation
    {
        private int _runs;

        public Size OutputSize(Size input) => input;

        public void Run<TPixel>(OperationInput<TPixel> input)
            where TPixel : unmanaged, IPixelType<TPixel>
        {
            if (++_runs == run)
            {
                throw new InvalidOperationException("This run fails.");
            }

            for (int y = 0; y < input.Source.Height; y++)
            {
                input.Source.Row(y).CopyTo(input.Destination.Row(y));
            }
        }
    }

    private sealed class Tracked : FormatDetails
    {
        public bool Changed { get; set; }

        public override FormatDetails Copy() => this;

        protected internal override void PixelsChanged() => Changed = true;
    }

    private sealed class CountingSource : IPixelMemorySource
    {
        private int _live;

        public int Live => _live;

        public int Peak { get; private set; }

        public int MaxBlockBytes => 1 << 20;

        public System.Buffers.IMemoryOwner<byte> Allocate(int byteLength, ClearMode clear)
        {
            Peak = Math.Max(Peak, Interlocked.Increment(ref _live));
            return new Block(this, byteLength);
        }

        private sealed class Block(CountingSource owner, int length) : System.Buffers.IMemoryOwner<byte>
        {
            private bool _disposed;

            public Memory<byte> Memory { get; } = new byte[length];

            public void Dispose()
            {
                if (!_disposed)
                {
                    _disposed = true;
                    Interlocked.Decrement(ref owner._live);
                }
            }
        }
    }
}

using Egami.Analysis;
using Egami.Colors;
using Egami.Formats;
using Egami.Metadata;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Tests;

/// <summary>Raster calls at the edges of their arguments: disposed sources, huge sizes, limits and masks.</summary>
public class RasterEdgeTests
{
    [Fact]
    public void LiveBlocksCountsPastEightMillion()
    {
        PixelMemoryUsage usage = new();
        const int Count = (1 << 23) + 1;
        for (int i = 0; i < Count; i++)
        {
            usage.Allocated(0);
        }

        Assert.Equal(Count, usage.LiveBlocks);
    }

    [Fact]
    public void WarningsTakenOverKeepTheirCountOfRepeats()
    {
        WarningList read = new();
        for (int i = 0; i < 15; i++)
        {
            read.Add("Test.Repeated", "again");
        }

        WarningList taken = new();
        taken.ReplaceWith(read);
        List<EgamiDiagnostic> sent = [];
        taken.Bind(sent.Add);
        taken.Flush();

        Assert.Equal(11, sent.Count);
        Assert.Contains("5 more times", sent[^1].Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("FF", 1)]
    [InlineData("#FF00", 2)]
    public void HexWithNulCharactersIsRefused(string digits, int nuls)
    {
        Assert.False(Rgba8.TryFromHex(digits + new string('\0', nuls), out _));
    }

    [Fact]
    public void ChannelWidthsThatWrapAreRefused()
    {
        Assert.Throws<ArgumentException>(
            () => new PixelLayoutInfo(PixelChannelOrder.Rgb, PixelChannelType.Packed, AlphaKind.None, 16, int.MaxValue, int.MaxValue, 2));
    }

    [Fact]
    public void EveryRouteRounds16BitValuesToTheSameLevel()
    {
        for (int v = 0; v <= ushort.MaxValue; v++)
        {
            Rgba16 value = new((ushort)v, (ushort)v, (ushort)v, (ushort)v);
            Assert.Equal(Rgb10A2.FromRgba16(value), Rgb10A2.FromScaled(value.ToScaled()));
        }
    }

    [Fact]
    public void ATransferredFrameFromADisposedRasterTakesNoMemory()
    {
        PooledPixelMemorySource memory = new();
        EgamiContext context = new() { Memory = memory };
        using Raster<Rgb8> target = Raster.Create<Rgb8>(4, 4, context);
        Raster<Rgb8> other = Raster.Create<Rgb8>(4, 4);
        Frame<Rgb8> frame = other.Frames[0];
        other.Dispose();
        long before = memory.Usage.LiveBlocks;

        Assert.Throws<ObjectDisposedException>(() => target.Frames.Add(frame));

        Assert.Equal(before, memory.Usage.LiveBlocks);
    }

    [Fact]
    public void AllTheMipLevelsShareOneBudget()
    {
        EgamiContext context = new() { Limits = new SafetyLimits { MaxTotalBytes = 170_000 } };
        using Raster<Rgba8> source = Raster.Create<Rgba8>(400, 400, context);
        Assert.Throws<LimitExceededException>(() => MipChain.Build(source).Dispose());
    }

    [Fact]
    public void MipLevelsAndResizesKeepTheGainMapAsItIs()
    {
        using Raster<Rgb8> source = Raster.Create<Rgb8>(189, 101);
        GainMap map = new(new GainMapInfo(), 48, 26, 1, new byte[48 * 26]);
        source.Metadata.GainMap = map;
        using MipChain chain = MipChain.Build(source);

        Assert.All(chain.Levels, level => Assert.Same(map, level.Metadata.GainMap));
        using Raster small = chain.Resize(20, 11);
        Assert.Same(map, small.Metadata.GainMap);
        using Raster smaller = chain.Resize(47, 25);
        Assert.Same(map, smaller.Metadata.GainMap);
    }

    [Fact]
    public void ADisposedRasterIsReportedAsSuchWhateverItsSize()
    {
        EgamiContext context = new() { MaxParallelism = 4 };
        Raster<Rgb8> gone = Raster.Create<Rgb8>(1000, 1000, context);
        using Raster<Rgb8> other = Raster.Create<Rgb8>(1000, 1000, context);
        gone.Dispose();

        Assert.Throws<ObjectDisposedException>(() => gone.Histogram(ColorChannel.Red));
        Assert.Throws<ObjectDisposedException>(() => gone.Statistics());
        Assert.Throws<ObjectDisposedException>(() => gone.IsGray());
        Assert.Throws<ObjectDisposedException>(() => Raster.Compare(gone, other));
        Assert.Throws<ObjectDisposedException>(() => Raster.Compare(other, gone));
        Assert.Throws<ObjectDisposedException>(() => Raster.Stack([other, gone], StackMode.Mean));
    }

    [Fact]
    public void AFailureOnAnotherThreadComesOutAsItself()
    {
        EgamiContext context = new() { MaxParallelism = 4 };
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(1000, 1000, context);
        Assert.Throws<FormatException>(() => raster.ForEachRow((_, _) => throw new FormatException(), TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(7)]
    public void ChannelsExactlyTheToleranceApartAreGray(int steps)
    {
        for (int low = 0; low + steps < 256; low++)
        {
            using Raster<Rgb8> raster = Raster.Create(1, 1, new Rgb8((byte)(low + steps), (byte)low, (byte)low));
            Assert.True(raster.IsGray(steps / 255f), $"from {low}");
            Assert.False(raster.IsGray((steps - 1) / 255f), $"from {low}, one step less");
        }

        using Raster<Rgb16> wide = Raster.Create(1, 1, new Rgb16((ushort)(1000 + steps), 1000, 1000));
        Assert.True(wide.IsGray(steps / 65535f));
        Assert.False(wide.IsGray((steps - 1) / 65535f));
    }

    [Theory]
    [InlineData(DifferenceStyle.Absolute)]
    [InlineData(DifferenceStyle.Highlight)]
    public void TheDifferenceOfTwoMasksShowsWhereTheyDiffer(DifferenceStyle style)
    {
        using Raster<Alpha8> a = Raster.Create<Alpha8>(2, 1);
        using Raster<Alpha8> b = Raster.Create<Alpha8>(2, 1);
        b.Row(0)[1] = new Alpha8(255);

        using Raster difference = Raster.Difference(a, b, style);

        Raster<Alpha8> result = Assert.IsType<Raster<Alpha8>>(difference);
        Assert.Equal(0, result.Row(0)[0].A);
        Assert.Equal(255, result.Row(0)[1].A);
    }

    [Fact]
    public void AGridOfVeryManyColumnsIsOneRow()
    {
        using Raster<Rgb8> a = Raster.Create<Rgb8>(3, 2);
        using Raster<Rgb8> b = Raster.Create<Rgb8>(3, 2);
        using Raster sheet = Raster.Grid([a, b], int.MaxValue);
        Assert.Equal((6, 2), (sheet.Width, sheet.Height));
    }

    [Fact]
    public async Task ANullPathIsAnArgumentNull()
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(1, 1);
        Assert.Throws<ArgumentNullException>(() => raster.Save((string)null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => raster.SaveAsync((string)null!, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void ANullFirstRasterIsAnArgumentNull()
    {
        using MemoryStream stream = new();
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".tif");
        Assert.Throws<ArgumentNullException>(() => Raster.SaveAll([null!], stream, "tiff"));
        Assert.Throws<ArgumentNullException>(() => Raster.SaveAll([null!], path));
        Assert.Throws<ArgumentNullException>(() => Raster.SaveAll([null!], stream, "tiff", null, null, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentNullException>(() => Raster.SaveAll([null!], path, null, null, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SavingAllPagesToAPathWritesTheWorldFile(bool withProgress)
    {
        string folder = Directory.CreateTempSubdirectory("egami").FullName;
        try
        {
            using Raster<Rgb8> raster = Raster.Create<Rgb8>(4, 4);
            raster.Metadata.GeoReference = GeoReference.FromTransform(new GeoTransform(100, 200, 1, -1), GeoCrs.Projected(32633));
            WriterOptions options = new() { WriteWorldFile = true };
            string path = Path.Combine(folder, "map.tif");
            if (withProgress)
            {
                Raster.SaveAll([raster], path, options, null, TestContext.Current.CancellationToken);
            }
            else
            {
                Raster.SaveAll([raster], path, options);
            }

            Assert.True(File.Exists(Path.Combine(folder, "map.tfw")));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void ALinkStaysALinkWhenItsFileIsReplaced()
    {
        string folder = Directory.CreateTempSubdirectory("egami").FullName;
        try
        {
            string target = Path.Combine(folder, "photo.bin"), link = Path.Combine(folder, "link.bin");
            File.WriteAllText(target, "old");
            try
            {
                File.CreateSymbolicLink(link, target);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return; // Windows without the right to make links.
            }

            string temporary = Raster.TemporaryBeside(link);
            File.WriteAllText(temporary, "new");
            Raster.ReplaceWithTemporary(temporary, link);

            Assert.NotNull(new FileInfo(link).LinkTarget);
            Assert.Equal("new", File.ReadAllText(target));
            Assert.Equal(2, Directory.GetFiles(folder).Length);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void TrimmingASpriteLooksAtItsFirstFrameOnly()
    {
        using Raster<Rgba8> animation = Raster.Create<Rgba8>(40, 40);
        animation.Row(13)[12] = new Rgba8(255, 0, 0, 255);
        animation.Frames.Add(animation.Frames[0]);
        animation.Frames[1].Row(30)[30] = new Rgba8(0, 255, 0, 255);

        using SpriteSheet sheet = SpriteSheet.Pack([animation], new SpritePackOptions { Trim = true });

        Assert.Equal(new Rect(0, 0, 1, 1), sheet.Frames[0]);
        Assert.Equal(new Point(12, 13), sheet.Offsets[0]);
    }

    [Theory]
    [InlineData(0, 1 << 30, 4096)]
    [InlineData(int.MaxValue, 0, int.MaxValue)]
    [InlineData(int.MaxValue, int.MaxValue, int.MaxValue)]
    public void HugeSpriteMarginsAreRefused(int padding, int extrude, int maxWidth)
    {
        using Raster<Rgba8> one = Raster.Create<Rgba8>(1, 1);
        SpritePackOptions options = new() { Padding = padding, Extrude = extrude, MaxWidth = maxWidth, PowerOfTwo = true };
        Assert.Throws<ArgumentException>(() => SpriteSheet.Pack([one], options));
    }

    [Fact]
    public void APowerOfTwoSheetStaysWithinMaxWidth()
    {
        using Raster<Rgba8> sprite = Raster.Create<Rgba8>(900, 10);
        SpritePackOptions options = new() { MaxWidth = 3000, PowerOfTwo = true };

        using SpriteSheet sheet = SpriteSheet.Pack([sprite, sprite, sprite], options);

        Assert.True(sheet.Image.Width <= 2048, $"{sheet.Image.Width} wide");
        using Raster<Rgba8> wide = Raster.Create<Rgba8>(2500, 10);
        Assert.Throws<ArgumentException>(() => SpriteSheet.Pack([wide], options));
    }
}

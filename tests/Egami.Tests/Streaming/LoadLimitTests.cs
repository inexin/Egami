using Egami.Formats;
using Egami.Formats.Png;
using Egami.Pixels;

namespace Egami.Tests.Streaming;

/// <summary>A stream longer than the budget, and cancelling a load that reshapes.</summary>
public class LoadLimitTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AStreamLongerThanTheBudgetIsNotCutShort(bool all)
    {
        byte[] data = Png();
        Array.Resize(ref data, 140_000);
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxTotalBytes = 100_000 } };

        LimitExceededException e = await Assert.ThrowsAsync<LimitExceededException>(async () =>
        {
            if (all)
            {
                using RasterList list = Raster.LoadAll(new ForwardOnly(data), context);
            }
            else
            {
                using Raster raster = await Raster.LoadAsync(new MemoryStream(data), context, cancellationToken: TestContext.Current.CancellationToken);
            }
        });

        Assert.Equal(nameof(SafetyLimits.MaxTotalBytes), e.LimitName);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AReshapingLoadAsyncCanBeCancelled(bool typed)
    {
        using CancellationTokenSource source = new();
        ReaderOptions options = new() { MinimumSize = new Size(8, 8) };
        CancelAtEnd stream = new(Png(), source);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            using Raster raster = typed
                ? await Raster.LoadAsync<Rgba8>(stream, options: options, cancellationToken: source.Token)
                : await Raster.LoadAsync(stream, options: options, cancellationToken: source.Token);
        });
    }

    private static byte[] Png()
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(32, 32, Rgba8.White);
        using MemoryStream stream = new();
        raster.Save(stream, PngFormat.Info);
        return stream.ToArray();
    }

    private sealed class ForwardOnly(byte[] data) : MemoryStream(data, writable: false)
    {
        public override bool CanSeek => false;
    }

    // Cancels the source once the last byte has been handed over, as decoding starts.
    private sealed class CancelAtEnd(byte[] data, CancellationTokenSource source) : MemoryStream(data, writable: false)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int read = await base.ReadAsync(buffer, CancellationToken.None);
            if (read == 0)
            {
                await source.CancelAsync();
            }

            return read;
        }
    }
}

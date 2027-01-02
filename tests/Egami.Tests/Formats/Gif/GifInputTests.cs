using Egami.Formats;
using Egami.Formats.Gif;

namespace Egami.Tests.Formats.Gif;

/// <summary>Cancelling, metadata limits and binary application codes.</summary>
public class GifInputTests
{
    [Fact]
    public async Task CancellingStopsTheDecode()
    {
        using CancellationTokenSource source = new();
        using MemoryStream stream = new(GifDamageTests.Build(64, 64, [(0, 0, 64, 64, new byte[64 * 64])]));
        EgamiContext context = EgamiContext.Default with { Memory = new CancelOnAllocation(source) };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => (await Raster.LoadAsync(stream, context, cancellationToken: source.Token)).Dispose());
    }

    [Fact]
    public void CommentsCountAgainstTheMetadataLimit()
    {
        byte[] gif = GifDamageTests.Build(1, 1, [(0, 0, 1, 1, [0])]);
        byte[] block = [255, .. Enumerable.Repeat((byte)'a', 255)];
        byte[] data = [.. gif[..^1], 0x21, 0xFE, .. Enumerable.Repeat(block, 8).SelectMany(b => b), 0, 0x3B];
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxMetadataBytes = 1000 } };

        Assert.Throws<LimitExceededException>(() => Raster.Load(data, context).Dispose());
    }

    [Fact]
    public void ABinaryAuthenticationCodeRoundTrips()
    {
        byte[] gif = GifDamageTests.Build(1, 1, [(0, 0, 1, 1, [0])]);
        byte[] extension = [0x21, 0xFF, 11, .. "MYAPPEXT"u8, 0x9A, 0x01, 0x02, 1, 7, 0];
        byte[] data = [.. gif[..^1], .. extension, 0x3B];

        using Raster raster = Raster.Load(data);
        using MemoryStream stream = new();
        raster.Save(stream, GifFormat.Info);

        Assert.True(stream.ToArray().AsSpan().IndexOf([(byte)'E', (byte)'X', (byte)'T', (byte)0x9A, (byte)0x01, (byte)0x02]) >= 0);
    }
}

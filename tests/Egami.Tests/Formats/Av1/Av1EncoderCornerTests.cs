using System.Diagnostics;

using Egami.Formats.Av1;
using Egami.Pixels;

namespace Egami.Tests.Formats.Av1;

/// <summary>
/// Corners of the AV1 encoder (far copies, narrow chroma blocks, several restoration units, forced header flags, repeating
/// pictures) and of the stand-ins the decoder makes for missing references.
/// </summary>
public class Av1EncoderCornerTests
{
    private static Av1Frame Decode(byte[] stream) => Av1Decoder.DecodeFirstFrame(stream, "AV1", cancellationToken: TestContext.Current.CancellationToken);

    [Fact]
    public void ABlockRepeatedPastTheVectorRangeRoundTrips()
    {
        const int Width = 3136, Height = 64;
        Random random = new(5);
        ushort[] luma = new ushort[Width * Height];
        for (int i = 0; i < luma.Length; i++)
        {
            luma[i] = (ushort)(random.Next(4) * 60);
        }

        // The last 64 x 64 block repeats the first, 3,072 samples to its left: more than a block copy vector reaches.
        for (int y = 0; y < Height; y++)
        {
            luma.AsSpan(y * Width, 64).CopyTo(luma.AsSpan((y * Width) + 3072, 64));
        }

        Av1EncoderInput input = new() { Width = Width, Height = Height, BitDepth = 8, Chroma = ChromaFormat.Yuv400, Planes = [luma] };
        Av1Encoder encoded = Av1Encoder.Encode(input, new Av1EncoderSettings { Lossless = true, ScreenContent = true, IntraBlockCopy = true, Effort = 6 });

        Av1Frame decoded = Decode(encoded.Stream);

        Assert.False(decoded.TileDataDamaged);
        Av1EncoderTests.AssertSame(encoded.Reconstruction, decoded);
    }

    [Fact]
    public void NarrowAndFlatChromaBlocksTakePalettesAtTheFrameEdge()
    {
        Av1EncoderInput input = Av1EncoderTests.ScreenPicture(64, 64, 8, ChromaFormat.Yuv420, seed: 1);

        Av1Encoder encoded = Av1Encoder.Encode(input, new Av1EncoderSettings { QIndex = 40, ScreenContent = true, Effort = 7 });

        Av1EncoderTests.AssertSame(encoded.Reconstruction, Decode(encoded.Stream));
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void SeveralRestorationUnitsInARowReconstructAsDecodersDo()
    {
        const int Width = 768, Height = 256;
        Random random = new(3);
        using YuvRaster<byte> picture = YuvRaster.Create(Width, Height, ChromaFormat.Yuv420, YuvColor.Bt601Limited);
        for (int y = 0; y < Height; y++)
        {
            Span<byte> row = picture.Y.Row(y);
            for (int x = 0; x < Width; x++)
            {
                row[x] = (byte)Math.Clamp((int)(128 + (60 * Math.Sin(x * 0.35) * Math.Cos(y * 0.3))) + random.Next(-14, 15), 0, 255);
            }
        }

        foreach (YuvPlane<byte> plane in (YuvPlane<byte>[])[picture.U!, picture.V!])
        {
            for (int y = 0; y < plane.Height; y++)
            {
                plane.Row(y).Fill(128);
            }
        }

        using Av1StreamEncoder encoder = new(new Av1SequenceOptions { Width = Width, Height = Height });
        using Av1StreamDecoder decoder = new();
        foreach (int q in new[] { 100, 160 })
        {
            decoder.Send(encoder.Encode(picture, new Av1FramePlan { Kind = Av1FrameKind.Key, QIndex = q, Effort = 5 }).Data.Span);
            Av1StreamEncoderTests.AssertDecodesToReconstruction(decoder, encoder.Reconstruction!, Width, Height, 8, ChromaFormat.Yuv420);
        }
    }

    [Fact]
    public void AHeaderThatForcesScreenContentToolsOffIsFollowed()
    {
        (Av1SequenceHeader header, _) = new Av1SequenceOptions { Width = 256, Height = 128 }.Build();
        List<byte> obu = [];
        Av1ObuWriter.Obu(obu, Av1ObuType.SequenceHeader, Av1ObuWriter.SequenceHeader(header with { ForceScreenContentTools = 0, ForceIntegerMv = 2 }));
        using Av1StreamEncoder encoder = new(Av1SequenceOptions.FromSequenceHeader([.. obu]));
        using Av1StreamDecoder decoder = new();
        using YuvRaster screen = Av1StreamEncoderTests.Screen(256, 128, 0);

        decoder.Send(encoder.Encode(screen, new Av1FramePlan { Effort = 4, Quality = 60 }).Data.Span);

        Assert.False(encoder.Reconstruction!.Header.AllowScreenContentTools);
        Av1StreamEncoderTests.AssertDecodesToReconstruction(decoder, encoder.Reconstruction!, 256, 128, 8, ChromaFormat.Yuv420);
    }

    /// <summary>Gets a stream's sequence header and an error-resilient inter frame, without the key frame it predicts from.</summary>
    private static (byte[] Header, byte[] Inter) FrameWithoutItsReferences()
    {
        using Av1StreamEncoder encoder = new(new Av1SequenceOptions { Width = 512, Height = 512 });
        using YuvRaster picture = Av1StreamEncoderTests.Screen(512, 512, 0);
        encoder.Encode(picture, new Av1FramePlan { Effort = 0 });
        Av1EncodedFrame inter = encoder.Encode(picture, new Av1FramePlan { Kind = Av1FrameKind.Inter, ErrorResilient = true, Effort = 0, RefreshSlots = 1 });
        return (encoder.SequenceHeader.ToArray(), inter.Data.ToArray());
    }

    [Fact]
    public void StandInsForMissingReferencesAreHeldToTheLimits()
    {
        (byte[] header, byte[] inter) = FrameWithoutItsReferences();
        EgamiContext context = EgamiContext.Default with { Limits = new SafetyLimits { MaxTotalBytes = 500_000 }, MaxParallelism = 1 };
        using Av1StreamDecoder decoder = new(context: context);

        LimitExceededException e = Assert.Throws<LimitExceededException>(() => decoder.Send([.. header, .. inter]));
        Assert.Equal(nameof(SafetyLimits.MaxTotalBytes), e.LimitName);
    }

    [Fact]
    public void StandInsForMissingReferencesShareTheirSamples()
    {
        (byte[] header, byte[] inter) = FrameWithoutItsReferences();
        byte[] unit = [.. header, .. inter];
        Av1Stream stream = new("AV1") { Parallelism = 1 };

        stream.DecodeUnit(unit, 0, unit.Length, TestContext.Current.CancellationToken);

        Assert.Single(stream.Slots.Skip(1).Select(s => s!.Planes![0]).Distinct());
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void LookingUpARepeatingPictureDoesNotWalkEveryPlace()
    {
        const int Size = 1024;
        ushort[] luma = new ushort[Size * Size];
        for (int i = 0; i < luma.Length; i++)
        {
            luma[i] = (ushort)((((i % Size) + (i / Size)) & 1) * 255);
        }

        Av1BlockHash hash = new(luma, Size, Size, Size);
        ulong key = hash.Hash(0, 0, 0);
        Stopwatch watch = Stopwatch.StartNew();
        int looks = 0;
        for (; looks < 20_000 && watch.Elapsed.TotalSeconds < 2; looks++)
        {
            Assert.False(hash.Find(0, key).IsEmpty);
        }

        Assert.True(looks == 20_000, $"{looks} of 20,000 lookups in {watch.Elapsed.TotalSeconds:F1} s.");
    }
}

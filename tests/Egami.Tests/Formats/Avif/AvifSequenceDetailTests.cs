using System.Buffers;

using Egami.Colors;
using Egami.Formats;
using Egami.Formats.Av1;
using Egami.Formats.Avif;
using Egami.Formats.Heif;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Tests.Formats.Avif;

/// <summary>
/// What an animation's tracks say comes back as a still's items do (lossless, film grain, color boxes), a saved animation takes
/// any loaded depth and returns its memory, and every color frame needs its alpha sample.
/// </summary>
public class AvifSequenceDetailTests
{
    private const int Width = 64, Height = 48;

    [Fact]
    public void ALosslessAnimationStaysLossless()
    {
        using Raster<Rgba8> anim = AvifAnimationWriteTests.Animation(40, 30, 3, alpha: true);
        using Raster<Rgba8> first = Raster.Load<Rgba8>(AvifWriterTests.Save(anim, new AvifWriterOptions { Lossless = true }));
        Assert.True(((AvifDetails)first.Metadata.FormatDetails!).Lossless);

        using Raster<Rgba8> again = Raster.Load<Rgba8>(AvifWriterTests.Save(first, new AvifWriterOptions()));
        for (int i = 0; i < 3; i++)
        {
            for (int y = 0; y < 30; y++)
            {
                Assert.True(anim.Frames[i].Row(y).SequenceEqual(again.Frames[i].Row(y)), $"Frame {i} differs on row {y}.");
            }
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GrainAddedOnLoadIsNotWrittenAgain(bool addGrain)
    {
        AvifFilmGrain grain;
        using (Raster still = Raster.Load(Path.Combine(AppContext.BaseDirectory, "images", "avif", "duck-grain.avif")))
        {
            grain = ((AvifDetails)still.Metadata.FormatDetails!).FilmGrain!;
        }

        byte[] file = Sequence(colorFrames: 2, alphaFrames: 0, grain);
        // One frame of the animation, which saves as a still.
        using Raster loaded = Raster.Load(file, options: new AvifReaderOptions { FilmGrain = addGrain, Frames = 0..1 });
        Assert.NotNull(((AvifDetails)loaded.Metadata.FormatDetails!).FilmGrain);

        using MemoryStream still1 = new();
        loaded.Save(still1, "avif", null);
        using Raster back = Raster.Load(still1.ToArray(), options: new AvifReaderOptions { FilmGrain = false });

        // Grain already in the pixels is not written again; grain left out on load is.
        Assert.Equal(!addGrain, ((AvifDetails)back.Metadata.FormatDetails!).FilmGrain is not null);
    }

    [Fact]
    public void AnAnimationKeepsItsIccProfile()
    {
        using Raster<Rgba8> anim = AvifAnimationWriteTests.Animation(32, 24, 2, alpha: false);
        anim.Metadata.IccProfile = ColorProfile.AdobeRgb.ToIcc();
        using Raster back = Raster.Load(AvifWriterTests.Save(anim, new AvifWriterOptions { Effort = 2 }));
        Assert.Equal(2, back.FrameCount);
        Assert.Equal(anim.Metadata.IccProfile.ToArray(), back.Metadata.IccProfile.ToArray());
    }

    [Fact]
    public void AFrameWithoutAnAlphaSampleIsRefused()
    {
        byte[] file = Sequence(colorFrames: 3, alphaFrames: 1);

        CorruptDataException e = Assert.Throws<CorruptDataException>(() => Raster.Load(file, options: new ReaderOptions { Recovery = RecoveryMode.Strict }));
        Assert.Contains("alpha", e.Message);

        using Raster lenient = Raster.Load(file);
        Assert.Equal(1, lenient.FrameCount);
        Assert.Contains(lenient.Metadata.Warnings, w => w.Id == "Avif.FramesDropped");
    }

    [Theory]
    [InlineData(null, true, 12, true)]
    [InlineData(null, false, 10, false)]
    [InlineData(16, true, 12, true)]
    [InlineData(16, false, 12, true)]
    [InlineData(12, true, 12, false)]
    public void AnAnimationFromA16BitFileSaves(int? bitDepth, bool lossless, int written, bool warns)
    {
        List<EgamiDiagnostic> warnings = [];
        EgamiContext context = EgamiContext.Default with { Diagnostics = warnings.Add };
        using Raster<Rgb16> anim = Raster.Create(24, 16, new Rgb16(1000, 20000, 60000), context);
        anim.Frames.Add(anim.Frames[0]);
        anim.Metadata.FormatDetails = new AvifDetails { BitDepth = 16, Lossless = lossless };
        using Raster back = Raster.Load(AvifWriterTests.Save(anim, new AvifWriterOptions { BitDepth = bitDepth, Effort = 2 }));
        Assert.Equal(2, back.FrameCount);
        Assert.Equal(written, ((AvifDetails)back.Metadata.FormatDetails!).BitDepth);
        Assert.Equal(warns, warnings.Any(w => w.Id == "Avif.BitDepthReduced"));
    }

    [Fact]
    public void SavingAnAnimationReturnsItsMemory()
    {
        CountingSource source = new();
        EgamiContext context = new() { Memory = source };
        using (Raster<Rgba8> anim = Raster.Create(32, 24, new Rgba8(10, 20, 30, 255), context))
        {
            anim.Frames.Add(anim.Frames[0]);
            using MemoryStream file = new();
            anim.Save(file, "avif", new AvifWriterOptions { Effort = 2 });
        }

        Assert.Equal(0, source.Live);
    }

    /// <summary>An image sequence of flat frames: a color track, with film grain if given, and an alpha track of its own length.</summary>
    private static byte[] Sequence(int colorFrames, int alphaFrames, AvifFilmGrain? grain = null)
    {
        AvifWriter.Track color = Track(1, "pict", ChromaFormat.Yuv420, colorFrames, grain);
        AvifWriter.Track? alpha = alphaFrames == 0 ? null : Track(2, "auxv", ChromaFormat.Yuv400, alphaFrames, null);
        using MemoryStream file = new();
        AvifWriter.WriteSequenceFile(file, Width, Height, color, alpha, 1, 13, 6,
            HeifImageMetadata.From(new RasterMetadata(), new AvifWriterOptions(), false), 0);
        return file.ToArray();
    }

    private static AvifWriter.Track Track(uint id, string handler, ChromaFormat chroma, int frames, AvifFilmGrain? grain)
    {
        using Av1StreamEncoder encoder = new(new Av1SequenceOptions
        {
            Width = Width,
            Height = Height,
            Chroma = chroma,
            CodePoints = chroma == ChromaFormat.Yuv400 ? new ColorCodePoints(2, 2, 2, true) : new ColorCodePoints(1, 13, 6, true),
            FilmGrain = grain is not null,
        });
        ushort[][] planes = chroma == ChromaFormat.Yuv400
            ? [Flat(Width * Height)]
            : [Flat(Width * Height), Flat(Width * Height / 4), Flat(Width * Height / 4)];
        Av1EncoderInput input = new()
        {
            Width = Width,
            Height = Height,
            BitDepth = 8,
            Chroma = chroma,
            Planes = planes,
            FullRange = true,
        };
        List<byte[]> samples = [];
        for (int i = 0; i < frames; i++)
        {
            samples.Add(encoder.EncodePlanes(input, new Av1FramePlan
            {
                Kind = i == 0 ? Av1FrameKind.Key : Av1FrameKind.Inter,
                Effort = 2,
                FilmGrain = grain is null ? null : AvifWriter.Grain(grain, input),
            }).Data.ToArray());
        }

        return new AvifWriter.Track(id, handler, encoder.Sequence, encoder.SequenceHeader.ToArray(), samples,
            [.. Enumerable.Repeat(40L, frames)], chroma == ChromaFormat.Yuv400 ? null : HeifWriter.ColorNclx(1, 13, 6, true), default);

        static ushort[] Flat(int length) => [.. Enumerable.Repeat((ushort)120, length)];
    }

    private sealed class CountingSource : IPixelMemorySource
    {
        private int _live;

        public int MaxBlockBytes => PooledPixelMemorySource.Shared.MaxBlockBytes;

        public int Live => _live;

        public IMemoryOwner<byte> Allocate(int byteLength, ClearMode clear)
        {
            Interlocked.Increment(ref _live);
            return new Block(this, PooledPixelMemorySource.Shared.Allocate(byteLength, clear));
        }

        private sealed class Block(CountingSource owner, IMemoryOwner<byte> inner) : IMemoryOwner<byte>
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

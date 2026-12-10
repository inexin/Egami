using Egami.Pixels;

namespace Egami.Video.Hevc.Tests;

/// <summary>
/// Inputs the fuzz harness found failing (tests/video/fuzz-regressions/hevc). Each must now be read or rejected with an
/// EgamiException; eleven-bit.h265, a broken 11-bit stream, comes out as 12-bit frames when errors are concealed. The finds of
/// the hevcthreads target (fuzz-regressions/hevc/threads) must give the same frames on any number of threads.
/// </summary>
public sealed class FuzzRegressionTests
{
    public static TheoryData<string> Inputs => [.. Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "fuzz-regressions")).Select(f => Path.GetFileName(f))];

    [Theory]
    [MemberData(nameof(Inputs))]
    public void ReadsOrRejectsCleanly(string input)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fuzz-regressions", input));
        MediaContext context = MediaContext.Default.WithHevc() with { Egami = EgamiContext.Default with { MaxParallelism = 2, Diagnostics = _ => { } } };
        int frames = 0;
        foreach (DecodeErrorMode mode in (DecodeErrorMode[])[DecodeErrorMode.Skip, DecodeErrorMode.Conceal])
        {
            try
            {
                using VideoReader reader = VideoReader.Open(new MemoryStream(data), new VideoReaderOptions { Errors = mode }, context);
                while (reader.ReadFrame() is { } frame)
                {
                    using (frame)
                    {
                        if (input == "eleven-bit.h265")
                        {
                            Assert.Equal(12, Assert.IsType<YuvRaster<ushort>>(frame.Planes).BitDepth);
                        }

                        frames++;
                    }
                }
            }
            catch (EgamiException)
            {
            }
        }

        if (input == "eleven-bit.h265")
        {
            Assert.True(frames > 0);
        }
    }

    public static TheoryData<string> ThreadInputs => [.. Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "fuzz-regressions", "threads")).Select(f => Path.GetFileName(f))];

    [Theory]
    [MemberData(nameof(ThreadInputs))]
    public void BrokenStreamsConcealAlikeOnAnyThreadCount(string input)
    {
        // The hevcthreads fuzz target's finds (V10 stage B). error-mid-packet.bin: a NAL unit in the middle of a packet is
        // broken, after a picture has gone to a frame worker; the frames out before the error must be whole when the adapter
        // takes them and starts again at the next IRAP picture.
        byte[] data = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fuzz-regressions", "threads", input));
        List<string> one = Frames(data, 1);
        Assert.Equal(one, Frames(data, 2));
        Assert.Equal(one, Frames(data, 8));
    }

    private static List<string> Frames(byte[] data, int threads)
    {
        MediaContext context = MediaContext.Default.WithHevc() with { Egami = EgamiContext.Default with { MaxParallelism = threads, Diagnostics = _ => { } } };
        using VideoReader reader = VideoReader.Open(new MemoryStream(data), new VideoReaderOptions { Errors = DecodeErrorMode.Conceal }, context);
        List<string> hashes = [];
        while (reader.ReadFrame() is { } frame)
        {
            using (frame)
            {
                hashes.Add(DecodeTests.Md5(frame.Raster));
            }
        }

        return hashes;
    }
}

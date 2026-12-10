namespace Egami.Video.H264.Tests;

/// <summary>
/// Inputs the fuzz harness found failing (tests/video/fuzz-regressions/h264): broken parameter sets in a raw stream or an avcC
/// record. Each must now be read or rejected with an EgamiException, and a broken stream never throws the codec's
/// CorruptDataException outside Throw mode.
/// </summary>
public sealed class FuzzRegressionTests
{
    public static TheoryData<string> Inputs => [.. Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "fuzz-regressions")).Select(f => Path.GetFileName(f))];

    [Theory]
    [MemberData(nameof(Inputs))]
    public void ReadsOrRejectsCleanly(string input)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fuzz-regressions", input));
        MediaContext context = MediaContext.Default.WithH264() with { Egami = EgamiContext.Default with { MaxParallelism = 2, Diagnostics = _ => { } } };
        foreach (DecodeErrorMode mode in (DecodeErrorMode[])[DecodeErrorMode.Skip, DecodeErrorMode.Conceal])
        {
            try
            {
                using VideoReader reader = VideoReader.Open(new MemoryStream(data), new VideoReaderOptions { Errors = mode }, context);
                while (reader.ReadFrame() is { } frame)
                {
                    frame.Dispose();
                }
            }
            catch (EgamiException e) when (e is not CorruptDataException { FormatName: "H.264" })
            {
            }
        }
    }

    public static TheoryData<string> ThreadInputs => [.. Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "fuzz-regressions", "threads")).Select(f => Path.GetFileName(f))];

    [Theory]
    [MemberData(nameof(ThreadInputs))]
    public void BrokenMbaffPairsConcealAlikeOnAnyThreadCount(string input)
    {
        // The h264threads fuzz target's finds (V10): MBAFF slices that break inside a macroblock pair, or run out after its top
        // macroblock. The pair is filled from the frame before, so no frame depends on what a reused buffer held.
        byte[] data = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fuzz-regressions", "threads", input));
        Assert.Equal(Frames(data, 1), Frames(data, 8));
    }

    private static List<string> Frames(byte[] data, int threads)
    {
        MediaContext context = MediaContext.Default.WithH264() with { Egami = EgamiContext.Default with { MaxParallelism = threads, Diagnostics = _ => { } } };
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

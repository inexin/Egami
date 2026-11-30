using Egami.Formats;
using Egami.Formats.Av1;
using Egami.Pixels;
using Egami.Tests.Streaming;

namespace Egami.Tests.Formats.Avif;

/// <summary>
/// Inputs the AVIF fuzz targets found (tests/images/fuzz/avif and av1): each must load every way or throw an
/// <see cref="EgamiException"/>.
/// </summary>
public class AvifFuzzRegressionTests
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "images", "fuzz");

    public static TheoryData<string> AvifFiles() => [.. Directory.GetFiles(Path.Combine(Folder, "avif")).Select(p => Path.GetFileName(p)).Order(StringComparer.Ordinal)];

    public static TheoryData<string> Av1StreamFiles() => [.. Directory.GetFiles(Path.Combine(Folder, "av1stream")).Select(p => Path.GetFileName(p)).Order(StringComparer.Ordinal)];

    public static TheoryData<string> Av1Files() => [.. Directory.GetFiles(Path.Combine(Folder, "av1")).Select(p => Path.GetFileName(p)).Order(StringComparer.Ordinal)];

    [Theory]
    [MemberData(nameof(AvifFiles))]
    public void AvifInputsLoadOrFailCleanly(string file)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Folder, "avif", file));
        foreach (RecoveryMode recovery in (RecoveryMode[])[RecoveryMode.Lenient, RecoveryMode.Strict])
        {
            ReaderOptions options = new() { Recovery = recovery };
            try
            {
                Raster.Probe(data, options: options);
                using Raster raster = Raster.Load(data, options: options);
                using Raster<Rgba8> converted = Raster.Load<Rgba8>(new SimpleStreamingTests.NonSeekableStream(data), options: options);
            }
            catch (EgamiException)
            {
            }
        }
    }

    /// <summary>
    /// A gain map grid the file does not locate is dropped with a warning that names no offset, rather than -1, which no
    /// diagnostic may carry (found by the avif target, 2026-10-31).
    /// </summary>
    [Fact]
    public void ADroppedGainMapGridWarnsWithoutAnOffset()
    {
        List<EgamiDiagnostic> diagnostics = [];
        EgamiContext context = EgamiContext.Default with { Diagnostics = diagnostics.Add, DiagnosticLevel = DiagnosticLevel.Debug };
        using Raster raster = Raster.Load(File.ReadAllBytes(Path.Combine(Folder, "avif", "gain-map-grid-unlocated.avif")), context);
        EgamiDiagnostic dropped = Assert.Single(diagnostics, d => d.Id == "Avif.GainMapDropped");
        Assert.Null(dropped.Offset);
        Assert.All(diagnostics, d => Assert.True(d.Offset is null or >= 0));
    }

    /// <summary>The raw AV1 inputs decode, on one thread and on four, or throw a <see cref="CorruptDataException"/> either way.</summary>
    [Theory]
    [MemberData(nameof(Av1Files))]
    public void Av1InputsDecodeOrFailCleanly(string file)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Folder, "av1", file));
        foreach (int parallelism in (int[])[1, 4])
        {
            try
            {
                Av1Frame frame = Av1Decoder.DecodeFirstFrame(data, "AV1", parallelism: parallelism, cancellationToken: TestContext.Current.CancellationToken);
                Av1FilmGrainSynthesis.Apply(frame);
            }
            catch (EgamiException)
            {
            }
        }
    }

    /// <summary>
    /// The av1stream target's inputs, laid out as it reads them (an options byte, then temporal units behind two-byte lengths):
    /// each unit decodes or throws an <see cref="EgamiException"/>. tile-group-gap-* hold tile groups that skip tiles, which
    /// left blocks unset for the loop filter to trip on (found 2026-11-30).
    /// </summary>
    [Theory]
    [MemberData(nameof(Av1StreamFiles))]
    public void Av1StreamInputsDecodeOrFailCleanly(string file)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Folder, "av1stream", file));
        foreach (int parallelism in (int[])[1, 4])
        {
            using Av1StreamDecoder decoder = new(new Av1DecoderOptions { ApplyFilmGrain = (data[0] & 1) != 0 }, EgamiContext.Default with { MaxParallelism = parallelism });
            for (int at = 1; at + 2 <= data.Length;)
            {
                int length = Math.Min(data[at] | (data[at + 1] << 8), data.Length - at - 2);
                byte[] unit = data.AsSpan(at + 2, length).ToArray();
                at += 2 + length;
                try
                {
                    decoder.Send(unit);
                }
                catch (EgamiException)
                {
                }
            }
        }
    }
}

using System.Security.Cryptography;

using Egami.Formats.Psd;
using Egami.Pixels;
using Egami.Tests.Formats.Tiff;

namespace Egami.Tests.Formats.Psd;

/// <summary>
/// The flattener's output over the PSD corpus, bit for bit: each way of flattening each file against the hash recorded in
/// <c>reference/psd/flatten-hashes.txt</c>. A change that means to alter the output rewrites the file with
/// <c>EGAMI_UPDATE_PSD_HASHES=1</c> and says why.
/// </summary>
public class PsdFlattenHashTests
{
    private const string Name = "flatten-hashes.txt";

    [Fact]
    public void FlatteningTheCorpusGivesTheSameBits()
    {
        SortedDictionary<string, string> actual = new(StringComparer.Ordinal);
        foreach (string path in Directory.GetFiles(PsdReaderTests.Images))
        {
            string name = Path.GetFileName(path);
            Add(actual, name + " load", () => Raster.Load(path, EgamiContext.Default, new PsdReaderOptions { Composite = PsdComposite.Flatten }));
            Add(actual, name + " flatten", () => Flat(path, null));
            Add(actual, name + " plain", () => Flat(path, new PsdFlattenOptions { ApplyEffects = false, ApplyAdjustments = false }));
            using PsdDocument? document = Try(() => PsdImage.ReadLayers(path));
            if (document?.ColorMode == PsdColorMode.Cmyk)
            {
                using InkRaster ink = document.FlattenInk();
                actual[name + " ink"] = Hash(ink);
            }
        }

        string lines = string.Concat(actual.Select(e => $"{e.Key} {e.Value}\n"));
        if (Environment.GetEnvironmentVariable("EGAMI_UPDATE_PSD_HASHES") == "1")
        {
            File.WriteAllText(Path.Combine(Source(), "reference", "psd", Name), lines);
        }

        string[] expected = File.ReadAllLines(Path.Combine(PsdReaderTests.References, Name));
        Assert.Equal(expected, lines.Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    private static string Source([System.Runtime.CompilerServices.CallerFilePath] string file = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", "..", ".."));

    private static Raster Flat(string path, PsdFlattenOptions? options)
    {
        using PsdDocument document = PsdImage.ReadLayers(path);
        return document.Flatten(options);
    }

    private static T? Try<T>(Func<T> read)
        where T : class
    {
        try
        {
            return read();
        }
        catch (EgamiException)
        {
            return null;
        }
    }

    private static void Add(SortedDictionary<string, string> hashes, string key, Func<Raster> flatten)
    {
        using Raster? raster = Try(flatten);
        if (raster is null)
        {
            hashes[key] = "refused";
            return;
        }

        string warnings = string.Join(',', raster.Metadata.Warnings.Select(w => w.Id));
        string type = raster.GetType().GenericTypeArguments[0].Name;
        hashes[key] = $"{raster.Width}x{raster.Height} {type} {Convert.ToHexStringLower(SHA256.HashData(TiffReference.Bytes(raster)))} [{warnings}]";
    }

    private static string Hash(InkRaster ink)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (int y = 0; y < ink.Height; y++)
        {
            for (int p = 0; p <= ink.Plates.Count; p++)
            {
                InkPlate plate = p < ink.Plates.Count ? ink.Plates[p] : ink.Alpha;
                hash.AppendData(plate.Depth == InkDepth.Unorm8 ? plate.Row8(y) : System.Runtime.InteropServices.MemoryMarshal.AsBytes(plate.Row16(y)));
            }
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}

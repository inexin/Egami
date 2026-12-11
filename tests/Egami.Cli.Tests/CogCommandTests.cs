using System.Text.Json;

using Egami.Formats.Tiff;
using Egami.Metadata;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Cli.Tests;

/// <summary>COG stage C: <c>convert --cog</c> writes a Cloud Optimized GeoTIFF, and <c>info</c> and <c>info --check-cog</c> report one.</summary>
public sealed class CogCommandTests : IDisposable
{
    private readonly Tool _tool = new();

    public void Dispose() => _tool.Dispose();

    [Fact]
    public void ConvertCogWritesWhatTheLibraryWrites()
    {
        string name = SaveMap("map.tif", 1100, 700);
        ToolRun run = _tool.Run("convert", name, "-o", "cog.tif", "--cog", "--set", "tiff.tile-size=256", "--set", "tiff.overview-filter=nearest", "--set", "tiff.overview-count=2");
        Assert.True(run.Code == 0, run.Error);

        using Raster source = Raster.Load(_tool.PathOf(name));
        using MemoryStream expected = new();
        source.Save(expected, TiffFormat.Info, new TiffWriterOptions { CloudOptimized = true, TileSize = 256, OverviewFilter = ResampleFilter.Nearest, OverviewCount = 2 });
        Assert.Equal(expected.ToArray(), File.ReadAllBytes(_tool.PathOf("cog.tif")));
        CloudOptimizedCheck check = TiffImage.CheckCloudOptimized(_tool.PathOf("cog.tif"));
        Assert.True(check.IsCloudOptimized, string.Join("; ", check.Errors));
        Assert.Equal([new Size(550, 350), new Size(275, 175)], check.Overviews);
    }

    [Fact]
    public void CogIsForTiffOnly()
    {
        string name = SaveMap("map.tif", 64, 64);
        ToolRun run = _tool.Run("convert", name, "-o", "map.png", "--cog");
        Assert.Equal(2, run.Code);
        Assert.Contains("--cog writes TIFF", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void InfoSaysWhetherATiffIsCloudOptimized()
    {
        string plain = SaveMap("plain.tif", 1100, 700);
        Assert.Equal(0, _tool.Run("convert", plain, "-o", "cog.tif", "--cog", "--set", "tiff.tile-size=256").Code);

        // A plain TIFF without overviews gets no cog line; a COG gets one with its overviews.
        ToolRun text = _tool.Run("info", plain, "cog.tif");
        Assert.Equal(0, text.Code);
        string[] lines = text.Text.Lines().Split('\n');
        int second = Array.FindIndex(lines, l => l.StartsWith("cog.tif:", StringComparison.Ordinal));
        Assert.DoesNotContain(lines[..second], l => l.StartsWith("  cog", StringComparison.Ordinal));
        Assert.Contains("  cog            yes, 3 overviews: 550x350, 275x175, 137x87", lines);

        JsonElement files = Files(_tool.Run("info", plain, "cog.tif", "--json"));
        Assert.False(files[0].GetProperty("cloudOptimized").GetBoolean());
        Assert.Equal(0, files[0].GetProperty("overviews").GetArrayLength());
        Assert.True(files[1].GetProperty("cloudOptimized").GetBoolean());
        Assert.Equal([550, 275, 137], files[1].GetProperty("overviews").EnumerateArray().Select(o => o.GetProperty("width").GetInt32()));
        Assert.Equal([350, 175, 87], files[1].GetProperty("overviews").EnumerateArray().Select(o => o.GetProperty("height").GetInt32()));
        Assert.False(files[1].TryGetProperty("cogErrors", out _));

        // A PNG has no cloudOptimized property.
        string png = _tool.Copy("pngsuite/basn6a08.png");
        Assert.False(Files(_tool.Run("info", png, "--json"))[0].TryGetProperty("cloudOptimized", out _));
    }

    [Fact]
    public void CheckCogListsProblemsAndFails()
    {
        string plain = SaveMap("plain.tif", 1100, 700);
        Assert.Equal(0, _tool.Run("convert", plain, "-o", "cog.tif", "--cog").Code);

        ToolRun good = _tool.Run("info", "--check-cog", "cog.tif");
        Assert.True(good.Code == 0, good.Error);
        Assert.Contains("  cog            yes, 2 overviews: 550x350, 275x175", good.Text.Lines().Split('\n'));

        ToolRun bad = _tool.Run("info", "--check-cog", "cog.tif", plain);
        Assert.Equal(1, bad.Code);
        string[] lines = bad.Text.Lines().Split('\n');
        Assert.Contains("  cog            no, no overviews", lines);
        Assert.Contains(lines, l => l.StartsWith("  cog error      ", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.StartsWith("  cog warning    No GDAL structural metadata", StringComparison.Ordinal));

        JsonElement files = Files(_tool.Run("info", "--check-cog", "--json", "cog.tif", plain), code: 1);
        Assert.Equal(0, files[0].GetProperty("cogErrors").GetArrayLength());
        Assert.NotEqual(0, files[1].GetProperty("cogErrors").GetArrayLength());
        Assert.NotEqual(0, files[1].GetProperty("cogWarnings").GetArrayLength());

        // A file that is not TIFF fails the check too.
        string png = _tool.Copy("pngsuite/basn6a08.png");
        ToolRun notTiff = _tool.Run("info", "--check-cog", png);
        Assert.Equal(1, notTiff.Code);
        Assert.Contains("  cog            no, PNG is not TIFF", notTiff.Text.Lines().Split('\n'));
    }

    [Fact]
    public void RunSaveTakesCogAndWorkflowsKeepIt()
    {
        string name = SaveMap("map.tif", 300, 200);
        ToolRun run = _tool.Run("run", name, "save", "cog.tif", "--cog", "--save-workflow", "w.json");
        Assert.True(run.Code == 0, run.Error);
        Assert.True(TiffImage.CheckCloudOptimized(_tool.PathOf("cog.tif")).IsCloudOptimized);
        using JsonDocument workflow = JsonDocument.Parse(File.ReadAllText(_tool.PathOf("w.json")));
        Assert.True(workflow.RootElement.GetProperty("steps")[0].GetProperty("cog").GetBoolean());

        File.Delete(_tool.PathOf("cog.tif"));
        ToolRun again = _tool.Run("run", name, "--workflow", "w.json");
        Assert.True(again.Code == 0, again.Error);
        Assert.True(TiffImage.CheckCloudOptimized(_tool.PathOf("cog.tif")).IsCloudOptimized);
    }

    private static JsonElement Files(ToolRun run, int code = 0)
    {
        Assert.True(run.Code == code, run.Error);
        using JsonDocument document = JsonDocument.Parse(run.Text);
        return document.RootElement.GetProperty("files").Clone();
    }

    private string SaveMap(string name, int width, int height)
    {
        using Raster<Gray16> raster = Raster.Create<Gray16>(width, height);
        for (int y = 0; y < height; y++)
        {
            Span<Gray16> row = raster.Row(y);
            for (int x = 0; x < width; x++)
            {
                row[x] = new Gray16((ushort)((x * 37) + (y * 11)));
            }
        }

        raster.Metadata.GeoReference = GeoReference.FromTransform(new GeoTransform(500000, 6650000, 30, -30), GeoCrs.Projected(32633));
        raster.Save(_tool.PathOf(name));
        return name;
    }
}

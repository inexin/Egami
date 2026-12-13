using Egami.Tests.Memory;

namespace Egami.Tests.Metadata;

/// <summary>
/// What reading and editing metadata allocate, for each format that can be edited: an edit and a read cost the metadata and the
/// file's structure, never the pixels.
/// </summary>
[Trait("Category", AllocationMeter.Category)]
public class MetadataAllocationTests
{
    private static readonly string Images = Path.Combine(AppContext.BaseDirectory, "images");

    // The image, then what an edit and a read may allocate: about half as much again as measured (2026-12-13).
    public static TheoryData<string, long, long> Budgets()
    {
        (string Image, long Edit, long Read)[] rows =
        [
            ("jpeg/duck-420.jpg", 70_000, 6_000),
            ("pngsuite/PngSuite.png", 65_000, 3_000),
            ("webp/anim-lossless.webp", 65_000, 2_000),
            ("gif/loop-3.gif", 80_000, 4_000),
            ("tiff/bilevel-g3.tif", 105_000, 8_000),
            ("psd/bitmap-rle.psd", 70_000, 2_000),
            ("avif/duck-420-q60.avif", 220_000, 150_000),
            ("heic/duck-hm-thumb.heic", 225_000, 150_000),
            ("jxl/camera-sony-rx1rm2-709-d1.jxl", 80_000, 21_000),
        ];
        TheoryData<string, long, long> data = [];
        foreach ((string image, long edit, long read) in rows)
        {
            data.Add(AllocationMeter.OnDemand
                ? new TheoryDataRow<string, long, long>(image, edit, read)
                : new TheoryDataRow<string, long, long>(image, edit, read) { Skip = "Allocation-budget test: set EGAMI_ALLOCATION_TESTS=1 to run it." });
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Budgets))]
    public void EditingAndReadingAllocate(string image, long editBudget, long readBudget)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Images, image));
        using MemoryStream destination = new((file.Length * 2) + 65536);
        long edit = AllocationMeter.Fewest(() =>
        {
            destination.SetLength(0);
            Raster.EditMetadata(new MemoryStream(file, false), destination, m => m.SetCopyright("Ada Lovelace"));
        });
        long read = AllocationMeter.Fewest(() => Raster.ReadMetadata(new MemoryStream(file, false)));
        long probe = AllocationMeter.Fewest(() => Raster.Probe(new MemoryStream(file, false)));
        TestContext.Current.TestOutputHelper!.WriteLine($"{image}: file {file.Length:N0}, edit {edit:N0}, read {read:N0}, probe {probe:N0} bytes allocated");
        Assert.True(edit < editBudget, $"The edit allocated {edit:N0} bytes; the budget is {editBudget:N0}");
        Assert.True(read < readBudget, $"The read allocated {read:N0} bytes; the budget is {readBudget:N0}");
    }
}

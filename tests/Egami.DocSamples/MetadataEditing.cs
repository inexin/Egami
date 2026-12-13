using Egami.Metadata;

namespace Egami.DocSamples;

[Collection("Samples")]
public class MetadataEditing
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Read()
    {
        using SampleFiles files = new();

        #region read
        // No pixel is decoded, so this is quick even for a huge file.
        RasterMetadata metadata = Raster.ReadMetadata("duck.jpg");
        Console.WriteLine($"{metadata.FormatName}: {metadata.Exif?.CameraModel}, {metadata.XmpData?.Title}");
        #endregion

        #region read-async
        RasterMetadata same = await Raster.ReadMetadataAsync("duck.jpg", cancellationToken: Ct);
        #endregion

        Assert.Equal(metadata.FormatName, same.FormatName);
    }

    [Fact]
    public void EditFile()
    {
        using SampleFiles files = new();

        #region edit-file
        // The pixels are copied as they are; only the metadata segments are written anew.
        Raster.EditMetadata("duck.jpg", metadata =>
        {
            metadata.RemoveGps();
            metadata.SetCopyright("© 2026 Ada Lovelace");
        });
        #endregion

        #region helpers
        Raster.EditMetadata("duck.jpg", m =>
        {
            m.SetArtist("Ada Lovelace");
            m.SetDescription("A duck on a pond");
            m.SetKeywords("duck", "pond");
            m.SetRating(5);
            m.SetDateTaken(new DateTime(2026, 6, 1, 14, 30, 0), TimeSpan.FromHours(2));
            m.SetOrientation(ImageOrientation.Normal);
            m.SetCopyright("© 2026 Ada Lovelace");
        });
        #endregion

        Assert.Equal(["duck", "pond"], Raster.ReadMetadata("duck.jpg").XmpData!.Keywords);
    }

    [Fact]
    public void Streams()
    {
        using SampleFiles files = new();

        #region edit-stream
        using (FileStream source = File.OpenRead("duck.jpg"))
        using (FileStream destination = File.Create("tagged.jpg"))
        {
            Raster.EditMetadata(source, destination, m => m.Text.Add(new TextEntry("Comment", "Checked")));
        }
        #endregion

        #region copy-metadata
        // Give one file the EXIF and XMP of another, leaving its color profile and comments alone.
        RasterMetadata from = Raster.ReadMetadata("tagged.jpg");
        using (FileStream source = File.OpenRead("sideways.jpg"))
        using (FileStream destination = File.Create("copied.jpg"))
        {
            MetadataEditOptions only = new() { Blocks = MetadataBlocks.Exif | MetadataBlocks.Xmp };
            Raster.EditMetadata(source, destination, from, only);
        }
        #endregion

        Assert.True(File.Exists("copied.jpg"));
    }

    [Fact]
    public void Options()
    {
        using SampleFiles files = new();

        #region options
        MetadataEditOptions options = new()
        {
            Blocks = MetadataBlocks.All & ~MetadataBlocks.Icc, // never touch the color profile
            KeepExifThumbnail = false,                          // it may show what was cropped away
        };
        MetadataEditResult result = Raster.EditMetadata("duck.jpg", m => m.RemoveGps(), options);
        #endregion

        #region result
        Console.WriteLine($"{result.ChangedBlocks}: {result.BytesBefore} -> {result.BytesAfter} bytes");
        foreach (EgamiDiagnostic warning in result.Warnings)
        {
            Console.WriteLine($"{warning.Id}: {warning.Message}");
        }
        #endregion
    }
}

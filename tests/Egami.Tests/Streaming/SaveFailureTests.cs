using Egami.Formats.Png;
using Egami.Pixels;
using Egami.Quantization;

namespace Egami.Tests.Streaming;

/// <summary>A save to a path that cannot succeed leaves the file that is already there as it was.</summary>
public sealed class SaveFailureTests : IDisposable
{
    private static readonly byte[] Kept = [.. "kept"u8];

    private readonly string _folder = Directory.CreateTempSubdirectory("egami-save-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task SavingToAFormatWithoutAWriterKeepsTheFile()
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(4, 4);
        string path = Existing("a.eps");

        Assert.Throws<UnsupportedFormatException>(() => raster.Save(path));
        AssertKept(path);
        Assert.Throws<UnsupportedFormatException>(() => raster.Save(path, null, null, TestContext.Current.CancellationToken));
        AssertKept(path);
        await Assert.ThrowsAsync<UnsupportedFormatException>(() => raster.SaveAsync(path, null, TestContext.Current.CancellationToken));
        AssertKept(path);
        await Assert.ThrowsAsync<UnsupportedFormatException>(() => raster.SaveAsync(path, null, null, TestContext.Current.CancellationToken));
        AssertKept(path);
        Assert.Throws<UnsupportedFormatException>(() => Raster.SaveAll([raster], path));
        AssertKept(path);
        Assert.Throws<UnsupportedFormatException>(() => Raster.SaveAll([raster], path, null, null, TestContext.Current.CancellationToken));
        AssertKept(path);
    }

    [Fact]
    public async Task SavingADisposedRasterKeepsTheFile()
    {
        Raster<Rgba8> raster = Raster.Create<Rgba8>(4, 4);
        raster.Dispose();
        string path = Existing("a.png");

        Assert.Throws<ObjectDisposedException>(() => raster.Save(path));
        AssertKept(path);
        Assert.Throws<ObjectDisposedException>(() => raster.Save(path, null, null, TestContext.Current.CancellationToken));
        AssertKept(path);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => raster.SaveAsync(path, null, TestContext.Current.CancellationToken));
        AssertKept(path);
        Assert.Throws<ObjectDisposedException>(() => Raster.SaveAll([raster], path));
        AssertKept(path);
    }

    [Fact]
    public async Task SavingWithACanceledTokenKeepsTheFile()
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(4, 4);
        string path = Existing("a.png");
        CancellationToken canceled = new(canceled: true);

        Assert.ThrowsAny<OperationCanceledException>(() => raster.Save(path, null, null, canceled));
        AssertKept(path);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => raster.SaveAsync(path, null, canceled));
        AssertKept(path);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => raster.SaveAsync(path, null, null, canceled));
        AssertKept(path);
        Assert.ThrowsAny<OperationCanceledException>(() => Raster.SaveAll([raster], path, null, null, canceled));
        AssertKept(path);
    }

    [Fact]
    public void SavingAnIndexedImageThatCannotBeWrittenKeepsTheFile()
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(4, 4);
        using IndexedImage indexed = raster.ToIndexed();

        string jpeg = Existing("a.jpg");
        Assert.Throws<NotSupportedException>(() => indexed.Save(jpeg));
        AssertKept(jpeg);

        string eps = Existing("a.eps");
        Assert.Throws<UnsupportedFormatException>(() => indexed.Save(eps));
        AssertKept(eps);

        string png = Existing("a.png");
        using IndexedImage past = IndexedImage.Create(1, 1, indexed.Palette, [200]);
        Assert.Throws<InvalidOperationException>(() => past.Save(png));
        AssertKept(png);

        indexed.Dispose();
        Assert.Throws<ObjectDisposedException>(() => indexed.Save(png));
        AssertKept(png);
    }

    [Fact]
    public void AFileThatCannotBeOpenedIsNotDeleted()
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(4, 4);
        string path = Existing("a.png");

        // The holder lets others delete the file but not write it, so the open for writing fails.
        using (FileStream holder = new(path, FileMode.Open, FileAccess.Read, FileShare.Delete))
        {
            Assert.ThrowsAny<IOException>(() => raster.Save(path));
        }

        AssertKept(path);
    }

    [Fact]
    public void StartingAnEncoderForAFormatWithoutAWriterKeepsTheFile()
    {
        string path = Existing("a.psd");
        Assert.Throws<UnsupportedFormatException>(() => RasterEncoder.Create<Rgb8>(path, 4, 4));
        AssertKept(path);
    }

    [Fact]
    public void StartingAnEncoderWithRefusedOptionsKeepsTheFile()
    {
        string path = Existing("a.png");
        PngWriterOptions options = new() { ColorType = PngColorType.Palette };
        Assert.Throws<NotSupportedException>(() => RasterEncoder.Create<Rgb8>(path, 4, 4, options));
        AssertKept(path);
    }

    [Fact]
    public void AnEncoderReplacesAnExistingFile()
    {
        string path = Path.Combine(_folder, "a.png");
        File.WriteAllBytes(path, new byte[100_000]);
        using (Raster<Rgb8> raster = Raster.Create<Rgb8>(4, 4))
        using (RasterEncoder<Rgb8> encoder = RasterEncoder.Create<Rgb8>(path, 4, 4))
        {
            encoder.WriteRows(raster);
            encoder.Complete();
        }

        using MemoryStream expected = new();
        using (Raster<Rgb8> raster = Raster.Create<Rgb8>(4, 4))
        {
            raster.Save(expected, "png");
        }

        Assert.Equal(expected.ToArray(), File.ReadAllBytes(path));
    }

    private string Existing(string name)
    {
        string path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, Kept);
        return path;
    }

    private static void AssertKept(string path)
    {
        Assert.True(File.Exists(path), "The file is gone.");
        Assert.Equal(Kept, File.ReadAllBytes(path));
    }
}

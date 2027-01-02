using System.Buffers.Binary;

using Egami.Formats;
using Egami.Formats.Png;
using Egami.Metadata;
using Egami.Pixels;
using Egami.Streaming;

namespace Egami.Tests.Formats.Png;

/// <summary>Animations, options and large headers that PNG reading and writing take as the PNG specification has them.</summary>
public class PngCompatibilityTests
{
    [Fact]
    public void WorkingBytesOfTheLargestInterlacedImageStayPositive()
    {
        PngBuilder builder = new(1, 1, PngColorType.Rgba, 16) { Interlaced = true };
        byte[] file = builder.Build();
        BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(16), int.MaxValue);
        BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(20), int.MaxValue);
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(29), Crc32.Update(0, file.AsSpan(12, 17)));
        EgamiContext context = new() { Limits = new SafetyLimits { MaxWidth = int.MaxValue, MaxHeight = int.MaxValue, MaxPixels = long.MaxValue } };

        RasterInfo info = Raster.Probe(file, context: context);

        Assert.Equal(long.MaxValue, info.WorkingBytes);
    }

    [Fact]
    public void ABadZlibHeaderIsRefusedAgainByALaterRead()
    {
        PngBuilder builder = new(4, 4, PngColorType.Rgb, 8) { EditCompressed = data => [0, 0, .. data.AsSpan(2)] };
        using RasterDecoder decoder = RasterDecoder.Open(builder.Build(), PngFormat.Info);
        using Raster<Rgb8> band = Raster.Create<Rgb8>(4, 4);

        Assert.Throws<CorruptDataException>(() => decoder.ReadRows(band));
        Assert.Throws<CorruptDataException>(() => decoder.ReadRows(band));
    }

    [Fact]
    public void ReadingAnAnimationsMetadataGivesItsPlayCount()
    {
        using Raster<Rgba8> animation = Raster.Create<Rgba8>(4, 4);
        animation.Frames.Add(animation.Frames[0]);
        animation.Metadata.LoopCount = 3;
        using MemoryStream file = new();
        animation.Save(file, PngFormat.Info);

        RasterMetadata metadata = Raster.ReadMetadata(file.ToArray());

        Assert.Equal(3, metadata.LoopCount);
    }

    [Fact]
    public void ARangeOfFramesKeepsTheMetadataAfterThem()
    {
        using Raster<Rgba8> animation = Raster.Create<Rgba8>(4, 4);
        animation.Frames.Add(animation.Frames[0]);
        animation.Frames.Add(animation.Frames[0]);
        using MemoryStream saved = new();
        animation.Save(saved, PngFormat.Info);
        byte[] whole = saved.ToArray();
        byte[] text = Chunk("tEXt", PngBuilder.Latin1("Title", "after"));
        byte[] file = [.. whole.AsSpan(0, whole.Length - 12), .. text, .. whole.AsSpan(whole.Length - 12)];
        ReaderOptions options = new() { Frames = ..1 };

        using Raster loaded = Raster.Load(file, options: options);
        using RasterDecoder decoder = RasterDecoder.Open(file, PngFormat.Info, options: options);
        using Raster streamed = decoder.ReadAll();

        Assert.Equal("after", Assert.Single(loaded.Metadata.Text, t => t.Key == "Title").Value);
        Assert.Equal("after", Assert.Single(streamed.Metadata.Text, t => t.Key == "Title").Value);
    }

    [Theory]
    [InlineData("ABCD")]
    [InlineData("ab1d")]
    public void ADamagedChunkAfterARangeOfFramesIsReportedAndTheFramesAreKept(string type)
    {
        byte[] rows = new byte[4 * 13];
        byte[] whole = Apng.Build(4, 4, 8, 2, [(new Rect(0, 0, 4, 4), rows, 0, 0), (new Rect(0, 0, 4, 4), rows, 0, 0)]);
        byte[] unknown = Chunk(type, [1, 2, 3]);
        byte[] file = [.. whole.AsSpan(0, whole.Length - 12), .. unknown, .. whole.AsSpan(whole.Length - 12)];
        ReaderOptions options = new() { Frames = ..1 };

        using Raster loaded = Raster.Load(file, options: options);
        using RasterDecoder decoder = RasterDecoder.Open(file, PngFormat.Info, options: options);
        using Raster streamed = decoder.ReadAll();

        Assert.Contains(loaded.Metadata.Warnings, w => w.Id == "Png.ChunksNotRead");
        Assert.Contains(streamed.Metadata.Warnings, w => w.Id == "Png.ChunksNotRead");
        Assert.Throws<CorruptDataException>(() => Raster.Load(file, options: options with { Recovery = RecoveryMode.Strict }));
    }

    [Fact]
    public void AFrameOutOfSequenceIsNotReportedAsEmpty()
    {
        byte[] rows = new byte[4 * 13];
        byte[] file = Apng.Build(4, 4, 8, 2, [(new Rect(0, 0, 4, 4), rows, 0, 0), (new Rect(0, 0, 4, 4), rows, 0, 0)]);
        int at = file.AsSpan().IndexOf("fdAT"u8);
        int length = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(at - 4));
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(at + 4), 99);
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(at + 4 + length), Crc32.Update(0, file.AsSpan(at, 4 + length)));

        using Raster loaded = Raster.Load(file);

        Assert.Contains(loaded.Metadata.Warnings, w => w.Id == "Png.SequenceError");
        Assert.DoesNotContain(loaded.Metadata.Warnings, w => w.Id == "Png.DataEmpty");
    }

    [Fact]
    public void AnEditReplacesRemovesAndAddsTextChunksByKey()
    {
        PngBuilder builder = new(1, 1, PngColorType.Gray, 8);
        foreach ((string key, string value) in new[] { ("a", "1"), ("b", "2"), ("a", "1"), ("c", "3") })
        {
            builder.ChunksAfterImageData.Add(("tEXt", PngBuilder.Latin1(key, value)));
        }

        using MemoryStream edited = new();
        Raster.EditMetadata(new MemoryStream(builder.Build()), edited, m =>
        {
            m.Text.Clear();
            foreach ((string key, string value) in new[] { ("a", "1"), ("c", "new"), ("d", "4") })
            {
                m.Text.Add(new TextEntry(key, value));
            }
        });

        RasterMetadata metadata = Raster.ReadMetadata(edited.ToArray());

        Assert.Equal(["a=1", "c=new", "d=4"], metadata.Text.Select(t => $"{t.Key}={t.Value}").Order());
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void AnEditOfVeryManyTextChunksTakesTimeInProportion()
    {
        PngBuilder builder = new(1, 1, PngColorType.Gray, 8);
        builder.ChunksAfterImageData.AddRange(Enumerable.Repeat(("tEXt", PngBuilder.Latin1("a", string.Empty)), 300_000));
        byte[] file = builder.Build();
        System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();

        Raster.EditMetadata(new MemoryStream(file), new MemoryStream(), m => m.Text.Add(new TextEntry("Title", "t")));

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"{clock.Elapsed}");
    }

    [Fact]
    public void AnUnknownFilterModeIsRefused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PngWriterOptions { Filter = (PngFilterMode)99 });
    }

    private static byte[] Chunk(string type, byte[] data)
    {
        byte[] chunk = new byte[12 + data.Length];
        BinaryPrimitives.WriteInt32BigEndian(chunk, data.Length);
        System.Text.Encoding.ASCII.GetBytes(type, chunk.AsSpan(4));
        data.CopyTo(chunk, 8);
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(8 + data.Length), Crc32.Update(0, chunk.AsSpan(4, 4 + data.Length)));
        return chunk;
    }
}

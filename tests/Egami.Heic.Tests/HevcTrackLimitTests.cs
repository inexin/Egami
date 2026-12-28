using Egami.Formats;
using Egami.Formats.Heic;
using Egami.Formats.Heif;
using Egami.Heic.Hevc;
using Egami.Tests.Formats.Heif;

namespace Egami.Heic.Tests;

/// <summary>A HEIC image sequence holds only the pictures its decoder still needs, and checks where its samples lie.</summary>
public class HevcTrackLimitTests
{
    private static HeifFile PanSequence() => HeifFile.Parse(File.ReadAllBytes(Path.Combine(HevcTestFiles.Corpus, "pan-sequence.heic")), "HEIC");

    [Fact]
    public void ATrackHoldsNoMorePicturesHoweverManySamplesItDecodes()
    {
        HeifFile heif = PanSequence();
        HeicSequence sequence = HeicSequence.Find(heif)!;
        using MemoryStream stream = new();
        using EgamiInput input = new(stream, EgamiContext.Default, TestContext.Current.CancellationToken);
        HevcCodec.TrackDecoder track = (HevcCodec.TrackDecoder)new HevcCodec().OpenTrack(sequence.Config, input, 1);
        int pictures = 0, most = 0;
        for (int round = 0; round < 20; round++)
        {
            foreach (HeifSample sample in sequence.Color.Samples)
            {
                track.Send(heif.Bytes.Slice((int)sample.Offset, sample.Size));
                while (round % 2 == 0 ? track.TryTake(out _) : track.TrySkip())
                {
                    pictures++;
                }

                most = Math.Max(most, track.LivePictures);
            }
        }

        Assert.True(pictures > 60, $"{pictures} pictures came out.");
        Assert.True(most <= 8, $"The decoder held {most} pictures at once.");
    }

    [Fact]
    public void AnItemsPlanesStateTheSizeOfTheCodedPicture()
    {
        // 10 x 10 is cut from a larger coded picture, which is what decoding it costs.
        using Egami.Raster<Egami.Pixels.Gray8> source = Egami.Raster.Create<Egami.Pixels.Gray8>(10, 10);
        using MemoryStream file = new();
        source.Save(file, HeicFormat.Info, new HeicWriterOptions());
        HeifFile heif = HeifFile.Parse(file.ToArray(), "HEIC");
        using MemoryStream stream = new();
        using EgamiInput input = new(stream, EgamiContext.Default, TestContext.Current.CancellationToken);

        HeifItem item = heif.PrimaryItem!;
        HeifProperty configuration = heif.Property(item, HeicFile.HvcC)!;
        HeifPlanes planes = new HevcCodec().Decode(HevcConfig.Read(heif, configuration), heif.ItemData(item, input.Limits), input, 1);

        Assert.Equal((10, 10), (planes.Width, planes.Height));
        Assert.True(planes.CodedPixels > 100, $"{planes.CodedPixels} pixels stated.");
    }

    [Fact]
    public void AGridCountsTheCodedPicturesOfItsCells()
    {
        // 25 cells of 2 x 2, each cut from a picture many times that: what is shown is within the limit, what is decoded is not.
        using Egami.Raster<Egami.Pixels.Gray8> source = Egami.Raster.Create<Egami.Pixels.Gray8>(2, 2);
        using MemoryStream saved = new();
        source.Save(saved, HeicFormat.Info, new HeicWriterOptions());
        HeifFile heif = HeifFile.Parse(saved.ToArray(), "HEIC");
        using MemoryStream stream = new();
        using EgamiInput input = new(stream, EgamiContext.Default, TestContext.Current.CancellationToken);

        HeifItem item = heif.PrimaryItem!;
        HeifProperty configuration = heif.Property(item, HeicFile.HvcC)!;
        byte[] data = heif.ItemData(item, input.Limits).ToArray();
        byte[] hvcC = heif.Bytes.Span[configuration.Box.StartIndex..configuration.Box.EndIndex].ToArray();
        byte[] file = TestHeif.Build(
            [new(1, "hvc1", data, [1, 2]), new(2, "grid", TestHeif.Grid(25, 1, 2, 50), [3])],
            [TestHeif.Size(2, 2), hvcC, TestHeif.Size(2, 50)], 2, [("dimg", 2, [.. Enumerable.Repeat(1, 25)])]);
        EgamiContext context = new EgamiContext { Limits = SafetyLimits.Default with { MaxPixels = 100 } }.WithHeic();

        LimitExceededException e = Assert.Throws<LimitExceededException>(() => Raster.Load(file, HeicFormat.Info, context));
        Assert.Equal(nameof(SafetyLimits.MaxPixels), e.LimitName);
    }

    [Fact]
    public void ASampleAtTheEndOfTheOffsetRangeLiesPastTheFile()
    {
        HeifFile source = PanSequence();
        var box = HeifTracks.Read(source)[0].EntryBoxes.Single(b => b.Type.ToString() == "hvcC");
        byte[] config = source.Bytes.Span[box.StartIndex..box.EndIndex].ToArray();
        byte[] file = TestHeif.Sequence("hevc", TestHeif.Track(1, "hvc1", config, TestHeif.Sizes(100, 1), TestHeif.OneChunk(1), TestHeif.Chunk(long.MaxValue)));

        Assert.Throws<CorruptDataException>(() => Raster.Load(file, new EgamiContext().WithHeic()));
    }
}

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
    public void ASampleAtTheEndOfTheOffsetRangeLiesPastTheFile()
    {
        HeifFile source = PanSequence();
        var box = HeifTracks.Read(source)[0].EntryBoxes.Single(b => b.Type.ToString() == "hvcC");
        byte[] config = source.Bytes.Span[box.StartIndex..box.EndIndex].ToArray();
        byte[] file = TestHeif.Sequence("hevc", TestHeif.Track(1, "hvc1", config, TestHeif.Sizes(100, 1), TestHeif.OneChunk(1), TestHeif.Chunk(long.MaxValue)));

        Assert.Throws<CorruptDataException>(() => Raster.Load(file, new EgamiContext().WithHeic()));
    }
}

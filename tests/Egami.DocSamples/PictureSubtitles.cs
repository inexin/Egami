using Egami.Video;
using Egami.Video.Containers;
using Egami.Video.Subtitles;

namespace Egami.DocSamples;

[Collection("Samples")]
public class PictureSubtitleSamples
{
    [Fact]
    public void Files()
    {
        using SampleFiles files = new();

        #region picture-subtitles
        // A DVD's subtitles as ripping tools write them: movie.idx with movie.sub. Each cue is decoded when you ask for it.
        PictureSubtitles subtitles = PictureSubtitles.Load("movie.idx");
        Console.WriteLine($"{subtitles.Language}: {subtitles.Cues.Count} pictures on a {subtitles.Canvas.Width}x{subtitles.Canvas.Height} canvas");

        for (int i = 0; i < subtitles.Cues.Count; i++)
        {
            PictureSubtitleCue cue = subtitles.Cues[i];
            foreach (SubtitlePicture picture in subtitles.Decode(i))
            {
                using (picture)
                {
                    picture.Pixels.Save($"{cue.Start.ToTimeSpan():hh\\.mm\\.ss\\.fff}.png");
                    Console.WriteLine($"{cue.Start.ToTimeSpan()} to {cue.End.ToTimeSpan()} at {picture.Position.X},{picture.Position.Y}");
                }
            }
        }
        #endregion

        Assert.Equal(8, subtitles.Cues.Count);
        Assert.Equal(8, Directory.GetFiles(".", "00.*.png").Length);
    }

    [Fact]
    public void Track()
    {
        using SampleFiles files = new();

        #region picture-subtitles-track
        using IDemuxer demuxer = MediaFile.OpenDemuxer("disc.mkv");
        TrackInfo track = demuxer.Tracks.First(t => PictureSubtitles.IsPictureCodec(t.CodecId));
        PictureSubtitles subtitles = PictureSubtitles.ReadTrack(demuxer, track);
        int forced = subtitles.Cues.Count(cue => cue.Forced);
        #endregion

        Assert.Equal(1, forced);
    }
}

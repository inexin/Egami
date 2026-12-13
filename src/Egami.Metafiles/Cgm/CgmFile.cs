using Egami.Metafiles.Reading;

namespace Egami.Metafiles.Cgm;

/// <summary>Where a picture starts in its file, its size in points and the VDC units in an inch at that size.</summary>
internal readonly record struct CgmPicture(int Start, float Width, float Height, float UnitsPerInch);

/// <summary>
/// A CGM file as its pictures: one walk over the commands finds where each begins, and each picture asked for is played once
/// without a canvas, to check it, gather its warnings and learn its size.
/// </summary>
internal static class CgmFile
{
    /// <summary>Returns whether the data is a CGM, in the binary or the clear text encoding.</summary>
    public static bool IsCgm(ReadOnlySpan<byte> data) =>
        CgmBinaryReader.LooksLikeBinaryCgm(data) || CgmTextReader.LooksLikeClearText(data);

    /// <summary>Finds where the pictures begin; what is wrong with the file as a whole goes into <paramref name="report"/>.</summary>
    public static List<int> FindPictures(byte[] data, SafetyLimits limits, MetafileReport report)
    {
        List<int> starts = [];
        CgmReader reader = CgmReader.Create(data);
        bool ended = false;
        while (!ended && reader.MoveNext())
        {
            if (reader.Element.Code == 3)
            {
                if (starts.Count >= limits.MaxFrames)
                {
                    throw new LimitExceededException(nameof(SafetyLimits.MaxFrames), limits.MaxFrames, starts.Count + 1L);
                }

                starts.Add((int)reader.Offset);
            }

            ended = reader.Element.Code == 2;
        }

        if (!ended)
        {
            report.Warn("Metafile.TruncatedRecord", "The CGM ends before END METAFILE; what was read is kept.", reader.Position);
        }

        return starts;
    }

    /// <summary>Reads one picture's facts.</summary>
    public static MetafileContent ReadPicture(byte[] data, int start, MetafileReport report)
    {
        CgmPlayer player = CgmPlayer.Play(data, start, report);
        IReadOnlyList<MetafileObject> objects = player.Objects();
        return new MetafileContent
        {
            Data = data,
            Kind = MetafileKind.Cgm,
            Records = [],
            Description = player.Description,
            Cgm = new CgmPicture(start, player.Width, player.Height, player.UnitsPerInch),
            Objects = objects,
            ObjectVisibility = objects.Any(o => !o.IsVisible) ? objects.ToDictionary(o => o.Id, o => o.IsVisible, StringComparer.Ordinal) : null,
        };
    }
}

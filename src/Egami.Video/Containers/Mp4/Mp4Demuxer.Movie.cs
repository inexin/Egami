using System.IO.Compression;
using System.Text;

using Egami.Formats.Iso;

namespace Egami.Video.Containers.Mp4;

/// <summary>
/// The two movie atoms of the QuickTime File Format that stand in for a plain one: a compressed movie (cmov) and a reference
/// movie (rmra).
/// </summary>
internal sealed partial class Mp4Demuxer
{
    /// <summary>The most alternatives of a reference movie that are listed.</summary>
    internal const int MaxReferenceMovies = 64;

    /// <summary>The most times deflate expands its input (zlib's technical details), with room to spare.</summary>
    private const long MaxDeflateRatio = 1032;

    private static readonly FourCC Zlib = FourCC.Parse("zlib");

    private IReadOnlyList<ReferenceMovie> _referenceMovies = [];

    /// <summary>
    /// Inflates a compressed movie atom ("Compressed Movie Resources"): dcom names the compression, and cmvd holds the
    /// inflated size and the data, which inflate to a whole moov atom. Returns that atom's content.
    /// </summary>
    private byte[] Inflate(IsoBoxReader moov, IsoBox cmov)
    {
        FourCC? algorithm = null;
        uint size = 0;
        byte[]? packed = null;
        IsoBoxReader children = moov.Children(cmov);
        while (children.Next(out IsoBox box))
        {
            switch (box.Type.ToString())
            {
                case "dcom":
                    algorithm = new FourCC(new BoxFields(children.Content(box), box).U32());
                    break;
                case "cmvd":
                    BoxFields f = new(children.Content(box), box);
                    size = f.U32();
                    packed = f.Rest.ToArray();
                    break;
            }
        }

        if (algorithm is not { } compression || packed is null)
        {
            throw _input.Corrupt(cmov.Start, "The compressed movie atom lacks its dcom or cmvd atom.");
        }

        if (compression != Zlib)
        {
            throw new UnsupportedFormatException($"The movie atom is compressed with '{compression}'; only 'zlib' is read.");
        }

        if (size > _context.Limits.MaxHeaderBytes)
        {
            throw new LimitExceededException("MaxHeaderBytes", _context.Limits.MaxHeaderBytes, size);
        }

        // A size the data cannot inflate to is refused before memory is taken for it.
        if (size < 8 || size > MaxDeflateRatio * packed.Length || size > Array.MaxLength)
        {
            throw _input.Corrupt(cmov.Start, $"The compressed movie atom says it inflates to {size} bytes, which its {packed.Length} bytes of data cannot.");
        }

        byte[] movie = new byte[size];
        try
        {
            using ZLibStream zlib = new(new MemoryStream(packed, writable: false), CompressionMode.Decompress);
            if (zlib.ReadAtLeast(movie, movie.Length, throwOnEndOfStream: false) != movie.Length || zlib.ReadByte() >= 0)
            {
                throw _input.Corrupt(cmov.Start, $"The compressed movie atom does not inflate to the {size} bytes it says.");
            }
        }
        catch (InvalidDataException e)
        {
            throw new CorruptDataException(_input.FormatName, cmov.Start, "The compressed movie atom's zlib data is broken.", e);
        }

        IsoBoxReader inflated = new(movie, _input.FormatName, cmov.Start);
        if (!inflated.Next(out IsoBox inner) || inner.Type.ToString() != "moov")
        {
            throw _input.Corrupt(cmov.Start, "The compressed movie atom does not hold a movie atom.");
        }

        return inflated.Content(inner).ToArray();
    }

    /// <summary>
    /// Reads a reference movie atom's alternatives ("Reference Movies"), best first: by quality, then data rate, then CPU speed,
    /// each highest first, and else in the file's order. The system requirements (rmvc, rmcd) are not evaluated.
    /// </summary>
    private IReadOnlyList<ReferenceMovie> ReadReferenceMovies(IsoBoxReader moov, IsoBox rmra)
    {
        List<ReferenceMovie> movies = [];
        IsoBoxReader children = moov.Children(rmra);
        while (children.Next(out IsoBox box))
        {
            if (box.Type.ToString() != "rmda" || ReadReferenceMovie(children, box) is not { } movie)
            {
                continue;
            }

            if (movies.Count == MaxReferenceMovies)
            {
                Warn("mov-reference-limit", $"The reference movie lists more than {MaxReferenceMovies} alternatives; the rest were left out.");
                break;
            }

            movies.Add(movie);
        }

        return [.. movies.OrderByDescending(m => m.Quality).ThenByDescending(m => m.DataRate ?? 0).ThenByDescending(m => m.CpuSpeed ?? 0)];
    }

    /// <summary>
    /// Reads one rmda atom, or <see langword="null"/> when it names no other movie: it has no data reference, an empty URL, or
    /// stands for the movie of the file's own header (flag 1), which a file with no tracks does not have.
    /// </summary>
    private ReferenceMovie? ReadReferenceMovie(IsoBoxReader rmra, IsoBox rmda)
    {
        FourCC? type = null;
        byte[] data = [];
        long quality = 0;
        long? dataRate = null, cpuSpeed = null;
        IsoBoxReader atoms = rmra.Children(rmda);
        while (atoms.Next(out IsoBox box))
        {
            BoxFields f = new(atoms.Content(box), box);
            switch (box.Type.ToString())
            {
                case "rdrf" when type is null:
                    if ((f.U32() & 1) != 0)
                    {
                        return null;
                    }

                    type = new FourCC(f.U32());
                    data = f.Take((int)Math.Min(f.U32(), int.MaxValue)).ToArray();
                    break;
                case "rmdr":
                    f.U32();
                    dataRate = f.U32();
                    break;
                case "rmcs":
                    f.U32();
                    cpuSpeed = f.U32();
                    break;
                case "rmqu":
                    quality = f.U32();
                    break;
            }
        }

        if (type is not { } kind || data.Length == 0)
        {
            return null;
        }

        string? url = null;
        if (kind.ToString() == "url ")
        {
            int end = Array.IndexOf(data, (byte)0);
            url = Encoding.UTF8.GetString(data, 0, end < 0 ? data.Length : end);
            if (url.Length == 0)
            {
                return null;
            }
        }

        return new ReferenceMovie
        {
            ReferenceType = kind.ToString(),
            Data = data,
            Url = url,
            ResolvedUri = url is null ? null : Resolve(_location, url),
            Quality = quality,
            DataRate = dataRate,
            CpuSpeed = cpuSpeed,
        };
    }

    /// <summary>Makes a reference movie's URL absolute against the movie's own location, when that is known.</summary>
    private static Uri? Resolve(Uri? location, string url) =>
        (location is null ? Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) : Uri.TryCreate(location, url, out uri)) ? uri : null;
}

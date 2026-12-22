using Egami.Pixels;

namespace Egami.Video.Subtitles.Rendering;

/// <summary>
/// The picture subtitle showing at a time, decoded and placed for a frame size once and kept while it stays on screen.
/// </summary>
internal sealed class PictureTrack
{
    private readonly PictureSubtitles _subtitles;
    private readonly SubtitleRenderOptions _options;
    private readonly MediaContext _context;
    private readonly long[] _starts, _ends;
    private int _shown = -1;
    private int _width, _height, _transfer;
    private CueImage[] _images = [];

    public PictureTrack(PictureSubtitles subtitles, SubtitleRenderOptions options, MediaContext context)
    {
        _subtitles = subtitles;
        _options = options;
        _context = context;
        _starts = new long[subtitles.Cues.Count];
        _ends = new long[_starts.Length];
        for (int i = 0; i < _starts.Length; i++)
        {
            _starts[i] = SubtitleRenderer.Nanoseconds(subtitles.Cues[i].Start);
            _ends[i] = SubtitleRenderer.Nanoseconds(subtitles.Cues[i].End);
        }
    }

    /// <summary>
    /// Returns the pictures to blend into a frame of a size at a time, none when no subtitle shows. The transfer is 16 (PQ)
    /// or 18 (HLG) for an HDR frame, else 0.
    /// </summary>
    public CueImage[] Select(long time, int width, int height, int transfer, EgamiContext egami)
    {
        // The last cue that has started: on a disc a subtitle takes the place of the one before it.
        int lo = 0, hi = _starts.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (_starts[mid] <= time)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        int cue = lo > 0 && _ends[lo - 1] > time ? lo - 1 : -1;
        if (cue != _shown || width != _width || height != _height || transfer != _transfer)
        {
            _images = cue < 0 ? [] : Place(cue, width, height, transfer, egami);
            _shown = cue;
            _width = width;
            _height = height;
            _transfer = transfer;
        }

        return _images;
    }

    public void Release()
    {
        _images = [];
        _shown = -1;
    }

    private CueImage[] Place(int cue, int width, int height, int transfer, EgamiContext egami)
    {
        if (_options.ForcedOnly && !_subtitles.Cues[cue].Forced)
        {
            return [];
        }

        Size canvas = _subtitles.Canvas;
        bool squeeze = _options.PictureFit == PictureFit.Squeeze;
        double scaleX = (double)width / canvas.Width;
        double scaleY = squeeze ? (double)height / canvas.Height : scaleX;
        double top = squeeze ? 0 : (height - (canvas.Height * scaleY)) / 2;

        List<CueImage> images = [];
        if (transfer != 0 && _subtitles.DecodeHdr(cue, transfer) is { } deep)
        {
            foreach (HdrSubtitlePicture picture in deep)
            {
                using (picture)
                {
                    Raster<Rgba16> pixels = picture.Pixels;
                    if (Fit(picture.Position, pixels.Width, pixels.Height) is (int x, int y, int across, int down))
                    {
                        using Raster<Rgba16>? scaled = across != pixels.Width || down != pixels.Height ? pixels.Derive(o => o.Resize(across, down)) : null;
                        Add(images, CueImage.From(scaled ?? pixels, x, y), width, height);
                    }
                }
            }

            return [.. images];
        }

        foreach (SubtitlePicture picture in _subtitles.Decode(cue))
        {
            using (picture)
            {
                if (_options.ForcedOnly && !picture.Forced)
                {
                    continue;
                }

                Raster<Rgba8> pixels = picture.Pixels;
                if (Fit(picture.Position, pixels.Width, pixels.Height) is (int x, int y, int across, int down))
                {
                    using Raster<Rgba8>? scaled = across != pixels.Width || down != pixels.Height ? pixels.Derive(o => o.Resize(across, down)) : null;
                    Add(images, CueImage.From(scaled ?? pixels, x, y), width, height);
                }
            }
        }

        return [.. images];

        // Where a picture of the canvas goes on the frame and at what size, or null when that is over the limits.
        (int X, int Y, int Width, int Height)? Fit(Point position, int pictureWidth, int pictureHeight)
        {
            double left = position.X * scaleX, upper = (position.Y * scaleY) + top;
            double right = (position.X + pictureWidth) * scaleX, lower = ((position.Y + pictureHeight) * scaleY) + top;
            int x = Round(left), y = Round(upper);
            long across = Math.Max(1, Round(right) - (long)x), down = Math.Max(1, Round(lower) - (long)y);

            // A frame far from the canvas's shape can ask for more than the limits allow.
            if ((across != pictureWidth || down != pictureHeight)
                && (across > int.MaxValue || down > int.MaxValue || across > egami.Limits.MaxPixels / down))
            {
                _context.Warnings?.Invoke(new MediaWarning("subtitle-not-drawn", $"A picture subtitle scaled to {across}x{down} is over the pixel limit and is not drawn."));
                return null;
            }

            return (x, y, (int)across, (int)down);
        }
    }

    private void Add(List<CueImage> images, CueImage? image, int width, int height)
    {
        if (image is null)
        {
            return;
        }

        // Only what shows counts: a disc's picture often has wide see-through margins.
        images.Add(_options.PictureFit == PictureFit.Inside
            ? image.MovedTo(Inside(image.X, image.Width, width), Inside(image.Y, image.Height, height))
            : image);
    }

    /// <summary>Moves a span into 0 to <paramref name="limit"/>, or centres one longer than that.</summary>
    private static int Inside(int position, int size, int limit) => size > limit ? (limit - size) / 2 : Math.Clamp(position, 0, limit - size);

    private static int Round(double value) => (int)Math.Clamp(Math.Round(value), int.MinValue / 4, int.MaxValue / 4);
}

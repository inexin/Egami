using System.Numerics;

using Egami.Drawing;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Metafiles;

public sealed partial class EmfCanvas
{
    private static readonly SamplingOptions Unsampled = new() { Filter = ResampleFilter.Nearest };

    /// <summary>
    /// Every call written to the file so far (states, clips and drawing), to replay as the backdrop of a call that blends with what
    /// is beneath it: each takes the canvas and the transform from device units to its pixels.
    /// </summary>
    private readonly List<Action<Canvas, Matrix3x2>> _history = [];

    // From the second call that blends on, the history is drawn once onto a raster of the whole picture, kept for the calls that
    // follow: the first _backdropApplied calls remembered are on it.
    private Raster<RgbaF32>? _backdrop;
    private RasterCanvas<RgbaF32>? _backdropCanvas;
    private int _backdropApplied;
    private int _backdropCalls;
    private bool _blurs;

    /// <summary>
    /// Gets or sets the most pixels, at <see cref="EmfWriteOptions.FallbackScale"/>, of a picture whose backdrop raster is kept
    /// (16 bytes a pixel). A larger picture replays its history for every call that blends.
    /// </summary>
    internal long MaxBackdropPixels { get; set; } = 1 << 24;

    /// <summary>Remembers a call made under the current transform.</summary>
    private void Remember(Action<Canvas> draw)
    {
        Matrix3x2 m = Matrix;
        _history.Add((c, under) =>
        {
            c.SetMatrix(m * under);
            draw(c);
        });
    }

    /// <summary>
    /// Notes a paint that blurs. Only the canvas of <see cref="Canvas.RasterizeFallback"/> widens a blur by the fallback scale, so
    /// at a scale other than 1 the history of a picture with one is replayed there, not kept.
    /// </summary>
    private void NoteBlur(Paint? paint) => _blurs |= paint?.Blur is not null;

    /// <summary>
    /// Draws what lies beneath a call that blends, the first calls remembered, onto a fallback's canvas, which holds nothing yet and
    /// whose transform maps device units.
    /// </summary>
    private void DrawBackdrop(Canvas canvas, int count)
    {
        if (KeptBackdrop(count) is not Raster<RgbaF32> kept)
        {
            PlayHistory(canvas, count);
            return;
        }

        // The fallback's pixels are those of the kept raster, shifted by whole pixels: they are copied, not sampled.
        Matrix3x2 under = canvas.Matrix;
        canvas.SetMatrix(Matrix3x2.CreateTranslation(under.M31, under.M32));
        RectF all = new(0, 0, kept.Width, kept.Height);
        canvas.DrawImage(kept, all, all, Unsampled);
        canvas.SetMatrix(under);
    }

    /// <summary>The kept raster with the first calls remembered drawn on it, or null when the history is to be replayed.</summary>
    private Raster<RgbaF32>? KeptBackdrop(int count)
    {
        float scale = Options.FallbackScale;
        double width = Math.Ceiling((double)(Width * scale)), height = Math.Ceiling((double)(Height * scale));

        // The first call that blends replays: a picture with only one needs no raster of the whole of it.
        if (_backdropCalls++ == 0 || (_blurs && scale != 1) || !(width * height <= MaxBackdropPixels))
        {
            ReleaseBackdrop();
            return null;
        }

        if (_backdrop is null)
        {
            _backdrop = Raster.Create<RgbaF32>((int)width, (int)height);
            _backdropCanvas = new RasterCanvas<RgbaF32>(_backdrop);
            _backdropApplied = 0;
        }

        Matrix3x2 under = Matrix3x2.CreateScale(scale);
        for (; _backdropApplied < count; _backdropApplied++)
        {
            _history[_backdropApplied](_backdropCanvas!, under);
        }

        return _backdrop;
    }

    private void ReleaseBackdrop()
    {
        _backdropCanvas?.Dispose();
        _backdrop?.Dispose();
        (_backdropCanvas, _backdrop) = (null, null);
    }

    /// <summary>Replays the first calls remembered onto a canvas whose transform maps device units, in a saved state.</summary>
    private void PlayHistory(Canvas canvas, int count)
    {
        Matrix3x2 under = canvas.Matrix;
        int saved = canvas.Save();
        try
        {
            for (int i = 0; i < count; i++)
            {
                _history[i](canvas, under);
            }
        }
        finally
        {
            canvas.RestoreToCount(saved);
            canvas.SetMatrix(under);
        }
    }
}

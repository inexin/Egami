using System;
using System.IO;
using System.Threading;

namespace Egami.Formats.Extended.QuickDraw;

/// <summary>
/// The drawing a picture may ask for while it plays: pixels painted and copied, scan lines converted and region bands
/// combined. A few bytes can repeat a large shape, so the total is bounded by the canvas and the picture's length. It
/// belongs to the thread that plays, and a picture embedded in another shares the outer one's.
/// </summary>
internal sealed class PictureWork
{
    private const long Minimum = 1L << 28;
    private const long PerCanvasPixel = 32;
    private const long PerByte = 1024;

    // The most inversion points a polygon may hold at once while it is scan-converted (128 MiB).
    private const long MaxPoints = 1L << 25;

    // The work done between looks at the cancellation token.
    private const long CancellationStep = 1L << 20;

    [ThreadStatic]
    private static PictureWork? current;

    private readonly CancellationToken cancellationToken;
    private long left;
    private long points;
    private long sinceCancellationCheck;

    private PictureWork(long canvasPixels, long dataLength, CancellationToken cancellationToken)
    {
        left = Minimum + (canvasPixels * PerCanvasPixel) + (dataLength * PerByte);
        this.cancellationToken = cancellationToken;
    }

    /// <summary>The picture being played on this thread, or null: drawing through a port is not limited.</summary>
    public static PictureWork? Current => current;

    /// <summary>Starts counting for a picture, unless one is already being counted; dispose of the result when it has played.</summary>
    public static Scope Enter(long canvasPixels, long dataLength, CancellationToken cancellationToken)
    {
        if (current != null)
        {
            return default;
        }

        current = new PictureWork(canvasPixels, dataLength, cancellationToken);
        return new Scope(true);
    }

    /// <summary>Counts work about to be done.</summary>
    /// <exception cref="InvalidDataException">The picture asks for far more than its size needs.</exception>
    public void Spend(long work)
    {
        left -= work;
        if (left < 0)
        {
            throw new InvalidDataException("The picture asks for far more drawing than its size and length need.");
        }

        sinceCancellationCheck += work;
        if (sinceCancellationCheck >= CancellationStep)
        {
            sinceCancellationCheck = 0;
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    /// <summary>Counts inversion points kept, or with a negative count let go.</summary>
    /// <exception cref="InvalidDataException">A polygon needs more than any drawing does.</exception>
    public void Hold(long count)
    {
        points += count;
        if (points > MaxPoints)
        {
            throw new InvalidDataException("A polygon of the picture has more edge crossings than any drawing needs.");
        }
    }

    public readonly struct Scope(bool owner) : IDisposable
    {
        public void Dispose()
        {
            if (owner)
            {
                current = null;
            }
        }
    }
}

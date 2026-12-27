using System.Buffers;

using Egami.Metadata;
using Egami.Operations;
using Egami.Operations.Geometry;

namespace Egami;

/// <content>Quarter turns, flips and orienting by EXIF on the planes.</content>
public abstract partial class YuvRaster
{
    /// <summary>
    /// Returns a new raster turned clockwise by a multiple of 90°, plane by plane, with no conversion and no filtering of luma or
    /// alpha. A quarter turn swaps the width and height. 4:2:0, 4:4:4, 4:0:0 and 4:1:0 chroma turns exactly; 4:2:2 and 4:1:1
    /// chroma, subsampled across only, is turned and then resampled to the new raster's chroma size, since no chroma format
    /// subsamples down only. Chroma siting is kept as it is and the chroma samples are not filtered, so chroma can move
    /// against luma: by half a chroma sample along a mirrored axis where centered chroma has an odd width or height, or where
    /// co-sited chroma (<see cref="Pixels.ChromaSiting.Left"/> across, <see cref="Pixels.ChromaSiting.TopLeft"/> both ways) has an even one, and
    /// by a quarter turn of <see cref="Pixels.ChromaSiting.Left"/> planes.
    /// </summary>
    /// <param name="degrees">The turn, clockwise: 0, 90, 180, 270 or any other multiple of 90, negative turning counter-clockwise.</param>
    /// <returns>The new raster, with a copy of the metadata, EXIF orientation set to Normal and the stored size updated. The caller must dispose it.</returns>
    /// <exception cref="ArgumentException"><paramref name="degrees"/> is not a multiple of 90.</exception>
    /// <exception cref="LimitExceededException">The new raster breaks the context's <see cref="SafetyLimits"/>.</exception>
    /// <exception cref="ObjectDisposedException">The raster has been disposed.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/PlanarYuv.cs" region="orient"/>
    /// </example>
    public YuvRaster Rotate(int degrees) => OrientCore(QuarterTurn(degrees));

    /// <summary>Returns a new raster mirrored left to right, plane by plane. See <see cref="Rotate(int)"/> for chroma siting.</summary>
    /// <returns>The new raster, with a copy of the metadata and EXIF orientation set to Normal. The caller must dispose it.</returns>
    /// <exception cref="ObjectDisposedException">The raster has been disposed.</exception>
    public YuvRaster FlipHorizontal() => OrientCore(ImageOrientation.FlipHorizontal);

    /// <summary>Returns a new raster mirrored top to bottom, plane by plane. See <see cref="Rotate(int)"/> for chroma siting.</summary>
    /// <returns>The new raster, with a copy of the metadata and EXIF orientation set to Normal. The caller must dispose it.</returns>
    /// <exception cref="ObjectDisposedException">The raster has been disposed.</exception>
    public YuvRaster FlipVertical() => OrientCore(ImageOrientation.FlipVertical);

    /// <summary>
    /// Returns a new raster turned and mirrored upright from a picture stored as <paramref name="orientation"/> says, as
    /// <see cref="RasterOps.AutoOrient"/> does for a <see cref="Raster{TPixel}"/>: pass a video track's
    /// <see cref="ImageOrientation"/> to turn a phone's sideways frames before encoding them. The five orientations that swap
    /// axes swap the width and height; see <see cref="Rotate(int)"/> for what happens to the chroma.
    /// </summary>
    /// <param name="orientation">How the picture is stored. <see cref="ImageOrientation.Normal"/> and <see cref="ImageOrientation.Unknown"/> copy it as it is.</param>
    /// <returns>The new raster, with a copy of the metadata and EXIF orientation set to Normal. The caller must dispose it.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="orientation"/> is not a defined value.</exception>
    /// <exception cref="LimitExceededException">The new raster breaks the context's <see cref="SafetyLimits"/>.</exception>
    /// <exception cref="ObjectDisposedException">The raster has been disposed.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/PlanarYuv.cs" region="orient"/>
    /// </example>
    public YuvRaster AutoOrient(ImageOrientation orientation) => OrientCore(Checked(orientation));

    private protected abstract YuvRaster OrientCore(ImageOrientation orientation);

    /// <summary>Returns the orientation whose upright form is <paramref name="degrees"/> clockwise.</summary>
    private protected static ImageOrientation QuarterTurn(int degrees)
    {
        if (degrees % 90 != 0)
        {
            throw new ArgumentException($"A planar raster turns by multiples of 90°, not {degrees}°; convert it with ToRaster to turn it by any angle.", nameof(degrees));
        }

        return (((degrees % 360) + 360) % 360) switch
        {
            90 => ImageOrientation.Rotate90,
            180 => ImageOrientation.Rotate180,
            270 => ImageOrientation.Rotate270,
            _ => ImageOrientation.Normal,
        };
    }

    /// <summary>Returns <paramref name="orientation"/> if it is a defined value.</summary>
    private protected static ImageOrientation Checked(ImageOrientation orientation) =>
        orientation is >= ImageOrientation.Unknown and <= ImageOrientation.Rotate270
            ? orientation
            : throw new ArgumentOutOfRangeException(nameof(orientation), orientation, "Not an EXIF orientation.");
}

/// <content>Quarter turns, flips and orienting by EXIF on the planes.</content>
public sealed partial class YuvRaster<TSample>
{
    /// <summary>Returns a new raster turned clockwise by a multiple of 90°. See <see cref="YuvRaster.Rotate(int)"/>.</summary>
    /// <param name="degrees">The turn, clockwise, a multiple of 90.</param>
    /// <returns>The new raster. The caller must dispose it.</returns>
    /// <exception cref="ArgumentException"><paramref name="degrees"/> is not a multiple of 90.</exception>
    /// <exception cref="LimitExceededException">The new raster breaks the context's <see cref="SafetyLimits"/>.</exception>
    /// <exception cref="ObjectDisposedException">The raster has been disposed.</exception>
    public new YuvRaster<TSample> Rotate(int degrees) => Orient(QuarterTurn(degrees));

    /// <summary>Returns a new raster mirrored left to right. See <see cref="YuvRaster.FlipHorizontal"/>.</summary>
    /// <returns>The new raster. The caller must dispose it.</returns>
    /// <exception cref="ObjectDisposedException">The raster has been disposed.</exception>
    public new YuvRaster<TSample> FlipHorizontal() => Orient(ImageOrientation.FlipHorizontal);

    /// <summary>Returns a new raster mirrored top to bottom. See <see cref="YuvRaster.FlipVertical"/>.</summary>
    /// <returns>The new raster. The caller must dispose it.</returns>
    /// <exception cref="ObjectDisposedException">The raster has been disposed.</exception>
    public new YuvRaster<TSample> FlipVertical() => Orient(ImageOrientation.FlipVertical);

    /// <summary>Returns a new raster upright from a picture stored as <paramref name="orientation"/> says. See <see cref="YuvRaster.AutoOrient(ImageOrientation)"/>.</summary>
    /// <param name="orientation">How the picture is stored.</param>
    /// <returns>The new raster. The caller must dispose it.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="orientation"/> is not a defined value.</exception>
    /// <exception cref="LimitExceededException">The new raster breaks the context's <see cref="SafetyLimits"/>.</exception>
    /// <exception cref="ObjectDisposedException">The raster has been disposed.</exception>
    public new YuvRaster<TSample> AutoOrient(ImageOrientation orientation) => Orient(Checked(orientation));

    /// <inheritdoc/>
    private protected override YuvRaster OrientCore(ImageOrientation orientation) => Orient(orientation);

    /// <summary>Makes the upright raster for <paramref name="orientation"/>, the same mapping <see cref="AutoOrientOperation"/> uses.</summary>
    private YuvRaster<TSample> Orient(ImageOrientation orientation)
    {
        ThrowIfDisposed();
        bool swaps = orientation >= ImageOrientation.Transpose;
        int width = swaps ? Height : Width;
        int height = swaps ? Width : Height;
        YuvRaster<TSample> result = Allocate(width, height, ChromaFormat, BitDepth, Color, HasAlpha, Metadata.Copy(), Context, ClearMode.None);
        try
        {
            Size input = new(Width, Height);
            if (swaps)
            {
                // dest(x, y) = source(column c(y), row r(x)), as RotateQuarterOperation turns.
                (bool fromLastRow, bool reversed) = orientation switch
                {
                    ImageOrientation.Transpose => (false, false),
                    ImageOrientation.Rotate90 => (true, false),
                    ImageOrientation.Transverse => (true, true),
                    _ => (false, true),
                };
                Turn(Y, result.Y, fromLastRow, reversed);
                Turn(A, result.A, fromLastRow, reversed);
                TurnChroma(U, result.U, fromLastRow, reversed);
                TurnChroma(V, result.V, fromLastRow, reversed);
                ExifUpkeep.Dimensions(result.Metadata, new Size(width, height));
                ExifUpkeep.SwapResolution(result.Metadata);
                ExifUpkeep.Subject(result.Metadata, SubjectMap.Quarter(input, fromLastRow, reversed), input);
            }
            else
            {
                bool horizontal = orientation is ImageOrientation.FlipHorizontal or ImageOrientation.Rotate180;
                bool vertical = orientation is ImageOrientation.FlipVertical or ImageOrientation.Rotate180;
                Flip(Y, result.Y, horizontal, vertical);
                Flip(A, result.A, horizontal, vertical);
                Flip(U, result.U, horizontal, vertical);
                Flip(V, result.V, horizontal, vertical);
                if (horizontal || vertical)
                {
                    ExifUpkeep.Subject(result.Metadata, SubjectMap.Flip(input, horizontal, vertical), input);
                }
            }

            ExifUpkeep.Upright(result.Metadata);
            if (orientation is not (ImageOrientation.Normal or ImageOrientation.Unknown))
            {
                ExifUpkeep.DropThumbnail(result.Metadata);
            }

            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    /// <summary>Copies a plane mirrored in either direction, or as it is.</summary>
    private void Flip(YuvPlane<TSample>? from, YuvPlane<TSample>? to, bool horizontal, bool vertical)
    {
        if (from is null || to is null)
        {
            return;
        }

        RowRunner.Run(to.Height, (long)to.Width * System.Runtime.CompilerServices.Unsafe.SizeOf<TSample>(), Context.MaxParallelism, (start, end) =>
        {
            for (int y = start; y < end; y++)
            {
                Span<TSample> row = to.Row(y);
                from.Row(vertical ? from.Height - 1 - y : y).CopyTo(row);
                if (horizontal)
                {
                    row.Reverse();
                }
            }
        }, CancellationToken.None);
    }

    /// <summary>
    /// Turns a chroma plane. Where the turned plane has the target's size (every format but 4:2:2 and 4:1:1) it is exact;
    /// otherwise it is turned into a scratch plane and resampled to the target's size.
    /// </summary>
    private void TurnChroma(YuvPlane<TSample>? from, YuvPlane<TSample>? to, bool fromLastRow, bool reversed)
    {
        if (from is null || to is null)
        {
            return;
        }

        if (from.Width == to.Height && from.Height == to.Width)
        {
            Turn(from, to, fromLastRow, reversed);
            return;
        }

        using YuvRaster<TSample> scratch = Allocate(from.Height, from.Width, Pixels.ChromaFormat.Yuv400, BitDepth, Color, alpha: false, new RasterMetadata(), Context, ClearMode.None);
        Turn(from, scratch.Y, fromLastRow, reversed);
        YuvPlaneResize.Resize(scratch.Y, to, ResampleFilter.Bicubic, MaxSample, Context.MaxParallelism);
    }

    /// <summary>
    /// Swaps rows and columns through tiles: destination column x comes from source row (height - 1 - x) when
    /// <paramref name="fromLastRow"/>, else row x, and destination row y from source column (width - 1 - y) when
    /// <paramref name="reversed"/>, else column y.
    /// </summary>
    private void Turn(YuvPlane<TSample>? from, YuvPlane<TSample>? to, bool fromLastRow, bool reversed)
    {
        if (from is null || to is null)
        {
            return;
        }

        const int Tile = GeometryKernels.Tile;
        RowRunner.Run(to.Height, (long)to.Width * System.Runtime.CompilerServices.Unsafe.SizeOf<TSample>(), Context.MaxParallelism, (start, end) =>
        {
            TSample[] buffer = ArrayPool<TSample>.Shared.Rent(Tile * Tile);
            try
            {
                for (int y0 = start; y0 < end; y0 += Tile)
                {
                    int rows = Math.Min(Tile, end - y0);
                    int column = reversed ? from.Width - y0 - rows : y0;
                    for (int x0 = 0; x0 < to.Width; x0 += Tile)
                    {
                        int columns = Math.Min(Tile, to.Width - x0);

                        // Source rows for destination columns x0.., each sliced to the source columns of destination rows y0...
                        for (int i = 0; i < columns; i++)
                        {
                            int x = x0 + i;
                            from.Row(fromLastRow ? from.Height - 1 - x : x).Slice(column, rows).CopyTo(buffer.AsSpan(i * Tile, rows));
                        }

                        for (int j = 0; j < rows; j++)
                        {
                            Span<TSample> target = to.Row(y0 + j).Slice(x0, columns);
                            int k = reversed ? rows - 1 - j : j;
                            for (int i = 0; i < columns; i++)
                            {
                                target[i] = buffer[(i * Tile) + k];
                            }
                        }
                    }
                }
            }
            finally
            {
                ArrayPool<TSample>.Shared.Return(buffer);
            }
        }, CancellationToken.None);
    }
}

using System.Buffers;
using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

namespace Egami.Formats.Jpeg2000;

/// <summary>
/// Decoded JPEG 2000 samples: one plane per component, at each component's own (reduced) size, holding the component rows from
/// <see cref="RowOffsets"/> on: the whole image, or the rows of one row of tiles.
/// </summary>
internal sealed class J2kImage
{
    internal required int[][] Planes { get; init; }

    /// <summary>Gets each component's first row held, counting from the component's first row.</summary>
    internal required int[] RowOffsets { get; init; }

    internal required int[] Widths { get; init; }

    internal required int[] Heights { get; init; }

    internal required J2kComponent[] Components { get; init; }

    /// <summary>Gets or sets whether the codestream ended early; what it held was decoded.</summary>
    internal bool Truncated { get; set; }

    /// <summary>Gets or sets the number of tiles that had no data.</summary>
    internal int MissingTiles { get; set; }

    /// <summary>Returns the planes, which come from the shared array pool, once the samples are no longer needed.</summary>
    internal void Release()
    {
        for (int c = 0; c < Planes.Length; c++)
        {
            if (Planes[c].Length > 0)
            {
                ArrayPool<int>.Shared.Return(Planes[c]);
                Planes[c] = [];
            }
        }
    }
}

/// <summary>A rectangle on the reference grid after the levels dropped, to which a decode may limit its work.</summary>
internal readonly record struct J2kWindow(int X0, int Y0, int X1, int Y1);

/// <summary>
/// Decodes a JPEG 2000 codestream (T.800) tile by tile: tier 2 gathers each code-block's passes, tier 1 decodes the code-blocks
/// in parallel, then dequantization, the inverse wavelet and component transforms, the DC level shift and clamping (Annex G).
/// </summary>
internal sealed class J2kDecoder
{
    private readonly J2kCodestream _stream;
    private readonly int _reduce;
    private readonly int _keepLayers;
    private readonly int _parallelism;
    private readonly CancellationToken _cancellationToken;
    private long _structures;
    private long _changes;

    internal J2kDecoder(J2kCodestream stream, int reduce, int keepLayers, int parallelism, CancellationToken cancellationToken)
    {
        _stream = stream;
        _reduce = reduce;
        _keepLayers = keepLayers <= 0 ? int.MaxValue : keepLayers;
        _parallelism = Math.Max(1, parallelism);
        _cancellationToken = cancellationToken;
    }

    /// <summary>
    /// Gets which components to decode, or <see langword="null"/> for all: the ones the pixels use, and the first three when the
    /// component transform combines them. The rest are still parsed, as their packets lie between the others'.
    /// </summary>
    internal bool[]? Needed { get; init; }

    /// <summary>Gets the size of component <paramref name="c"/> after dropping <paramref name="reduce"/> resolution levels.</summary>
    internal static (int Width, int Height) ComponentSize(J2kCodestream stream, int c, int reduce)
    {
        J2kComponent component = stream.Components[c];
        int x0 = J2kTier2.CeilShift(J2kTier2.CeilDiv(stream.OffsetX, component.Dx), reduce);
        int y0 = J2kTier2.CeilShift(J2kTier2.CeilDiv(stream.OffsetY, component.Dy), reduce);
        int x1 = J2kTier2.CeilShift(J2kTier2.CeilDiv(stream.Width, component.Dx), reduce);
        int y1 = J2kTier2.CeilShift(J2kTier2.CeilDiv(stream.Height, component.Dy), reduce);
        return (x1 - x0, y1 - y0);
    }

    internal J2kImage Decode() => Decode(_stream.OffsetY, _stream.Height, null);

    /// <summary>
    /// Decodes the tiles covering reference grid rows <paramref name="y0"/> to <paramref name="y1"/>, those inside
    /// <paramref name="window"/> when it is given, and only the code-blocks the window needs, into planes holding those rows.
    /// </summary>
    internal J2kImage Decode(int y0, int y1, J2kWindow? window)
    {
        int count = _stream.Components.Length;
        for (int c = 0; c < count; c++)
        {
            (int w, int h) = ComponentSize(_stream, c, _reduce);
            if ((Needed is null || Needed[c]) && (w < 1 || h < 1))
            {
                throw new InvalidDataException($"Component {c} has no samples: its subsampling of {_stream.Components[c].Dx}×{_stream.Components[c].Dy} leaves none in the image.");
            }

            if ((Needed is null || Needed[c]) && _stream.Components[c].Precision > (_stream.OpenExr ? 32 : 30))
            {
                throw new UnsupportedFormatException($"Component {c} has {_stream.Components[c].Precision}-bit samples; Egami reads JPEG 2000 components of up to 30 bits.");
            }
        }

        int[][] planes = new int[count][];
        int[] widths = new int[count];
        int[] heights = new int[count];
        int[] offsets = new int[count];
        for (int c = 0; c < count; c++)
        {
            J2kComponent component = _stream.Components[c];
            int origin = J2kTier2.CeilShift(J2kTier2.CeilDiv(_stream.OffsetY, component.Dy), _reduce);
            offsets[c] = J2kTier2.CeilShift(J2kTier2.CeilDiv(y0, component.Dy), _reduce) - origin;
            heights[c] = J2kTier2.CeilShift(J2kTier2.CeilDiv(y1, component.Dy), _reduce) - origin - offsets[c];
            widths[c] = ComponentSize(_stream, c, _reduce).Width;
            planes[c] = Needed is null || Needed[c] ? Rent<int>((long)widths[c] * heights[c]) : [];
        }

        J2kImage image = new() { Planes = planes, RowOffsets = offsets, Widths = widths, Heights = heights, Components = _stream.Components };
        _stream.SplitPackedHeaders();
        CountStructures(y0, y1, window);
        for (int t = 0; t < _stream.TileCount; t++)
        {
            if (!Decodes(t, y0, y1, window))
            {
                continue;
            }

            _cancellationToken.ThrowIfCancellationRequested();
            J2kTileData? tile = _stream.Tiles[t];
            if (tile is null)
            {
                image.MissingTiles++;
                continue;
            }

            if (DecodeTile(tile, image, window))
            {
                image.Truncated = true;
            }
        }

        image.Truncated |= _stream.Truncated;
        return image;
    }

    private bool Decodes(int tile, int y0, int y1, J2kWindow? window)
    {
        (int tx0, int ty0, int tx1, int ty1) = _stream.TileRect(tile);
        return ty1 > y0 && ty0 < y1 && (window is not { } w || Touches(w, tx0, ty0, tx1, ty1));
    }

    /// <summary>
    /// Every tile builds each component's resolutions, bands and precincts: counts those of the tiles about to be decoded,
    /// added to the ones before, and fails before building any when there are far more than the image has samples.
    /// </summary>
    private void CountStructures(int y0, int y1, J2kWindow? window)
    {
        long limit = (Samples() / 4) + (1 << 20);

        // Each progression order change looks at every component and resolution it spans, in every tile that uses it. Real files
        // have a few changes; those of the main header are counted once for all the tiles that share them.
        long changesLimit = 32 * limit;
        long shared = -1;
        for (int t = 0; t < _stream.TileCount; t++)
        {
            if (_stream.Tiles[t] is not { } tile || !Decodes(t, y0, y1, window))
            {
                continue;
            }

            for (int c = 0; c < _stream.Components.Length; c++)
            {
                _structures += _stream.Levels(tile, c) + 2;
            }

            _changes += tile.ProgressionChanges.Count > 0
                ? Spanned(tile.ProgressionChanges)
                : shared >= 0 ? shared : shared = Spanned(_stream.ProgressionChanges);
            if (_changes > changesLimit)
            {
                throw new InvalidDataException("The codestream has far more progression order changes than its samples need.");
            }

            if (_structures > limit)
            {
                throw new InvalidDataException("The codestream has far more tiles and components than its samples can fill.");
            }
        }
    }

    // The component and resolution pairs the changes walk over, one more for each change.
    private long Spanned(List<J2kProgressionChange> changes)
    {
        const int maxResolutions = 33;
        long spanned = 0;
        foreach (J2kProgressionChange change in changes)
        {
            long components = Math.Max(0, Math.Min(change.ComponentEnd, _stream.Components.Length) - change.ComponentStart);
            long resolutions = Math.Max(0, Math.Min(change.ResolutionEnd, maxResolutions) - change.ResolutionStart);
            spanned += 1 + (components * resolutions);
        }

        return spanned;
    }

    private long Samples()
    {
        long samples = 0;
        for (int c = 0; c < _stream.Components.Length; c++)
        {
            (int w, int h) = ComponentSize(_stream, c, 0);
            samples += (long)w * h;
        }

        return samples;
    }

    /// <summary>Returns whether a tile's rectangle, reduced, meets the window.</summary>
    private bool Touches(J2kWindow window, int tx0, int ty0, int tx1, int ty1)
    {
        return J2kTier2.CeilShift(tx0, _reduce) < window.X1 && J2kTier2.CeilShift(tx1, _reduce) > window.X0
            && J2kTier2.CeilShift(ty0, _reduce) < window.Y1 && J2kTier2.CeilShift(ty1, _reduce) > window.Y0;
    }

    /// <summary>
    /// Returns whether a code-block of a band <paramref name="halvings"/> levels below the decoded resolution can affect the
    /// window, given in that resolution's coordinates: its rectangle, scaled up, widened by the synthesis filters' reach.
    /// </summary>
    private static bool Reaches(J2kCodeBlock block, int halvings, (int X0, int Y0, int X1, int Y1) window)
    {
        // Each synthesis level reaches at most three samples either side of a sample's position at that level, so a band
        // sample reaches no further than six of its own steps; eight is a safe margin.
        const int Margin = 8;
        return block.X0 - Margin < (window.X1 >> halvings) + 1 && block.X1 + Margin > window.X0 >> halvings
            && block.Y0 - Margin < (window.Y1 >> halvings) + 1 && block.Y1 + Margin > window.Y0 >> halvings;
    }

    /// <summary>Decodes one tile into the image's planes; returns whether its data ended early.</summary>
    private bool DecodeTile(J2kTileData tile, J2kImage image, J2kWindow? window)
    {
        J2kTier2 tier2 = new(_stream, tile, _keepLayers);
        tier2.ReadPackets(_cancellationToken);
        J2kTileComponent[] components = tier2.Components;
        int count = components.Length;
        int[]?[] integers = new int[count][];
        float[]?[] floats = new float[count][];
        int[] tops = new int[count];
        long[]?[]? wide = null;
        List<(J2kCodeBlock Block, J2kBand Band, int Component, int Offset)> work = [];
        for (int c = 0; c < count; c++)
        {
            J2kTileComponent tc = components[c];
            int top = tc.Style.Levels - _reduce;
            if (top < 0)
            {
                throw new InvalidDataException($"A tile-component has {tc.Style.Levels} decomposition levels, fewer than the {_reduce} to drop.");
            }

            tops[c] = top;
            if (Needed is not null && !Needed[c])
            {
                continue;
            }

            J2kResolution highest = tc.Resolutions[top];
            J2kComponent component = _stream.Components[c];
            (int X0, int Y0, int X1, int Y1)? local = window is { } w
                ? (FloorDiv(w.X0, component.Dx) - 1, FloorDiv(w.Y0, component.Dy) - 1, J2kTier2.CeilDiv(w.X1, component.Dx) + 1, J2kTier2.CeilDiv(w.Y1, component.Dy) + 1)
                : null;
            int stride = highest.Width;
            long size = (long)highest.Width * highest.Height;
            if (_stream.NltTables[c] is not null && tc.Style.Reversible)
            {
                throw new InvalidDataException($"Component {c} has an NLT table and the reversible wavelet, which cannot undo it.");
            }

            bool isWide = Wide(c, components);
            if (isWide && _stream.OpenExr && (tc.RoiShift != 0 || (!tc.Style.Reversible && !component.Signed)))
            {
                throw new UnsupportedFormatException($"Component {c} has samples of more than 30 bits with a region of interest, or unsigned with the irreversible wavelet, which Egami does not read.");
            }

            if (isWide && tc.Style.Reversible)
            {
                wide ??= new long[count][];
                wide[c] = Rent<long>(size);
            }
            else if (tc.Style.Reversible)
            {
                integers[c] = Rent<int>(size);
            }
            else
            {
                floats[c] = Rent<float>(size);
            }

            for (int r = 0; r <= top; r++)
            {
                J2kResolution res = tc.Resolutions[r];
                AddBlocks(res.FirstPage);
                if (res.LaterPages is { } pages)
                {
                    foreach (J2kPrecinct[] page in pages.Values)
                    {
                        AddBlocks(page);
                    }
                }

                void AddBlocks(J2kPrecinct[] states)
                {
                    foreach (J2kPrecinct state in states)
                    {
                        if (state.Bands is not { } precinct)
                        {
                            continue;
                        }

                        for (int b = 0; b < precinct.Length; b++)
                        {
                            J2kBand band = res.Bands[b];
                            foreach (J2kCodeBlock? block in precinct[b].Blocks)
                            {
                                if (block is null || block.Bytes == 0)
                                {
                                    continue;
                                }

                                // The band's level below the decoded resolution: LL at resolution 0 lies top levels down, a
                                // detail band of resolution r one level below resolution r.
                                int halvings = r == 0 ? top : top - r + 1;
                                if (local is { } l && !Reaches(block, halvings, l))
                                {
                                    continue;
                                }

                                int offset = ((band.BufferY + block.Y0 - band.Y0) * stride) + band.BufferX + block.X0 - band.X0;
                                work.Add((block, band, c, offset));
                            }
                        }
                    }
                }
            }
        }

        RunTier1(work, components, integers, floats, wide, tops);
        ForEach(count, c =>
        {
            if (integers[c] is null && floats[c] is null && wide?[c] is null)
            {
                return;
            }

            J2kTileComponent tc = components[c];
            J2kResolution highest = tc.Resolutions[tops[c]];
            int threads = Math.Max(1, _parallelism / Math.Max(1, Math.Min(count, _parallelism)));
            if (wide?[c] is { } longs)
            {
                J2kWavelet.Reverse53(longs, highest.Width, tc.Resolutions, tops[c], threads);
            }
            else if (integers[c] is { } ints)
            {
                J2kWavelet.Reverse53(ints, highest.Width, tc.Resolutions, tops[c], threads);
            }
            else
            {
                J2kWavelet.Reverse97(floats[c]!, highest.Width, tc.Resolutions, tops[c], threads);
            }
        });

        bool transform = components[0].Style.Mct == 1 && count >= 3 && SameSize(components, tops);
        if (transform)
        {
            if (integers[0] is { } y0 && integers[1] is { } y1 && integers[2] is { } y2)
            {
                ForRanges(y0.Length, (from, to) => InverseRct(y0.AsSpan(from, to - from), y1.AsSpan(from, to - from), y2.AsSpan(from, to - from)));
            }
            else if (wide is not null && wide[0] is { } w0 && wide[1] is { } w1 && wide[2] is { } w2)
            {
                // The rented arrays may be longer than the tile: the samples beyond it are never read.
                ForRanges(Math.Min(w0.Length, Math.Min(w1.Length, w2.Length)), (from, to) => InverseRct(w0.AsSpan(from, to - from), w1.AsSpan(from, to - from), w2.AsSpan(from, to - from)));
            }
            else if (floats[0] is { } f0 && floats[1] is { } f1 && floats[2] is { } f2)
            {
                ForRanges(f0.Length, (from, to) => InverseIct(f0.AsSpan(from, to - from), f1.AsSpan(from, to - from), f2.AsSpan(from, to - from)));
            }
            else
            {
                throw new InvalidDataException("The component transform mixes reversible and irreversible components.");
            }
        }

        ForEach(count, c =>
        {
            if (integers[c] is not null || floats[c] is not null)
            {
                Store(components[c], tops[c], c, integers[c], floats[c], image);
            }
            else if (wide?[c] is { } longs)
            {
                Store(components[c], tops[c], c, longs, image);
            }
        });

        for (int c = 0; c < count; c++)
        {
            if (integers[c] is { } ints)
            {
                ArrayPool<int>.Shared.Return(ints);
            }

            if (floats[c] is { } fl)
            {
                ArrayPool<float>.Shared.Return(fl);
            }

            if (wide?[c] is { } longs)
            {
                ArrayPool<long>.Shared.Return(longs);
            }
        }

        return tier2.Truncated;
    }

    /// <summary>Rents an array of at least <paramref name="size"/> elements from the shared pool, its first <paramref name="size"/> cleared.</summary>
    private static T[] Rent<T>(long size)
    {
        if (size > Array.MaxLength)
        {
            throw new InvalidDataException("A component is larger than an array can hold.");
        }

        T[] array = ArrayPool<T>.Shared.Rent((int)Math.Max(size, 1));
        array.AsSpan(0, (int)size).Clear();
        return array;
    }

    private static bool SameSize(J2kTileComponent[] components, int[] tops)
    {
        J2kResolution a = components[0].Resolutions[tops[0]];
        for (int c = 1; c < 3; c++)
        {
            J2kResolution b = components[c].Resolutions[tops[c]];
            if (a.Width != b.Width || a.Height != b.Height)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Whether a component's coefficients can need more than 32 bits with the reversible wavelet: in an OpenEXR chunk, its
    /// float and uint channels of more than 30 bits; else 28 bits or more, and the other components a transform joins to one.
    /// </summary>
    private bool Wide(int c, J2kTileComponent[] components)
    {
        if (_stream.OpenExr)
        {
            return _stream.Components[c].Precision > 30;
        }

        bool Deep(int i) => components[i].Style.Reversible && _stream.Components[i].Precision >= 28;
        return Deep(c) || (c < 3 && components.Length >= 3 && components[c].Style.Reversible && components[0].Style.Mct == 1 && (Deep(0) || Deep(1) || Deep(2)));
    }

    private void RunTier1(List<(J2kCodeBlock Block, J2kBand Band, int Component, int Offset)> work, J2kTileComponent[] components, int[]?[] integers, float[]?[] floats, long[]?[]? wide, int[] tops)
    {
        void Range(J2kTier1 tier1, int from, int to)
        {
            for (int i = from; i < to; i++)
            {
                (J2kCodeBlock block, J2kBand band, int c, int offset) = work[i];
                J2kTileComponent tc = components[c];
                int stride = tc.Resolutions[tops[c]].Width;
                tier1.Decode(block, band, tc, integers[c], floats[c], offset, stride, wide?[c]);
            }
        }

        int threads = Math.Min(_parallelism, Math.Max(1, work.Count / 16));
        if (threads <= 1)
        {
            Range(new J2kTier1(), 0, work.Count);
            return;
        }

        ParallelOptions options = new() { MaxDegreeOfParallelism = threads, CancellationToken = _cancellationToken };
        try
        {
            Parallel.ForEach(Partitioner.Create(0, work.Count, Math.Max(4, work.Count / (threads * 8))), options, () => new J2kTier1(), (range, _, tier1) =>
            {
                Range(tier1, range.Item1, range.Item2);
                return tier1;
            }, _ => { });
        }
        catch (AggregateException e) when (e.InnerExceptions.Count > 0)
        {
            ExceptionDispatchInfo.Capture(e.InnerExceptions[0]).Throw();
        }
    }

    private void ForEach(int count, Action<int> action)
    {
        if (_parallelism <= 1 || count == 1)
        {
            for (int i = 0; i < count; i++)
            {
                action(i);
            }

            return;
        }

        ParallelOptions options = new() { MaxDegreeOfParallelism = Math.Min(_parallelism, count), CancellationToken = _cancellationToken };
        try
        {
            Parallel.For(0, count, options, action);
        }
        catch (AggregateException e) when (e.InnerExceptions.Count > 0)
        {
            ExceptionDispatchInfo.Capture(e.InnerExceptions[0]).Throw();
        }
    }

    /// <summary>Runs <paramref name="body"/> over 0 to <paramref name="count"/> in ranges, on several threads when the count is large.</summary>
    private void ForRanges(int count, Action<int, int> body)
    {
        int parts = count < 1 << 16 ? 1 : Math.Min(_parallelism, count >> 15);
        if (parts <= 1)
        {
            body(0, count);
            return;
        }

        ForEach(parts, i => body((int)((long)count * i / parts), (int)((long)count * (i + 1) / parts)));
    }

    /// <summary>The inverse reversible component transform (G.2.2).</summary>
    private static void InverseRct<T>(Span<T> y0, Span<T> y1, Span<T> y2)
        where T : IBinaryInteger<T>
    {
        for (int i = 0; i < y0.Length; i++)
        {
            T g = y0[i] - ((y2[i] + y1[i]) >> 2);
            T r = y2[i] + g;
            T b = y1[i] + g;
            y0[i] = r;
            y1[i] = g;
            y2[i] = b;
        }
    }

    /// <summary>The inverse irreversible component transform (G.3.2).</summary>
    private static void InverseIct(Span<float> y0, Span<float> y1, Span<float> y2)
    {
        for (int i = 0; i < y0.Length; i++)
        {
            float y = y0[i];
            float cb = y1[i];
            float cr = y2[i];
            y0[i] = y + (1.402f * cr);
            y1[i] = y - (0.34413f * cb) - (0.71414f * cr);
            y2[i] = y + (1.772f * cb);
        }
    }

    /// <summary>Level-shifts, rounds and clamps a tile-component (G.1.2) into its place in the component's plane.</summary>
    private void Store(J2kTileComponent tc, int top, int c, int[]? integers, float[]? floats, J2kImage image)
    {
        J2kComponent component = _stream.Components[c];
        J2kResolution res = tc.Resolutions[top];
        int originX = J2kTier2.CeilShift(J2kTier2.CeilDiv(_stream.OffsetX, component.Dx), _reduce);
        int originY = J2kTier2.CeilShift(J2kTier2.CeilDiv(_stream.OffsetY, component.Dy), _reduce) + image.RowOffsets[c];
        int planeWidth = image.Widths[c];
        int[] plane = image.Planes[c];
        int precision = Math.Min(component.Precision, 30);
        long shift = component.Signed ? 0 : 1L << (precision - 1);
        long min = component.Signed ? -(1L << (precision - 1)) : 0;
        long max = component.Signed ? (1L << (precision - 1)) - 1 : (1L << precision) - 1;
        int w = res.Width;
        int from = Math.Max(0, originY - res.Y0);
        int to = Math.Min(res.Height, originY + image.Heights[c] - res.Y0);
        int complement = component.BinaryComplement ? (int)((1L << (component.Precision - 1)) - 1) : 0;
        for (int y = from; y < to; y++)
        {
            Span<int> target = plane.AsSpan(((res.Y0 - originY + y) * planeWidth) + res.X0 - originX, w);
            if (integers is not null)
            {
                StoreRow(integers.AsSpan(y * w, w), target, (int)shift, (int)min, (int)max);
            }
            else
            {
                StoreFloats(component, _stream.NltTables[c], floats!.AsSpan(y * w, w), target, (int)shift, (int)min, (int)max);
            }

            if (complement != 0)
            {
                FlipNegatives(target, complement);
            }
        }
    }

    /// <summary>
    /// Stores a row the irreversible wavelet gave. Kept out of <see cref="Store(J2kTileComponent, int, int, int[], float[], J2kImage)"/>,
    /// whose loop over integer rows gets slower with more in it.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void StoreFloats(J2kComponent component, J2kNltTable? table, ReadOnlySpan<float> source, Span<int> target, int shift, int min, int max)
    {
        if (table is not null)
        {
            table.Map(source, target);
        }
        else if (component.Precision > 30)
        {
            // Signed, so no level shift; the conversion saturates.
            for (int x = 0; x < source.Length; x++)
            {
                target[x] = (int)MathF.Round(source[x]);
            }
        }
        else
        {
            StoreRow(source, target, shift, min, max);
        }
    }

    /// <summary>
    /// <see cref="Store(J2kTileComponent, int, int, int[], float[], J2kImage)"/> for 64-bit coefficients. In an OpenEXR
    /// chunk the plane takes the low 32 bits of each level-shifted sample, without clamping: its encoder codes a uint sample
    /// as the signed integer of the same bits, so one of 2^31 or more lies below the unsigned range until it wraps.
    /// </summary>
    private void Store(J2kTileComponent tc, int top, int c, long[] samples, J2kImage image)
    {
        J2kComponent component = _stream.Components[c];
        J2kResolution res = tc.Resolutions[top];
        int originX = J2kTier2.CeilShift(J2kTier2.CeilDiv(_stream.OffsetX, component.Dx), _reduce);
        int originY = J2kTier2.CeilShift(J2kTier2.CeilDiv(_stream.OffsetY, component.Dy), _reduce) + image.RowOffsets[c];
        int planeWidth = image.Widths[c];
        int[] plane = image.Planes[c];
        long shift = component.Signed ? 0 : 1L << (component.Precision - 1);
        long min = long.MinValue;
        long max = long.MaxValue;
        if (!_stream.OpenExr)
        {
            min = component.Signed ? -(1L << (component.Precision - 1)) : 0;
            max = min + (1L << component.Precision) - 1;
        }

        int w = res.Width;
        int from = Math.Max(0, originY - res.Y0);
        int to = Math.Min(res.Height, originY + image.Heights[c] - res.Y0);
        int complement = component.BinaryComplement ? (int)((1L << (component.Precision - 1)) - 1) : 0;
        for (int y = from; y < to; y++)
        {
            Span<int> target = plane.AsSpan(((res.Y0 - originY + y) * planeWidth) + res.X0 - originX, w);
            ReadOnlySpan<long> source = samples.AsSpan(y * w, w);
            int x = 0;
            if (Vector.IsHardwareAccelerated)
            {
                Vector<long> add = new(shift);
                Vector<long> low = new(min);
                Vector<long> high = new(max);
                for (; x <= w - (2 * Vector<long>.Count); x += 2 * Vector<long>.Count)
                {
                    Vector<long> first = Vector.Min(Vector.Max(new Vector<long>(source[x..]) + add, low), high);
                    Vector<long> second = Vector.Min(Vector.Max(new Vector<long>(source[(x + Vector<long>.Count)..]) + add, low), high);
                    Vector.Narrow(first, second).CopyTo(target[x..]);
                }
            }

            for (; x < w; x++)
            {
                target[x] = (int)Math.Clamp(source[x] + shift, min, max);
            }

            if (complement != 0)
            {
                FlipNegatives(target, complement);
            }
        }
    }

    private static int FloorDiv(int a, int b) => a >= 0 ? a / b : -((-a + b - 1) / b);

    /// <summary>NLT type 3: flips the bits below the sign of each negative sample.</summary>
    private static void FlipNegatives(Span<int> samples, int mask)
    {
        int x = 0;
        if (Vector.IsHardwareAccelerated)
        {
            Vector<int> bits = new(mask);
            for (; x <= samples.Length - Vector<int>.Count; x += Vector<int>.Count)
            {
                Vector<int> v = new(samples[x..]);
                (v ^ (Vector.ShiftRightArithmetic(v, 31) & bits)).CopyTo(samples[x..]);
            }
        }

        for (; x < samples.Length; x++)
        {
            samples[x] ^= (samples[x] >> 31) & mask;
        }
    }

    /// <summary>Level-shifts and clamps a row of integer samples.</summary>
    private static void StoreRow(ReadOnlySpan<int> source, Span<int> target, int shift, int min, int max)
    {
        int x = 0;
        if (Vector.IsHardwareAccelerated)
        {
            Vector<int> add = new(shift);
            Vector<int> low = new(min);
            Vector<int> high = new(max);
            for (; x + Vector<int>.Count <= source.Length; x += Vector<int>.Count)
            {
                Vector.Min(Vector.Max(new Vector<int>(source[x..]) + add, low), high).CopyTo(target[x..]);
            }
        }

        for (; x < source.Length; x++)
        {
            target[x] = Math.Clamp(source[x] + shift, min, max);
        }
    }

    /// <summary>Rounds (half to even), level-shifts and clamps a row of float samples.</summary>
    internal static void StoreRow(ReadOnlySpan<float> source, Span<int> target, int shift, int min, int max)
    {
        int x = 0;
        if (Vector.IsHardwareAccelerated)
        {
            Vector<int> add = new(shift);
            Vector<int> low = new(min);
            Vector<int> high = new(max);
            Vector<float> lowF = new(min - shift);
            Vector<float> highF = new(max - shift);
            for (; x + Vector<int>.Count <= source.Length; x += Vector<int>.Count)
            {
                Vector<float> v = Vector.Min(Vector.Max(Vector.Round(new Vector<float>(source[x..])), lowF), highF);
                Vector.Min(Vector.ConvertToInt32(v) + add, high).CopyTo(target[x..]);
            }
        }

        // Past 24 bits the float limits can round up past the integer ones, so the integers are clamped too.
        long from = (long)min - shift;
        long to = (long)max - shift;
        for (; x < source.Length; x++)
        {
            float rounded = MathF.Round(source[x]);
            long value = float.IsNaN(rounded) ? 0 : (long)Math.Clamp(rounded, int.MinValue, int.MaxValue);
            target[x] = (int)Math.Clamp(value, from, to) + shift;
        }
    }
}

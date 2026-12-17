using System.Buffers;
using System.Runtime.CompilerServices;

using Egami.Metadata;
using Egami.Pixels;
using Egami.Quantization;

namespace Egami.Formats.Png;

/// <content>Palette images as indices: the same chunks and scanlines as Load, stopping before the palette lookup.</content>
internal sealed partial class PngReader
{
    public IndexedImage ReadIndexed(EgamiInput input, ReaderOptions options)
    {
        State state = ReadIndexedHeader(input, options);
        return ReadStillIndexed(state, Palette.FromColors(state.Palette), new RasterMetadata());
    }

    public IndexedAnimation ReadIndexedAnimation(EgamiInput input, ReaderOptions options)
    {
        State state = ReadIndexedHeader(input, options);
        PngHeader header = state.Header;
        Palette palette = Palette.FromColors(state.Palette);
        RasterMetadata metadata = new();
        Range range = options.Frames;
        List<IndexedAnimationFrame> frames = [];
        try
        {
            if (!state.Animated)
            {
                if (AnimationCanvasRange.Clamp(range, 1).Length == 0)
                {
                    throw input.Corrupt(input.Position, "No frame of the animation is in the requested range.");
                }

                FrameControl control = state.FirstControl ?? default;
                IndexedImage image = ReadStillIndexed(state, palette, metadata);
                frames.Add(new IndexedAnimationFrame(image, 0, 0, control.Delay, control.Disposal, control.Blend));
            }
            else
            {
                bool fromEnd = range.Start.IsFromEnd || range.End.IsFromEnd;
                int first = fromEnd ? 0 : range.Start.Value;
                int end = fromEnd ? int.MaxValue : range.End.Value;
                try
                {
                    IndexFrames sink = new(state, palette, metadata, first, end, frames);
                    WalkFrames(state, ref sink, end);
                }
                catch (CorruptDataException e) when (options.Recovery == RecoveryMode.Lenient && e.IsTruncation && frames.Count > 0)
                {
                    state.Metadata.WarningList.Add("Png.AnimationTruncated", "The file ends inside the animation; the frames before that are kept.");
                }

                if (fromEnd)
                {
                    (int offset, int count) = AnimationCanvasRange.Clamp(range, frames.Count);
                    for (int i = 0; i < frames.Count; i++)
                    {
                        if (i < offset || i >= offset + count)
                        {
                            frames[i].Image.Dispose();
                        }
                    }

                    frames = frames.GetRange(offset, count);
                }

                if (frames.Count == 0)
                {
                    throw input.Corrupt(input.Position, "No frame of the animation is in the requested range or could be read.");
                }

                CopyMetadata(state, metadata);
                metadata.LoopCount = state.Plays;
            }

            return new IndexedAnimation(header.Width, header.Height, palette, null, frames, metadata);
        }
        catch
        {
            foreach (IndexedAnimationFrame frame in frames)
            {
                frame.Image.Dispose();
            }

            throw;
        }
    }

    private static State ReadIndexedHeader(EgamiInput input, ReaderOptions options)
    {
        State state = ReadUpToImageData(input, options);
        return state.Header.ColorType == PngColorType.Palette ? state : throw IndexedImage.NotIndexed("PNG");
    }

    /// <summary>Decodes the IDAT image as indices, reads the rest of the file and fills <paramref name="metadata"/>.</summary>
    private static IndexedImage ReadStillIndexed(State state, Palette palette, RasterMetadata metadata)
    {
        PngHeader header = state.Header;
        state.SeenImageData = true;
        state.Position = PngChunkPosition.AfterImageData;
        IdatStream idat = new(state.Chunks, state.FirstIdatLength);
        byte[] indices = RentIndices(state.Input, header.Width, header.Height, 0);
        try
        {
            byte[]? missing = DecodeIndices(state, idat, indices);
            state.NextChunk = idat.Ended && !idat.Truncated && idat.NextType != 0 ? (idat.NextLength, idat.NextType) : null;
            ReadToEnd(state);
            CopyMetadata(state, metadata);
            return new IndexedImage(indices, header.Width, header.Height, palette, header.BitDepth, metadata, state.Input.Context, new IndexedDisplay(Rgba8.Black, -1, missing, null));
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(indices);
            throw;
        }
    }

    /// <summary>Rents the indices of one image, checked against the limits with the <paramref name="held"/> bytes of earlier frames.</summary>
    private static byte[] RentIndices(EgamiInput input, int width, int height, long held)
    {
        input.CheckFrameSize(width, height);
        long count = (long)width * height;
        input.CheckMemory(held + count);
        if (count > Array.MaxLength)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxPixels), Array.MaxLength, count);
        }

        return ArrayPool<byte>.Shared.Rent((int)count);
    }

    /// <summary>Decodes one image's data as indices; returns a mask of the pixels a cut-short file never gave, or null.</summary>
    private static byte[]? DecodeIndices(State state, IdatStream data, byte[] indices)
    {
        IndexRows sink = new(state, indices, new StrongBox<int>());
        DecodeStream(state, data, ref sink);
        return sink.Missing();
    }

    /// <summary>Takes rows as indices.</summary>
    private readonly struct IndexRows(State state, byte[] indices, StrongBox<int> lines) : IImageRows
    {
        public bool Rows(InflatedReader inflated, out uint adler)
        {
            adler = 1;
            PngHeader header = state.Header;
            int width = header.Width;
            int maxRowBytes = (int)header.RowBytes(width);
            byte[] current = ArrayPool<byte>.Shared.Rent(maxRowBytes + 1);
            byte[] previous = ArrayPool<byte>.Shared.Rent(maxRowBytes + 1);
            try
            {
                if (header.Interlaced)
                {
                    for (int pass = 0; pass < 7; pass++)
                    {
                        int columns = Adam7.Columns(pass, width);
                        int rows = Adam7.Rows(pass, header.Height);
                        if (columns == 0 || rows == 0)
                        {
                            continue;
                        }

                        int rowBytes = (int)header.RowBytes(columns);
                        previous.AsSpan(0, rowBytes + 1).Clear();
                        for (int r = 0; r < rows; r++)
                        {
                            if (!ReadScanline(state, inflated, ref adler, current.AsSpan(0, 1), current.AsSpan(1, rowBytes), previous.AsSpan(1, rowBytes), lines.Value))
                            {
                                return false;
                            }

                            ReadOnlySpan<byte> samples = state.Unpacker.Indices(current.AsSpan(1, rowBytes), columns);
                            Span<byte> row = indices.AsSpan((Adam7.YStart[pass] + (r * Adam7.YStep[pass])) * width, width);
                            for (int i = 0; i < columns; i++)
                            {
                                row[Adam7.XStart[pass] + (i * Adam7.XStep[pass])] = samples[i];
                            }

                            lines.Value++;
                            (current, previous) = (previous, current);
                        }
                    }
                }
                else if (header.BitDepth == 8)
                {
                    // The scanlines are the indices: each is inflated and unfiltered straight in its row.
                    previous.AsSpan(0, width).Clear();
                    for (int y = 0; y < header.Height; y++)
                    {
                        Span<byte> row = indices.AsSpan(y * width, width);
                        ReadOnlySpan<byte> above = y == 0 ? previous.AsSpan(0, width) : indices.AsSpan((y - 1) * width, width);
                        if (!ReadScanline(state, inflated, ref adler, current.AsSpan(0, 1), row, above, y))
                        {
                            return false;
                        }

                        state.Unpacker.Indices(row, width);
                        lines.Value++;
                    }
                }
                else
                {
                    previous.AsSpan(0, maxRowBytes + 1).Clear();
                    for (int y = 0; y < header.Height; y++)
                    {
                        if (!ReadScanline(state, inflated, ref adler, current.AsSpan(0, 1), current.AsSpan(1, maxRowBytes), previous.AsSpan(1, maxRowBytes), y))
                        {
                            return false;
                        }

                        state.Unpacker.Indices(current.AsSpan(1, maxRowBytes), width).CopyTo(indices.AsSpan(y * width, width));
                        lines.Value++;
                        (current, previous) = (previous, current);
                    }
                }

                return true;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(current);
                ArrayPool<byte>.Shared.Return(previous);
            }
        }

        public void NoData()
        {
        }

        /// <summary>Zeroes the pixels no scanline gave and returns a mask of them, or null when all arrived.</summary>
        public byte[]? Missing()
        {
            PngHeader header = state.Header;
            int width = header.Width;
            int decoded = lines.Value;
            int count = width * header.Height;
            if (!header.Interlaced)
            {
                if (decoded == header.Height)
                {
                    return null;
                }

                byte[] rest = new byte[count];
                rest.AsSpan(decoded * width).Fill(1);
                indices.AsSpan(decoded * width, count - (decoded * width)).Clear();
                return rest;
            }

            int total = 0;
            for (int pass = 0; pass < 7; pass++)
            {
                total += Adam7.Columns(pass, width) == 0 ? 0 : Adam7.Rows(pass, header.Height);
            }

            if (decoded == total)
            {
                return null;
            }

            byte[] missing = new byte[count];
            missing.AsSpan().Fill(1);
            for (int pass = 0; pass < 7 && decoded > 0; pass++)
            {
                int columns = Adam7.Columns(pass, width);
                if (columns == 0)
                {
                    continue;
                }

                for (int r = 0; r < Adam7.Rows(pass, header.Height) && decoded > 0; r++, decoded--)
                {
                    int y = Adam7.YStart[pass] + (r * Adam7.YStep[pass]);
                    for (int i = 0; i < columns; i++)
                    {
                        missing[(y * width) + Adam7.XStart[pass] + (i * Adam7.XStep[pass])] = 0;
                    }
                }
            }

            for (int i = 0; i < count; i++)
            {
                if (missing[i] != 0)
                {
                    indices[i] = 0;
                }
            }

            return missing;
        }
    }

    /// <summary>Keeps each frame of an APNG as its own indexed image.</summary>
    private struct IndexFrames(State state, Palette palette, RasterMetadata metadata, int first, int end, List<IndexedAnimationFrame> frames) : IFrameSink
    {
        private long _held;

        public bool Draw(FrameControl control, IdatStream data, int index)
        {
            EgamiInput input = state.Input;
            input.Limits.CheckFrameCount(index + 1);
            input.CancellationToken.ThrowIfCancellationRequested();
            if (index < first || index >= end)
            {
                data.Drain();
                if (data.OutOfSequence)
                {
                    OutOfSequence(index);
                }

                return !data.Truncated && !data.OutOfSequence;
            }

            Rect bounds = control.Bounds;
            State frame = state.ForFrame(state.Header with { Width = bounds.Width, Height = bounds.Height });
            byte[] indices = RentIndices(input, bounds.Width, bounds.Height, _held);
            byte[]? missing;
            try
            {
                missing = DecodeIndices(frame, data, indices);
            }
            catch
            {
                ArrayPool<byte>.Shared.Return(indices);
                throw;
            }

            if (data.OutOfSequence)
            {
                ArrayPool<byte>.Shared.Return(indices);
                OutOfSequence(index);
                return false;
            }

            _held += (long)bounds.Width * bounds.Height;
            IndexedImage image = new(indices, bounds.Width, bounds.Height, palette, state.Header.BitDepth, metadata, input.Context, new IndexedDisplay(Rgba8.Black, -1, missing, null));
            frames.Add(new IndexedAnimationFrame(image, bounds.X, bounds.Y, control.Delay, control.Disposal, control.Blend));
            return !data.Truncated;
        }

        private readonly void OutOfSequence(int index) =>
            state.Metadata.WarningList.Add("Png.SequenceError", $"Frame {index}'s data is out of sequence; the animation ends before it.");
    }
}

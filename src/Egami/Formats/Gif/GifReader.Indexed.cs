using System.Buffers;

using Egami.Metadata;
using Egami.Pixels;
using Egami.Quantization;

namespace Egami.Formats.Gif;

/// <content>Frames as indices: the same block walk and LZW decode as Load, with nothing drawn on a canvas.</content>
internal sealed partial class GifReader
{
    public IndexedImage ReadIndexed(EgamiInput input, ReaderOptions options)
    {
        Decoding<Rgba8> state = new(input, options, probe: false);
        try
        {
            return state.ReadIndexedStill();
        }
        finally
        {
            state.Dispose();
        }
    }

    public IndexedAnimation ReadIndexedAnimation(EgamiInput input, ReaderOptions options)
    {
        Decoding<Rgba8> state = new(input, options, probe: false);
        try
        {
            return state.ReadIndexedFrames();
        }
        finally
        {
            state.Dispose();
        }
    }

    private sealed partial class Decoding<TPixel>
    {
        private IndexedFrames? _indexed;

        /// <summary>Gets the bits an index of the first image takes, rounded up to 1, 2, 4 or 8.</summary>
        internal int? FirstBits { get; private set; }

        /// <summary>Reads the first image and puts it on the canvas, as indices.</summary>
        internal IndexedImage ReadIndexedStill()
        {
            IndexedFrames indexed = ReadAllIndexed(still: true);
            try
            {
                return OnCanvas(indexed.Frames[0]);
            }
            catch
            {
                indexed.Release();
                throw;
            }
        }

        internal IndexedAnimation ReadIndexedFrames()
        {
            IndexedFrames indexed = ReadAllIndexed(still: false);
            List<StoredFrame> stored = indexed.Frames;
            if (_options.Frames.Start.IsFromEnd || _options.Frames.End.IsFromEnd)
            {
                (int offset, int length) = AnimationCanvasRange.Clamp(_options.Frames, stored.Count);
                for (int i = 0; i < stored.Count; i++)
                {
                    if (i < offset || i >= offset + length)
                    {
                        ArrayPool<byte>.Shared.Return(stored[i].Indices);
                    }
                }

                stored = stored.GetRange(offset, length);
                if (stored.Count == 0)
                {
                    throw _input.Corrupt(-1, "No frame is in the requested range.");
                }
            }

            List<IndexedAnimationFrame> frames = new(stored.Count);
            foreach (StoredFrame frame in stored)
            {
                Rect at = frame.Bounds;
                IndexedImage image = new(frame.Indices, at.Width, at.Height, FramePalette(frame), frame.Bits, Metadata, _input.Context,
                    new IndexedDisplay(default, frame.Transparent, frame.Missing, null));
                frames.Add(new IndexedAnimationFrame(image, at.X, at.Y, frame.Delay, frame.Disposal, FrameBlend.Over));
            }

            Palette? global = _global.Length > 0 ? Palette.FromColors(Opaque(_global)) : null;
            return new IndexedAnimation(Width, Height, global, global is null ? null : _details.BackgroundIndex, frames, Metadata);
        }

        private static int TableBits(Rgb8[] table) => table.Length switch
        {
            0 => 8,
            <= 2 => 1,
            <= 4 => 2,
            <= 16 => 4,
            _ => 8,
        };

        private static Rgba8[] Opaque(Rgb8[] table)
        {
            Rgba8[] colors = new Rgba8[table.Length];
            for (int i = 0; i < table.Length; i++)
            {
                colors[i] = new Rgba8(table[i].R, table[i].G, table[i].B, 255);
            }

            return colors;
        }

        /// <summary>A frame's palette: its color table with the transparent entry's alpha 0, or 256 empty entries without a table.</summary>
        private static Palette FramePalette(StoredFrame frame)
        {
            Rgba8[] colors = frame.Table.Length > 0 ? Opaque(frame.Table) : new Rgba8[256];
            int? transparent = frame.Transparent >= 0 && frame.Transparent < colors.Length ? frame.Transparent : null;
            if (transparent is int t)
            {
                colors[t].A = 0;
            }

            return Palette.FromColors(colors, transparent);
        }

        private static bool OutOfRange(ReadOnlySpan<byte> indices, int count, int transparent)
        {
            if (count >= 256)
            {
                return false;
            }

            foreach (byte index in indices)
            {
                if (index >= count && index != transparent)
                {
                    return true;
                }
            }

            return false;
        }

        private IndexedFrames ReadAllIndexed(bool still)
        {
            IndexedFrames indexed = new(still);
            _indexed = indexed;
            try
            {
                Run();
                if (indexed.Frames.Count == 0)
                {
                    throw _input.Corrupt(_input.Position, FramesSeen == 0 ? "The GIF has no image." : "No frame is in the requested range.");
                }

                return indexed;
            }
            catch
            {
                indexed.Release();
                throw;
            }
        }

        /// <summary>Decodes one image's indices, rows from the top, and keeps them.</summary>
        private void AddIndexed(long at, ReadOnlySpan<byte> data, int minCodeSize, Rect bounds, bool interlaced, Rgb8[] local, int transparent, FrameDisposal disposal, TimeSpan delay, bool complete)
        {
            int width = bounds.Width, height = bounds.Height;
            _input.Limits.CheckFrameSize(width, height);
            int pixels = width * height;
            _input.CheckMemory(_indexed!.Held + pixels);
            Rgb8[] table = local.Length > 0 ? local : _global;
            byte[] indices = ArrayPool<byte>.Shared.Rent(pixels);
            byte[]? scratch = interlaced && pixels > 0 ? ArrayPool<byte>.Shared.Rent(pixels) : null;
            try
            {
                Span<byte> stored = (scratch ?? indices).AsSpan(0, pixels);
                int written = 0;
                if (pixels > 0)
                {
                    _lzw ??= new LzwDecoder();
                    if (_lzw.Decode(minCodeSize, data, stored, out written) == LzwStatus.BadCode)
                    {
                        throw _input.Corrupt(at, "The LZW data has a code that cannot exist.");
                    }

                    if (table.Length == 0)
                    {
                        Problem(at, "Gif.ColorTableMissing", "A frame has no color table; it is drawn transparent.");
                    }
                    else if (OutOfRange(stored[..written], table.Length, transparent))
                    {
                        Problem(at, "Gif.IndexOutOfRange", "A frame uses color indices past its color table; they are drawn transparent.");
                    }
                }

                if (!complete || written < pixels)
                {
                    Problem(at, "Gif.ImageDataShort", "The image data ends early.");
                }

                // What never arrived takes the transparent index, or is noted as missing when there is none.
                stored[written..].Fill((byte)Math.Max(transparent, 0));
                byte[]? missing = null;
                if (written < pixels && transparent < 0)
                {
                    missing = new byte[pixels];
                    missing.AsSpan(written).Fill(1);
                }

                if (scratch is not null)
                {
                    byte[]? moved = missing is null ? null : new byte[pixels];
                    for (int r = 0; r < height; r++)
                    {
                        int y = InterlacedRow(r, height);
                        stored.Slice(r * width, width).CopyTo(indices.AsSpan(y * width, width));
                        missing?.AsSpan(r * width, width).CopyTo(moved.AsSpan(y * width, width));
                    }

                    missing = moved;
                }

                _indexed.Frames.Add(new StoredFrame(indices, bounds, table, TableBits(table), transparent, disposal, delay, missing, interlaced, local));
                _indexed.Held += pixels;
                _indexed.Full = _indexed.Still;
            }
            catch
            {
                ArrayPool<byte>.Shared.Return(indices);
                throw;
            }
            finally
            {
                if (scratch is not null)
                {
                    ArrayPool<byte>.Shared.Return(scratch);
                }
            }
        }

        /// <summary>The first frame on the whole canvas, as Load shows it: what lies outside the frame reads as transparent.</summary>
        private IndexedImage OnCanvas(StoredFrame frame)
        {
            Palette palette = FramePalette(frame);
            Rect bounds = frame.Bounds;
            FrameMetadata metadata = new()
            {
                Delay = frame.Delay,
                Disposal = frame.Disposal,
                Blend = FrameBlend.Over,
                Bounds = bounds,
                FormatDetails = new GifFrameDetails { LocalPalette = frame.Local, TransparentIndex = frame.Transparent >= 0 ? frame.Transparent : null, Interlaced = frame.Interlaced },
            };
            if (bounds == new Rect(0, 0, Width, Height))
            {
                return new IndexedImage(frame.Indices, Width, Height, palette, frame.Bits, Metadata, _input.Context,
                    new IndexedDisplay(default, frame.Transparent, frame.Missing, metadata));
            }

            int pixels = checked(Width * Height);
            _input.CheckMemory(_indexed!.Held + pixels);
            byte[] canvas = ArrayPool<byte>.Shared.Rent(pixels);
            int background = _details.BackgroundIndex < palette.Count ? _details.BackgroundIndex : 0;
            canvas.AsSpan(0, pixels).Fill((byte)(frame.Transparent >= 0 ? frame.Transparent : background));
            byte[]? missing = null;
            if (frame.Transparent < 0)
            {
                missing = new byte[pixels];
                missing.AsSpan().Fill(1);
            }

            int copy = Math.Max(0, Math.Min(bounds.Width, Width - bounds.X));
            for (int y = 0; copy > 0 && y < bounds.Height && bounds.Y + y < Height; y++)
            {
                int target = ((bounds.Y + y) * Width) + bounds.X;
                frame.Indices.AsSpan(y * bounds.Width, copy).CopyTo(canvas.AsSpan(target));
                if (missing is not null)
                {
                    if (frame.Missing is null)
                    {
                        missing.AsSpan(target, copy).Clear();
                    }
                    else
                    {
                        frame.Missing.AsSpan(y * bounds.Width, copy).CopyTo(missing.AsSpan(target));
                    }
                }
            }

            ArrayPool<byte>.Shared.Return(frame.Indices);
            return new IndexedImage(canvas, Width, Height, palette, frame.Bits, Metadata, _input.Context,
                new IndexedDisplay(default, frame.Transparent, missing, metadata));
        }
    }

    /// <summary>One image as read: its indices rented from the pool, and what its blocks said.</summary>
    private sealed record StoredFrame(
        byte[] Indices, Rect Bounds, Rgb8[] Table, int Bits, int Transparent, FrameDisposal Disposal, TimeSpan Delay, byte[]? Missing, bool Interlaced, Rgb8[] Local);

    /// <summary>What an indexed read keeps as it walks the blocks.</summary>
    private sealed class IndexedFrames(bool still)
    {
        public List<StoredFrame> Frames { get; } = [];

        public bool Still { get; } = still;

        /// <summary>Gets or sets a value indicating whether the walk needs no more image data.</summary>
        public bool Full { get; set; }

        public long Held { get; set; }

        public void Release()
        {
            foreach (StoredFrame frame in Frames)
            {
                ArrayPool<byte>.Shared.Return(frame.Indices);
            }

            Frames.Clear();
        }
    }
}

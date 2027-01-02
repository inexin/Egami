using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

using Egami.Formats.Bmp;
using Egami.Formats.Ico;
using Egami.Formats.Png;
using Egami.Metadata;
using Egami.Pixels;
using Egami.Streaming;

namespace Egami.Formats.Ani;

/// <summary>
/// Reads animated cursors: <see cref="AniFile"/> parses the chunks and each stored frame's directory, and Egami's ICO reader
/// decodes the entries. The animation is played out step by step, so a frame the <c>seq </c> list shows twice is in the raster
/// twice; each stored frame is decoded once. All frames have one size, chosen as an icon's entry is: the largest, or with
/// <see cref="ReaderOptions.MinimumSize"/> the smallest big enough. A stored frame without that size is resized from its nearest
/// larger entry.
/// </summary>
internal sealed class AniReader : IFormatReader, IRowSourceReader, IMultiImageReader, IMetadataReader
{
    internal static readonly AniReader Instance = new();

    /// <summary>A jiffy, the unit of ANI display rates: 1/60 s.</summary>
    private const double TicksPerJiffy = TimeSpan.TicksPerSecond / 60.0;

    private AniReader()
    {
    }

    public RasterMetadata ReadMetadata(EgamiInput input, ReaderOptions options)
    {
        return Run(input, options, file =>
        {
            RasterMetadata metadata = new();
            Describe(metadata, file);
            CopyFirstColor(input, file, options, metadata);
            metadata.WarningList.Prepend(file.Warnings);
            return metadata;
        });
    }

    /// <summary>
    /// Puts the color and resolution of the first step's picture that can be read into <paramref name="metadata"/>, as a load does,
    /// without decoding pixels.
    /// </summary>
    private static void CopyFirstColor(EgamiInput input, AniFile file, ReaderOptions options, RasterMetadata metadata)
    {
        Size target = Choose(file, options);
        HashSet<int> tried = [];
        foreach (int index in file.Sequence)
        {
            // Many steps may show one picture: it is tried once.
            if (!tried.Add(index))
            {
                continue;
            }

            AniFile.Picture picture = file.Pictures[index];
            ReadOnlyMemory<byte> bytes = file.Data.Slice(picture.Offset, picture.Length);
            try
            {
                if (picture.Directory is IcoDirectory directory)
                {
                    IcoDirectory.Entry entry = Order(directory.Entries, target)[0];
                    ReadOnlyMemory<byte> body = bytes.Slice(entry.Offset, entry.Size);
                    CopyColor(
                        entry.Encoding == IcoEntryEncoding.Png
                            ? IcoReader.WithInput(input, body, sub => PngReader.Instance.ReadMetadata(sub, IcoReader.Inner(options)))
                            : IcoReader.BmpMetadata(input, body.Span, options),
                        metadata);
                }
                else if (picture.Raw!.Kind is RawFrameKind.BmpFile or RawFrameKind.Dib)
                {
                    ReadOnlyMemory<byte> bmp = picture.Raw.Kind == RawFrameKind.BmpFile ? bytes : WithFileHeader(bytes.Span, picture.Raw);
                    CopyColor(IcoReader.WithInput(input, bmp, sub => BmpReader.Instance.ReadMetadata(sub, IcoReader.Inner(options))), metadata);
                }
                else if (picture.Raw.Kind == RawFrameKind.IconDib)
                {
                    CopyColor(IcoReader.BmpMetadata(input, bytes.Span, options), metadata);
                }

                return;
            }
            catch (CorruptDataException) when (options.Recovery != RecoveryMode.Strict)
            {
                // The next step's picture stands in, as a load leaves this one out.
            }
        }
    }

    private static void CopyColor(RasterMetadata source, RasterMetadata target)
    {
        target.Resolution = source.Resolution;
        target.IccProfile = source.IccProfile;
        target.ColorSpace = source.ColorSpace;
        target.Gamma = source.Gamma;
        target.CodePoints = source.CodePoints;
        target.Primaries = source.Primaries;
        target.Hdr = source.Hdr;
    }

    /// <summary>Returns whether two pictures' pixels mean the same colors; no color tag at all means sRGB.</summary>
    private static bool SameColor(RasterMetadata a, RasterMetadata b)
    {
        static ColorSpaceHint Hint(RasterMetadata m) => m.ColorSpace == ColorSpaceHint.Unknown ? ColorSpaceHint.Srgb : m.ColorSpace;
        return a.IccProfile.Span.SequenceEqual(b.IccProfile.Span) && Hint(a) == Hint(b) && a.Gamma == b.Gamma
            && Equals(a.CodePoints, b.CodePoints) && Equals(a.Primaries, b.Primaries);
    }

    /// <summary>Puts what the animation says about itself into <paramref name="metadata"/>.</summary>
    private static void Describe(RasterMetadata metadata, AniFile file)
    {
        metadata.FormatName = AniFormat.Info.Name;
        metadata.LoopCount = 0;
        metadata.FormatDetails = new AniDetails
        {
            Title = file.Title,
            Artist = file.Artist,
            DefaultDelay = Jiffies(file.DefaultRate),
            StoredFrames = file.Pictures.Count,
            Steps = [.. file.Sequence],
            Sizes = file.Sizes(),
            RawBitmaps = file.RawBitmaps,
        };

        // The keys PNG and TGA use, so the title and artist carry over when the cursor is saved in another format.
        if (file.Title is not null)
        {
            metadata.Text.Add(new TextEntry("Title", file.Title));
        }

        if (file.Artist is not null)
        {
            metadata.Text.Add(new TextEntry("Author", file.Artist));
        }
    }

    public RasterInfo ReadInfo(EgamiInput input, ReaderOptions options)
    {
        return Run(input, options, file =>
        {
            Size size = Choose(file, options);
            (_, int length) = AnimationCanvasRange.Clamp(options.Frames, file.Sequence.Count);
            return new RasterInfo
            {
                Format = AniFormat.Info,
                Width = size.Width,
                Height = size.Height,
                Layout = Rgba8.Layout,
                FrameCount = length,
                ImageCount = file.Sizes().Count,
                LoopCount = 0,
                HasMetadata = file.Title is not null || file.Artist is not null,
                EstimatedBytes = (long)size.Width * size.Height * 4 * Math.Max(1, length),
            };
        });
    }

    public Raster<TPixel> Read<TPixel>(EgamiInput input, ReaderOptions options)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        return Run(input, options, file => Build<TPixel>(input, file, options));
    }

    public Raster Read(EgamiInput input, ReaderOptions options) => Read<Rgba8>(input, options);

    /// <summary>Decodes the animation whole, so <see cref="ReaderOptions.MinimumSize"/> picks the size before the row stage reduces it.</summary>
    public RowSource Open(EgamiInput input, ReaderOptions options) => BufferedRowSource.From(Read(input, options));

    public IReadOnlyList<ReaderOptions> Images(EgamiInput input, ReaderOptions options)
    {
        IReadOnlyList<Size> sizes = Run(input, options, file =>
        {
            IReadOnlyList<Size> found = file.Sizes();

            // Every size decodes every stored frame and lists its entries, so the two together are held to the frame limit, the
            // entries at a hundred to a frame.
            long entries = file.Pictures.Sum(picture => (long)(picture.Directory?.Entries.Count ?? 1));
            input.CheckFrameCount((long)found.Count * file.Pictures.Count);
            input.CheckFrameCount((found.Count * entries) / 100);
            return found;
        });
        return [.. sizes.Select(size => new AniSizeOptions(options) { Size = size })];
    }

    /// <summary>Reads the whole file, which cursors keep small, parses it and runs <paramref name="action"/>.</summary>
    private static T Run<T>(EgamiInput input, ReaderOptions options, Func<AniFile, T> action)
    {
        (byte[] data, int length, bool pooled) = InputBytes.ReadAll(input);
        try
        {
            return action(AniFile.Parse(input, data.AsMemory(0, length), options.Recovery == RecoveryMode.Strict));
        }
        finally
        {
            if (pooled)
            {
                ArrayPool<byte>.Shared.Return(data);
            }
        }
    }

    /// <summary>
    /// Picks the size every frame is loaded at: the one LoadAll named, else with a minimum size the smallest size at least that
    /// big, else the largest.
    /// </summary>
    private static Size Choose(AniFile file, ReaderOptions options)
    {
        IReadOnlyList<Size> sizes = file.Sizes();
        if (sizes.Count == 0)
        {
            throw new CorruptDataException(AniFormat.Info.Name, -1, "No frame of the animation has a readable size.");
        }

        if (options is AniSizeOptions named)
        {
            return named.Size;
        }

        if (options.MinimumSize is Size minimum)
        {
            Size? enough = sizes.Where(s => Fits(s, minimum, options.Region)).Cast<Size?>().LastOrDefault();
            if (enough is Size found)
            {
                return found;
            }
        }

        return sizes[0];
    }

    /// <summary>Returns whether a size is at least <paramref name="minimum"/>, counting only <paramref name="region"/> when one is asked for.</summary>
    private static bool Fits(Size size, Size minimum, Rect? region)
    {
        int width = size.Width;
        int height = size.Height;
        if (region is Rect r)
        {
            width = Math.Max(0, Math.Min(size.Width, r.X + r.Width) - Math.Max(0, r.X));
            height = Math.Max(0, Math.Min(size.Height, r.Y + r.Height) - Math.Max(0, r.Y));
        }

        return width >= minimum.Width && height >= minimum.Height;
    }

    /// <summary>Decodes the stored frames the chosen steps show, once each, then lays the steps out as frames.</summary>
    private static Raster<TPixel> Build<TPixel>(EgamiInput input, AniFile file, ReaderOptions options)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        Size target = Choose(file, options);
        input.Limits.CheckFrameSize(target.Width, target.Height);
        (int offset, int length) = AnimationCanvasRange.Clamp(options.Frames, file.Sequence.Count);
        if (length == 0)
        {
            throw input.Corrupt(-1, "No frame is in the requested range.");
        }

        input.CheckFrameCount(length);
        WarningList warnings = new();
        Dictionary<int, Decoded?> decoded = [];
        Raster<TPixel>? raster = null;
        try
        {
            // The decoded frames are all held until the steps are laid out, so together they count against the memory budget,
            // whether or not the reader that decoded them used this load's memory.
            long frameBytes = (long)target.Width * target.Height * 4;
            long held = 0;
            for (int step = offset; step < offset + length; step++)
            {
                input.CancellationToken.ThrowIfCancellationRequested();
                int index = file.Sequence[step];
                if (!decoded.ContainsKey(index))
                {
                    input.CheckMemory(Math.Max(0, held + frameBytes - input.Memory.LiveBytes));
                    Decoded? picture = Decode(input, file, file.Pictures[index], target, options, warnings);
                    decoded[index] = picture;
                    held += picture is null ? 0 : frameBytes;
                }
            }

            long output = (long)target.Width * target.Height * Unsafe.SizeOf<TPixel>() * length;
            input.CheckMemory(Math.Max(0, held - input.Memory.LiveBytes) + output);

            RasterMetadata? color = null;
            bool mixed = false;
            HashSet<int> reported = [];
            for (int step = offset; step < offset + length; step++)
            {
                input.CancellationToken.ThrowIfCancellationRequested();
                if (decoded[file.Sequence[step]] is not Decoded picture)
                {
                    continue;
                }

                if (reported.Add(file.Sequence[step]))
                {
                    warnings.AddRange(picture.Source.WarningList, raster?.FrameCount ?? 0);
                    color ??= picture.Source;
                    mixed |= !SameColor(color, picture.Source);
                }

                Frame<TPixel> frame = raster is null ? (raster = input.CreateRaster<TPixel>(target.Width, target.Height)).Frames[0] : input.AddFrame(raster);
                for (int y = 0; y < target.Height; y++)
                {
                    PixelConvert.Convert<Rgba8, TPixel>(picture.Pixels.Row(y), frame.Row(y));
                }

                frame.Metadata.Delay = Jiffies(file.Rates[step]);
                frame.Metadata.Disposal = FrameDisposal.ClearToBackground;
                frame.Metadata.Blend = FrameBlend.Source;
                frame.Metadata.FormatDetails = picture.Details.Copy();
            }

            if (raster is null)
            {
                throw input.Corrupt(-1, "No frame of the animation could be decoded.");
            }

            Describe(raster.Metadata, file);
            AniDetails details = (AniDetails)raster.Metadata.FormatDetails!;
            details.Steps = [.. details.Steps.Where(i => !decoded.TryGetValue(i, out Decoded? d) || d is not null)];
            CopyColor(color!, raster.Metadata);
            if (mixed)
            {
                warnings.Add("Ani.ColorMismatch", "The frames have different color profiles or color tags; the raster has the first frame's, so other frames' colors may be off.");
            }

            raster.Metadata.WarningList.Prepend(file.Warnings);
            raster.Metadata.WarningList.AddRange(warnings);
            return raster;
        }
        catch
        {
            raster?.Dispose();
            throw;
        }
        finally
        {
            foreach (Decoded? picture in decoded.Values)
            {
                picture?.Pixels.Dispose();
            }
        }
    }

    /// <summary>
    /// Decodes one stored frame at <paramref name="target"/>: the entry of exactly that size (the deepest, then the first), else the
    /// smallest larger entry, else the largest, resized. A frame that cannot be decoded is left out with a warning in lenient mode,
    /// and its steps with it.
    /// </summary>
    private static Decoded? Decode(EgamiInput input, AniFile file, AniFile.Picture picture, Size target, ReaderOptions options, WarningList warnings)
    {
        bool strict = options.Recovery == RecoveryMode.Strict;
        ReadOnlyMemory<byte> bytes = file.Data.Slice(picture.Offset, picture.Length);
        if (picture.Directory is IcoDirectory directory)
        {
            List<IcoDirectory.Entry> order = Order(directory.Entries, target);
            for (int i = 0; i < order.Count; i++)
            {
                IcoDirectory.Entry entry = order[i];
                Raster<Rgba8> pixels;
                try
                {
                    pixels = IcoReader.Decode<Rgba8>(input, bytes.Slice(entry.Offset, entry.Size), entry, options);
                }
                catch (CorruptDataException e) when (!strict)
                {
                    if (i + 1 < order.Count)
                    {
                        warnings.Add("Ico.EntryDamaged", $"Frame {picture.Index}'s entry {entry.Index} could not be decoded ({e.Message}); entry {order[i + 1].Index} was used instead.", e);
                        continue;
                    }

                    warnings.Add("Ani.FrameDamaged", $"Frame {picture.Index} could not be decoded ({e.Message}); the steps that show it were left out.", e);
                    return null;
                }

                Point? hotspot = entry.Hotspot;
                RasterMetadata source = pixels.Metadata;
                pixels = Fit(input, pixels, target, picture.Index, warnings, ref hotspot);
                IcoDetails details = new()
                {
                    Index = entry.Index,
                    Encoding = entry.Encoding,
                    BitsPerPixel = entry.Bits,
                    Hotspot = hotspot,
                    Entries = [.. directory.Entries.Select(e => e.Public)],
                };
                warnings.AddRange(directory.Warnings);
                return new Decoded(pixels, details, source);
            }

            return null;
        }

        RawFrame raw = picture.Raw!;
        Raster<Rgba8> rawPixels;
        try
        {
            rawPixels = DecodeRaw(input, bytes, raw, options);
        }
        catch (CorruptDataException e) when (!strict)
        {
            warnings.Add("Ani.FrameDamaged", $"Frame {picture.Index} could not be decoded ({e.Message}); the steps that show it were left out.", e);
            return null;
        }

        Point? none = null;
        RasterMetadata rawSource = rawPixels.Metadata;
        rawPixels = Fit(input, rawPixels, target, picture.Index, warnings, ref none);
        return new Decoded(rawPixels, new IcoDetails { Index = 0, Encoding = IcoEntryEncoding.Bmp, BitsPerPixel = raw.Bits, Hotspot = null, Entries = [] }, rawSource);
    }

    /// <summary>Orders a frame's entries for a size: exact ones (deepest, then first), then larger ones (smallest first), then the rest (largest first).</summary>
    private static List<IcoDirectory.Entry> Order(IReadOnlyList<IcoDirectory.Entry> entries, Size target)
    {
        IEnumerable<IcoDirectory.Entry> exact = entries.Where(e => e.Width == target.Width && e.Height == target.Height)
            .OrderByDescending(e => e.RankBits).ThenBy(e => e.Index);
        IEnumerable<IcoDirectory.Entry> larger = entries.Where(e => e.Width >= target.Width && e.Height >= target.Height && (e.Width, e.Height) != (target.Width, target.Height))
            .OrderBy(e => e.Area).ThenByDescending(e => e.RankBits).ThenBy(e => e.Index);
        IEnumerable<IcoDirectory.Entry> rest = entries.Where(e => e.Width < target.Width || e.Height < target.Height)
            .OrderByDescending(e => e.Area).ThenByDescending(e => e.RankBits).ThenBy(e => e.Index);
        return [.. exact, .. larger, .. rest];
    }

    /// <summary>Resizes a decoded frame that is not at the animation's size, scaling its hotspot with it, and says so.</summary>
    private static Raster<Rgba8> Fit(EgamiInput input, Raster<Rgba8> pixels, Size target, int index, WarningList warnings, ref Point? hotspot)
    {
        if (pixels.Width == target.Width && pixels.Height == target.Height)
        {
            return pixels;
        }

        try
        {
            warnings.Add("Ani.SizeMissing", $"Frame {index} has no {target.Width}×{target.Height} image; its {pixels.Width}×{pixels.Height} image was resized.");
            if (hotspot is Point h)
            {
                hotspot = new Point(
                    (int)Math.Clamp((long)h.X * target.Width / pixels.Width, 0, target.Width - 1),
                    (int)Math.Clamp((long)h.Y * target.Height / pixels.Height, 0, target.Height - 1));
            }

            return pixels.Derive(ops => ops.Resize(target.Width, target.Height), input.CancellationToken);
        }
        finally
        {
            pixels.Dispose();
        }
    }

    /// <summary>Decodes a raw-bitmap frame.</summary>
    private static Raster<Rgba8> DecodeRaw(EgamiInput input, ReadOnlyMemory<byte> bytes, RawFrame raw, ReaderOptions options)
    {
        input.Limits.CheckFrameSize(raw.Width, raw.Height);
        switch (raw.Kind)
        {
            case RawFrameKind.BmpFile:
                return Bmp(input, bytes, options);
            case RawFrameKind.IconDib:
                return IcoReader.DecodeBmp(input, bytes.Span, raw.Dib!, options);
            case RawFrameKind.Dib:
                return Bmp(input, WithFileHeader(bytes.Span, raw), options);
            default:
                return Rows(input, bytes.Span, raw);
        }
    }

    /// <summary>Returns a plain bitmap as a BMP file.</summary>
    private static byte[] WithFileHeader(ReadOnlySpan<byte> dib, RawFrame raw)
    {
        byte[] file = new byte[14 + dib.Length];
        file[0] = (byte)'B';
        file[1] = (byte)'M';
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(2), (uint)file.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(10), (uint)(14 + raw.PixelOffset));
        dib.CopyTo(file.AsSpan(14));
        return file;
    }

    private static Raster<Rgba8> Bmp(EgamiInput input, ReadOnlyMemory<byte> bytes, ReaderOptions options)
    {
        Raster<Rgba8> raster = IcoReader.WithInput(input, bytes, sub => BmpReader.Instance.Read<Rgba8>(sub, IcoReader.Inner(options)));
        raster.Metadata.FormatDetails = null;
        return raster;
    }

    /// <summary>Decodes bare bottom-up rows at 24 or 32 bits; 32-bit rows whose alpha is 0 everywhere are opaque, as in icons.</summary>
    private static Raster<Rgba8> Rows(EgamiInput input, ReadOnlySpan<byte> bytes, RawFrame raw)
    {
        int stride = (int)((((long)raw.Width * raw.Bits) + 31) / 32 * 4);
        Raster<Rgba8> raster = input.CreateRaster<Rgba8>(raw.Width, raw.Height);
        bool alpha = false;
        for (int fileRow = 0; fileRow < raw.Height; fileRow++)
        {
            ReadOnlySpan<byte> row = bytes.Slice(fileRow * stride, stride);
            Span<Rgba8> target = raster.Row(raw.Height - 1 - fileRow);
            if (raw.Bits == 32)
            {
                PixelConvert.Convert<Bgra8, Rgba8>(MemoryMarshal.Cast<byte, Bgra8>(row[..(raw.Width * 4)]), target);
                foreach (Rgba8 p in target)
                {
                    alpha |= p.A != 0;
                }
            }
            else
            {
                PixelConvert.Convert<Bgr8, Rgba8>(MemoryMarshal.Cast<byte, Bgr8>(row[..(raw.Width * 3)]), target);
            }
        }

        if (raw.Bits == 32 && !alpha)
        {
            for (int y = 0; y < raw.Height; y++)
            {
                foreach (ref Rgba8 p in raster.Row(y))
                {
                    p.A = 255;
                }
            }
        }

        return raster;
    }

    private static TimeSpan Jiffies(int rate) => TimeSpan.FromTicks((long)Math.Round(rate * TicksPerJiffy));

    /// <summary>A stored frame decoded at the animation's size, with what its frames' details say and its decoder's metadata.</summary>
    private sealed record Decoded(Raster<Rgba8> Pixels, IcoDetails Details, RasterMetadata Source);
}

/// <summary>The options LoadAll loads one size of an animated cursor with.</summary>
internal sealed record AniSizeOptions : ReaderOptions
{
    internal AniSizeOptions(ReaderOptions options)
        : base(options)
    {
    }

    /// <summary>Gets the size every frame is loaded at.</summary>
    public required Size Size { get; init; }
}

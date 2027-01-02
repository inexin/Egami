using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Text;

using Egami.Formats.Ico;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Formats.Tga;

/// <summary>
/// Reads TGA, written from the Truevision TGA File Format Specification 2.0: color-mapped, true-color and gray images, raw and
/// run-length encoded, 8 to 32 bits, all four origins, and the 2.0 footer and extension area. Packets may cross row ends but
/// not the end of the image.
/// </summary>
internal sealed partial class TgaReader : IFormatReader, IMetadataReader
{
    internal static readonly TgaReader Instance = new();

    internal const int HeaderLength = 18;
    internal const int FooterLength = 26;
    internal const int ExtensionLength = 495;

    /// <summary>Gets the footer signature, "TRUEVISION-XFILE." and a zero byte.</summary>
    internal static ReadOnlySpan<byte> FooterSignature => "TRUEVISION-XFILE.\0"u8;

    /// <summary>
    /// Returns whether the 18 bytes are a consistent TGA header: a known image type with a color-map type that fits it, a color-map
    /// entry size that is 0 exactly when there is no map, a pixel depth that fits the type, a nonzero size and clear reserved bits.
    /// </summary>
    internal static bool Matches(ReadOnlySpan<byte> header)
    {
        if (header.Length < HeaderLength)
        {
            return false;
        }

        int mapType = header[1];
        int type = header[2];
        int mapLength = BinaryPrimitives.ReadUInt16LittleEndian(header[5..]);
        int entry = header[7];
        int width = BinaryPrimitives.ReadUInt16LittleEndian(header[12..]);
        int height = BinaryPrimitives.ReadUInt16LittleEndian(header[14..]);
        int depth = header[16];
        int descriptor = header[17];
        bool mapped = type is 1 or 9 or 32 or 33;
        bool mapFits = mapped
            ? mapType == 1 && mapLength > 0 && entry is 15 or 16 or 24 or 32
            : mapType == 0 ? entry == 0 : mapType == 1 && entry is 15 or 16 or 24 or 32;
        bool depthFits = type switch
        {
            1 or 9 or 32 or 33 => depth is 8 or 16,
            2 or 10 => depth is 15 or 16 or 24 or 32,
            3 or 11 => depth is 8 or 16,
            _ => false,
        };
        return mapFits && depthFits && width > 0 && height > 0 && (descriptor & 0xC0) == 0;
    }

    public RasterMetadata ReadMetadata(EgamiInput input, ReaderOptions options)
    {
        if (input.Length is null)
        {
            // The footer is at the end, so a stream that cannot seek is read whole.
            (byte[] data, int length, bool pooled) = InputBytes.ReadAll(input);
            try
            {
                return IcoReader.WithInput(input, data.AsMemory(0, length), sub => ReadMetadata(sub, options));
            }
            finally
            {
                if (pooled)
                {
                    ArrayPool<byte>.Shared.Return(data);
                }
            }
        }

        RasterMetadata metadata = new();
        Header header = ReadHeader(input, options, probe: true);
        if (header.ExtensionInPixelsAt is long at)
        {
            ExtensionInPixels(input, header, options.Recovery == RecoveryMode.Strict, at);
        }

        if (header.Rle && header.Extension is not null)
        {
            CheckExtensionAfterPackets(input, header, options.Recovery == RecoveryMode.Strict);
        }

        ApplyMetadata(header, metadata, options);
        return metadata;
    }

    // As a load finds it: what looks like a footer or extension area inside the run-length packets is pixel data.
    private static void CheckExtensionAfterPackets(EgamiInput input, Header header, bool strict)
    {
        try
        {
            for (long pixels = (long)header.Width * header.Height; pixels > 0;)
            {
                int packet = input.ReadByte();
                int count = (packet & 0x7F) + 1;
                input.Skip((packet & 0x80) != 0 ? header.BytesPerPixel : (long)count * header.BytesPerPixel);
                pixels -= count;
            }
        }
        catch (CorruptDataException) when (!strict)
        {
            return;
        }

        long end = input.Position;
        if (input.Length - FooterLength < end)
        {
            header.Extension = null;
        }
        else if (header.Extension is not null && header.ExtensionOffset < end)
        {
            ExtensionInPixels(input, header, strict, header.ExtensionOffset);
            header.Extension = null;
        }
    }

    public RasterInfo ReadInfo(EgamiInput input, ReaderOptions options)
    {
        bool streams = Streams(input, options);
        Header header = ReadHeader(input, options, probe: true);
        PixelLayoutInfo layout = header.Natural;
        return new RasterInfo
        {
            Format = TgaFormat.Info,
            Width = header.Width,
            Height = header.Height,
            Layout = layout,
            BitsPerIndex = HasIndices(header) ? 8 : null,
            FrameCount = 1,
            HasMetadata = header.ImageId.Length > 0 || header.Extension is not null,
            EstimatedBytes = (long)header.Width * header.Height * layout.BytesPerPixel,
            Access = streams ? RasterAccess.Streamed : RasterAccess.Buffered,
            WorkingBytes = streams ? WorkingBytes(header) : 0,
        };
    }

    public Raster<TPixel> Read<TPixel>(EgamiInput input, ReaderOptions options)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        return Decode<TPixel>(input, options, ReadHeader(input, options, probe: false));
    }

    public Raster Read(EgamiInput input, ReaderOptions options)
    {
        Header header = ReadHeader(input, options, probe: false);
        PixelLayoutInfo natural = header.Natural;
        return natural == Gray8.Layout ? Decode<Gray8>(input, options, header)
            : natural == GrayAlpha8.Layout ? Decode<GrayAlpha8>(input, options, header)
            : natural == Bgra8.Layout ? Decode<Bgra8>(input, options, header)
            : Decode<Bgr8>(input, options, header);
    }

    private static Header ReadHeader(EgamiInput input, ReaderOptions options, bool probe)
    {
        Span<byte> bytes = stackalloc byte[HeaderLength];
        input.ReadExactly(bytes);
        if (!Matches(bytes))
        {
            throw input.Corrupt(0, "The TGA header is not consistent.");
        }

        Header header = new()
        {
            Type = bytes[2],
            MapFirst = BinaryPrimitives.ReadUInt16LittleEndian(bytes[3..]),
            MapLength = BinaryPrimitives.ReadUInt16LittleEndian(bytes[5..]),
            MapEntry = bytes[1] == 1 ? bytes[7] : 0,
            Width = BinaryPrimitives.ReadUInt16LittleEndian(bytes[12..]),
            Height = BinaryPrimitives.ReadUInt16LittleEndian(bytes[14..]),
            Depth = bytes[16],
            AttributeBits = bytes[17] & 0x0F,
            RightToLeft = (bytes[17] & 0x10) != 0,
            TopDown = (bytes[17] & 0x20) != 0,
        };
        if (header.Type is 32 or 33)
        {
            throw new UnsupportedFormatException("Huffman and delta compressed TGA files (types 32 and 33) are not supported.");
        }

        header.ImageId = new byte[bytes[0]];
        input.ReadExactly(header.ImageId);
        if (header.MapEntry > 0)
        {
            int entryBytes = (header.MapEntry + 7) / 8;
            byte[] map = new byte[header.MapLength * entryBytes];
            input.ReadExactly(map);
            if (header.Mapped)
            {
                header.Palette = ReadPalette(map, header.MapEntry, header.AttributeBits);
            }
        }

        if (options.ReadMetadata || header.HasAlphaBits)
        {
            ReadFooter(input, header, probe);
        }

        return header;
    }

    private static Bgra8[] ReadPalette(ReadOnlySpan<byte> map, int entry, int attributeBits)
    {
        int entryBytes = (entry + 7) / 8;
        Bgra8[] palette = new Bgra8[map.Length / entryBytes];
        for (int i = 0; i < palette.Length; i++)
        {
            ReadOnlySpan<byte> e = map.Slice(i * entryBytes, entryBytes);
            palette[i] = entry switch
            {
                15 or 16 => Color16(BinaryPrimitives.ReadUInt16LittleEndian(e), entry == 16 && attributeBits == 1),
                24 => new Bgra8(e[0], e[1], e[2], 255),
                _ => new Bgra8(e[0], e[1], e[2], attributeBits > 0 ? e[3] : (byte)255),
            };
        }

        return palette;
    }

    /// <summary>Reads the TGA 2.0 footer and extension area from the end of a seekable stream; others get them after the pixels.</summary>
    private static void ReadFooter(EgamiInput input, Header header, bool probe)
    {
        if (input.Length is not long length || length < HeaderLength + FooterLength)
        {
            header.FooterAfterPixels = !probe;
            return;
        }

        // Raw pixels end at a known place: a footer that starts before that is pixel data, as a stream that cannot seek sees it.
        Span<byte> footer = stackalloc byte[FooterLength];
        long rawEnd = header.Rle ? 0 : input.Position + ((long)header.Width * header.Height * header.BytesPerPixel);
        if ((!header.Rle && length - FooterLength < rawEnd)
            || !input.TryReadAt(length - FooterLength, footer) || !footer[8..].SequenceEqual(FooterSignature))
        {
            return;
        }

        long offset = BinaryPrimitives.ReadUInt32LittleEndian(footer);
        byte[] extension = new byte[ExtensionLength];
        if (offset >= HeaderLength && offset + ExtensionLength <= length - FooterLength && input.TryReadAt(offset, extension))
        {
            // An extension area inside raw pixels is pixel data, which is settled before any pixel is decoded by it.
            if (offset < rawEnd)
            {
                header.ExtensionInPixelsAt = offset;
                return;
            }

            header.Extension = extension;
            header.ExtensionOffset = offset;
        }
    }

    private static Bgra8 Color16(ushort v, bool alpha)
    {
        ReadOnlySpan<byte> scale = Scale5;
        return new Bgra8(scale[v & 31], scale[(v >> 5) & 31], scale[(v >> 10) & 31], alpha && (v & 0x8000) == 0 ? (byte)0 : (byte)255);
    }

    /// <summary>Returns whether a pixel layout keeps alpha at 8 bits or more.</summary>
    private static bool HoldsAlpha(PixelLayoutInfo layout) => layout.HasAlpha && (layout.ChannelBits.IsEmpty || layout.ChannelBits[^1] >= 8);

    private static Raster<TPixel> ConvertFrom<TPixel>(EgamiInput input, Raster<Bgra8> source)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        Raster<TPixel> raster = input.CreateRaster<TPixel>(source.Width, source.Height);
        try
        {
            for (int y = 0; y < source.Height; y++)
            {
                input.CancellationToken.ThrowIfCancellationRequested();
                PixelConvert.Convert<Bgra8, TPixel>(source.Row(y), raster.Row(y));
            }

            raster.Metadata.ReplaceWith(source.Metadata);
            return raster;
        }
        catch
        {
            raster.Dispose();
            throw;
        }
    }

    /// <summary>Gets round(v × 255 / 31) for 5-bit values.</summary>
    private static ReadOnlySpan<byte> Scale5 =>
    [
        0, 8, 16, 25, 33, 41, 49, 58, 66, 74, 82, 90, 99, 107, 115, 123, 132, 140, 148, 156, 165, 173, 181, 189, 197, 206, 214, 222, 230, 239, 247, 255,
    ];

    private static Raster<TPixel> Decode<TPixel>(EgamiInput input, ReaderOptions options, Header header)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        // An alpha type found only after the pixels may say they are premultiplied, and dividing that out needs their alpha: a
        // pixel type that cannot hold 8 bits of it is converted to from a decode that can.
        bool alphaTypeLater = header.FooterAfterPixels || (header.Rle && header.AlphaChangesPixels);
        if (alphaTypeLater && header.HasAlphaBits && header.AttributeBits > 0 && !HoldsAlpha(TPixel.Layout))
        {
            using Raster<Bgra8> full = Decode<Bgra8>(input, options, header);
            return ConvertFrom<TPixel>(input, full);
        }

        Raster<TPixel> raster = input.CreateRaster<TPixel>(header.Width, header.Height);
        try
        {
            bool strict = options.Recovery == RecoveryMode.Strict;
            using Decoder<TPixel> decoder = new(input, header, strict);
            // Run-length pixels may reach into what looked like a footer, which then is none; an alpha type that changes the
            // pixels waits until that is known, as on a stream that cannot seek.
            byte[]? deferred = header.Rle && header.AlphaChangesPixels ? header.Extension : null;
            if (deferred is not null)
            {
                header.Extension = null;
            }

            decoder.Run(raster);
            if (header.FooterAfterPixels)
            {
                ReadTrailingFooter(input, header, strict);
                decoder.FixAlphaAfterwards(raster);
            }
            else if (deferred is not null && !decoder.IsDamaged)
            {
                // Damaged pixels end nowhere certain, and a stream that cannot seek then has no footer either.
                header.Extension = deferred;
                if (decoder.CheckExtension(input.Position))
                {
                    decoder.FixAlphaAfterwards(raster);
                }
            }
            else
            {
                decoder.CheckExtension(input.Position);
            }

            ApplyMetadata(header, raster.Metadata, options);
            return raster;
        }
        catch
        {
            raster.Dispose();
            throw;
        }
    }

    /// <summary>Finds the footer in the bytes after the pixels of a stream that cannot seek, when they fit MaxMetadataBytes.</summary>
    private static void ReadTrailingFooter(EgamiInput input, Header header, bool strict)
    {
        long start = input.Position;
        input.ImageEnd = start;
        long cap = Math.Min(input.Limits.MaxMetadataBytes, 1 << 24);
        byte[] rest = ArrayPool<byte>.Shared.Rent(64 * 1024);
        int length = 0;
        try
        {
            while (true)
            {
                if (length == rest.Length)
                {
                    if (length >= cap)
                    {
                        return;
                    }

                    byte[] larger = ArrayPool<byte>.Shared.Rent(length * 2);
                    rest.AsSpan(0, length).CopyTo(larger);
                    ArrayPool<byte>.Shared.Return(rest);
                    rest = larger;
                }

                int n = input.Read(rest.AsSpan(length));
                if (n == 0)
                {
                    break;
                }

                length += n;
            }

            if (length < FooterLength || !rest.AsSpan(length - FooterLength + 8, 18).SequenceEqual(FooterSignature))
            {
                return;
            }

            long at = BinaryPrimitives.ReadUInt32LittleEndian(rest.AsSpan(length - FooterLength));
            long offset = at - start;
            if (offset >= 0 && offset + ExtensionLength <= length - FooterLength)
            {
                header.Extension = rest.AsSpan((int)offset, ExtensionLength).ToArray();
            }
            else if (at >= HeaderLength && at < start && at + ExtensionLength <= start + length - FooterLength)
            {
                // The bytes it points at have gone by; a seekable file reports the same (Decoder.CheckExtension).
                ExtensionInPixels(input, header, strict, at);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rest);
        }
    }

    /// <summary>Notes a TGA 2.0 extension area that starts inside the pixels: damage, which Strict refuses.</summary>
    private static void ExtensionInPixels(EgamiInput input, Header header, bool strict, long at)
    {
        const string Message = "The TGA 2.0 extension area starts inside the image data.";
        if (strict)
        {
            throw new CorruptDataException(TgaFormat.Info.Name, at, Message);
        }

        header.Warnings.Add("Tga.ExtensionInPixels", Message, at);
    }

    private static void ApplyMetadata(Header header, RasterMetadata metadata, ReaderOptions options)
    {
        TgaDetails details = new()
        {
            ImageType = header.Type,
            BitsPerPixel = header.Depth,
            AttributeBits = header.AttributeBits,
            Origin = (header.TopDown, header.RightToLeft) switch
            {
                (false, false) => TgaOrigin.BottomLeft,
                (false, true) => TgaOrigin.BottomRight,
                (true, false) => TgaOrigin.TopLeft,
                _ => TgaOrigin.TopRight,
            },
            ImageId = header.ImageId,
            AlphaType = header.AlphaType,
            Palette = MapColors(header),
        };
        metadata.FormatDetails = details;
        metadata.WarningList.AddRange(header.Warnings);

        if (header.Extension is not byte[] e || !options.ReadMetadata)
        {
            return;
        }

        string author = Field(e.AsSpan(2, 41));
        if (author.Length > 0)
        {
            metadata.Text.Add(new TextEntry("Author", author));
        }

        string comment = string.Join('\n', Enumerable.Range(0, 4).Select(i => Field(e.AsSpan(43 + (81 * i), 81)))).TrimEnd('\n');
        if (comment.Length > 0)
        {
            metadata.Text.Add(new TextEntry("Comment", comment));
        }

        ReadOnlySpan<byte> date = e.AsSpan(367, 12);
        int month = BinaryPrimitives.ReadUInt16LittleEndian(date), day = BinaryPrimitives.ReadUInt16LittleEndian(date[2..]);
        int year = BinaryPrimitives.ReadUInt16LittleEndian(date[4..]), hour = BinaryPrimitives.ReadUInt16LittleEndian(date[6..]);
        int minute = BinaryPrimitives.ReadUInt16LittleEndian(date[8..]), second = BinaryPrimitives.ReadUInt16LittleEndian(date[10..]);
        if (year is >= 1 and <= 9999 && month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month) && hour < 24 && minute < 60 && second < 60)
        {
            details.Timestamp = new DateTime(year, month, day, hour, minute, second, DateTimeKind.Unspecified);
        }

        details.JobName = NullIfEmpty(Field(e.AsSpan(379, 41)));
        details.Software = NullIfEmpty(Field(e.AsSpan(426, 41)));
        int aspectX = BinaryPrimitives.ReadUInt16LittleEndian(e.AsSpan(474)), aspectY = BinaryPrimitives.ReadUInt16LittleEndian(e.AsSpan(476));
        details.PixelAspectRatio = aspectX > 0 && aspectY > 0 ? (double)aspectX / aspectY : null;
        int gammaNumerator = BinaryPrimitives.ReadUInt16LittleEndian(e.AsSpan(478)), gammaDenominator = BinaryPrimitives.ReadUInt16LittleEndian(e.AsSpan(480));
        if (gammaNumerator > 0 && gammaDenominator > 0)
        {
            metadata.ColorSpace = ColorSpaceHint.Gamma;
            metadata.Gamma = (double)gammaNumerator / gammaDenominator;
        }
    }

    /// <summary>The color map's colors as the pixel values index them, black before its first index, up to 65536 entries.</summary>
    private static Rgb8[] MapColors(Header header)
    {
        if (!header.Mapped || header.Palette.Length == 0)
        {
            return [];
        }

        Rgb8[] colors = new Rgb8[Math.Min(header.MapFirst + header.Palette.Length, 1 << header.Depth)];
        for (int i = header.MapFirst; i < colors.Length; i++)
        {
            Bgra8 c = header.Palette[i - header.MapFirst];
            colors[i] = new Rgb8(c.R, c.G, c.B);
        }

        return colors;
    }

    private static string? NullIfEmpty(string text)
    {
        return text.Length == 0 ? null : text;
    }

    /// <summary>Reads a zero-terminated ASCII field, trimmed of trailing spaces.</summary>
    private static string Field(ReadOnlySpan<byte> bytes)
    {
        int end = bytes.IndexOf((byte)0);
        return Encoding.Latin1.GetString(end < 0 ? bytes : bytes[..end]).TrimEnd(' ');
    }

    /// <summary>What the header, color map and footer say.</summary>
    private sealed class Header
    {
        public int Type { get; init; }

        public int MapFirst { get; init; }

        public int MapLength { get; init; }

        public int MapEntry { get; init; }

        public int Width { get; init; }

        public int Height { get; init; }

        public int Depth { get; init; }

        public int AttributeBits { get; init; }

        public bool RightToLeft { get; init; }

        public bool TopDown { get; init; }

        public byte[] ImageId { get; set; } = [];

        public Bgra8[] Palette { get; set; } = [];

        public byte[]? Extension { get; set; }

        /// <summary>Gets or sets where an extension area that starts inside raw pixels was said to be, which is damage.</summary>
        public long? ExtensionInPixelsAt { get; set; }

        /// <summary>Gets or sets where <see cref="Extension"/> was read from, on a seekable file.</summary>
        public long ExtensionOffset { get; set; }

        /// <summary>Gets or sets whether the footer can only be looked for after the pixels (the stream cannot seek).</summary>
        public bool FooterAfterPixels { get; set; }

        public WarningList Warnings { get; } = new();

        public bool Mapped => Type is 1 or 9;

        public bool Gray => Type is 3 or 11;

        public bool Rle => Type >= 9;

        public int BytesPerPixel => (Depth + 7) / 8;

        /// <summary>Gets whether the pixels or color map have bits the descriptor or the footer may call alpha.</summary>
        public bool HasAlphaBits => Mapped
            ? MapEntry == 32 || (MapEntry == 16 && AttributeBits == 1)
            : Gray ? Depth == 16 : Depth == 32 || (Depth == 16 && AttributeBits == 1);

        /// <summary>Gets whether the 2.0 alpha type changes the decoded pixels: it says alpha bits are not alpha, or premultiplied.</summary>
        public bool AlphaChangesPixels => HasAlphaBits && AttributeBits > 0 && AlphaType is TgaAlphaType.None or TgaAlphaType.UndefinedIgnore or TgaAlphaType.Premultiplied;

        public TgaAlphaType? AlphaType => Extension is { } e && BinaryPrimitives.ReadUInt16LittleEndian(e) >= ExtensionLength && e[494] <= 4 ? (TgaAlphaType)e[494] : null;

        /// <summary>Gets whether the alpha bits are alpha: the descriptor's attribute bits say so, unless the 2.0 alpha type says none.</summary>
        public bool UsesAlpha => HasAlphaBits && AttributeBits > 0 && AlphaType is not (TgaAlphaType.None or TgaAlphaType.UndefinedIgnore);

        public PixelLayoutInfo Natural => Gray
            ? (Depth == 16 ? GrayAlpha8.Layout : Gray8.Layout)
            : HasAlphaBits ? Bgra8.Layout : Bgr8.Layout;
    }

    /// <summary>Decodes raw or run-length encoded pixels row by row.</summary>
    private sealed class Decoder<TPixel>(EgamiInput input, Header header, bool strict) : IDisposable
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        private readonly ByteReader? _bytes = header.Rle ? new ByteReader(input) : null;
        private readonly byte[] _packet = new byte[4];
        private byte[] _stored = ArrayPool<byte>.Shared.Rent(header.Width * header.BytesPerPixel);
        private Bgra8[] _color = ArrayPool<Bgra8>.Shared.Rent(header.Width);
        private GrayAlpha8[] _gray = ArrayPool<GrayAlpha8>.Shared.Rent(header.Width);
        private int _remaining;
        private bool _damaged;
        private bool _repeat;
        private bool _pastPalette;
        private bool _disposed;

        /// <summary>Gets whether damage stopped the decode before the last row.</summary>
        public bool IsDamaged => _damaged;

        /// <summary>Gets the bytes of one stored row.</summary>
        public Span<byte> Stored => _stored.AsSpan(0, header.Width * header.BytesPerPixel);

        public void Run(Raster<TPixel> raster)
        {
            int bpp = header.BytesPerPixel;
            // 15 and 16-bit pixels are the memory of Bgr555 and Bgra5551, whose top bit is cleared or set when it is not alpha.
            bool packed = header.Depth is 15 or 16 && header.AlphaType != TgaAlphaType.Premultiplied
                && (typeof(TPixel) == typeof(Bgr555) || typeof(TPixel) == typeof(Bgra5551));
            bool direct = !header.Gray && !header.Mapped && !header.RightToLeft
                && ((header.Depth == 32 && (typeof(TPixel) == typeof(Bgra8) || typeof(TPixel) == typeof(Rgba8))) || (header.Depth == 24 && typeof(TPixel) == typeof(Bgr8)) || packed);
            int row = 0;
            try
            {
                for (; row < header.Height; row++)
                {
                    input.CancellationToken.ThrowIfCancellationRequested();
                    if (direct)
                    {
                        // The stored layout is the target's: read straight into the row.
                        Span<TPixel> row0 = raster.Row(header.TopDown ? row : header.Height - 1 - row);
                        Span<byte> into = MemoryMarshal.AsBytes(row0);
                        ReadStored(into);
                        if (packed)
                        {
                            TopBits(MemoryMarshal.Cast<byte, ushort>(into), typeof(TPixel) == typeof(Bgra5551) && !header.UsesAlpha, typeof(TPixel) == typeof(Bgr555));
                        }
                        else if (bpp == 4)
                        {
                            Span<Bgra8> pixels = MemoryMarshal.Cast<byte, Bgra8>(into);
                            if (!header.UsesAlpha)
                            {
                                SetOpaque(MemoryMarshal.Cast<byte, uint>(into));
                            }
                            else if (header.AlphaType == TgaAlphaType.Premultiplied)
                            {
                                Unpremultiply(pixels);
                            }

                            if (typeof(TPixel) == typeof(Rgba8))
                            {
                                SwapRedBlue(MemoryMarshal.Cast<byte, uint>(into));
                            }
                        }

                        continue;
                    }

                    Span<byte> stored = Stored;
                    ReadStored(stored);
                    Convert(stored, raster.Row(header.TopDown ? row : header.Height - 1 - row));
                }

                FinishRows();
            }
            catch (CorruptDataException e) when (!strict)
            {
                for (int rest = row; rest < header.Height; rest++)
                {
                    raster.Row(header.TopDown ? rest : header.Height - 1 - rest).Clear();
                }

                Damaged(e, row);
            }
            finally
            {
                // Hand back the bytes read ahead, so a footer after the pixels is found.
                _bytes?.Finish();
            }
        }

        /// <summary>Sets or clears bit 15 of every pixel when it does not hold alpha.</summary>
        private static void TopBits(Span<ushort> values, bool set, bool clear)
        {
            if (set)
            {
                foreach (ref ushort v in values)
                {
                    v |= 0x8000;
                }
            }
            else if (clear)
            {
                foreach (ref ushort v in values)
                {
                    v &= 0x7FFF;
                }
            }
        }

        /// <summary>
        /// Returns whether the bytes of the next stored row have arrived: the row itself, or for run-length data, the rest of a
        /// packet carried over and the packets that cover the row. Always true outside an incremental decode or once the input ended.
        /// </summary>
        public bool RowArrived()
        {
            if (!input.Incremental || input.AtEndOfInput)
            {
                return true;
            }

            int bpp = header.BytesPerPixel;
            if (!header.Rle)
            {
                return input.Available >= (long)header.Width * bpp;
            }

            long offset = _bytes!.Pending;
            int pixels = header.Width;
            if (_remaining > 0)
            {
                int n = Math.Min(_remaining, pixels);
                offset += _repeat ? 0 : (long)n * bpp;
                pixels -= n;
            }

            Span<byte> packet = stackalloc byte[1];
            while (pixels > 0)
            {
                if (!input.TryPeekAt(offset, packet))
                {
                    return false;
                }

                int count = Math.Min((packet[0] & 0x7F) + 1, pixels);
                offset += 1 + ((packet[0] & 0x80) != 0 ? bpp : (long)count * bpp);
                pixels -= count;
            }

            return input.Available >= offset;
        }

        /// <summary>Returns whether the rest of a raw packet that runs past the image has arrived, which <see cref="FinishRows"/> reads.</summary>
        public bool RestArrived()
        {
            return !input.Incremental || input.AtEndOfInput || _remaining == 0 || _repeat
                || input.Available >= _bytes!.Pending + ((long)_remaining * header.BytesPerPixel);
        }

        /// <summary>Hands back the bytes the packet reader read ahead.</summary>
        public void FinishBytes()
        {
            _bytes?.Finish();
        }

        /// <summary>
        /// Checks the footer and extension area of a seekable file against the end of the pixels, <paramref name="pixelEnd"/>, as a
        /// stream that cannot seek finds them after the pixels, so both decodes agree (found by fuzzing). A footer that starts
        /// inside the pixels is pixel data and is dropped; an extension area inside them is damage. Returns whether the
        /// extension area is kept.
        /// </summary>
        public bool CheckExtension(long pixelEnd)
        {
            if (header.ExtensionInPixelsAt is long at)
            {
                ExtensionInPixels(input, header, strict, at);
            }

            if (header.Extension is null)
            {
                return false;
            }

            if (input.Length is long length && length - FooterLength < pixelEnd)
            {
                header.Extension = null;
                return false;
            }

            if (!_damaged && header.ExtensionOffset < pixelEnd)
            {
                ExtensionInPixels(input, header, strict, header.ExtensionOffset);
                header.Extension = null;
                return false;
            }

            return true;
        }

        /// <summary>Notes damage found at stored row <paramref name="row"/>: the rows from there on are left black.</summary>
        public void Damaged(CorruptDataException e, int row)
        {
            _damaged = true;
            header.Warnings.Add("Tga.RowsMissing", $"{e.Message} The {header.Height - row} rows not decoded are left black.", e);
            header.FooterAfterPixels = false;
        }

        /// <summary>Reads the next stored row, from packets that may continue from the row before, or raw.</summary>
        public void ReadStored(Span<byte> stored)
        {
            if (header.Rle)
            {
                ReadPackets(stored, _packet.AsSpan(0, header.BytesPerPixel));
            }
            else
            {
                input.ReadExactly(stored);
            }
        }

        /// <summary>Converts one stored row to <paramref name="target"/>, mirrored when the image is stored right to left.</summary>
        public void Convert(Span<byte> stored, Span<TPixel> target)
        {
            int width = header.Width;
            if (header.Gray)
            {
                Span<GrayAlpha8> pixels = _gray.AsSpan(0, width);
                Gray(stored, pixels);
                if (header.RightToLeft)
                {
                    pixels.Reverse();
                }

                PixelConvert.Convert<GrayAlpha8, TPixel>(pixels, target);
            }
            else if (header.Depth == 32 && !header.Mapped && header.UsesAlpha && header.AlphaType != TgaAlphaType.Premultiplied && !header.RightToLeft)
            {
                // Straight 32-bit BGRA: convert from the stored bytes without a copy.
                PixelConvert.Convert<Bgra8, TPixel>(MemoryMarshal.Cast<byte, Bgra8>(stored), target);
            }
            else
            {
                Span<Bgra8> pixels = _color.AsSpan(0, width);
                Color(stored, pixels);
                if (header.RightToLeft)
                {
                    pixels.Reverse();
                }

                PixelConvert.Convert<Bgra8, TPixel>(pixels, target);
            }
        }

        /// <summary>After the last row: reports a packet running past the image and indices outside the color map.</summary>
        public void FinishRows()
        {
            if (_remaining > 0)
            {
                Problem("Tga.RunPastImage", "A run-length packet goes past the end of the image; the rest of it was ignored.");
                if (!_repeat)
                {
                    for (int i = 0; i < _remaining * header.BytesPerPixel; i++)
                    {
                        _bytes!.Next();
                    }
                }
            }

            if (_pastPalette)
            {
                header.Warnings.Add("Tga.IndexOutOfRange", "Some pixels use indices outside the color map; they are drawn black.");
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _bytes?.Finish();
            _bytes?.Release();
            ArrayPool<byte>.Shared.Return(_stored);
            ArrayPool<Bgra8>.Shared.Return(_color);
            ArrayPool<GrayAlpha8>.Shared.Return(_gray);
            _stored = [];
            _color = [];
            _gray = [];
        }

        /// <summary>
        /// Applies a footer found only after the pixels (a stream that cannot seek): an alpha type of none makes the pixels opaque,
        /// and premultiplied alpha is divided out, through 8-bit BGRA.
        /// </summary>
        public void FixAlphaAfterwards(Raster<TPixel> raster)
        {
            TgaAlphaType? type = header.AlphaType;
            bool opaque = header.HasAlphaBits && header.AttributeBits > 0 && type is TgaAlphaType.None or TgaAlphaType.UndefinedIgnore;
            bool premultiplied = header.UsesAlpha && type == TgaAlphaType.Premultiplied;
            if (!TPixel.Layout.HasAlpha || !(opaque || premultiplied))
            {
                return;
            }

            Bgra8[] buffer = ArrayPool<Bgra8>.Shared.Rent(raster.Width);
            try
            {
                for (int y = 0; y < raster.Height; y++)
                {
                    Span<Bgra8> pixels = buffer.AsSpan(0, raster.Width);
                    PixelConvert.Convert<TPixel, Bgra8>(raster.Row(y), pixels);
                    if (opaque)
                    {
                        foreach (ref Bgra8 p in pixels)
                        {
                            p.A = 255;
                        }
                    }
                    else
                    {
                        Unpremultiply(pixels);
                    }

                    PixelConvert.Convert<Bgra8, TPixel>(pixels, raster.Row(y));
                }
            }
            finally
            {
                ArrayPool<Bgra8>.Shared.Return(buffer);
            }
        }

        /// <summary>Turns packed BGRA into RGBA in place.</summary>
        private static void SwapRedBlue(Span<uint> pixels)
        {
            int x = 0;
            if (Vector256.IsHardwareAccelerated)
            {
                Span<Vector256<uint>> vectors = MemoryMarshal.Cast<uint, Vector256<uint>>(pixels);
                Vector256<uint> keep = Vector256.Create(0xFF00_FF00u);
                Vector256<uint> low = Vector256.Create(0xFFu);
                foreach (ref Vector256<uint> v in vectors)
                {
                    v = (v & keep) | ((v >> 16) & low) | ((v & low) << 16);
                }

                x = vectors.Length * Vector256<uint>.Count;
            }

            for (; x < pixels.Length; x++)
            {
                uint p = pixels[x];
                pixels[x] = (p & 0xFF00_FF00) | ((p >> 16) & 0xFF) | ((p & 0xFF) << 16);
            }
        }

        private static void SetOpaque(Span<uint> pixels)
        {
            int x = 0;
            if (Vector256.IsHardwareAccelerated)
            {
                Span<Vector256<uint>> vectors = MemoryMarshal.Cast<uint, Vector256<uint>>(pixels);
                foreach (ref Vector256<uint> v in vectors)
                {
                    v |= Vector256.Create(0xFF00_0000u);
                }

                x = vectors.Length * Vector256<uint>.Count;
            }

            for (; x < pixels.Length; x++)
            {
                pixels[x] |= 0xFF00_0000;
            }
        }

        public static void Unpremultiply(Span<Bgra8> pixels)
        {
            foreach (ref Bgra8 p in pixels)
            {
                if (p.A == 0)
                {
                    p = default;
                }
                else if (p.A < 255)
                {
                    int a = p.A;
                    p.B = (byte)Math.Min(255, ((p.B * 510) + a) / (2 * a));
                    p.G = (byte)Math.Min(255, ((p.G * 510) + a) / (2 * a));
                    p.R = (byte)Math.Min(255, ((p.R * 510) + a) / (2 * a));
                }
            }
        }

        private void Problem(string id, string problem)
        {
            if (strict)
            {
                throw new CorruptDataException(TgaFormat.Info.Name, input.Position, problem);
            }

            header.Warnings.Add(id, problem, input.Position);
        }

        /// <summary>Fills one row from packets, which may continue from the row before.</summary>
        private void ReadPackets(Span<byte> stored, Span<byte> pixel)
        {
            int bpp = pixel.Length;
            int x = 0;
            int width = stored.Length / bpp;
            while (x < width)
            {
                if (_remaining == 0)
                {
                    byte b = _bytes!.Next();
                    _remaining = (b & 0x7F) + 1;
                    _repeat = (b & 0x80) != 0;
                    if (_repeat)
                    {
                        _bytes.Take(bpp).CopyTo(pixel);
                    }
                }

                int n = Math.Min(_remaining, width - x);
                Span<byte> target = stored.Slice(x * bpp, n * bpp);
                if (!_repeat)
                {
                    _bytes!.Take(n * bpp).CopyTo(target);
                }
                else if (bpp == 4)
                {
                    MemoryMarshal.Cast<byte, uint>(target).Fill(MemoryMarshal.Read<uint>(pixel));
                }
                else if (bpp == 1)
                {
                    target.Fill(pixel[0]);
                }
                else
                {
                    for (int i = 0; i < n; i++)
                    {
                        pixel.CopyTo(target[(i * bpp)..]);
                    }
                }

                x += n;
                _remaining -= n;
            }
        }

        private void Gray(ReadOnlySpan<byte> stored, Span<GrayAlpha8> pixels)
        {
            bool alpha = header.UsesAlpha;
            if (header.Depth == 8)
            {
                for (int x = 0; x < pixels.Length; x++)
                {
                    pixels[x] = new GrayAlpha8(stored[x], 255);
                }

                return;
            }

            for (int x = 0; x < pixels.Length; x++)
            {
                byte a = alpha ? stored[(2 * x) + 1] : (byte)255;
                pixels[x] = new GrayAlpha8(stored[2 * x], a);
            }

            if (alpha && header.AlphaType == TgaAlphaType.Premultiplied)
            {
                foreach (ref GrayAlpha8 p in pixels)
                {
                    p.L = p.A == 0 ? (byte)0 : (byte)Math.Min(255, ((p.L * 510) + p.A) / (2 * p.A));
                }
            }
        }

        private void Color(ReadOnlySpan<byte> stored, Span<Bgra8> pixels)
        {
            bool alpha = header.UsesAlpha;
            switch (header.Mapped ? 0 : header.Depth)
            {
                case 0:
                    Bgra8[] palette = header.Palette;
                    bool wide = header.Depth == 16;
                    for (int x = 0; x < pixels.Length; x++)
                    {
                        int index = (wide ? BinaryPrimitives.ReadUInt16LittleEndian(stored[(2 * x)..]) : stored[x]) - header.MapFirst;
                        if ((uint)index < (uint)palette.Length)
                        {
                            Bgra8 c = palette[index];
                            pixels[x] = alpha ? c : new Bgra8(c.B, c.G, c.R, 255);
                        }
                        else
                        {
                            pixels[x] = new Bgra8(0, 0, 0, 255);
                            _pastPalette = true;
                        }
                    }

                    break;
                case 15 or 16:
                    for (int x = 0; x < pixels.Length; x++)
                    {
                        pixels[x] = Color16(BinaryPrimitives.ReadUInt16LittleEndian(stored[(2 * x)..]), alpha);
                    }

                    break;
                case 24:
                    for (int x = 0; x < pixels.Length; x++)
                    {
                        pixels[x] = new Bgra8(stored[3 * x], stored[(3 * x) + 1], stored[(3 * x) + 2], 255);
                    }

                    break;
                default:
                    MemoryMarshal.Cast<byte, Bgra8>(stored).CopyTo(pixels);
                    if (!alpha)
                    {
                        foreach (ref Bgra8 p in pixels)
                        {
                            p.A = 255;
                        }
                    }

                    break;
            }

            if (alpha && header.AlphaType == TgaAlphaType.Premultiplied)
            {
                Unpremultiply(pixels);
            }
        }
    }
}

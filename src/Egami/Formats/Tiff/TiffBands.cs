using System.Buffers;
using System.Buffers.Binary;

using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Formats.Tiff;

/// <summary>
/// Reads one sample of every pixel of a page as a band of values, and writes gray rasters as the samples of one page: what
/// <see cref="TiffImage"/>'s ReadBand and WriteBands do. Written from the TIFF 6.0 specification (SamplesPerPixel, ExtraSamples,
/// SampleFormat, PlanarConfiguration).
/// </summary>
internal static class TiffBands
{
    /// <summary>Reads band <paramref name="band"/> of the page Load reads: each sample's value as stored, as a float.</summary>
    public static Raster<GrayF32> Read(EgamiInput input, ReaderOptions options, int band)
    {
        using TiffContainer image = TiffContainer.Open(input, options);
        (int index, int sub) = image.PageToLoad(options);
        TiffPage page = image.Page(index, sub);
        if (band >= page.Samples)
        {
            throw new ArgumentOutOfRangeException(nameof(band), band, $"TIFF: the page has {page.Samples} band{(page.Samples == 1 ? string.Empty : "s")}.");
        }

        if (page.Encoded || page.Subsampled || page.Compression is TiffCodes.SgiLog or TiffCodes.SgiLog24)
        {
            throw new NotSupportedException($"TIFF: the page's samples are {(page.Subsampled ? "subsampled YCbCr" : TiffCodes.Name(page.Compression) + " data")}, not stored values; read it with Load.");
        }

        input.Limits.CheckFrameSize(page.Width, page.Height);

        // A planar page's band is a plane of its own, so the other samples are not decoded.
        if (!page.Planar)
        {
            page.CheckSampleBytes(input.Limits, (long)page.Width * page.Height);
        }

        // Nothing is dropped or offset here: those warnings are Load's.
        Drop(page.Warnings, "Tiff.ExtraSamplesDropped");
        Drop(page.Warnings, "Tiff.SignedSamples");
        RasterMetadata metadata = image.Metadata(page, options);
        Raster<GrayF32> raster = input.CreateRaster<GrayF32>(page.Width, page.Height);
        try
        {
            int shortUnits = Decode(input, page, band, raster, options.Recovery == RecoveryMode.Strict);
            if (shortUnits > 0)
            {
                metadata.WarningList.Add("Tiff.UnitsShort", $"{shortUnits} strip{(shortUnits == 1 ? string.Empty : "s")} or tile{(shortUnits == 1 ? string.Empty : "s")} of the page decode to fewer bytes than their rows, or not at all; what they lack is read as zero samples.");
            }

            raster.Metadata.ReplaceWith(metadata);
            return raster;
        }
        catch
        {
            raster.Dispose();
            throw;
        }
    }

    private static void Drop(WarningList warnings, string id)
    {
        for (int i = warnings.Count - 1; i >= 0; i--)
        {
            if (warnings[i].Id == id)
            {
                warnings.RemoveRange(i, 1);
            }
        }
    }

    /// <summary>Decodes every strip or tile of the band's plane and copies the band's samples out; returns the units that came up short.</summary>
    private static int Decode(EgamiInput input, TiffPage page, int band, Raster<GrayF32> raster, bool strict)
    {
        using TiffDecoder decoder = new(page);
        int unitBytes = page.BufferBytes(1);
        int rowBytes = (int)page.UnitRowBytes;
        int plane = page.Planar ? band : 0;
        int sample = page.Planar ? 0 : band;
        int stride = page.UnitSamples;
        long perPlane = (long)page.Across * page.Down;
        int shortUnits = 0;
        using IMemoryOwner<byte> scratch = input.RentScratch(unitBytes);
        Span<byte> buffer = scratch.Memory.Span[..unitBytes];
        for (int down = 0; down < page.Down; down++)
        {
            int rows = Math.Min(page.UnitHeight, page.Height - (down * page.UnitHeight));
            int unitRows = page.Tiled ? page.UnitHeight : rows;
            for (int across = 0; across < page.Across; across++)
            {
                input.CancellationToken.ThrowIfCancellationRequested();
                long unit = (plane * perPlane) + ((long)down * page.Across) + across;
                int written = decoder.Decode(unit, unitRows, buffer);
                if (written < (long)rowBytes * unitRows)
                {
                    if (strict)
                    {
                        throw new CorruptDataException(TiffFormat.Info.Name, (long)Math.Min(unit < page.UnitCount ? page.Offsets[unit] : 0, long.MaxValue),
                            $"Strip or tile {unit} of the page decodes to fewer bytes than its rows.");
                    }

                    shortUnits++;
                }

                int x0 = across * page.UnitWidth;
                int columns = Math.Min(page.UnitWidth, page.Width - x0);
                for (int r = 0; r < rows; r++)
                {
                    Span<GrayF32> target = raster.Row((down * page.UnitHeight) + r).Slice(x0, columns);
                    Extract(page, buffer.Slice(r * rowBytes, rowBytes), sample, stride, target);
                }
            }
        }

        return shortUnits;
    }

    /// <summary>Copies sample <paramref name="sample"/> of each pixel of a raw row (as the decoder leaves it: little-endian) out as floats.</summary>
    private static void Extract(TiffPage page, ReadOnlySpan<byte> row, int sample, int stride, Span<GrayF32> target)
    {
        int bits = page.Bits;
        bool signed = page.Format == 2;
        if (page.Float)
        {
            for (int x = 0; x < target.Length; x++)
            {
                int i = (x * stride) + sample;
                target[x] = new GrayF32(bits switch
                {
                    16 => (float)BitConverter.UInt16BitsToHalf(BinaryPrimitives.ReadUInt16LittleEndian(row[(i * 2)..])),
                    32 => BinaryPrimitives.ReadSingleLittleEndian(row[(i * 4)..]),
                    _ => (float)BinaryPrimitives.ReadDoubleLittleEndian(row[(i * 8)..]),
                });
            }

            return;
        }

        switch (bits)
        {
            case 8:
                for (int x = 0; x < target.Length; x++)
                {
                    byte b = row[(x * stride) + sample];
                    target[x] = new GrayF32(signed ? (sbyte)b : b);
                }

                return;
            case 16:
                for (int x = 0; x < target.Length; x++)
                {
                    ushort v = BinaryPrimitives.ReadUInt16LittleEndian(row[(((x * stride) + sample) * 2)..]);
                    target[x] = new GrayF32(signed ? (short)v : v);
                }

                return;
            case 32:
                for (int x = 0; x < target.Length; x++)
                {
                    uint v = BinaryPrimitives.ReadUInt32LittleEndian(row[(((x * stride) + sample) * 4)..]);
                    target[x] = new GrayF32(signed ? (int)v : v);
                }

                return;
        }

        for (int x = 0; x < target.Length; x++)
        {
            long index = ((long)x * stride) + sample;
            ulong v = bits == 24
                ? (ulong)(row[(int)(index * 3)] | (row[(int)(index * 3) + 1] << 8) | (row[(int)(index * 3) + 2] << 16))
                : Bits(row, index * bits, bits);
            target[x] = new GrayF32(signed ? (long)(v << (64 - bits)) >> (64 - bits) : v);
        }
    }

    /// <summary>Reads <paramref name="count"/> bits from <paramref name="bit"/>, most significant first.</summary>
    private static ulong Bits(ReadOnlySpan<byte> row, long bit, int count)
    {
        ulong value = 0;
        for (int k = 0; k < count; k++, bit++)
        {
            value = (value << 1) | (uint)((row[(int)(bit >> 3)] >> (7 - (int)(bit & 7))) & 1);
        }

        return value;
    }

    /// <summary>Checks WriteBands' arguments before anything is written.</summary>
    public static void Check(IReadOnlyList<Raster<GrayF32>> bands, TiffBandType? type, TiffWriterOptions? options)
    {
        ArgumentNullException.ThrowIfNull(bands);
        if (bands.Count == 0)
        {
            throw new ArgumentException("There must be at least one band.", nameof(bands));
        }

        if (bands.Count > ushort.MaxValue)
        {
            throw new ArgumentException($"TIFF pages hold up to 65,535 samples a pixel; there are {bands.Count} bands.", nameof(bands));
        }

        Raster<GrayF32> first = bands[0] ?? throw new ArgumentNullException(nameof(bands), "A band is null.");
        foreach (Raster<GrayF32> band in bands)
        {
            ArgumentNullException.ThrowIfNull(band, nameof(bands));
            band.ThrowIfDisposed();
            if (band.Width != first.Width || band.Height != first.Height)
            {
                throw new ArgumentException($"Every band must be {first.Width} × {first.Height}, as the first is; one is {band.Width} × {band.Height}.", nameof(bands));
            }
        }

        if (type is TiffBandType t && !Enum.IsDefined(t))
        {
            throw new ArgumentOutOfRangeException(nameof(type), t, "The band type is not one TIFF has.");
        }

        if (options?.Compression is TiffCompression chosen && chosen is not (TiffCompression.None or TiffCompression.Lzw or TiffCompression.Deflate
            or TiffCompression.Zstd or TiffCompression.Lzma or TiffCompression.PackBits))
        {
            throw new ArgumentException($"TIFF: bands are written with a compression that keeps values exactly; {chosen} does not.", nameof(options));
        }

        if (options is { CloudOptimized: true, TileSize: 0 })
        {
            throw new ArgumentException("TIFF: a Cloud Optimized GeoTIFF is tiled; TileSize 0 (strips) cannot be used.", nameof(options));
        }
    }

    /// <summary>Writes the bands as one page of as many samples, stored as <paramref name="type"/> says.</summary>
    public static void Write(Stream stream, IReadOnlyList<Raster<GrayF32>> bands, TiffBandType? type, TiffWriterOptions options, EgamiContext context)
    {
        Raster<GrayF32> first = bands[0];
        TiffDetails? source = first.Metadata.FormatDetails as TiffDetails;
        TiffBandType stored = type ?? TypeOf(source) ?? TiffBandType.Float32;
        (int bits, int format) = stored switch
        {
            TiffBandType.UInt8 => (8, 1),
            TiffBandType.Int8 => (8, 2),
            TiffBandType.UInt16 => (16, 1),
            TiffBandType.Int16 => (16, 2),
            TiffBandType.UInt32 => (32, 1),
            TiffBandType.Int32 => (32, 2),
            _ => (32, 3),
        };
        int compression = options.Compression is TiffCompression chosen ? (int)chosen : source?.Compression switch
        {
            TiffCompression.None => TiffCodes.None,
            TiffCompression.Lzw => TiffCodes.Lzw,
            TiffCompression.Zstd => TiffCodes.Zstd,
            TiffCompression.Lzma => TiffCodes.Lzma,
            TiffCompression.PackBits => TiffCodes.PackBits,
            _ => TiffCodes.Deflate,
        };
        int predictor = 1;
        if (compression is TiffCodes.Lzw or TiffCodes.Deflate or TiffCodes.Zstd or TiffCodes.Lzma)
        {
            TiffPredictor? wanted = options.Predictor ?? (options.Compression is null ? source?.Predictor : null);
            predictor = wanted switch
            {
                TiffPredictor.None => 1,
                TiffPredictor.Horizontal => 2,
                TiffPredictor.FloatingPoint when format == 3 => 3,
                _ => format == 3 ? 3 : 2,
            };
        }

        int tile = options.TileSize ?? (options.CloudOptimized ? TiffCog.DefaultTileSize : source is { TileWidth: int w, TileHeight: int h } && w == h && w % 16 == 0 ? w : 0);
        int width = first.Width;
        int height = first.Height;
        int samples = bands.Count;
        int size = bits / 8;
        TiffPlan plan = new(TiffStore.Bands, 1, samples, bits, format, -1, compression, predictor, tile, AssociatedFromStraight: false);
        plan.CheckTileBuffers(width);
        if (options.CloudOptimized)
        {
            EncodeStart<GrayF32> cogStart = new(width, height, first.Metadata, options, context, first, seekable: false);
            using TiffCogEncoder<GrayF32> cog = new(stream, cogStart, plan);
            byte[] packed = new byte[checked(width * samples * size)];
            for (int y = 0; y < height; y++)
            {
                for (int b = 0; b < samples; b++)
                {
                    Pack(bands[b].Row(y), packed.AsSpan(b * size), samples * size, stored);
                }

                cog.WriteStored(packed);
            }

            cog.Complete();
            return;
        }

        bool big = TiffPlan.Big(options, (long)width * height * samples * size);
        using TiffOutput file = new(stream, TiffPlan.BigEndianFor(first.Metadata, options), big);
        EncodeStart<GrayF32> start = new(width, height, first.Metadata, options, context, first, seekable: false);
        using (TiffPageEncoder<GrayF32> encoder = new(file, start, pageIndex: 0, pageCount: 1, ownsFile: false, plan))
        {
            byte[] row = new byte[checked(width * samples * size)];
            for (int y = 0; y < height; y++)
            {
                for (int b = 0; b < samples; b++)
                {
                    Pack(bands[b].Row(y), row.AsSpan(b * size), samples * size, stored);
                }

                encoder.WriteStored(row);
            }

            encoder.Complete();
        }

        file.Finish();
    }

    /// <summary>Returns the stored type of a TIFF source's samples, when a band type matches it.</summary>
    private static TiffBandType? TypeOf(TiffDetails? source) => source is null ? null : (source.SampleFormat, source.BitsPerSample) switch
    {
        (TiffSampleFormat.UnsignedInteger, 8) => TiffBandType.UInt8,
        (TiffSampleFormat.SignedInteger, 8) => TiffBandType.Int8,
        (TiffSampleFormat.UnsignedInteger, 16) => TiffBandType.UInt16,
        (TiffSampleFormat.SignedInteger, 16) => TiffBandType.Int16,
        (TiffSampleFormat.UnsignedInteger, 32) => TiffBandType.UInt32,
        (TiffSampleFormat.SignedInteger, 32) => TiffBandType.Int32,
        (TiffSampleFormat.Float, 32) => TiffBandType.Float32,
        _ => null,
    };

    /// <summary>Stores a band's values, every <paramref name="step"/> bytes from the start of <paramref name="target"/>, in the host's order.</summary>
    private static void Pack(ReadOnlySpan<GrayF32> values, Span<byte> target, int step, TiffBandType type)
    {
        for (int x = 0; x < values.Length; x++)
        {
            float v = values[x].L;
            Span<byte> at = target[(x * step)..];
            switch (type)
            {
                case TiffBandType.UInt8: at[0] = (byte)Round(v, 0, byte.MaxValue); break;
                case TiffBandType.Int8: at[0] = (byte)(sbyte)Round(v, sbyte.MinValue, sbyte.MaxValue); break;
                case TiffBandType.UInt16: BinaryPrimitives.WriteUInt16LittleEndian(at, (ushort)Round(v, 0, ushort.MaxValue)); break;
                case TiffBandType.Int16: BinaryPrimitives.WriteInt16LittleEndian(at, (short)Round(v, short.MinValue, short.MaxValue)); break;
                case TiffBandType.UInt32: BinaryPrimitives.WriteUInt32LittleEndian(at, (uint)Round(v, 0, uint.MaxValue)); break;
                case TiffBandType.Int32: BinaryPrimitives.WriteInt32LittleEndian(at, (int)Round(v, int.MinValue, int.MaxValue)); break;
                default: BinaryPrimitives.WriteSingleLittleEndian(at, v); break;
            }
        }
    }

    /// <summary>Rounds to the nearest integer, halves away from zero, clamped to the range; NaN is 0.</summary>
    private static long Round(float value, long min, long max) =>
        float.IsNaN(value) ? 0 : (long)Math.Clamp(Math.Round((double)value, MidpointRounding.AwayFromZero), min, max);
}

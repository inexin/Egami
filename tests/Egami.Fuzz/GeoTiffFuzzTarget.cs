using System.Buffers.Binary;
using System.Text;

using Egami.Formats;
using Egami.Formats.Tiff;
using Egami.Metadata;

namespace Egami.Fuzz;

/// <summary>
/// The geotiff fuzz target (GeoTIFF stage A): the input becomes the geo tags of a 2 by 2 gray TIFF, so mutations reach the GeoKey
/// parser directly. The first byte picks the byte order and which tags the page has; two bytes give the GeoKey directory's
/// length in shorts and the shorts follow, then two bytes give the double pool's length and the doubles follow; the rest is the
/// ASCII pool, then (after a 0x01 byte) GDAL_NODATA, then (after another) GDAL_METADATA. The file is probed and loaded leniently
/// and strictly, which may fail only with an <see cref="EgamiException"/>; what loads leniently must save as TIFF and load again
/// to the same reference.
/// </summary>
internal static class GeoTiffFuzzTarget
{
    private static readonly EgamiContext s_context = EgamiContext.Default with
    {
        MaxParallelism = 1,
        Limits = SafetyLimits.Default with { MaxPixels = 1024, MaxTotalBytes = 64L * 1024 * 1024, MaxMetadataBytes = 1024 * 1024 },
    };

    public static void Run(byte[] data)
    {
        if (data.Length < 5)
        {
            return;
        }

        byte[] file = Build(data);
        foreach (RecoveryMode recovery in new[] { RecoveryMode.Lenient, RecoveryMode.Strict })
        {
            TiffReaderOptions options = new() { Recovery = recovery };
            GeoReference? geo;
            try
            {
                RasterInfo info = Raster.Probe(file, s_context, options);
                using Raster raster = Raster.Load(file, s_context, options);
                geo = raster.Metadata.GeoReference;
                if (!Same(info.GeoReference, geo))
                {
                    throw new InvalidOperationException("Probe and Load read different references.");
                }

                if (geo is null)
                {
                    continue;
                }

                MemoryStream saved = new();
                try
                {
                    raster.Save(saved, TiffFormat.Info, new TiffWriterOptions());
                }
                catch (ArgumentException)
                {
                    // Keys whose values run past what GeoTIFF's 16-bit indexes reach cannot be written; the writer says so.
                    continue;
                }

                using Raster back = Raster.Load(saved.ToArray(), s_context, new TiffReaderOptions { Recovery = RecoveryMode.Strict });
                if (!Same(geo, back.Metadata.GeoReference))
                {
                    throw new InvalidOperationException("The reference changed in a save and load.");
                }
            }
            catch (EgamiException)
            {
            }
        }
    }

    private static bool Same(GeoReference? a, GeoReference? b)
    {
        if (a is null || b is null)
        {
            return a is null && b is null;
        }

        return a.Transform == b.Transform && a.Keys.DistinctBy(k => k.Id).OrderBy(k => k.Id).SequenceEqual(b.Keys)
            && BitConverter.DoubleToInt64Bits(a.NoData ?? 0) == BitConverter.DoubleToInt64Bits(b.NoData ?? 0) && a.NoData.HasValue == b.NoData.HasValue
            && a.GdalMetadata.SequenceEqual(b.GdalMetadata) && (a.Transform is not null || a.TiePoints.SequenceEqual(b.TiePoints));
    }

    private static byte[] Build(byte[] data)
    {
        int flags = data[0];
        bool be = (flags & 1) != 0;
        int at = 1;
        int shorts = Math.Min(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at)), (data.Length - 3) / 2);
        at += 2;
        ushort[] directory = new ushort[shorts];
        for (int i = 0; i < shorts; i++, at += 2)
        {
            directory[i] = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at));
        }

        int doubles = at + 2 <= data.Length ? Math.Min(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at)), (data.Length - at - 2) / 8) : 0;
        at = Math.Min(at + 2, data.Length);
        double[] pool = new double[doubles];
        for (int i = 0; i < doubles; i++, at += 8)
        {
            pool[i] = BinaryPrimitives.ReadDoubleLittleEndian(data.AsSpan(at));
        }

        string[] texts = Encoding.Latin1.GetString(data, at, data.Length - at).Split('\u0001', 3);
        List<(int Tag, int Type, byte[] Value)> tags = [];
        if ((flags & 2) != 0)
        {
            tags.Add((33550, 12, Doubles([1, 1, 0], be)));
            tags.Add((33922, 12, Doubles([0, 0, 0, 10, 20, 0], be)));
        }

        if ((flags & 4) != 0)
        {
            tags.Add((34264, 12, Doubles([2, 0.5, 0, 1, -0.5, -2, 0, 3, 0, 0, 0, 0, 0, 0, 0, 1], be)));
        }

        if (directory.Length > 0)
        {
            tags.Add((34735, 3, Shorts(directory, be)));
        }

        if (pool.Length > 0)
        {
            tags.Add((34736, 12, Doubles(pool, be)));
        }

        if (texts[0].Length > 0)
        {
            tags.Add((34737, 2, [.. Encoding.Latin1.GetBytes(texts[0]), 0]));
        }

        if (texts.Length > 2)
        {
            tags.Add((42112, 2, [.. Encoding.Latin1.GetBytes(texts[2]), 0]));
        }

        if (texts.Length > 1)
        {
            tags.Add((42113, 2, [.. Encoding.Latin1.GetBytes(texts[1]), 0]));
        }

        return Tiff(tags, be);
    }

    // A classic TIFF of one 2 by 2 gray page with the tags given, in ascending order, their values after the IFD.
    private static byte[] Tiff(List<(int Tag, int Type, byte[] Value)> extra, bool be)
    {
        List<(int Tag, int Type, int Count, byte[] Value)> entries =
        [
            (256, 3, 1, Shorts([2], be)), (257, 3, 1, Shorts([2], be)), (258, 3, 1, Shorts([8], be)), (259, 3, 1, Shorts([1], be)),
            (262, 3, 1, Shorts([1], be)), (273, 4, 1, Long(8, be)), (277, 3, 1, Shorts([1], be)), (278, 3, 1, Shorts([2], be)),
            (279, 4, 1, Long(4, be)),
        ];
        foreach ((int tag, int type, byte[] value) in extra)
        {
            entries.Add((tag, type, value.Length / (type == 12 ? 8 : type == 3 ? 2 : 1), value));
        }

        MemoryStream file = new();
        file.Write(be ? "MM\0*"u8 : "II*\0"u8);
        file.Write(Long(12, be));
        file.Write([1, 2, 3, 4]);
        long values = 12 + 2 + (entries.Count * 12) + 4;
        MemoryStream tail = new();
        file.Write(Shorts([(ushort)entries.Count], be));
        foreach ((int tag, int type, int count, byte[] value) in entries)
        {
            file.Write(Shorts([(ushort)tag, (ushort)type], be));
            file.Write(Long((uint)count, be));
            if (value.Length <= 4)
            {
                byte[] inline = new byte[4];
                value.CopyTo(inline, 0);
                file.Write(inline);
            }
            else
            {
                file.Write(Long((uint)(values + tail.Length), be));
                tail.Write(value);
                if (tail.Length % 2 != 0)
                {
                    tail.WriteByte(0);
                }
            }
        }

        file.Write(Long(0, be));
        file.Write(tail.ToArray());
        return file.ToArray();
    }

    private static byte[] Shorts(ushort[] values, bool be)
    {
        byte[] bytes = new byte[values.Length * 2];
        for (int i = 0; i < values.Length; i++)
        {
            if (be)
            {
                BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(i * 2), values[i]);
            }
            else
            {
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2), values[i]);
            }
        }

        return bytes;
    }

    private static byte[] Long(uint value, bool be)
    {
        byte[] bytes = new byte[4];
        if (be)
        {
            BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        }

        return bytes;
    }

    private static byte[] Doubles(double[] values, bool be)
    {
        byte[] bytes = new byte[values.Length * 8];
        for (int i = 0; i < values.Length; i++)
        {
            if (be)
            {
                BinaryPrimitives.WriteDoubleBigEndian(bytes.AsSpan(i * 8), values[i]);
            }
            else
            {
                BinaryPrimitives.WriteDoubleLittleEndian(bytes.AsSpan(i * 8), values[i]);
            }
        }

        return bytes;
    }
}

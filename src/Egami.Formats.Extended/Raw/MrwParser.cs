using System.Buffers.Binary;

namespace Egami.Formats.Extended.Raw;

/// <summary>
/// Reads Minolta's MRW files: a block container (<c>\0MRM</c>, a length, then blocks named <c>\0PRD</c>, <c>\0TTW</c>, <c>\0WBG</c>
/// and <c>\0RIF</c>) in front of a 12-bit Bayer mosaic. The block layouts follow craft-raw's <c>crates/raw/src/mrw.rs</c> (commit
/// f3256fd, MIT OR Apache-2.0), which took them from the public prose notes on the format and measured them on CC0 samples.
/// <c>PRD</c> holds the sizes, the storage method and the Bayer layout; <c>WBG</c> the as-shot gains; <c>TTW</c> is a TIFF with
/// IFD0 (the camera's name, the orientation), the Exif IFD and the maker note.
/// </summary>
internal static class MrwParser
{
    private const int MaxBlocks = 64;

    private const byte Packed12 = 0x59, Words16 = 0x52;

    /// <summary>Gets whether a header starts an MRW file.</summary>
    public static bool IsMrw(ReadOnlySpan<byte> header) => header.StartsWith("\0MRM"u8);

    /// <summary>Reads an MRW; returns its frame and a view of the whole file, which the data's offsets count from.</summary>
    public static (RawFrame Frame, RawTiff Tiff) Parse(RawSource source)
    {
        if (!source.Ensure(8) || !IsMrw(source.Data.AsSpan(0, source.Length)))
        {
            throw new InvalidDataException("The file is no MRW.");
        }

        long dataOffset = 8L + BinaryPrimitives.ReadUInt32BigEndian(source.Data.AsSpan(4));
        if (dataOffset > int.MaxValue - 16 || !source.Ensure(dataOffset))
        {
            throw new InvalidDataException("The MRW's header lies past the file.");
        }

        // The blocks: a four-byte name (NUL first), a big-endian length and the bytes, up to the sensor data.
        Dictionary<string, (int At, int Length)> blocks = [];
        int at = 8;
        ReadOnlySpan<byte> bytes = source.Data.AsSpan(0, source.Length);
        for (int i = 0; i < MaxBlocks && at + 8 <= dataOffset; i++)
        {
            long length = BinaryPrimitives.ReadUInt32BigEndian(bytes[(at + 4)..]);
            if (at + 8 + length > dataOffset)
            {
                break;
            }

            if (bytes[at] == 0)
            {
                blocks.TryAdd(System.Text.Encoding.Latin1.GetString(bytes.Slice(at + 1, 3)), (at + 8, (int)length));
            }

            at += 8 + (int)length;
        }

        if (!blocks.TryGetValue("PRD", out (int At, int Length) prd) || prd.Length < 24)
        {
            throw new InvalidDataException("The MRW has no PRD block.");
        }

        ReadOnlySpan<byte> p = bytes.Slice(prd.At, prd.Length);
        int sensorHeight = BinaryPrimitives.ReadUInt16BigEndian(p[8..]), sensorWidth = BinaryPrimitives.ReadUInt16BigEndian(p[10..]);
        int imageHeight = BinaryPrimitives.ReadUInt16BigEndian(p[12..]), imageWidth = BinaryPrimitives.ReadUInt16BigEndian(p[14..]);
        bool packed = p[16] == 12 && p[18] == Packed12;
        if (!packed && !(p[16] == 16 && p[18] == Words16))
        {
            throw new NotSupportedException($"Egami does not read this MRW's storage ({p[16]} bits, method 0x{p[18]:X2}).");
        }

        string pattern = BinaryPrimitives.ReadUInt16BigEndian(p[22..]) switch
        {
            1 => "RGGB",
            4 => "GBRG",
            var other => throw new NotSupportedException($"Egami does not read this MRW's Bayer layout ({other})."),
        };
        if (sensorWidth <= 0 || sensorHeight <= 0 || (packed && sensorWidth % 2 != 0))
        {
            throw new InvalidDataException("The MRW's sensor size is wrong.");
        }

        long samples = (long)sensorWidth * sensorHeight;
        RawTiff tiff = new(source, true);
        RawIfd empty = new(tiff, 0, [], 0);
        // 12 bits packed two samples in three bytes, most significant first (TIFF's own packing), or a big-endian word each.
        RawSensor raw = MakerParser.Sensor(empty, packed ? RawCodec.Tiff : RawCodec.MrwWords, sensorWidth, sensorHeight, 12, null, dataOffset, packed ? samples / 2 * 3 : samples * 2);
        RawFrame frame = new() { Sensor = raw };
        frame.Cfa = MakerParser.Bayer(pattern);
        frame.White = [4095];
        frame.Active = new Rect(0, 0, sensorWidth, sensorHeight);
        // Every edge of the sensor holds picture: the whole frame is the active area, and the image size is the default crop.
        frame.Crop = (0, 0, Math.Min(imageWidth, sensorWidth), Math.Min(imageHeight, sensorHeight));

        // WBG: four scale bytes, then four coefficients in the Bayer cell's order; red and blue over green are the gains.
        if (blocks.TryGetValue("WBG", out (int At, int Length) wbg) && wbg.Length >= 12)
        {
            double[] sum = new double[3], count = new double[3];
            for (int i = 0; i < 4; i++)
            {
                int c = frame.Cfa.Colors[i];
                sum[c] += BinaryPrimitives.ReadUInt16BigEndian(bytes[(wbg.At + 4 + (2 * i))..]);
                count[c]++;
            }

            if (count.All(c => c > 0) && sum.All(s => s > 0))
            {
                double r = sum[0] / count[0], g = sum[1] / count[1], b = sum[2] / count[2];
                frame.AsShotNeutral = [g / r, 1, g / b];
            }
        }

        // TTW: a TIFF whose offsets count from the block.
        RawIfd? ifd0 = null;
        List<RawIfd> all = [];
        if (blocks.TryGetValue("TTW", out (int At, int Length) ttw) && ttw.Length >= 8
            && RawTiff.TryHeader(bytes.Slice(ttw.At, 8), out bool bigEndian, out ushort magic, out uint first) && magic == 42)
        {
            RawTiff exifTiff = new(source, bigEndian, ttw.At);
            foreach (RawIfd ifd in exifTiff.Chain(first, 4))
            {
                MakerParser.Collect(ifd, all, 0);
            }

            ifd0 = all.FirstOrDefault();
        }

        if (ifd0 is not null)
        {
            MakerParser.Common(frame, ifd0, ifd0.Sub(RawTags.ExifIfd), all, null);
        }
        else
        {
            MakerParser.CameraTable(frame);
        }

        return (frame, tiff);
    }
}

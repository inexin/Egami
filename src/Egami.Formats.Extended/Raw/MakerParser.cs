using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Egami.Formats.Extended.Raw;

/// <summary>The RAW formats Egami reads, told apart by their headers.</summary>
internal enum RawKind
{
    Dng,
    Cr2,
    Nef,
    Pef,
    Arw,
    Orf,
    Rw2,
    Raf,
    Cr3,
    Srw,

    /// <summary>Epson's R-D1 family (ERF).</summary>
    Erf,

    /// <summary>Mamiya's ZD (MEF).</summary>
    Mef,

    /// <summary>Hasselblad's 3FR and FFF, which are TIFF with DNG's tags in a SubIFD.</summary>
    Hasselblad,
    Crw,
    Mrw,
}

/// <summary>The codecs of maker sensor data, decoded by <see cref="MakerDecoders"/>; <see cref="Tiff"/> is TIFF's own compressions.</summary>
internal enum RawCodec
{
    Tiff,
    PentaxHuffman,
    Nikon,
    SonyArw2,
    SonyArw1,
    SonyLossless,
    SonyArw6,
    Olympus,
    OlympusPacked,
    PanasonicV4,
    PanasonicV5,
    PanasonicV6,
    PanasonicV7,
    PanasonicV8,
    Canon,
    Packed12Lsb,
    Packed14,
    Unpacked16,
    FujiCompressed,
    CanonSraw,
    NikonPacked,
    NikonSmall,
    CanonCrx,
    SamsungUncompressed,
    SamsungV0,
    SamsungV1,
    SamsungV2,

    /// <summary>Epson's 12-bit blocks: 16 bytes hold ten samples, most significant bit first, then a pad byte.</summary>
    EpsonBlocks,
    CanonCrw,
    MrwWords,
}

/// <summary>
/// Reads the maker RAW formats that are TIFF underneath (CR2, NEF, NRW, PEF, ARW, SR2, ORF, RW2) and RAF's container into a
/// <see cref="RawFrame"/>: the raw IFD and its codec, from the clean-room format specifications Egami's maker decoders are
/// written from; the maker notes' tags (as ExifTool's public tag-name pages name them, read as facts) for white balance, black
/// levels and crops; and, for what a file does not say, the camera table Adobe DNG Converter's output was measured into.
/// </summary>
internal static class MakerParser
{
    /// <summary>Returns the kind of RAW file a header holds, or <see langword="null"/>: by magic number, then by IFD0's Make.</summary>
    public static RawKind? Detect(ReadOnlySpan<byte> header)
    {
        if (header.Length >= 16 && header.StartsWith("FUJIFILMCCD-RAW"u8))
        {
            return RawKind.Raf;
        }

        if (Cr3Parser.IsCr3(header))
        {
            return RawKind.Cr3;
        }

        if (CrwParser.IsCrw(header))
        {
            return RawKind.Crw;
        }

        if (MrwParser.IsMrw(header))
        {
            return RawKind.Mrw;
        }

        if (!RawTiff.TryHeader(header, out bool bigEndian, out ushort magic, out uint first))
        {
            return null;
        }

        if (magic == 0x4F52 || magic == 0x5352)
        {
            return RawKind.Orf;
        }

        if (magic == 0x55)
        {
            return RawKind.Rw2;
        }

        if (magic != 42)
        {
            return null;
        }

        if (header.Length >= 10 && header[8] == 'C' && header[9] == 'R')
        {
            return RawKind.Cr2;
        }

        if (first + 2L > header.Length && header.IndexOf("Hasselblad"u8) >= 0)
        {
            // Some big-endian FFF files put IFD0 after their thumbnail, far past the bytes a match reads; the maker's name, which
            // the thumbnail's own tags spell out near the start, is what tells them.
            return RawKind.Hasselblad;
        }

        string? make = Ascii(header, bigEndian, first, RawTags.Make);
        if (make is null)
        {
            // IFD0 may be within reach and the Make it points to past it: the maker's name near the start tells then too.
            return header.IndexOf("Hasselblad"u8) >= 0 && ValueIsPast(header, bigEndian, first, RawTags.Make) && !IsPlainPicture(header, bigEndian, first)
                ? RawKind.Hasselblad
                : null;
        }

        string upper = make.ToUpperInvariant();
        RawKind? kind = upper.StartsWith("NIKON", StringComparison.Ordinal) ? RawKind.Nef
            : upper.StartsWith("PENTAX", StringComparison.Ordinal) || upper.StartsWith("RICOH IMAGING", StringComparison.Ordinal) || upper.StartsWith("SAMSUNG TECHWIN", StringComparison.Ordinal) ? RawKind.Pef
            : upper.StartsWith("SONY", StringComparison.Ordinal) ? RawKind.Arw
            : upper.StartsWith("SAMSUNG", StringComparison.Ordinal) ? RawKind.Srw
            : upper.Contains("EPSON", StringComparison.Ordinal) ? RawKind.Erf
            : upper.StartsWith("MAMIYA", StringComparison.Ordinal) ? RawKind.Mef
            : upper.StartsWith("HASSELBLAD", StringComparison.Ordinal) ? RawKind.Hasselblad
            : null;

        // Hasselblad also sold Sony's cameras under its own name; their files are Sony's ARW.
        if (kind == RawKind.Hasselblad && Ascii(header, bigEndian, first, RawTags.Model) is string model && IsSonyBuilt(model)
            && !IsPlainPicture(header, bigEndian, first))
        {
            return RawKind.Arw;
        }

        // These makers' names also sit in the Make of ordinary TIFFs, such as scans and edited pictures, which stay with the TIFF
        // reader.
        return kind is not null && IsPlainPicture(header, bigEndian, first) ? null : kind;
    }

    /// <summary>
    /// Whether the IFD at <paramref name="first"/> is a full-size picture with no raw image behind it: it has a width, is neither a
    /// reduced copy nor a mosaic or linear raw, has no color filter pattern and no maker's raw compression, and names no SubIFDs
    /// and no original raw header (an FFF's tag 0xC51B). The raw files of these makers keep a thumbnail in IFD0 and the sensor
    /// data under it, or say in IFD0 that it is the sensor data. An IFD that <paramref name="header"/> cuts off is not judged.
    /// </summary>
    private static bool IsPlainPicture(ReadOnlySpan<byte> header, bool bigEndian, uint first)
    {
        if (first + 2L > header.Length)
        {
            return false;
        }

        int count = U16(header, (int)first, bigEndian);
        if (first + 2L + (count * 12L) > header.Length)
        {
            return false;
        }

        bool hasWidth = false;
        for (int i = 0; i < count; i++)
        {
            int at = (int)first + 2 + (i * 12);
            int tag = U16(header, at, bigEndian);
            if (tag is RawTags.SubIfds or RawTags.HasselbladRawHeader or RawTags.CfaPattern)
            {
                return false;
            }

            // The other tags read here hold one SHORT or LONG, kept in the entry itself.
            long value = U16(header, at + 2, bigEndian) == 3 ? U16(header, at + 8, bigEndian) : U32(header, at + 8, bigEndian);
            if ((tag == RawTags.NewSubFileType && (value & 1) != 0)
                || (tag == RawTags.Compression && value is 32766 or 32767 or (>= 32769 and <= 32772) or 34713 or 65535)
                || (tag == RawTags.Photometric && value is DngParser.PhotometricCfa or DngParser.PhotometricLinearRaw))
            {
                return false;
            }

            hasWidth |= tag == RawTags.ImageWidth;
        }

        return hasWidth;
    }

    private static bool IsSonyBuilt(string model)
    {
        model = model.StartsWith("Hasselblad ", StringComparison.OrdinalIgnoreCase) ? model[11..].TrimStart() : model;
        return Array.Exists(["Lunar", "Stellar", "HV", "Lusso"], name => model.StartsWith(name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Whether the IFD at <paramref name="first"/> has a tag whose value lies past <paramref name="header"/>.</summary>
    private static bool ValueIsPast(ReadOnlySpan<byte> header, bool bigEndian, uint first, int tag)
    {
        if (first + 2L > header.Length)
        {
            return false;
        }

        int count = U16(header, (int)first, bigEndian);
        for (int i = 0; i < count; i++)
        {
            long at = first + 2L + (i * 12L);
            if (at + 12 > header.Length)
            {
                return false;
            }

            if (U16(header, (int)at, bigEndian) == tag)
            {
                long n = U32(header, (int)at + 4, bigEndian);
                return n > 4 && U32(header, (int)at + 8, bigEndian) + n > header.Length;
            }
        }

        return false;
    }

    /// <summary>Reads an ASCII tag of the IFD at <paramref name="first"/> when it lies within <paramref name="header"/>.</summary>
    private static string? Ascii(ReadOnlySpan<byte> header, bool bigEndian, uint first, int tag)
    {
        if (first + 2L > header.Length)
        {
            return null;
        }

        int count = U16(header, (int)first, bigEndian);
        for (int i = 0; i < count; i++)
        {
            long at = first + 2L + (i * 12L);
            if (at + 12 > header.Length)
            {
                return null;
            }

            if (U16(header, (int)at, bigEndian) != tag)
            {
                continue;
            }

            long n = U32(header, (int)at + 4, bigEndian);
            long offset = n <= 4 ? at + 8 : U32(header, (int)at + 8, bigEndian);
            if (n <= 0 || offset + n > header.Length)
            {
                return null;
            }

            ReadOnlySpan<byte> bytes = header.Slice((int)offset, (int)n);
            int end = bytes.IndexOf((byte)0);
            return Encoding.Latin1.GetString(end < 0 ? bytes : bytes[..end]).Trim();
        }

        return null;
    }

    private static int U16(ReadOnlySpan<byte> b, int at, bool bigEndian) => bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(b[at..]) : BinaryPrimitives.ReadUInt16LittleEndian(b[at..]);

    private static uint U32(ReadOnlySpan<byte> b, int at, bool bigEndian) => bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(b[at..]) : BinaryPrimitives.ReadUInt32LittleEndian(b[at..]);

    /// <summary>Reads a TIFF-structured maker file. Throws <see cref="InvalidDataException"/> when it has no raw image Egami reads.</summary>
    public static RawFrame Parse(RawTiff tiff, uint firstIfd, RawKind kind)
    {
        List<RawIfd> chain = tiff.Chain(firstIfd, 16);
        if (chain.Count == 0)
        {
            throw new InvalidDataException("The RAW file has no IFD.");
        }

        RawIfd ifd0 = chain[0];
        List<RawIfd> all = [];
        foreach (RawIfd ifd in chain)
        {
            Collect(ifd, all, 0);
        }

        RawIfd? exif = ifd0.Sub(RawTags.ExifIfd);
        MakerNote? note = MakerNote.Read(tiff, exif, kind);
        if (kind == RawKind.Hasselblad)
        {
            return Hasselblad(tiff, firstIfd, ifd0);
        }

        RawFrame frame = kind switch
        {
            RawKind.Cr2 => Cr2(tiff, chain, all, note),
            RawKind.Nef => Nef(tiff, all, note),
            RawKind.Pef => Pef(all, note, exif),
            RawKind.Arw => Arw(tiff, ifd0, all),
            RawKind.Orf => Orf(tiff, ifd0, note),
            RawKind.Rw2 => Rw2(tiff, ifd0),
            RawKind.Srw => Srw(ifd0, all, note),
            RawKind.Erf => Erf(tiff, all, note),
            RawKind.Mef => Mef(all),
            _ => throw new InvalidDataException("The RAW file is not a format Egami reads."),
        };
        Common(frame, ifd0, exif, all, note);
        if (kind == RawKind.Mef)
        {
            // The raw IFD's own orientation counts: IFD0 holds the thumbnail's.
            frame.Orientation = (int)frame.Sensor.Ifd.Int(RawTags.Orientation, frame.Orientation);
        }

        if (kind == RawKind.Rw2 && RecordedByPanasonic(ifd0) is Rect borders)
        {
            RawInCameraLens.Panasonic(frame, ifd0, borders);
        }
        else if (kind == RawKind.Arw && all.FirstOrDefault(i => i.Has(0x7037)) is RawIfd sony)
        {
            RawInCameraLens.Sony(frame, sony);
        }
        else if (kind == RawKind.Nef && all.FirstOrDefault(i => i.Has(0xC7D5)) is RawIfd nikon)
        {
            RawInCameraLens.Nikon(frame, nikon, note?.Ifd);
        }

        return frame;
    }

    internal static void Collect(RawIfd ifd, List<RawIfd> all, int depth)
    {
        if (all.Count >= 64 || all.Any(i => i.Offset == ifd.Offset))
        {
            return;
        }

        all.Add(ifd);
        if (depth < 3 && ifd.Ints(RawTags.SubIfds, 64) is long[] subs)
        {
            foreach (long at in subs)
            {
                if (ifd.File.ReadIfd(at) is RawIfd sub)
                {
                    Collect(sub, all, depth + 1);
                }
            }
        }
    }

    /// <summary>Fills in what every maker format shares: camera, exposure, previews, and the camera table's colour and levels.</summary>
    internal static void Common(RawFrame frame, RawIfd ifd0, RawIfd? exif, List<RawIfd> all, MakerNote? note, (string Make, string Model)? otherwise = null)
    {
        frame.MetadataIfd = ifd0;
        frame.Make = ifd0.Ascii(RawTags.Make) ?? "";
        frame.Model = ifd0.Ascii(RawTags.Model) ?? "";
        if (frame.Model.Length == 0 && otherwise is (string make, { Length: > 0 } model))
        {
            (frame.Make, frame.Model) = (make, model);
        }
        frame.Orientation = (int)ifd0.Int(RawTags.Orientation, 1);
        double? Exif(int tag) => exif?.Has(tag) == true ? exif.Double(tag) : ifd0.Has(tag) ? ifd0.Double(tag) : null;
        frame.Iso = Exif(RawTags.IsoSpeed);
        frame.ExposureTime = Exif(RawTags.ExposureTime);
        frame.FNumber = Exif(RawTags.FNumber);
        frame.FocalLength = Exif(RawTags.FocalLength);
        frame.FocalLength35 = Exif(0xA405) is double f35 and > 0 ? f35 : null;
        frame.FocusDistance = Exif(0x9206) is double d and > 0 ? d : null;
        frame.LensModel = exif?.Ascii(RawTags.LensModel);
        frame.MakerNote = note?.Bytes;
        foreach (RawIfd ifd in all)
        {
            if (ifd != frame.Sensor.Ifd && DngParserPreview(ifd) is RawPreviewSource preview)
            {
                frame.Previews.Add(preview);
            }
        }

        CameraTable(frame);
    }

    /// <summary>Applies the camera table's colour, and its area and levels where the format gave none, to a frame.</summary>
    internal static void CameraTable(RawFrame frame)
    {
        RawCameraEntry? camera = RawCameraTable.Find(frame.Make, frame.Model);
        if (camera is not null)
        {
            frame.Profile = camera.ProfileFor(frame.Sensor.Width, frame.Sensor.Height);
            frame.BaselineExposure = frame.Profile.BaselineExposure;
            if (camera.ExposureBias is double measured && frame.ExposureBias is double bias)
            {
                // Adobe's baseline exposure follows the bias one for one: move it by this file's difference from the sample's.
                frame.BaselineExposure += measured - bias;
            }

            if (frame.Sensor.Codec == RawCodec.CanonSraw && camera.ReducedExposure is double reduced)
            {
                // sRAW and mRAW data take the baseline exposure Adobe gives them with the table's white level for them.
                frame.BaselineExposure = reduced;
            }
            // The table's area applies when the raw is a measured size, or larger by padding Adobe's DNG leaves out (a NEF's
            // extra columns at the right). A size with no line of its own takes the full-size line's margins.
            (RawCameraEntry row, bool fits) = camera.ForSize(frame.Sensor.Width, frame.Sensor.Height);
            if (fits && row.ActiveArea is Rect active && !frame.HasOwnCrop)
            {
                frame.Active = active;
                frame.Crop = row.DefaultCrop is Rect c ? (c.X, c.Y, c.Width, c.Height) : (0, 0, active.Width, active.Height);
            }
            else if (!fits && !frame.HasOwnCrop && frame.Sensor.Samples == 1 && camera.MarginsFor(frame.Sensor.Width, frame.Sensor.Height) is { } margins)
            {
                frame.Active = margins.Active;
                frame.Crop = (margins.Crop.X, margins.Crop.Y, margins.Crop.Width, margins.Crop.Height);
            }
            else if (frame.HasOwnCrop && row.ActiveArea is Rect adobeArea && row.DefaultCrop is Rect adobeCrop
                && (frame.Crop.Width, frame.Crop.Height) == (adobeCrop.Width, adobeCrop.Height))
            {
                // The file's own crop (a CR2's SensorInfo, a RAF's crop tags, a RW2's borders) is the one Adobe measured: the
                // active area is Adobe's around it, moved by where the two crops lie (Adobe's DNG leaves out some bodies' first
                // columns), so demosaic and lens corrections see the pixels past the crop's edge. The crop stays put.
                int left = frame.Active.X + (int)frame.Crop.X, top = frame.Active.Y + (int)frame.Crop.Y;
                Rect wider = new(left - adobeCrop.X, top - adobeCrop.Y, adobeArea.Width, adobeArea.Height);
                if (wider.X >= 0 && wider.Y >= 0 && wider.Right <= frame.Sensor.Width && wider.Bottom <= frame.Sensor.Height)
                {
                    frame.Active = wider;
                    frame.Crop = (left - wider.X, top - wider.Y, frame.Crop.Width, frame.Crop.Height);
                }
            }

            if (frame.OwnBlackOnly && row.White > 0)
            {
                bool otherDepth = row.Bits > 0 && frame.Sensor.Bits is > 0 and <= 16 && frame.Sensor.Bits != row.Bits;
                frame.White = [row.White * (otherDepth ? Math.Pow(2, frame.Sensor.Bits - row.Bits) : 1)];
            }

            // The table's levels are one sample's a pixel; data with more keeps the levels its own tags give for each.
            if (!frame.HasOwnLevels && row.White > 0 && frame.Sensor.Samples == 1)
            {
                frame.BlackRows = row.BlackRepeat.Rows;
                frame.BlackColumns = row.BlackRepeat.Columns;
                frame.Black = row.Black.Length == row.BlackRepeat.Rows * row.BlackRepeat.Columns ? row.Black : [row.Black.Average()];
                if (frame.Black.Length != frame.BlackRows * frame.BlackColumns)
                {
                    frame.BlackRows = frame.BlackColumns = 1;
                }

                frame.White = [row.White];
                if (row.Bits > 0 && frame.Sensor.Bits is > 0 and <= 16 && frame.Sensor.Bits != row.Bits)
                {
                    // The line was measured on a file of another bit depth; Adobe's levels follow the depth by powers of two.
                    double scale = Math.Pow(2, frame.Sensor.Bits - row.Bits);
                    frame.Black = [.. frame.Black.Select(v => v * scale)];
                    frame.White = [row.White * scale];
                }

                if (frame.Sensor.CodecData is PanasonicTags { Ifd: RawIfd p } && p.Int(0x002D, 0) is 3 or 4 && frame.Cfa is { Rows: 2, Columns: 2 } cfa
                    && p.Has(0x001C) && p.Has(0x001D) && p.Has(0x001E))
                {
                    // For encodings 3 and 4 Adobe DNG Converter's black is the file's black level tags (red, green, blue) plus 15:
                    // it stores that for the GH4, GH5 and D-LUX 4 and subtracts it from the DMC-L10's values instead, so the
                    // table measured the L10's as 0.
                    double[] tags = [p.Double(0x001C) + 15, p.Double(0x001D) + 15, p.Double(0x001E) + 15];
                    frame.BlackRows = frame.BlackColumns = 2;
                    frame.Black = [.. Enumerable.Range(0, 4).Select(i => tags[cfa.ColorAt(i & 1, i >> 1)])];
                }
            }
        }
        else
        {
            frame.Repairs.Add(("CameraUnknown", $"The camera {frame.Make} {frame.Model} is not in Egami's camera table; colours use a generic matrix."));
        }

        if (frame.Active.Width == 0)
        {
            frame.Active = new Rect(0, 0, frame.Sensor.Width, frame.Sensor.Height);
            frame.Crop = (0, 0, frame.Sensor.Width, frame.Sensor.Height);
        }
    }

    private static RawPreviewSource? DngParserPreview(RawIfd ifd)
    {
        long at = ifd.Int(RawTags.JpegInterchangeFormat);
        long length = ifd.Int(RawTags.JpegInterchangeFormatLength);
        int width = (int)ifd.Int(RawTags.ImageWidth), height = (int)ifd.Int(RawTags.ImageLength);
        if (DngParser.Placed(at, length))
        {
            return new RawPreviewSource(width, height, true, ifd.File.Origin + at, length, ifd);
        }

        if (ifd.Int(RawTags.Compression, 1) == 6 && ifd.Ints(RawTags.StripOffsets, 1) is { Length: 1 } o && ifd.Ints(RawTags.StripByteCounts, 1) is { Length: 1 } n
            && ifd.Int(RawTags.Photometric, 6) is 2 or 6 && ifd.Int(RawTags.BitsPerSample, 8) == 8 && DngParser.Placed(o[0], n[0]))
        {
            return new RawPreviewSource(width, height, true, ifd.File.Origin + o[0], n[0], ifd);
        }

        return null;
    }

    /// <summary>A sensor description for a strip-stored maker raw IFD, with the codec that decodes it.</summary>
    internal static RawSensor Sensor(RawIfd ifd, RawCodec codec, int width, int height, int bits, object? data = null, long offset = -1, long count = -1)
    {
        long[] offsets = DngParser.InFile(offset >= 0 ? [offset] : ifd.Ints(RawTags.StripOffsets) ?? ifd.Ints(RawTags.TileOffsets) ?? []);
        long[] counts = DngParser.InFile(count >= 0 ? [count] : ifd.Ints(RawTags.StripByteCounts) ?? ifd.Ints(RawTags.TileByteCounts) ?? []);
        bool tiled = offset < 0 && ifd.Has(RawTags.TileOffsets);
        return new RawSensor
        {
            Ifd = ifd,
            Width = width,
            Height = height,
            Bits = bits,
            Compression = (int)ifd.Int(RawTags.Compression, 1),
            Photometric = DngParser.PhotometricCfa,
            Tiled = tiled,
            UnitWidth = tiled ? (int)ifd.Int(RawTags.TileWidth) : width,
            UnitHeight = tiled ? (int)ifd.Int(RawTags.TileLength) : (int)Math.Clamp(ifd.Int(RawTags.RowsPerStrip, height), 1, Math.Max(height, 1)),
            Offsets = offsets,
            Counts = counts,
            BigEndian = ifd.File.BigEndian,
            Codec = codec,
            CodecData = data,
        };
    }

    internal static RawCfa Bayer(string pattern)
    {
        byte[] colors = [.. pattern.Select(c => (byte)(c == 'R' ? 0 : c == 'G' ? 1 : 2))];
        return new RawCfa(2, 2, colors);
    }

    /// <summary>Reads a TIFF/EP CFA pattern (0x828D repeat size, 0x828E colours) from an IFD, or <see langword="null"/>.</summary>
    private static RawCfa? TiffEpCfa(RawIfd ifd)
    {
        if (ifd.Ints(RawTags.CfaRepeatPatternDim, 2) is { Length: 2 } dims && dims[0] is > 0 and <= 8 && dims[1] is > 0 and <= 8)
        {
            ReadOnlySpan<byte> pattern = ifd.Bytes(RawTags.CfaPattern);
            if (pattern.Length >= dims[0] * dims[1] && pattern[..(int)(dims[0] * dims[1])].IndexOfAnyExceptInRange((byte)0, (byte)2) < 0)
            {
                return new RawCfa((int)dims[0], (int)dims[1], pattern[..(int)(dims[0] * dims[1])].ToArray());
            }
        }

        return null;
    }

    /// <summary>
    /// Reads EXIF's CFAPattern (tag 0xA302: two 16-bit repeat sizes, then the colours row by row) when it is a 2 × 2 pattern,
    /// as Pentax gives the pattern of its raw data (the K-5's is BGGR); or <see langword="null"/>.
    /// </summary>
    internal static RawCfa? ExifCfa(RawIfd? exif)
    {
        ReadOnlySpan<byte> b = exif is null ? [] : exif.Bytes(0xA302);
        bool twoByTwo = b.Length >= 8 && ((b[0] == 0 && b[1] == 2 && b[2] == 0 && b[3] == 2) || (b[0] == 2 && b[1] == 0 && b[2] == 2 && b[3] == 0));
        return twoByTwo && b[4..8].IndexOfAnyExceptInRange((byte)0, (byte)2) < 0 ? new RawCfa(2, 2, b[4..8].ToArray()) : null;
    }

    /// <summary>Returns the largest strip-stored image among IFDs that pass <paramref name="accept"/>.</summary>
    private static RawIfd? Largest(List<RawIfd> all, Func<RawIfd, bool> accept)
    {
        return all.Where(i => i.Has(RawTags.StripOffsets) || i.Has(RawTags.TileOffsets)).Where(accept)
            .OrderByDescending(i => i.Int(RawTags.ImageWidth) * i.Int(RawTags.ImageLength)).FirstOrDefault();
    }

    private static RawFrame Nef(RawTiff tiff, List<RawIfd> all, MakerNote? note)
    {
        RawIfd raw = Largest(all, i => i.Has(RawTags.CfaPattern) || i.Int(RawTags.Compression) == 34713)
            ?? throw new InvalidDataException("The NEF has no raw IFD.");
        int width = (int)raw.Int(RawTags.ImageWidth), height = (int)raw.Int(RawTags.ImageLength), bits = (int)raw.Int(RawTags.BitsPerSample, 12);
        long count = raw.Ints(RawTags.StripByteCounts)?.Sum() ?? 0;
        int compression = (int)raw.Int(RawTags.Compression, 1);
        RawCodec codec = RawCodec.Tiff;
        object? data = null;
        bool small = false;
        if (compression == 34713)
        {
            bool uncompressedSize = count == (long)width * height * bits / 8 || (count > (long)width * height * bits / 8 && (count - ((long)width * height * bits / 8)) < 16L * height);
            byte[] table = note is null ? [] : note.Ifd.Bytes(0x0096).ToArray();
            byte[] meta = table.Length > 0 || note is null ? table : note.Ifd.Bytes(0x008C).ToArray();
            int strips = raw.Ints(RawTags.StripByteCounts)?.Length ?? 0;
            if (table.Length == 0 && strips == 1 && count == (long)width * height * 3 && width % 2 == 0)
            {
                // Small raw (sNEF): 4:2:2 YCbCr as 12-bit samples, three bytes per pixel, in place of the mosaic.
                codec = RawCodec.NikonSmall;
                small = true;
                bits = 12;
            }
            else if (PackedLayout(width, height, bits, count, (int)(note?.Ifd.Int(0x0093, 0) ?? 0)) is NikonPacking packing)
            {
                codec = RawCodec.NikonPacked;
                data = packing;
                bits = packing.Bits;
            }
            else if (!uncompressedSize && meta.Length > 0)
            {
                codec = RawCodec.Nikon;
                data = new NikonMeta(meta, note!.Ifd.File.BigEndian);
            }
            else
            {
                codec = count >= (long)width * height * 2 ? RawCodec.Unpacked16 : RawCodec.Tiff;
            }
        }
        else if (compression == 1 && count >= (long)width * height * 2)
        {
            codec = RawCodec.Unpacked16;
        }

        if (small)
        {
            return NikonSmall(raw, note, width, height);
        }

        RawFrame frame = new() { Sensor = Sensor(raw, codec, width, height, bits, data) };
        frame.Cfa = TiffEpCfa(raw) ?? Bayer("RGGB");
        if (note is not null && note.Ifd.Doubles(0x000C, 4) is { Length: >= 2 } wb && wb[0] > 0 && wb[1] > 0)
        {
            frame.AsShotNeutral = [1 / wb[0], 1, 1 / wb[1]];
        }

        frame.White = [Math.Pow(2, bits) - 1];
        _ = tiff;
        return frame;
    }

    /// <summary>
    /// Finds the packed layout of data labelled compression 34713 that is not compressed: samples of 12 or 14 bits stored
    /// LSB-first, row after row, each row <c>ceil(width × bits / 8)</c> bytes or that rounded up to 16 (the Z series pads); or
    /// the D100's rows, where each 16 bytes hold ten 12-bit samples stored MSB-first and one byte of padding. A linearization
    /// table in the maker note does not say which: it can be there either way.
    /// The data must fit one layout exactly (its bytes divide into the rows as a stride), so a compressed strip is never taken
    /// for one. When both depths fit, maker-note tag 0x0093 (6: 12 bits, 10: 14 bits) decides, then the IFD's depth.
    /// </summary>
    /// <param name="width">The raw width.</param>
    /// <param name="height">The raw height.</param>
    /// <param name="bits">The IFD's BitsPerSample.</param>
    /// <param name="count">The strip's byte count.</param>
    /// <param name="mode">Maker-note tag 0x0093, or 0.</param>
    internal static NikonPacking? PackedLayout(int width, int height, int bits, long count, int mode)
    {
        if (width <= 0 || height <= 0 || count <= 0 || count % height != 0)
        {
            return null;
        }

        long stride = count / height;
        List<int> fitting = [];
        foreach (int depth in new[] { 12, 14 })
        {
            long tight = ((long)width * depth + 7) / 8;
            if (stride == tight || stride == (tight + 15) / 16 * 16)
            {
                fitting.Add(depth);
            }
        }

        if (fitting.Count == 0)
        {
            return stride == (width + 9L) / 10 * 16 ? new NikonPacking((int)stride, 12, Tens: true) : null;
        }

        int chosen = fitting.Count == 1 ? fitting[0] : mode == 6 && fitting.Contains(12) ? 12 : mode == 10 && fitting.Contains(14) ? 14 : fitting.Contains(bits) ? bits : fitting[0];
        return new NikonPacking((int)stride, chosen);
    }

    /// <summary>
    /// A Nikon small raw (sNEF): three samples per pixel, as LinearRaw. The data is the camera's own white-balanced colour, so the
    /// as-shot neutral is 1 and the camera's white balance multipliers are the analog balance in front of the sensor's matrices,
    /// and the samples are tone-mapped, linearized by the one table (<see cref="NikonSmallCurve"/>), as Adobe DNG Converter's DNG
    /// of these files says.
    /// </summary>
    private static RawFrame NikonSmall(RawIfd raw, MakerNote? note, int width, int height)
    {
        RawSensor strip = Sensor(raw, RawCodec.NikonSmall, width, height, 12);
        RawFrame frame = new()
        {
            Sensor = new RawSensor
            {
                Ifd = raw,
                Width = width,
                Height = height,
                Samples = 3,
                Bits = 16,
                Photometric = DngParser.PhotometricLinearRaw,
                UnitWidth = width,
                UnitHeight = height,
                Offsets = strip.Offsets,
                Counts = strip.Counts,
                BigEndian = strip.BigEndian,
                Codec = RawCodec.NikonSmall,
            },
        };
        frame.Linearization = NikonSmallCurve.Table;
        frame.Black = [0, 0, 0];
        frame.White = [65535, 65535, 65535];
        frame.AsShotNeutral = [1, 1, 1];
        if (note is not null && note.Ifd.Doubles(0x000C, 4) is { Length: >= 2 } wb && wb[0] > 0 && wb[1] > 0)
        {
            frame.AnalogBalance = [wb[0], 1, wb[1]];
        }

        frame.HasOwnLevels = true;
        frame.HasOwnCrop = true;
        frame.Active = new Rect(0, 0, width, height);
        frame.Crop = (0, 0, width, height);
        return frame;
    }

    private static RawFrame Pef(List<RawIfd> all, MakerNote? note, RawIfd? exif)
    {
        RawIfd raw = Largest(all, i => i.Int(RawTags.BitsPerSample, 8) >= 12) ?? throw new InvalidDataException("The PEF has no raw IFD.");
        int width = (int)raw.Int(RawTags.ImageWidth), height = (int)raw.Int(RawTags.ImageLength), bits = (int)raw.Int(RawTags.BitsPerSample, 12);
        int compression = (int)raw.Int(RawTags.Compression, 1);
        object? table = compression == 65535 ? PentaxTable(note) : null;
        RawFrame frame = new() { Sensor = Sensor(raw, compression == 65535 ? RawCodec.PentaxHuffman : RawCodec.Tiff, width, height, bits, table) };
        frame.Cfa = TiffEpCfa(raw) ?? ExifCfa(exif) ?? Bayer("RGGB");
        frame.White = [(1 << Math.Clamp(bits, 1, 16)) - 1];
        if (note is not null)
        {
            // Tag 0x0200 does not hold the sensor's black on every body (a K-5 says 65 for about 512): black comes from the camera table.
            if (note.Ifd.Doubles(0x0201, 4) is { Length: 4 } wb && wb.All(v => v > 0))
            {
                frame.AsShotNeutral = [wb[1] / wb[0], 1, wb[1] / wb[3]];
            }
        }

        return frame;
    }

    /// <summary>Returns the Pentax Huffman table bytes of maker-note tag 0x0220, or <see langword="null"/> for the legacy fixed table.</summary>
    private static PentaxTable? PentaxTable(MakerNote? note)
    {
        if (note is null)
        {
            return null;
        }

        byte[] bytes = note.Ifd.Bytes(0x0220).ToArray();
        return bytes.Length >= 16 ? new PentaxTable(bytes, note.Ifd.File.BigEndian) : null;
    }

    private static RawFrame Arw(RawTiff tiff, RawIfd ifd0, List<RawIfd> all)
    {
        RawIfd raw = Largest(all, i => i.Int(RawTags.Compression) is 32766 or 32767 or 7 or 1 && i.Int(RawTags.BitsPerSample, 8) >= 8 && i.Int(RawTags.Photometric, DngParser.PhotometricCfa) == DngParser.PhotometricCfa && (i.Int(RawTags.Compression) == 32766 || i.Int(RawTags.ImageWidth) > 640))
            ?? ((ifd0.Ascii(RawTags.Model) ?? "").Equals("DSLR-A100", StringComparison.OrdinalIgnoreCase)
                ? throw new NotSupportedException("Egami does not read the Sony A100's raw layout yet.")
                : throw new InvalidDataException("The ARW has no raw IFD."));
        int width = (int)raw.Int(RawTags.ImageWidth), height = (int)raw.Int(RawTags.ImageLength), bits = (int)raw.Int(RawTags.BitsPerSample, 12);
        int compression = (int)raw.Int(RawTags.Compression, 1);
        long count = raw.Ints(RawTags.StripByteCounts)?.Sum() ?? 0;
        RawCodec codec;
        object? data = null;
        int white = 16383;
        if (compression == 32766)
        {
            // ARW6 decodes to twice the 14-bit scale; its own bit depth says which mode it is.
            codec = RawCodec.SonyArw6;
            data = new SonyArw6Tags(bits);
            bits = 16;
        }
        else if (compression == 7)
        {
            codec = RawCodec.SonyLossless;
        }
        else if (compression == 32767 && count == (long)width * height)
        {
            codec = RawCodec.SonyArw2;
            data = SonyCurve(raw);
            bits = 14;
        }
        else if (compression == 32767 && count == (long)width * height * 2)
        {
            codec = RawCodec.Unpacked16;
            bits = 14;
        }
        else if (compression == 32767 && bits == 12 && count == (long)width * height * 3 / 2)
        {
            codec = RawCodec.Packed12Lsb;
            white = 4095;
        }
        else if (compression == 32767)
        {
            codec = RawCodec.SonyArw1;
            white = 4095;
        }
        else
        {
            codec = RawCodec.Unpacked16;
            bits = 14;
        }

        RawFrame frame = new() { Sensor = Sensor(raw, codec, width, height, bits, data) };
        frame.Cfa = TiffEpCfa(raw) ?? Bayer("RGGB");
        frame.White = [white];
        if (raw.Ints(0x7038, 2) is { Length: 2 } size && size[0] > 0 && size[1] > 0 && size[0] <= width && size[1] <= height)
        {
            frame.Active = new Rect(0, 0, (int)size[0], (int)size[1]);
            frame.Crop = (0, 0, size[0], size[1]);
            frame.HasOwnCrop = true;
        }

        SonyPrivate.Read(tiff, ifd0, frame, codec == RawCodec.Packed12Lsb);
        if (codec == RawCodec.SonyArw6)
        {
            Arw6Levels(raw, frame, width, height);
        }

        return frame;
    }

    /// <summary>
    /// An ARW6's levels and crop: its samples are on twice the 14-bit scale, so the black (512) and the raw IFD's white level
    /// (16383) double; the crop is in tags 0x74c7 and 0x74c8.
    /// </summary>
    private static void Arw6Levels(RawIfd raw, RawFrame frame, int width, int height)
    {
        frame.Black = frame.HasOwnLevels ? [.. frame.Black.Select(v => 2 * v)] : [1024];
        frame.HasOwnLevels = true;
        frame.White = [raw.Doubles(RawTags.WhiteLevel, 1) is { Length: 1 } white && white[0] > 0 ? 2 * white[0] : 32766];
        if (raw.Ints(0x74c7, 2) is { Length: 2 } origin && raw.Ints(0x74c8, 2) is { Length: 2 } size
            && origin[0] >= 0 && origin[1] >= 0 && size[0] > 0 && size[1] > 0 && origin[0] <= width - size[0] && origin[1] <= height - size[1])
        {
            frame.Active = new Rect(0, 0, width, height);
            frame.Crop = (origin[0], origin[1], size[0], size[1]);
            frame.HasOwnCrop = true;
        }
    }

    /// <summary>Builds the ARW2 tone curve from tag 0x7010: slopes 1, 2, 4, 8 and 16 between its points (Sony spec, section 3).</summary>
    private static ushort[] SonyCurve(RawIfd raw)
    {
        int[] points = [0, 0, 0, 0, 0, 4095];
        if (raw.Ints(0x7010, 4) is { Length: 4 } tag)
        {
            for (int i = 0; i < 4; i++)
            {
                points[i + 1] = (int)((tag[i] >> 2) & 0xFFF);
            }
        }

        ushort[] curve = new ushort[0x4001];
        for (int i = 0; i < curve.Length; i++)
        {
            curve[i] = (ushort)i;
        }

        for (int k = 0; k < 5; k++)
        {
            for (int j = points[k] + 1; j <= points[k + 1] && j < curve.Length; j++)
            {
                curve[j] = (ushort)Math.Min(65535, curve[j - 1] + (1 << k));
            }
        }

        return curve;
    }

    private static RawFrame Orf(RawTiff tiff, RawIfd ifd0, MakerNote? note)
    {
        int width = (int)ifd0.Int(RawTags.ImageWidth), height = (int)ifd0.Int(RawTags.ImageLength);
        long[] offsets = ifd0.Ints(RawTags.StripOffsets) ?? throw new InvalidDataException("The ORF has no raw data.");
        long[] counts = ifd0.Ints(RawTags.StripByteCounts) ?? [];
        long size = counts.Length == offsets.Length && offsets.Length > 0 ? offsets[^1] + counts[^1] - offsets[0] : 0;
        RawIfd? processing = note?.Sub(0x2040);
        int bits = (int)(processing?.Int(0x0611, 12) ?? 12);
        RawCodec codec;
        object? data = null;
        long w = width, h = height;
        if (size == h * ((w * 3 / 2) + ((w + 2) / 10)))
        {
            codec = RawCodec.OlympusPacked;
            data = OlympusPacking.WithControl;
        }
        else if (size == w * h * 3 / 2)
        {
            codec = RawCodec.OlympusPacked;
            data = OlympusPacking.Msb32;
        }
        else if (size == w * h * 2)
        {
            codec = RawCodec.OlympusPacked;
            data = OlympusPacking.LeftAligned;
        }
        else if (size > w * h * 3 / 2)
        {
            codec = RawCodec.OlympusPacked;
            data = OlympusPacking.Interlaced;
        }
        else
        {
            codec = RawCodec.Olympus;
            ushort[] t = [0, 5, 0, 2, 5, 4, 3, 2, 3, 4, 7, 15, 12, (ushort)(bits > 12 ? 6 : 5)];
            for (int i = 0; i < 14; i++)
            {
                if (processing?.TryGet(0x0640 + i, out RawEntry e) == true)
                {
                    t[i] = (ushort)processing.Int(0x0640 + i);
                }
            }

            data = new OlympusParams(t, bits);
        }

        RawFrame frame = new() { Sensor = Sensor(ifd0, codec, width, height, bits, data, offsets[0], size) };
        frame.Cfa = Bayer("RGGB");
        frame.White = [Math.Pow(2, bits) - 1];
        if (processing is not null)
        {
            if (processing.Doubles(0x0100, 4) is { Length: >= 2 } wb && wb[0] > 0 && wb[1] > 0)
            {
                frame.AsShotNeutral = [256 / wb[0], 1, 256 / wb[1]];
            }

            if (processing.Doubles(0x0600, 4) is { Length: 4 } black)
            {
                frame.BlackRows = frame.BlackColumns = 2;
                frame.Black = black;
                frame.HasOwnLevels = frame.OwnBlackOnly = true;
            }

            if (processing.Ints(0x0612, 1) is { Length: 1 } left && processing.Ints(0x0613, 1) is { Length: 1 } top
                && processing.Ints(0x0614, 1) is { Length: 1 } cw && processing.Ints(0x0615, 1) is { Length: 1 } ch
                && left[0] >= 0 && top[0] >= 0 && cw[0] > 0 && ch[0] > 0 && left[0] + cw[0] <= width && top[0] + ch[0] <= height)
            {
                frame.Active = new Rect((int)left[0], (int)top[0], (int)cw[0], (int)ch[0]);
                frame.Crop = (0, 0, cw[0], ch[0]);
                frame.HasOwnCrop = true;
            }
        }

        // The older notes also hold the black levels and the red and blue balance in the note itself.
        if (note is not null && note.Bytes.AsSpan().StartsWith("OLYMP\0"u8))
        {
            if (frame.AsShotNeutral is null && note.Ifd.Doubles(0x1017, 2) is { Length: >= 1 } red && note.Ifd.Doubles(0x1018, 2) is { Length: >= 1 } blue
                && red[0] > 0 && blue[0] > 0)
            {
                frame.AsShotNeutral = [256 / red[0], 1, 256 / blue[0]];
            }

            if (!frame.HasOwnLevels && note.Ifd.Doubles(0x1012, 4) is { Length: 4 } levels)
            {
                frame.BlackRows = frame.BlackColumns = 2;
                frame.Black = levels;
                frame.HasOwnLevels = frame.OwnBlackOnly = true;
            }
        }

        _ = tiff;
        return frame;
    }

    /// <summary>
    /// A Samsung SRW (SRW spec, sections 1, 3 and 7 to 8): the raw IFD's compression picks the layout or codec, and the maker
    /// note's levels and white balance are stored plus the key in tag 0xA020.
    /// </summary>
    private static RawFrame Srw(RawIfd ifd0, List<RawIfd> all, MakerNote? note)
    {
        RawIfd raw = Largest(all, i => i.Int(RawTags.Compression) is >= 32769 and <= 32773) ?? throw new InvalidDataException("The SRW has no raw IFD.");
        int width = (int)raw.Int(RawTags.ImageWidth), height = (int)raw.Int(RawTags.ImageLength), bits = (int)raw.Int(RawTags.BitsPerSample, 12);
        int compression = (int)raw.Int(RawTags.Compression);
        if (raw.Ints(RawTags.StripOffsets) is not { Length: 1 } || raw.Ints(RawTags.StripByteCounts) is not { Length: 1 } counts)
        {
            throw new NotSupportedException("Egami reads SRW raw data in one strip.");
        }

        if (width <= 0 || height <= 0 || bits is not (12 or 14))
        {
            throw new InvalidDataException("The SRW raw IFD has no valid size or depth.");
        }

        string model = ifd0.Ascii(RawTags.Model) ?? "";
        long perRow = counts[0] / height;
        RawCodec codec;
        object? data = null;
        if (compression == 32772)
        {
            codec = RawCodec.SamsungV1;
        }
        else if (compression == 32773)
        {
            codec = RawCodec.SamsungV2;
        }
        else if (compression == 32770 && raw.Has(0xA010))
        {
            codec = RawCodec.SamsungV0;
            data = new SamsungRows(raw.Int(0xA010));
        }
        else
        {
            codec = RawCodec.SamsungUncompressed;
            // Rows of 1.5 bytes a sample are 12-bit packed: least significant bits first on the five bodies of raw width 5632
            // (measured against Adobe DNG Converter), most significant first on the others.
            data = perRow >= 2L * width ? SamsungLayout.Words16
                : compression == 32769 ? SamsungLayout.Packed12Unknown
                : width == 5632 ? SamsungLayout.Packed12Lsb : SamsungLayout.Packed12Msb;
        }

        RawFrame frame = new() { Sensor = Sensor(raw, codec, width, height, bits, data) };
        frame.Cfa = SrwCfa(model) ?? TiffEpCfa(raw) ?? Bayer("RGGB");
        if (note is not null && note.Ifd.Ints(0xA020, 11) is { Length: >= 4 } key)
        {
            if (note.Ifd.Ints(0xA021, 4) is { Length: 4 } wb && wb[0] > key[0] && wb[1] > key[1] && wb[3] > key[3])
            {
                // The as-shot levels without the black subtracted, as Adobe DNG Converter's AsShotNeutral reads them (open point 6),
                // scaled like Adobe's so the largest is 1.
                double r = wb[0] - key[0], g = wb[1] - key[1], b = wb[3] - key[3], top = Math.Max(1, Math.Max(g / r, g / b));
                frame.AsShotNeutral = [g / r / top, 1 / top, g / b / top];
            }

            if (note.Ifd.Ints(0xA028, 4) is { Length: 4 } black && black.Zip(key).All(p => p.First >= p.Second))
            {
                // R, G, G, B: each cell of the 2 × 2 pattern takes its colour's level, the first green on the first row.
                double[] levels = [.. black.Zip(key, (v, k) => (double)(v - k))];
                RawCfa cfa = frame.Cfa;
                frame.Black = [.. Enumerable.Range(0, 4).Select(i => cfa.Colors[i] switch { 0 => levels[0], 2 => levels[3], _ => i < 2 ? levels[1] : levels[2] })];
                frame.BlackRows = frame.BlackColumns = 2;
                int white = RawCameraTable.Find(ifd0.Ascii(RawTags.Make) ?? "", model)?.White ?? 0, max = (1 << bits) - 1;
                if (codec == RawCodec.SamsungV2 && white > 0 && (white > max || white <= max / 2))
                {
                    // The NX1 and NX500 write 12 or 14 bits; the table measured one. Adobe's levels for the two (NX500 samples).
                    white = bits == 14 ? 16100 : 4000;
                }

                frame.White = [white > 0 ? white : max];
                frame.HasOwnLevels = true;
            }
        }

        if (!frame.HasOwnLevels)
        {
            frame.White = [(1 << bits) - 1];
        }

        return frame;
    }

    /// <summary>
    /// Epson's ERF (R-D1, R-D1s, R-D1x): a big-endian TIFF whose raw IFD (compression 32769) holds 12-bit samples in 16-byte
    /// blocks. The maker note (tags as ExifTool's Epson page names them) gives the four black levels (0x0401, in the order of the
    /// 2 × 2 pattern) and the picture's size (0x020B, 0x020C: 3008 × 2000); the picture starts at column 20, row 12, as the
    /// embedded preview (maker-note tag 0x0280, a JPEG whose first byte is stored as 0xEE) registers against it. The files give
    /// no white balance: <see cref="RawFrame.EstimateWhite"/> asks for one measured from the preview.
    /// </summary>
    private static RawFrame Erf(RawTiff tiff, List<RawIfd> all, MakerNote? note)
    {
        RawIfd raw = all.FirstOrDefault(i => i.Int(RawTags.Compression) == 32769 && i.Int(RawTags.Photometric) == DngParser.PhotometricCfa && i.Has(RawTags.StripOffsets))
            ?? throw new InvalidDataException("The ERF has no raw IFD.");
        int width = (int)raw.Int(RawTags.ImageWidth), height = (int)raw.Int(RawTags.ImageLength), bits = (int)raw.Int(RawTags.BitsPerSample, 12);
        if (raw.Ints(RawTags.StripOffsets) is not { Length: 1 } || raw.Ints(RawTags.StripByteCounts) is not { Length: 1 })
        {
            throw new NotSupportedException("Egami reads ERF raw data in one strip.");
        }

        if (width <= 0 || height <= 0 || bits != 12)
        {
            throw new InvalidDataException("The ERF raw IFD has no valid size or depth.");
        }

        RawFrame frame = new() { Sensor = Sensor(raw, RawCodec.EpsonBlocks, width, height, 12) };
        frame.Cfa = TiffEpCfa(raw) ?? Bayer("RGGB");
        frame.White = [4095];
        frame.EstimateWhite = true;
        if (note?.Ifd.Ints(0x0401, 4) is { Length: 4 } black && black.All(v => v is >= 0 and < 4096))
        {
            frame.Black = [.. black.Select(v => (double)v)];
            frame.BlackRows = frame.BlackColumns = 2;
            frame.HasOwnLevels = true;
        }

        const int left = 20, top = 12;
        long pictureWidth = note?.Ifd.Int(0x020B) ?? 0, pictureHeight = note?.Ifd.Int(0x020C) ?? 0;
        frame.Active = new Rect(0, 0, width, height);
        frame.Crop = (0, 0, width, height);
        if (pictureWidth > 0 && pictureHeight > 0 && left + pictureWidth <= width && top + pictureHeight <= height)
        {
            frame.Crop = (left, top, pictureWidth, pictureHeight);
            frame.HasOwnCrop = true;
        }

        if (note is not null && note.Ifd.TryGet(0x0280, out RawEntry preview) && preview.Type is 1 or 7 && preview.Count > 4 && preview.ValueAt > 0 && preview.ValueAt + preview.Count <= int.MaxValue)
        {
            frame.Previews.Add(EpsonPreview(tiff.Source, (int)preview.ValueAt, (int)preview.Count));
        }

        return frame;
    }

    /// <summary>The ERF's preview, whose JPEG starts with a damaged first byte (<see cref="RawJpeg.Repair"/> restores it), sized from its frame header.</summary>
    private static RawPreviewSource EpsonPreview(RawSource source, int offset, int length)
    {
        int width = 0, height = 0;
        if (source.Ensure(offset + Math.Min(length, 1 << 16)))
        {
            int n = Math.Min(Math.Min(length, 1 << 16), source.Length - offset);
            byte[] head = source.Data.AsSpan(offset, n).ToArray();
            RawJpeg.Repair(head);
            (_, width, height) = RafParser.Jpeg(new RawSource(head, n), 0, n);
        }

        return new RawPreviewSource(width, height, true, offset, length, null);
    }

    /// <summary>
    /// Mamiya's MEF (ZD): a big-endian TIFF whose raw IFD is uncompressed 12-bit samples in TIFF's own packing, beside previews in
    /// uncompressed 8-bit RGB. The recorded picture is the largest preview's size times its ratio to the sensor, centred, as the
    /// camera's own crop of the sensor. The files give no levels or white balance (the white level is the depth's full scale;
    /// <see cref="RawFrame.EstimateWhite"/> asks for a balance measured from the preview).
    /// </summary>
    private static RawFrame Mef(List<RawIfd> all)
    {
        RawIfd raw = Largest(all, i => i.Int(RawTags.Photometric) == DngParser.PhotometricCfa && i.Int(RawTags.Compression, 1) == 1)
            ?? throw new InvalidDataException("The MEF has no raw IFD.");
        RawFrame frame = new() { Sensor = DngParser.Sensor(raw) };
        RawSensor sensor = frame.Sensor;
        if (sensor.Samples != 1 || sensor.Bits is < 8 or > 16 || sensor.Width <= 0 || sensor.Height <= 0)
        {
            throw new InvalidDataException("The MEF raw IFD has no valid size or depth.");
        }

        frame.Cfa = TiffEpCfa(raw) ?? Bayer("RGGB");
        frame.White = [(1 << sensor.Bits) - 1];
        frame.EstimateWhite = true;
        frame.Active = new Rect(0, 0, sensor.Width, sensor.Height);
        frame.Crop = (0, 0, sensor.Width, sensor.Height);
        RawPreviewSource? biggest = null;
        foreach (RawIfd ifd in all)
        {
            if (ifd != raw && DngParser.Preview(ifd) is RawPreviewSource preview)
            {
                frame.Previews.Add(preview);
                if (biggest is null || (long)preview.Width * preview.Height > (long)biggest.Width * biggest.Height)
                {
                    biggest = preview;
                }
            }
        }

        if (biggest is not null && biggest.Width > 0 && biggest.Height > 0)
        {
            int scale = Math.Min(sensor.Width / biggest.Width, sensor.Height / biggest.Height);
            long cropWidth = (long)biggest.Width * scale, cropHeight = (long)biggest.Height * scale;
            if (scale >= 2 && cropWidth <= sensor.Width && cropHeight <= sensor.Height)
            {
                // Centred, on a whole pattern cell.
                frame.Crop = (((sensor.Width - cropWidth) / 2) & ~1L, ((sensor.Height - cropHeight) / 2) & ~1L, cropWidth, cropHeight);
                frame.HasOwnCrop = true;
            }
        }

        return frame;
    }

    /// <summary>
    /// Hasselblad's 3FR and FFF: TIFF files that keep DNG's tags (black and white levels, default crop, AsShotNeutral) without a
    /// DNGVersion, in a full-resolution SubIFD that has no CFAPattern: the pattern is RGGB from the sensor's origin. The data are
    /// uncompressed or lossless JPEG with Hasselblad's selection value 8 (<see cref="LosslessJpeg"/>). The camera table's colour
    /// is Adobe's two-illuminant profile where it has the camera; an FFF, which carries the original 3FR's header whole in IFD0's
    /// private tag 0xC51B, takes the colour from that header for a camera the table does not have.
    /// </summary>
    private static RawFrame Hasselblad(RawTiff tiff, uint firstIfd, RawIfd ifd0)
    {
        RawFrame frame = DngParser.Parse(tiff, firstIfd, Bayer("RGGB"), preferTable: true);
        RawIfd raw = frame.Sensor.Ifd;
        if (frame.Sensor.Photometric == DngParser.PhotometricCfa && frame.Sensor.Samples != 1)
        {
            throw new InvalidDataException("The 3FR or FFF colour filter mosaic does not have one sample a pixel.");
        }

        frame.HasOwnLevels = raw.Has(RawTags.WhiteLevel);
        if (frame.White is [65535.0] && frame.Sensor.Bits == 16)
        {
            // The 16-bit bodies clip at 96% of full scale whatever their WhiteLevel tag says: Adobe DNG Converter writes 62914 (or
            // rescales the data so that this is 65535) for each of the 14 sample files whose tag says 65535.
            frame.White = [62914];
        }

        frame.HasOwnCrop = frame.Crop != (0, 0, frame.Active.Width, frame.Active.Height);
        if (frame.Profile.ColorMatrix1 is null && ifd0.TryGet(RawTags.HasselbladRawHeader, out RawEntry entry) && entry.Type == 7 && entry.ByteCount is > 16 and <= 1 << 20)
        {
            byte[] header = ifd0.Bytes(entry).ToArray();
            if (RawTiff.TryHeader(header, out bool bigEndian, out ushort magic, out uint first) && magic == 42
                && new RawTiff(new RawSource(header, header.Length), bigEndian).ReadIfd(first) is RawIfd original)
            {
                RawProfile profile = frame.Profile;
                profile.ColorMatrix1 = original.Doubles(RawTags.ColorMatrix1, 12);
                profile.ColorMatrix2 = original.Doubles(RawTags.ColorMatrix2, 12);
                profile.ForwardMatrix1 = original.Doubles(RawTags.ForwardMatrix1, 12);
                profile.ForwardMatrix2 = original.Doubles(RawTags.ForwardMatrix2, 12);
                profile.CameraCalibration1 = original.Doubles(RawTags.CameraCalibration1, 16);
                profile.CameraCalibration2 = original.Doubles(RawTags.CameraCalibration2, 16);
                profile.Illuminant1 = (int)original.Int(RawTags.CalibrationIlluminant1);
                profile.Illuminant2 = (int)original.Int(RawTags.CalibrationIlluminant2);
                frame.AsShotNeutral ??= original.Doubles(RawTags.AsShotNeutral, 4);
            }
        }

        CameraTable(frame);
        return frame;
    }

    /// <summary>
    /// The colour pattern at the raw array's top-left by body (SRW spec, section 8, confirmed against Adobe DNG Converter): the
    /// V0 and V1 bodies' CFAPattern tags do not describe the decoded array.
    /// </summary>
    private static RawCfa? SrwCfa(string model)
    {
        string m = model.ToUpperInvariant().Replace(" ", "", StringComparison.Ordinal);
        return m switch
        {
            "NX5" or "NX10" or "NX11" or "NX100" => Bayer("BGGR"),
            "NX20" or "NX200" or "NX210" or "NX1000" or "NX1100" or "NX2000" or "NX30" or "NX300" or "NX300M" or "NX3000" or "NX3300" or "EK-GN120" or "NX1" or "NX500" => Bayer("GRBG"),
            "NXMINI" or "EX1" or "EX2F" or "WB2000" => Bayer("RGGB"),
            _ => null,
        };
    }

    /// <summary>The RW2's sensor borders (RW2 spec, section 1) in sensor coordinates, or <see langword="null"/>.</summary>
    private static Rect? RecordedByPanasonic(RawIfd ifd0) =>
        ifd0.Ints(0x0004, 1) is { Length: 1 } top && ifd0.Ints(0x0005, 1) is { Length: 1 } left
            && ifd0.Ints(0x0006, 1) is { Length: 1 } bottom && ifd0.Ints(0x0007, 1) is { Length: 1 } right
            && top[0] >= 0 && left[0] >= 0 && bottom[0] > top[0] && right[0] > left[0]
            ? new Rect((int)left[0], (int)top[0], (int)(right[0] - left[0]), (int)(bottom[0] - top[0]))
            : null;

    private static RawFrame Rw2(RawTiff tiff, RawIfd ifd0)
    {
        int width = (int)ifd0.Int(0x0002), height = (int)ifd0.Int(0x0003), bits = (int)ifd0.Int(0x000A, 12);
        RawCodec codec;
        long offset;
        long count;
        if (ifd0.Has(0x0118))
        {
            offset = ifd0.Int(0x0118);
            count = 0;
            codec = ifd0.Int(0x002D, 4) switch
            {
                5 => RawCodec.PanasonicV5,
                6 => RawCodec.PanasonicV6,
                7 => RawCodec.PanasonicV7,
                8 => RawCodec.PanasonicV8,
                _ => RawCodec.PanasonicV4,
            };
        }
        else
        {
            width = (int)ifd0.Int(RawTags.ImageWidth, width);
            height = (int)ifd0.Int(RawTags.ImageLength, height);
            offset = ifd0.Ints(RawTags.StripOffsets, 1)?[0] ?? throw new InvalidDataException("The RW2 has no raw data.");
            count = 0;
            codec = RawCodec.PanasonicV4;
        }

        RawFrame frame = new() { Sensor = Sensor(ifd0, codec, width, height, bits, new PanasonicTags(ifd0, ifd0.Has(0x0118)), offset, count) };
        frame.Cfa = Bayer(ifd0.Int(0x0009, 1) switch { 2 => "GRBG", 3 => "GBRG", 4 => "BGGR", _ => "RGGB" });
        frame.White = [Math.Pow(2, bits) - 1];
        if (ifd0.Has(0x0024) && ifd0.Has(0x0025) && ifd0.Has(0x0026))
        {
            double r = ifd0.Double(0x0024), g = ifd0.Double(0x0025), b = ifd0.Double(0x0026);
            if (r > 0 && g > 0 && b > 0)
            {
                frame.AsShotNeutral = [g / r, 1, g / b];
            }
        }
        else if (ifd0.Has(0x0011) && ifd0.Has(0x0012) && ifd0.Double(0x0011) > 0 && ifd0.Double(0x0012) > 0)
        {
            // The oldest files (Leica Digilux 2) give only red and blue, with green at 256: Adobe DNG Converter's AsShotNeutral
            // for them is exactly 256 / red, 1, 256 / blue.
            frame.AsShotNeutral = [256 / ifd0.Double(0x0011), 1, 256 / ifd0.Double(0x0012)];
        }

        if (ifd0.Ints(0x0004, 1) is { Length: 1 } top && ifd0.Ints(0x0005, 1) is { Length: 1 } left
            && ifd0.Ints(0x0006, 1) is { Length: 1 } bottom && ifd0.Ints(0x0007, 1) is { Length: 1 } right
            && top[0] >= 0 && left[0] >= 0 && bottom[0] > top[0] && right[0] > left[0] && bottom[0] <= height && right[0] <= width)
        {
            // The sensor borders (RW2 spec, section 1) are the image's crop. Every row above and below is sensor data, and to
            // the right as many columns as the left border holds (past them some bodies store no image): the active area, as
            // Adobe DNG Converter's DNGs of these files give it within a few columns.
            int activeWidth = (int)Math.Min(width, right[0] + left[0]);
            frame.Active = new Rect(0, 0, activeWidth, height);
            frame.Crop = (left[0], top[0], right[0] - left[0], bottom[0] - top[0]);
            frame.HasOwnCrop = true;
        }

        return frame;
    }

    /// <summary>
    /// Canon's as-shot white balance as a neutral: ColorData's WB_RGGBLevelsAsShot, at the index its version (told by its
    /// length) puts it, as ExifTool's Canon tag page lists them; or <see langword="null"/>.
    /// </summary>
    internal static double[]? CanonAsShot(MakerNote? note)
    {
        if (note?.Ifd.Ints(0x4001, 8192) is not long[] color)
        {
            return null;
        }

        int index = color.Length switch
        {
            582 => 25,
            653 => 34,
            796 or 674 or 692 or 702 or 1227 or 1250 or 1251 or 1337 or 1338 or 1346 or 1273 or 1275 or 1312 or 1313 or 1316 or 1506
                or 1560 or 1592 or 1353 or 1602 => 63,
            5120 or 1816 or 1820 or 1824 => 71,
            2024 or 3656 => 85,
            3973 or 3778 or 4528 => 105,
            _ => -1,
        };
        return index >= 0 && index + 4 <= color.Length && color[index] > 0 && color[index + 1] > 0 && color[index + 3] > 0
            ? [color[index + 1] / (double)color[index], 1, color[index + 1] / (double)color[index + 3]]
            : null;
    }

    /// <summary>
    /// A Canon sRAW or mRAW CR2 (CR2 spec, sections 5 and 6), decoded to LinearRaw RGB. The decode stops before the spec's
    /// sRAW multipliers, which leaves the values Adobe DNG Converter stores for these files (measured bit for bit); the
    /// multipliers' levels (ColorData at the offset its length gives) instead divide the as-shot neutral, and the white level
    /// is the one Adobe gives the camera's reduced-resolution data, from the camera table.
    /// </summary>
    private static RawFrame CanonSraw(RawIfd ifd0, RawIfd raw, LosslessJpeg header, long[] slices, MakerNote? note)
    {
        int h = header.H0, v = header.V0;
        if (header.Components != 3 || h != 2 || v is not (1 or 2))
        {
            throw new NotSupportedException("The CR2's sRAW sampling is not one Egami reads.");
        }

        long groups = (long)header.McusPerLine * header.McuLines;
        // Slice widths count decoded values of one row of groups (some frames' headers are transposed, so the frame's own
        // width is not used when slices are given).
        int perGroup = (h * v) + 2;
        int width = slices is { Length: 3 } && slices[1] > 0 ? (int)(((slices[0] * slices[1]) + slices[2]) / perGroup * h) : header.McusPerLine * h;
        int height = (int)Math.Min(groups * h * v / Math.Max(width, 1), int.MaxValue);
        if (width <= 0 || height <= 0 || width % h != 0 || height % v != 0)
        {
            throw new InvalidDataException("The CR2's sRAW frame does not fit its slices.");
        }

        double[] levels = [1, 1, 1];
        if (note?.Ifd.Ints(0x4001, 8192) is long[] color)
        {
            int at = color.Length switch
            {
                674 or 692 or 702 or 1227 or 1250 or 1251 or 1337 or 1338 or 1346 => 0x4E,
                1273 or 1275 => 0x62,
                1312 or 1313 or 1316 or 1506 => 0x7B,
                1560 or 1592 or 1353 or 1602 => 0x80,
                _ => -1,
            };
            if (at >= 0 && at + 4 <= color.Length && color.Skip(at).Take(4).All(c => c > 0))
            {
                levels = [color[at] / (double)color[at + 1], 1, color[at + 3] / (double)color[at + 1]];
            }
        }

        // The body decides the formula set and the hue: by model, model ID (maker-note tag 0x0010) and firmware (tag 0x0007).
        long id = note?.Ifd.Int(0x0010) ?? 0;
        string model = ifd0.Ascii(RawTags.Model) ?? "";
        bool setA = model.EndsWith("5D Mark II", StringComparison.OrdinalIgnoreCase) || model.EndsWith("EOS 7D", StringComparison.OrdinalIgnoreCase)
            || model.EndsWith("EOS 50D", StringComparison.OrdinalIgnoreCase) || model.EndsWith("1D Mark IV", StringComparison.OrdinalIgnoreCase)
            || model.EndsWith("EOS 60D", StringComparison.OrdinalIgnoreCase);
        long firmware = CanonFirmware(note?.Ifd.Ascii(0x0007));

        int hue = CanonSrawHue(model, firmware, h, v);

        RawSensor strip = Sensor(raw, RawCodec.CanonSraw, width, height, 15);
        RawFrame frame = new()
        {
            Sensor = new RawSensor
            {
                Ifd = raw,
                Width = width,
                Height = height,
                Samples = 3,
                Bits = 15,
                Photometric = DngParser.PhotometricLinearRaw,
                UnitWidth = width,
                UnitHeight = height,
                Offsets = strip.Offsets,
                Counts = strip.Counts,
                BigEndian = strip.BigEndian,
                Codec = RawCodec.CanonSraw,
                CodecData = new CanonSraw(slices, h, v, setA, hue, id is > 0 and < 0x80000218),
            },
        };
        RawCameraEntry? camera = RawCameraTable.Find(ifd0.Ascii(RawTags.Make) ?? "", model);
        double white = camera?.ReducedWhite ?? (camera is { White: > 0 } ? camera.White - camera.Black.Average() : 16383);
        frame.Black = [0, 0, 0];
        frame.White = [white, white, white];
        if (CanonAsShot(note) is double[] neutral)
        {
            frame.AsShotNeutral = [neutral[0] / levels[0], 1, neutral[2] / levels[2]];
        }

        // The data is the sensor's scaled by those levels' inverse: an analog balance in front of the camera's own matrices,
        // as Adobe's DNGs of these files give it, so the illuminant is read in the sensor's colour space.
        frame.AnalogBalance = [1 / levels[0], 1, 1 / levels[2]];
        frame.HasOwnLevels = true;
        frame.HasOwnCrop = true;
        frame.Active = new Rect(0, 0, width, height);
        frame.Crop = (0, 0, width, height);
        return frame;
    }

    /// <summary>Returns a firmware version string's a.b.c as a × 10⁶ + b × 10³ + c, or 0.</summary>
    internal static long CanonFirmware(string? text)
    {
        // The tag says "Firmware Version 1.0.7" or the like: its start is all that is looked at, and each number is short.
        if (text is null || Regex.Match(text[..Math.Min(text.Length, 64)], @"([0-9]{1,6})\.([0-9]{1,6})\.([0-9]{1,6})") is not { Success: true } version)
        {
            return 0;
        }

        return (long.Parse(version.Groups[1].Value, CultureInfo.InvariantCulture) * 1_000_000)
            + (long.Parse(version.Groups[2].Value, CultureInfo.InvariantCulture) * 1000) + long.Parse(version.Groups[3].Value, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Gets the hue offset formula set A adds to an sRAW or mRAW file's chroma, as Adobe DNG Converter applies it (measured by
    /// changing only a file's firmware string): four times a group's luma samples for the 50D before firmware 1.0.6 and the
    /// 5D Mark II at exactly 1.0.6, and the group's sample count (luma and both chroma) for every other body and firmware.
    /// </summary>
    /// <param name="model">The body's model name.</param>
    /// <param name="firmware">The firmware version as a × 10⁶ + b × 10³ + c, or 0.</param>
    /// <param name="h">The luma samples of a group across.</param>
    /// <param name="v">The luma samples of a group down.</param>
    internal static int CanonSrawHue(string model, long firmware, int h, int v)
    {
        bool older = (model.EndsWith("EOS 50D", StringComparison.OrdinalIgnoreCase) && firmware < 1_000_006)
            || (model.EndsWith("5D Mark II", StringComparison.OrdinalIgnoreCase) && firmware == 1_000_006);
        return older ? h * v * 4 : (h * v) + 2;
    }

    private static RawFrame Cr2(RawTiff tiff, List<RawIfd> chain, List<RawIfd> all, MakerNote? note)
    {
        RawIfd raw = (chain.Count >= 4 ? chain[3] : null) ?? Largest(all, i => i.Int(RawTags.Compression) == 6)
            ?? throw new InvalidDataException("The CR2 has no raw IFD.");
        long[] slices = raw.Ints(0xC640, 3) ?? [];
        long start = tiff.Origin + (raw.Ints(RawTags.StripOffsets, 1)?[0] ?? 0);
        long size = raw.Ints(RawTags.StripByteCounts, 1)?[0] ?? 0;
        if (start <= 0 || size <= 0 || !tiff.Source.Ensure(start + Math.Min(size, 1 << 16)))
        {
            throw new InvalidDataException("The CR2's raw data lies outside the file.");
        }

        // The image size: the slices' total width, and the frame's values over it (CR2 spec, sections 3 and 4).
        LosslessJpeg header = LosslessJpeg.Open(tiff.Data, (int)start, (int)Math.Min(size, tiff.Length - start));
        int width = slices is { Length: 3 } && slices[1] > 0 ? (int)((slices[0] * slices[1]) + slices[2]) : header.Width * header.Components;
        int height = (int)Math.Min(header.SampleCount / Math.Max(width, 1), int.MaxValue);
        if (header.H0 != 1 || header.V0 != 1)
        {
            return CanonSraw(chain[0], raw, header, slices, note);
        }

        RawSensor sensor = Sensor(raw, RawCodec.Canon, width, height, 14, new CanonSlices(slices));
        RawFrame frame = new() { Sensor = sensor };
        frame.Cfa = Bayer("RGGB");
        // Without a camera table line, clipping is at the depth of the coded samples.
        frame.White = [(1 << header.Precision) - 1];
        if (note?.Ifd.Ints(0x00E0, 17) is { Length: >= 9 } info && info[1] > 0 && info[2] > 0)
        {
            // SensorInfo: sensor width and height, then the active area's left, top, right and bottom, inclusive.
            int left = (int)info[5], top = (int)info[6], right = (int)info[7], bottom = (int)info[8];
            if (left >= 0 && top >= 0 && right > left && bottom > top && right < info[1] && bottom < info[2] && right < width && bottom < height)
            {
                frame.Active = new Rect(left, top, right - left + 1, bottom - top + 1);
                frame.Crop = (0, 0, frame.Active.Width, frame.Active.Height);
                frame.HasOwnCrop = true;
            }
        }

        frame.AsShotNeutral = CanonAsShot(note) ?? frame.AsShotNeutral;

        // Black is measured from the masked columns left of the active area when nothing else gives it.
        frame.MaskedArea = frame.Active.X >= 16 ? new Rect(4, frame.Active.Y, frame.Active.X - 8, frame.Active.Height) : null;
        _ = tiff;
        return frame;
    }
}

/// <summary>
/// A Canon sRAW or mRAW frame's decoding parameters (CR2 spec, sections 5 and 6): the slices, the luma sampling factors,
/// which of the two formula sets the body uses, the hue offset and whether luma carries the older bodies' 512 offset.
/// </summary>
internal sealed record CanonSraw(long[] Slices, int H, int V, bool SetA, int Hue, bool Older);

/// <summary>A maker note: its IFD (with its own byte order and offset base) and its bytes.</summary>
internal sealed class MakerNote(RawIfd ifd, byte[] bytes)
{
    public RawIfd Ifd { get; } = ifd;

    public byte[] Bytes { get; } = bytes;

    public RawIfd? Sub(int tag) => Ifd.Sub(tag);

    /// <summary>
    /// Finds the maker note (EXIF tag 0x927C) and opens its IFD by the layout each maker uses, as ExifTool's tag pages describe
    /// them: Nikon's own TIFF after <c>Nikon\0</c>, Pentax's <c>AOC\0</c> and byte order, Olympus's <c>OLYMPUS\0</c>,
    /// <c>OLYMP\0</c> and <c>OM SYSTEM</c> headers, and Canon's and Sony's plain IFDs.
    /// </summary>
    public static MakerNote? Read(RawTiff tiff, RawIfd? exif, RawKind kind)
    {
        if (exif is null || !exif.TryGet(RawTags.MakerNote, out RawEntry entry))
        {
            return null;
        }

        int at = (int)entry.ValueAt;
        byte[] bytes = exif.Bytes(entry).ToArray();
        ReadOnlySpan<byte> b = bytes;
        try
        {
            if (kind == RawKind.Srw)
            {
                // Samsung: a bare IFD, its offsets counted from the note's start (SRW spec, section 7).
                return new RawTiff(tiff.Source, tiff.BigEndian, at).ReadIfd(0, atOrigin: true) is RawIfd srw ? new MakerNote(srw, bytes) : null;
            }

            if (b.StartsWith("Nikon\0"u8) && b.Length > 18)
            {
                bool be = b[10] == 'M';
                RawTiff inner = new(tiff.Source, be, at + 10);
                uint first = be ? BinaryPrimitives.ReadUInt32BigEndian(b[14..]) : BinaryPrimitives.ReadUInt32LittleEndian(b[14..]);
                return inner.ReadIfd(first) is RawIfd ifd ? new MakerNote(ifd, bytes) : null;
            }

            if (b.StartsWith("EPSON\0"u8) && b.Length > 10)
            {
                // Epson: an 8-byte header, then a plain IFD whose offsets count from the file's start.
                return tiff.ReadIfd(at + 8 - tiff.Origin) is RawIfd epson ? new MakerNote(epson, bytes) : null;
            }

            if (b.StartsWith("PENTAX \0"u8) && b.Length > 12)
            {
                bool pbe = b[8] == 'M';
                RawTiff pentax = new(tiff.Source, pbe, at);
                return pentax.ReadIfd(10) is RawIfd pifd ? new MakerNote(pifd, bytes) : null;
            }

            if (b.StartsWith("AOC\0"u8) && b.Length > 6)
            {
                bool be = b[4] == 'M';
                RawTiff inner = new(tiff.Source, be, kind == RawKind.Pef ? 0 : at);
                long offset = kind == RawKind.Pef ? at + 6 : 6;
                return inner.ReadIfd(offset) is RawIfd ifd ? new MakerNote(ifd, bytes) : null;
            }

            if (b.StartsWith("OLYMPUS\0"u8) || b.StartsWith("OM SYSTEM\0"u8))
            {
                int header = b[0] == 'O' && b[1] == 'L' ? 8 : 12;
                if (b.Length <= header)
                {
                    return null;
                }

                bool be = b[header] == 'M';
                RawTiff inner = new(tiff.Source, be, at);
                return inner.ReadIfd(header + 4) is RawIfd ifd ? new MakerNote(ifd, bytes) : null;
            }

            if (b.StartsWith("OLYMP\0"u8) && b.Length > 10)
            {
                // The older Olympus bodies: an 8-byte header, then a plain IFD whose offsets count from the file's TIFF header.
                return tiff.ReadIfd(at + 8 - tiff.Origin) is RawIfd older ? new MakerNote(older, bytes) : null;
            }

            if (b.StartsWith("SONY DSC \0\0\0"u8) || b.StartsWith("SONY CAM \0\0\0"u8))
            {
                return tiff.ReadIfd(at + 12 - tiff.Origin) is RawIfd ifd ? new MakerNote(ifd, bytes) : null;
            }

            // Canon (and anything else): an IFD at the start, its offsets counted from the file's TIFF header.
            return tiff.ReadIfd(at - tiff.Origin) is RawIfd plain ? new MakerNote(plain, bytes) : null;
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }
}

/// <summary>Nikon's metadata block (maker-note tag 0x0096): versions, initial predictors, curve and split row (NEF spec, section 3).</summary>
internal sealed record NikonMeta(byte[] Bytes, bool BigEndian);

/// <summary>
/// The layout of packed uncompressed NEF data: the bytes of a row and the bits of a sample; <paramref name="Tens"/> for the
/// D100's groups of ten MSB-first 12-bit samples in 16 bytes.
/// </summary>
internal sealed record NikonPacking(int Stride, int Bits, bool Tens = false);

/// <summary>Pentax's Huffman table (maker-note tag 0x0220, PEF spec, section 2).</summary>
internal sealed record PentaxTable(byte[] Bytes, bool BigEndian);

/// <summary>Canon's slice tag 0xC640: count, slice width, last slice width (CR2 spec, section 3).</summary>
internal sealed record CanonSlices(long[] Values);

/// <summary>Olympus's 14 decoder parameters (maker-note tags 0x0640 to 0x0653) and the sample depth (ORF spec, sections 4 and 5).</summary>
internal sealed record OlympusParams(ushort[] T, int Bits);

/// <summary>The uncompressed ORF layouts (ORF spec, sections 1 and 6).</summary>
internal enum OlympusPacking
{
    WithControl,
    Msb32,
    LeftAligned,
    Interlaced,
}

/// <summary>The Panasonic raw IFD's tags a decoder reads, and whether the file is a modern one with tag 0x0118 (RW2 spec, section 1).</summary>
internal sealed record PanasonicTags(RawIfd Ifd, bool Modern);

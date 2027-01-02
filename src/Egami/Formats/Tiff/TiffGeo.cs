using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Xml;

using Egami.Metadata;

namespace Egami.Formats.Tiff;

/// <summary>
/// Reads and writes GeoTIFF, written from OGC GeoTIFF 1.1 (OGC 19-008r4): ModelPixelScale, ModelTiepoint, ModelTransformation and
/// the GeoKey directory with its double and ASCII pools, into <see cref="GeoReference"/>; and GDAL's GDAL_METADATA and GDAL_NODATA
/// tags as GDAL's GTiff driver documents them.
/// </summary>
internal static class TiffGeo
{
    internal const int ModelPixelScale = 33550;
    internal const int ModelTiepoint = 33922;
    internal const int ModelTransformation = 34264;
    internal const int GeoKeyDirectory = 34735;
    internal const int GeoDoubleParams = 34736;
    internal const int GeoAsciiParams = 34737;
    internal const int GdalMetadataTag = 42112;
    internal const int GdalNoData = 42113;

    /// <summary>The most GeoKeys a directory may hold: far more than any CRS needs.</summary>
    internal const int MaxKeys = 4096;

    /// <summary>The most tie points read: ground control point sets run to thousands at most.</summary>
    internal const int MaxTiePoints = 1 << 16;

    /// <summary>The most values of a pool a key can point to: an offset and a count of 65535 at most each.</summary>
    private const int MaxPoolValues = 2 * ushort.MaxValue;

    /// <summary>Gets whether a tag is one this class reads, so it is not also kept raw.</summary>
    internal static bool IsGeoTag(int tag) => tag is ModelPixelScale or ModelTiepoint or ModelTransformation or GeoKeyDirectory
        or GeoDoubleParams or GeoAsciiParams or GdalMetadataTag or GdalNoData;

    /// <summary>Gets whether an IFD holds any tag this class reads.</summary>
    internal static bool Has(TiffIfd ifd) => ifd.Has(ModelPixelScale) || ifd.Has(ModelTiepoint) || ifd.Has(ModelTransformation)
        || ifd.Has(GeoKeyDirectory) || ifd.Has(GdalMetadataTag) || ifd.Has(GdalNoData);

    /// <summary>
    /// Gets whether an IFD's only geo tag is GDAL's no-data tag, as on the overviews of a Cloud Optimized GeoTIFF GDAL or Egami
    /// writes: such a page takes its full page's reference.
    /// </summary>
    internal static bool OnlyNoData(TiffIfd ifd) => ifd.Has(GdalNoData) && !ifd.Has(ModelPixelScale) && !ifd.Has(ModelTiepoint)
        && !ifd.Has(ModelTransformation) && !ifd.Has(GeoKeyDirectory) && !ifd.Has(GdalMetadataTag);

    /// <summary>
    /// Reads an IFD's geo tags, or returns <see langword="null"/> when it has none. Damage is a warning that skips the damaged
    /// part, or with <paramref name="strict"/> a <see cref="CorruptDataException"/>.
    /// </summary>
    public static GeoReference? Read(TiffFile file, TiffIfd ifd, WarningList warnings, bool strict, ref long kept)
    {
        if (!Has(ifd))
        {
            return null;
        }

        Reader reader = new(file, ifd, warnings, strict, kept);
        GeoReference geo = reader.Read();
        kept = reader.Kept;
        return Reader.Holds(geo) ? geo : null;
    }

    private sealed class Reader(TiffFile file, TiffIfd ifd, WarningList warnings, bool strict, long kept)
    {
        public long Kept { get; private set; } = kept;

        public GeoReference Read()
        {
            GeoReference geo = new();
            double[]? scale = Numbers(ModelPixelScale, 3);
            double[]? ties = Numbers(ModelTiepoint, 6L * MaxTiePoints);
            double[]? matrix = Numbers(ModelTransformation, 16);
            if (scale is { Length: < 2 or > 3 })
            {
                Problem("Tiff.GeoScaleDamaged", ModelPixelScale, $"ModelPixelScale has {scale.Length} values, not 3; it was skipped.");
                scale = null;
            }

            if (ties is not null && ties.Length % 6 != 0)
            {
                Problem("Tiff.GeoTiepointDamaged", ModelTiepoint, $"ModelTiepoint has {ties.Length} values, not a multiple of 6; the whole tie points were kept.");
                ties = ties[..(ties.Length / 6 * 6)];
            }

            if (matrix is { Length: not 16 })
            {
                Problem("Tiff.GeoTransformationDamaged", ModelTransformation, $"ModelTransformation has {matrix.Length} values, not 16; it was skipped.");
                matrix = null;
            }

            for (int i = 0; ties is not null && i + 5 < ties.Length; i += 6)
            {
                geo.TiePoints.Add(new GeoTiePoint(ties[i], ties[i + 1], ties[i + 2], ties[i + 3], ties[i + 4], ties[i + 5]));
            }

            if (matrix is not null)
            {
                if (scale is not null)
                {
                    Problem("Tiff.GeoTagsConflict", ModelPixelScale, "The page has both ModelTransformation and ModelPixelScale; the transformation was used.");
                }

                GeoTransform t = FromMatrix(matrix);
                if (Finite(t, ModelTransformation))
                {
                    geo.Transform = t;
                    geo.StoredMatrix = matrix;
                }
            }
            else if (scale is not null)
            {
                if (geo.TiePoints.Count == 0)
                {
                    Problem("Tiff.GeoTiepointMissing", ModelPixelScale, "ModelPixelScale has no ModelTiepoint to anchor it; it was skipped.");
                }
                else
                {
                    GeoTransform t = FromTie(geo.TiePoints[0], scale);
                    if (Finite(t, ModelPixelScale))
                    {
                        geo.Transform = t;
                        geo.StoredScale = scale;
                    }
                }
            }

            Keys(geo);
            NoData(geo);
            Gdal(geo);
            return geo;
        }

        /// <summary>Gets whether a read kept anything: a reference whose every tag was damaged is no reference.</summary>
        public static bool Holds(GeoReference geo) => geo.Transform is not null || geo.TiePoints.Count > 0 || geo.Keys.Count > 0
            || geo.NoData is not null || geo.GdalMetadata.Count > 0;

        private bool Finite(GeoTransform t, int tag)
        {
            if (t.IsFinite)
            {
                return true;
            }

            Problem("Tiff.GeoTransformInvalid", tag, $"Tag {tag} gives a transform that is not finite; it was skipped.");
            return false;
        }

        private void Keys(GeoReference geo)
        {
            if (!ifd.TryGet(GeoKeyDirectory, out TiffEntry entry))
            {
                return;
            }

            ushort[]? dir = Shorts(entry);
            if (dir is null)
            {
                return;
            }

            if (dir.Length < 4 || dir[0] != 1)
            {
                Problem("Tiff.GeoKeysDamaged", GeoKeyDirectory, dir.Length < 4
                    ? "The GeoKey directory is shorter than its header; the keys were skipped."
                    : $"The GeoKey directory has version {dir[0]}, not 1; the keys were skipped.");
                return;
            }

            geo.Version = new Version(dir[1], dir[2]);
            int count = dir[3];
            if (count > MaxKeys)
            {
                Problem("Tiff.GeoKeysDamaged", GeoKeyDirectory, $"The GeoKey directory says it has {count} keys; at most {MaxKeys} were read.");
                count = MaxKeys;
            }

            if (4 + (count * 4L) > dir.Length)
            {
                Problem("Tiff.GeoKeysDamaged", GeoKeyDirectory, $"The GeoKey directory says it has {count} keys but holds {(dir.Length - 4) / 4}; those were read.");
                count = (dir.Length - 4) / 4;
            }

            double[]? doubles = null;
            string? ascii = null;
            bool doublesRead = false;
            bool asciiRead = false;
            for (int k = 0; k < count; k++)
            {
                int at = 4 + (k * 4);
                int id = dir[at];
                int location = dir[at + 1];
                int n = dir[at + 2];
                int offset = dir[at + 3];
                if (id == 0)
                {
                    Problem("Tiff.GeoKeyDamaged", GeoKeyDirectory, "A GeoKey has id 0; it was skipped.");
                    continue;
                }

                if (geo.Find(id) is not null)
                {
                    Problem("Tiff.GeoKeyRepeated", GeoKeyDirectory, $"GeoKey {id} appears twice; the first was kept.");
                    continue;
                }

                GeoKey? key = null;
                switch (location)
                {
                    case 0:
                        key = GeoKey.FromShort(id, (ushort)offset);
                        break;
                    case GeoKeyDirectory:
                        if (n > 0 && offset + (long)n <= dir.Length)
                        {
                            Keep(n * sizeof(ushort));
                            key = GeoKey.FromShorts(id, dir.AsSpan(offset, n));
                        }

                        break;
                    case GeoDoubleParams:
                        if (!doublesRead)
                        {
                            doublesRead = true;
                            doubles = Numbers(GeoDoubleParams, MaxPoolValues);
                        }

                        if (doubles is not null && n > 0 && offset + (long)n <= doubles.Length)
                        {
                            Keep(n * sizeof(double));
                            key = GeoKey.FromDoubles(id, doubles.AsSpan(offset, n));
                        }

                        break;
                    case GeoAsciiParams:
                        if (!asciiRead)
                        {
                            asciiRead = true;
                            ascii = Ascii(GeoAsciiParams);
                        }

                        if (ascii is not null && n > 0 && offset < ascii.Length)
                        {
                            Keep(Math.Min(n, ascii.Length - offset) * sizeof(char));
                            key = GeoKey.FromText(id, Text(ascii, offset, n));
                        }

                        break;
                }

                if (key is null)
                {
                    Problem("Tiff.GeoKeyDamaged", GeoKeyDirectory, $"GeoKey {id}'s value (tag {location}, {n} at {offset}) is not there; the key was skipped.");
                    continue;
                }

                geo.Keys.Add(key);
            }
        }

        // Keys may share one stretch of a pool, and each holds its own copy: every copy counts against the metadata limit.
        private void Keep(long bytes)
        {
            Kept += bytes;
            file.Input.CheckMetadataBytes(Kept);
        }

        // An ASCII key's text: its count of characters ending with '|', read leniently when the count runs past the pool's end.
        private static string Text(string ascii, int offset, int count)
        {
            string text = ascii.Substring(offset, Math.Min(count, ascii.Length - offset));
            if (text.EndsWith('|'))
            {
                text = text[..^1];
            }

            return text.Contains('\0', StringComparison.Ordinal) ? text.Replace("\0", string.Empty, StringComparison.Ordinal) : text;
        }

        private void NoData(GeoReference geo)
        {
            string? text = Ascii(GdalNoData);
            if (text is null)
            {
                return;
            }

            if (ParseNoData(text) is double value)
            {
                geo.NoData = value;
                geo.NoDataText = text;
            }
            else
            {
                Problem("Tiff.GdalNoDataDamaged", GdalNoData, $"GDAL_NODATA \"{Shorten(text)}\" is not a number; it was skipped.");
            }
        }

        private void Gdal(GeoReference geo)
        {
            string? xml = Ascii(GdalMetadataTag, Encoding.UTF8);
            if (xml is null)
            {
                return;
            }

            try
            {
                List<GdalMetadataItem> items = ParseGdal(xml);
                foreach (GdalMetadataItem item in items)
                {
                    geo.GdalMetadata.Add(item);
                }

                geo.GdalXml = xml;
                geo.GdalItemsRead = [.. items];
            }
            catch (XmlException e)
            {
                Problem("Tiff.GdalMetadataDamaged", GdalMetadataTag, $"GDAL_METADATA is not well-formed XML ({e.Message}); it was skipped.");
            }
        }

        private double[]? Numbers(int tag, long max)
        {
            if (!ifd.TryGet(tag, out TiffEntry entry))
            {
                return null;
            }

            if (entry.Type is not (3 or 4 or 5 or 8 or 9 or 10 or 11 or 12 or 16 or 17))
            {
                Problem("Tiff.GeoTagDamaged", tag, $"Tag {tag} has type {entry.Type}, not a number; it was skipped.");
                return null;
            }

            if (entry.Count > max)
            {
                Problem("Tiff.GeoTagDamaged", tag, $"Tag {tag} has {entry.Count} values; at most {max} make sense. It was skipped.");
                return null;
            }

            return Guard(tag, entry, () => file.Numbers(entry, max));
        }

        private ushort[]? Shorts(TiffEntry entry)
        {
            long max = MaxPoolValues;
            if (entry.Type is not (3 or 8) || entry.Count > max)
            {
                Problem("Tiff.GeoKeysDamaged", GeoKeyDirectory, entry.Type is not (3 or 8)
                    ? $"The GeoKey directory has type {entry.Type}, not SHORT; it was skipped."
                    : $"The GeoKey directory has {entry.Count} values; at most {max} make sense. It was skipped.");
                return null;
            }

            return Guard(GeoKeyDirectory, entry, () =>
            {
                byte[] raw = file.Bytes(entry);
                ushort[] values = new ushort[entry.Count];
                for (int i = 0; i < values.Length; i++)
                {
                    values[i] = file.U16(raw.AsSpan(i * 2, 2));
                }

                return values;
            });
        }

        private string? Ascii(int tag, Encoding? encoding = null)
        {
            if (!ifd.TryGet(tag, out TiffEntry entry))
            {
                return null;
            }

            if (entry.Type is not (1 or 2 or 7))
            {
                Problem("Tiff.GeoTagDamaged", tag, $"Tag {tag} has type {entry.Type}, not ASCII; it was skipped.");
                return null;
            }

            return Guard(tag, entry, () =>
            {
                byte[] bytes = file.Bytes(entry);
                int end = bytes.Length;
                while (end > 0 && bytes[end - 1] == 0)
                {
                    end--;
                }

                return (encoding ?? Encoding.Latin1).GetString(bytes, 0, end);
            });
        }

        // Counts the tag's bytes against the metadata limit and reads it; a value outside the file is a problem, not a failure.
        private T? Guard<T>(int tag, TiffEntry entry, Func<T> read)
            where T : class
        {
            Keep(entry.ByteCount);
            if (entry.ValueAt < 0)
            {
                Problem("Tiff.GeoTagDamaged", tag, $"Tag {tag}'s values lie outside the file; it was skipped.");
                return null;
            }

            try
            {
                return read();
            }
            catch (CorruptDataException) when (!strict)
            {
                Problem("Tiff.GeoTagDamaged", tag, $"Tag {tag}'s values could not be read; it was skipped.");
                return null;
            }
        }

        private void Problem(string id, int tag, string problem)
        {
            long offset = ifd.TryGet(tag, out TiffEntry entry) && entry.ValueAt >= 0 ? entry.ValueAt : ifd.Offset;
            if (strict)
            {
                throw file.Input.Corrupt(offset, problem);
            }

            warnings.Add(id, problem, offset);
        }

        private static string Shorten(string text) => text.Length <= 40 ? text : text[..40] + "…";
    }

    /// <summary>Returns the transform a 4×4 ModelTransformation gives, its rows in order.</summary>
    internal static GeoTransform FromMatrix(double[] m) => new(m[3], m[7], m[0], m[5], m[1], m[4]);

    /// <summary>Returns the transform a tie point and a pixel scale give: north up, Y growing down the rows.</summary>
    internal static GeoTransform FromTie(GeoTiePoint tie, double[] scale) =>
        new(tie.X - (tie.I * scale[0]), tie.Y + (tie.J * scale[1]), scale[0], -scale[1]);

    /// <summary>Reads GDAL_NODATA's text: a number, or nan and inf in any case, with surrounding spaces.</summary>
    internal static double? ParseNoData(string text)
    {
        string t = text.Trim();
        if (t.Equals("nan", StringComparison.OrdinalIgnoreCase) || t.Equals("-nan", StringComparison.OrdinalIgnoreCase))
        {
            return double.NaN;
        }

        string unsigned = t.TrimStart('+', '-');
        if (unsigned.Equals("inf", StringComparison.OrdinalIgnoreCase) || unsigned.Equals("infinity", StringComparison.OrdinalIgnoreCase))
        {
            return t.StartsWith('-') ? double.NegativeInfinity : double.PositiveInfinity;
        }

        return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : null;
    }

    /// <summary>Returns GDAL_NODATA's text for a value: the shortest that reads back exactly, nan, inf or -inf.</summary>
    internal static string FormatNoData(double value) => double.IsNaN(value) ? "nan"
        : double.IsPositiveInfinity(value) ? "inf"
        : double.IsNegativeInfinity(value) ? "-inf"
        : value.ToString("R", CultureInfo.InvariantCulture).Replace("E", "e", StringComparison.Ordinal);

    /// <summary>Reads GDAL_METADATA: a GDALMetadata element of Item elements with name, sample, role and domain attributes.</summary>
    internal static List<GdalMetadataItem> ParseGdal(string xml)
    {
        List<GdalMetadataItem> items = [];
        XmlReaderSettings settings = new()
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            MaxCharactersInDocument = xml.Length + 1,
        };
        using StringReader text = new(xml);
        using XmlReader reader = XmlReader.Create(text, settings);
        reader.MoveToContent();
        if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "GDALMetadata")
        {
            throw new XmlException($"The root element is {reader.LocalName}, not GDALMetadata.");
        }

        if (reader.IsEmptyElement)
        {
            return items;
        }

        reader.Read();
        while (!reader.EOF)
        {
            if (reader.NodeType == XmlNodeType.Element && reader.Depth == 1 && reader.LocalName == "Item")
            {
                string name = reader.GetAttribute("name") ?? string.Empty;
                string? sample = reader.GetAttribute("sample");
                string? role = reader.GetAttribute("role");
                string? domain = reader.GetAttribute("domain");
                string value = string.Empty;
                if (reader.IsEmptyElement)
                {
                    reader.Read();
                }
                else
                {
                    // Leaves the reader on the node after the end tag, which may be the next Item.
                    value = reader.ReadElementContentAsString();
                }

                int? band = int.TryParse(sample, NumberStyles.Integer, CultureInfo.InvariantCulture, out int b) && b >= 0 ? b : null;
                items.Add(new GdalMetadataItem(name, value, band, role, domain));
            }
            else
            {
                reader.Read();
            }
        }

        return items;
    }

    /// <summary>Writes GDAL_METADATA as GDAL does: one Item a line, indented by two spaces.</summary>
    internal static string FormatGdal(IList<GdalMetadataItem> items)
    {
        StringBuilder xml = new("<GDALMetadata>\n");
        foreach (GdalMetadataItem item in items)
        {
            if (Unwritable(item.Name) || Unwritable(item.Value) || Unwritable(item.Role) || Unwritable(item.Domain))
            {
                string name = string.Concat(item.Name.Select(c => char.IsControl(c) || !XmlConvert.IsXmlChar(c) ? ' ' : c));
                throw new ArgumentException($"TIFF: GDAL metadata item '{name}' holds a character that XML cannot hold.");
            }

            xml.Append("  <Item name=\"").Append(Escape(item.Name, true)).Append('"');
            if (item.Domain is not null)
            {
                xml.Append(" domain=\"").Append(Escape(item.Domain, true)).Append('"');
            }

            if (item.Band is int band)
            {
                xml.Append(" sample=\"").Append(band.ToString(CultureInfo.InvariantCulture)).Append('"');
            }

            if (item.Role is not null)
            {
                xml.Append(" role=\"").Append(Escape(item.Role, true)).Append('"');
            }

            xml.Append('>').Append(Escape(item.Value, false)).Append("</Item>\n");
        }

        return xml.Append("</GDALMetadata>\n").ToString();

        // XML 1.0 has no form, not even a character reference, for the controls below a space but tab and the line breaks.
        // XML 1.0 holds tab, line breaks and the characters from U+0020 but U+FFFE, U+FFFF and surrogates that are not in pairs.
        static bool Unwritable(string? text)
        {
            for (int i = 0; i < text?.Length; i++)
            {
                if (char.IsSurrogatePair(text, i))
                {
                    i++;
                }
                else if (!XmlConvert.IsXmlChar(text[i]))
                {
                    return true;
                }
            }

            return false;
        }

        static string Escape(string text, bool attribute)
        {
            StringBuilder s = new(text.Length);
            foreach (char c in text)
            {
                s.Append(c switch
                {
                    '&' => "&amp;",
                    '<' => "&lt;",
                    '>' => "&gt;",
                    '"' when attribute => "&quot;",

                    // A reader turns these into a space in an attribute, and a carriage return into a line feed anywhere.
                    '\t' when attribute => "&#9;",
                    '\n' when attribute => "&#10;",
                    '\r' => "&#13;",
                    _ => c.ToString(),
                });
            }

            return s.ToString();
        }
    }

    /// <summary>Adds a reference's tags to a page's IFD: the transform or tie points, the GeoKeys and GDAL's tags.</summary>
    public static void Write(TiffIfdWriter ifd, GeoReference geo)
    {
        if (geo.Transform is GeoTransform t)
        {
            if (geo.StoredMatrix is double[] matrix && FromMatrix(matrix) == t)
            {
                Doubles(ifd, ModelTransformation, matrix);
            }
            else if (t.IsNorthUp && geo.StoredScale is double[] stored && geo.TiePoints.Count > 0 && FromTie(geo.TiePoints[0], Padded(stored)) == t)
            {
                Doubles(ifd, ModelTiepoint, Ties(geo.TiePoints));
                Doubles(ifd, ModelPixelScale, stored);
            }
            else if (t.IsNorthUp && t.PixelWidth > 0 && t.PixelHeight < 0)
            {
                // A new or moved north-up transform; a mirrored one (a negative scale) goes as a matrix, which every reader takes.
                GeoTiePoint first = geo.TiePoints.Count > 0 ? geo.TiePoints[0] : default;
                (double x, double y) = t.Map(first.I, first.J);
                Doubles(ifd, ModelTiepoint, [first.I, first.J, first.K, x, y, first.Z]);
                double z = geo.StoredScale is { Length: 3 } s ? s[2] : 0;
                Doubles(ifd, ModelPixelScale, [t.PixelWidth, -t.PixelHeight, z]);
            }
            else
            {
                Doubles(ifd, ModelTransformation, [t.PixelWidth, t.RowRotation, 0, t.OriginX, t.ColumnRotation, t.PixelHeight, 0, t.OriginY, 0, 0, 0, 0, 0, 0, 0, 1]);
            }
        }
        else if (geo.TiePoints.Count > 0)
        {
            Doubles(ifd, ModelTiepoint, Ties(geo.TiePoints));
        }

        WriteKeys(ifd, geo);
        WriteNoData(ifd, geo);

        if (geo.GdalMetadata.Count > 0)
        {
            string xml = geo.GdalXml is string read && geo.GdalItemsRead is GdalMetadataItem[] items && geo.GdalMetadata.SequenceEqual(items)
                ? read
                : FormatGdal(geo.GdalMetadata);
            Ascii(ifd, GdalMetadataTag, xml, Encoding.UTF8);
        }
    }

    /// <summary>
    /// Adds GDAL's no-data tag when the reference has a no-data value: to the page's IFD, and to each overview's IFD of a Cloud
    /// Optimized GeoTIFF, as GDAL's COG driver writes it there too.
    /// </summary>
    public static void WriteNoData(TiffIfdWriter ifd, GeoReference geo)
    {
        if (geo.NoData is double noData)
        {
            string text = geo.NoDataText is string read && ParseNoData(read) is double same
                && BitConverter.DoubleToInt64Bits(same) == BitConverter.DoubleToInt64Bits(noData) ? read : FormatNoData(noData);
            Ascii(ifd, GdalNoData, text);
        }
    }

    private static double[] Padded(double[] scale) => scale.Length >= 2 ? scale : [scale[0], 0];

    private static double[] Ties(IList<GeoTiePoint> points)
    {
        double[] values = new double[points.Count * 6];
        for (int i = 0; i < points.Count; i++)
        {
            GeoTiePoint p = points[i];
            ((ReadOnlySpan<double>)[p.I, p.J, p.K, p.X, p.Y, p.Z]).CopyTo(values.AsSpan(i * 6, 6));
        }

        return values;
    }

    // The key directory sorted by id, with codes inline (or after the keys, for several), numbers in the double pool and text in
    // the ASCII pool, each text ending with '|'.
    private static void WriteKeys(TiffIfdWriter ifd, GeoReference geo)
    {
        if (geo.Keys.Count == 0)
        {
            return;
        }

        List<GeoKey> keys = [.. geo.Keys.DistinctBy(k => k.Id).OrderBy(k => k.Id)];
        if (keys.Count > MaxKeys)
        {
            throw new ArgumentException($"GeoTIFF holds at most {MaxKeys} GeoKeys; the raster has {keys.Count}.");
        }

        Version version = geo.Version ?? (keys.Any(k => k.Id == GeoKeyIds.VerticalCrs) ? new Version(1, 1) : new Version(1, 0));
        List<ulong> dir = [1, (ulong)Math.Clamp(version.Major, 0, ushort.MaxValue), (ulong)Math.Clamp(version.Minor, 0, ushort.MaxValue), (ulong)keys.Count];
        List<ulong> extra = [];
        List<double> doubles = [];
        StringBuilder ascii = new();
        int extraStart = 4 + (keys.Count * 4);
        foreach (GeoKey key in keys)
        {
            switch (key.Type)
            {
                case GeoKeyType.Short when key.Shorts.Count == 1:
                    dir.AddRange([(ulong)key.Id, 0, 1, key.Shorts[0]]);
                    break;
                case GeoKeyType.Short:
                    dir.AddRange([(ulong)key.Id, GeoKeyDirectory, Count(key.Shorts.Count), Index(extraStart + extra.Count)]);
                    extra.AddRange(key.Shorts.Select(s => (ulong)s));
                    break;
                case GeoKeyType.Double:
                    dir.AddRange([(ulong)key.Id, GeoDoubleParams, Count(key.Doubles.Count), Index(doubles.Count)]);
                    doubles.AddRange(key.Doubles);
                    break;
                default:
                    dir.AddRange([(ulong)key.Id, GeoAsciiParams, Count(key.Text!.Length + 1), Index(ascii.Length)]);
                    ascii.Append(key.Text).Append('|');
                    break;
            }
        }

        dir.AddRange(extra);
        ifd.Add(GeoKeyDirectory, 3, [.. dir]);
        if (doubles.Count > 0)
        {
            Doubles(ifd, GeoDoubleParams, [.. doubles]);
        }

        if (ascii.Length > 0)
        {
            Ascii(ifd, GeoAsciiParams, ascii.ToString());
        }

        static ulong Count(int n) => n <= ushort.MaxValue ? (ulong)n : throw new ArgumentException($"A GeoKey holds at most {ushort.MaxValue} values; one has {n}.");

        static ulong Index(int at) => at <= ushort.MaxValue ? (ulong)at : throw new ArgumentException("The GeoKeys' values run past the 65535 GeoTIFF can point to.");
    }

    private static void Doubles(TiffIfdWriter ifd, int tag, double[] values)
    {
        byte[] bytes = new byte[values.Length * 8];
        for (int i = 0; i < values.Length; i++)
        {
            if (ifd.BigEndian)
            {
                BinaryPrimitives.WriteDoubleBigEndian(bytes.AsSpan(i * 8), values[i]);
            }
            else
            {
                BinaryPrimitives.WriteDoubleLittleEndian(bytes.AsSpan(i * 8), values[i]);
            }
        }

        ifd.AddRaw(tag, 12, values.Length, bytes);
    }

    private static void Ascii(TiffIfdWriter ifd, int tag, string text, Encoding? encoding = null)
    {
        encoding ??= Encoding.Latin1;
        byte[] bytes = new byte[encoding.GetByteCount(text) + 1];
        encoding.GetBytes(text, bytes);
        ifd.AddRaw(tag, 2, bytes.Length, bytes);
    }
}

using System.Globalization;
using System.Text;

namespace Egami.Metadata;

/// <summary>
/// An Esri world file: the six numbers, one a line, that place an image without geo tags of its own, kept in a sidecar file next to
/// it (scan.tfw beside scan.tif, photo.jgw beside photo.jpg). A and E are the pixel width and height (E negative when north is
/// up), D and B the rotation terms, and C and F the model position of the centre of the upper-left pixel. A world file names no
/// CRS: whoever reads it must know the coordinate system from elsewhere.
/// </summary>
/// <param name="A">Model X per column (line 1).</param>
/// <param name="D">Model Y per column, the rotation term (line 2).</param>
/// <param name="B">Model X per row, the rotation term (line 3).</param>
/// <param name="E">Model Y per row, negative when north is up (line 4).</param>
/// <param name="C">Model X of the centre of the upper-left pixel (line 5).</param>
/// <param name="F">Model Y of the centre of the upper-left pixel (line 6).</param>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Tiff.cs" region="world-files"/>
/// </example>
public sealed record WorldFile(double A, double D, double B, double E, double C, double F)
{
    /// <summary>Returns the transform for PixelIsArea raster space, whose origin is the upper-left pixel's outer corner.</summary>
    /// <returns>The transform.</returns>
    public GeoTransform ToGeoTransform() =>
        new(C - (A / 2) - (B / 2), F - (D / 2) - (E / 2), A, E, B, D);

    /// <summary>Returns the world file of a PixelIsArea transform (origin at the upper-left pixel's outer corner).</summary>
    /// <param name="transform">The transform.</param>
    /// <returns>The world file.</returns>
    public static WorldFile FromGeoTransform(GeoTransform transform)
    {
        (double x, double y) = transform.Map(0.5, 0.5);
        return new WorldFile(transform.PixelWidth, transform.ColumnRotation, transform.RowRotation, transform.PixelHeight, x, y);
    }

    /// <summary>
    /// Returns the world file of a reference, honouring its raster space (a PixelIsPoint transform's origin is already the
    /// upper-left pixel's centre); ground control points without a transform are fitted as <see cref="GeoReference.PixelToModel"/> does.
    /// </summary>
    /// <param name="reference">The reference.</param>
    /// <returns>The world file, or <see langword="null"/> when the reference has no transform and too few ground control points.</returns>
    public static WorldFile? FromGeoReference(GeoReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        if (reference.EffectiveTransform() is not GeoTransform t || reference.PixelToModel(0.5, 0.5) is not GeoPoint centre)
        {
            return null;
        }

        return new WorldFile(t.PixelWidth, t.ColumnRotation, t.RowRotation, t.PixelHeight, centre.X, centre.Y);
    }

    /// <summary>
    /// Parses a world file's text: six numbers in invariant culture (a point for the decimal mark, an exponent allowed), one a
    /// line. Blank lines and spaces or tabs around a number are ignored.
    /// </summary>
    /// <param name="text">The file's text.</param>
    /// <returns>The world file.</returns>
    /// <exception cref="CorruptDataException">A line is not a finite number, or there are not exactly six of them.</exception>
    public static WorldFile Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Span<double> values = stackalloc double[6];
        int count = 0;
        long offset = 0;
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim(' ', '\t', '\r', '﻿');
            if (line.Length > 0)
            {
                if (count == 6)
                {
                    throw Damaged(offset, "it has more than six values");
                }

                if (!double.TryParse(line, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || !double.IsFinite(value))
                {
                    string shown = line.Length > 40 ? line[..40] + "…" : line;
                    throw Damaged(offset, $"line {count + 1}, \"{shown}\", is not a finite number");
                }

                values[count++] = value;
            }

            offset += raw.Length + 1;
        }

        if (count < 6)
        {
            throw Damaged(offset, $"it has {count} values, not six");
        }

        return new WorldFile(values[0], values[1], values[2], values[3], values[4], values[5]);
    }

    /// <summary>Reads a world file from a stream as UTF-8 (or ASCII), at most <see cref="SafetyLimits.MaxMetadataBytes"/> of it.</summary>
    /// <param name="stream">The stream, read to its end and left open.</param>
    /// <param name="limits">The limits, or <see langword="null"/> for <see cref="SafetyLimits.Default"/>.</param>
    /// <returns>The world file.</returns>
    /// <exception cref="CorruptDataException">The text is not six finite numbers.</exception>
    /// <exception cref="LimitExceededException">The file is larger than <see cref="SafetyLimits.MaxMetadataBytes"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Tiff.cs" region="world-files"/>
    /// </example>
    public static WorldFile Read(Stream stream, SafetyLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        long max = (limits ?? SafetyLimits.Default).MaxMetadataBytes;
        using MemoryStream copy = new();
        byte[] buffer = new byte[4096];
        int read;
        while ((read = stream.Read(buffer)) > 0)
        {
            copy.Write(buffer, 0, read);
            if (copy.Length > max)
            {
                throw new LimitExceededException(nameof(SafetyLimits.MaxMetadataBytes), max, copy.Length);
            }
        }

        return Parse(Encoding.UTF8.GetString(copy.GetBuffer(), 0, (int)copy.Length));
    }

    /// <summary>Reads a world file from a path. See <see cref="Read(Stream, SafetyLimits?)"/>.</summary>
    /// <param name="path">The world file's path.</param>
    /// <param name="limits">The limits, or <see langword="null"/> for <see cref="SafetyLimits.Default"/>.</param>
    /// <returns>The world file.</returns>
    /// <exception cref="CorruptDataException">The text is not six finite numbers.</exception>
    /// <exception cref="LimitExceededException">The file is larger than <see cref="SafetyLimits.MaxMetadataBytes"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Tiff.cs" region="world-files"/>
    /// </example>
    public static WorldFile Read(string path, SafetyLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Read(stream, limits);
    }

    /// <summary>Writes the six lines, each number in the shortest form that reads back exactly.</summary>
    /// <param name="stream">The stream to write to, at its position; it is left open.</param>
    public void Write(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        stream.Write(Encoding.ASCII.GetBytes(ToString()));
    }

    /// <summary>Writes the six lines to a file, replacing it. See <see cref="Write(Stream)"/>.</summary>
    /// <param name="path">The path, usually <see cref="SidecarPath"/> of the image.</param>
    public void Write(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        using FileStream stream = new(path, FileMode.Create, FileAccess.Write, FileShare.None);
        Write(stream);
    }

    /// <summary>Returns the six lines, A, D, B, E, C and F, each ending with a line feed.</summary>
    /// <returns>The world file's text.</returns>
    public override string ToString()
    {
        StringBuilder text = new();
        foreach (double value in (ReadOnlySpan<double>)[A, D, B, E, C, F])
        {
            text.Append(value.ToString("R", CultureInfo.InvariantCulture)).Append('\n');
        }

        return text.ToString();
    }

    /// <summary>
    /// Returns the sidecar names a world file for <paramref name="imagePath"/> may have, in the order to look for them: the
    /// extension's first and last letters and a w (.tfw for .tif and .tiff, .jgw for .jpg and .jpeg, .pgw, .gfw, .bpw), the whole
    /// extension and a w (.tifw, .jpgw, .pngw), then .wld.
    /// </summary>
    /// <param name="imagePath">The image's path.</param>
    /// <returns>The candidate paths, in the image's folder.</returns>
    public static IReadOnlyList<string> SidecarPaths(string imagePath)
    {
        ArgumentNullException.ThrowIfNull(imagePath);
        string extension = Path.GetExtension(imagePath);
        List<string> paths = [];
        if (extension.Length >= 3)
        {
            paths.Add(Path.ChangeExtension(imagePath, $".{extension[1]}{extension[^1]}w"));
        }

        if (extension.Length >= 2)
        {
            paths.Add(Path.ChangeExtension(imagePath, extension + "w"));
        }

        paths.Add(Path.ChangeExtension(imagePath, ".wld"));
        return [.. paths.Distinct(StringComparer.Ordinal)];
    }

    /// <summary>Returns the sidecar name to write a world file under: the first of <see cref="SidecarPaths"/> (photo.jgw for photo.jpg).</summary>
    /// <param name="imagePath">The image's path.</param>
    /// <returns>The world file's path.</returns>
    public static string SidecarPath(string imagePath) => SidecarPaths(imagePath)[0];

    /// <summary>Returns the first of <see cref="SidecarPaths"/> that exists, or <see langword="null"/>; names are matched as the file system matches them.</summary>
    /// <param name="imagePath">The image's path.</param>
    /// <returns>The world file's path, or <see langword="null"/>.</returns>
    public static string? FindSidecar(string imagePath) => SidecarPaths(imagePath).FirstOrDefault(File.Exists);

    private static CorruptDataException Damaged(long offset, string problem) =>
        new("World file", offset, $"The world file is damaged: {problem}.");
}

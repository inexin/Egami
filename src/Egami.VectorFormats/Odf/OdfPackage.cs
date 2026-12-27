using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

using static Egami.VectorFormats.Odf.OdfNames;

namespace Egami.VectorFormats.Odf;

/// <summary>
/// An OpenDocument drawing read whole into memory within the context's limits (ODF 1.3 Part 2): a ZIP package with its
/// <c>mimetype</c>, manifest, <c>content.xml</c> and <c>styles.xml</c> and the files they name (pictures, embedded objects,
/// the thumbnail), or a flat XML document (FODG) holding all of it in one <c>office:document</c>. Moved from Egap's ODF
/// reader (same maintainer, MIT).
/// </summary>
internal sealed class OdfPackage
{
    /// <summary>The format name exceptions carry.</summary>
    public const string FormatName = "ODG";

    /// <summary>The most files a package may hold.</summary>
    public const int MaxEntries = 10_000;

    /// <summary>The most a file may inflate to, compared with its compressed size, once it is past a mebibyte.</summary>
    public const double MaxCompressionRatio = 1000;

    /// <summary>The most bytes a package's files may add up to, whatever the context allows.</summary>
    public const long MaxPackageBytes = 512L * 1024 * 1024;

    private readonly Dictionary<string, byte[]> _files = new(StringComparer.Ordinal);

    private readonly XmlNodeBudget _nodes;

    private OdfPackage(long limit)
    {
        Limit = limit;
        _nodes = new XmlNodeBudget(limit);
    }

    /// <summary>Gets the most bytes the package's files may add up to.</summary>
    public long Limit { get; }

    /// <summary>Gets the media type: the <c>mimetype</c> file's, the manifest's root entry's or the flat document's.</summary>
    public string? MediaType { get; private set; }

    /// <summary>Gets a value indicating whether this is a flat XML document, whose styles and content share one tree.</summary>
    public bool IsFlat { get; private set; }

    /// <summary>Gets the root of <c>content.xml</c>, or the flat document's.</summary>
    public XElement Content { get; private set; } = null!;

    /// <summary>Gets the root of <c>styles.xml</c>, or the flat document's; null when the package has none.</summary>
    public XElement? Styles { get; private set; }

    /// <summary>Gets the root of <c>settings.xml</c>, or the flat document's; null when the package has none.</summary>
    public XElement? Settings { get; private set; }

    /// <summary>Gets a value indicating whether the package was encrypted.</summary>
    public bool WasEncrypted { get; private set; }

    /// <summary>Reads an ODG, OTG or FODG file, decrypting an encrypted one with <paramref name="password"/>.</summary>
    /// <exception cref="CorruptDataException">Not an OpenDocument drawing, or broken.</exception>
    /// <exception cref="VectorPasswordException">Encrypted, and no password or not the right one was given.</exception>
    /// <exception cref="LimitExceededException">Past a limit.</exception>
    public static OdfPackage Read(byte[] bytes, SafetyLimits limits, string? password)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        OdfPackage package = new(Math.Min(limits.MaxTotalBytes, MaxPackageBytes));
        if (IsZip(bytes))
        {
            package.ReadZip(bytes, password, inner: false);
        }
        else
        {
            package.ReadFlat(bytes);
        }

        return package;
    }

    /// <summary>Returns whether the bytes start a ZIP file.</summary>
    public static bool IsZip(ReadOnlySpan<byte> head) => head is [0x50, 0x4B, 0x03, 0x04, ..];

    /// <summary>
    /// The media type an ODF package names in its first bytes (ODF 1.3 Part 2, 3.3: a stored, uncompressed first entry named
    /// <c>mimetype</c>), or null.
    /// </summary>
    public static string? MediaTypeOfZip(ReadOnlySpan<byte> head)
    {
        if (!IsZip(head) || head.Length < 38 || !head[30..38].SequenceEqual("mimetype"u8))
        {
            return null;
        }

        int extra = head[28] | (head[29] << 8);
        int size = head[18] | (head[19] << 8) | (head[20] << 16) | (head[21] << 24);
        int start = 38 + extra;
        if (size <= 0 || size > 200 || start + size > head.Length)
        {
            return null;
        }

        return Encoding.ASCII.GetString(head.Slice(start, size));
    }

    /// <summary>Returns whether the bytes start a flat ODF drawing: XML whose root is <c>office:document</c> of a graphics type.</summary>
    public static bool IsFlatDrawing(ReadOnlySpan<byte> head)
    {
        if (head is [0xEF, 0xBB, 0xBF, ..])
        {
            head = head[3..];
        }

        head = head.TrimStart(" \t\r\n"u8);
        return head.StartsWith("<"u8) && head.IndexOf("office:document"u8) >= 0
            && head.IndexOf("urn:oasis:names:tc:opendocument:xmlns:office:1.0"u8) >= 0
            && head.IndexOf("application/vnd.oasis.opendocument.graphics"u8) >= 0;
    }

    /// <summary>Returns whether a media type is an OpenDocument drawing's or drawing template's.</summary>
    public static bool IsDrawing(string? mediaType) => mediaType is GraphicsMediaType or GraphicsTemplateMediaType;

    /// <summary>The file at <paramref name="path"/> in the package (relative to its root, "./" and a leading "/" allowed), or null.</summary>
    public byte[]? GetFile(string path)
    {
        string name = NormalizePath(path);
        return name.Length > 0 && _files.TryGetValue(name, out byte[]? data) ? data : null;
    }

    /// <summary>A package path without "./", a leading "/" or "..", as the ZIP names it.</summary>
    public static string NormalizePath(string path)
    {
        List<string> parts = [];
        foreach (string part in path.Replace('\\', '/').Split('/'))
        {
            if (part is "" or ".")
            {
                continue;
            }

            if (part == "..")
            {
                if (parts.Count > 0)
                {
                    parts.RemoveAt(parts.Count - 1);
                }

                continue;
            }

            string unescaped;
            try
            {
                unescaped = Uri.UnescapeDataString(part);
            }
            catch (UriFormatException)
            {
                unescaped = part;
            }

            parts.Add(unescaped);
        }

        return string.Join('/', parts);
    }

    /// <summary>Parses XML within the package's limits: no DTD, no entities, no more characters than the limit.</summary>
    public XElement LoadXml(byte[] data, string name)
    {
        XmlReaderSettings settings = new()
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersFromEntities = 0,
            MaxCharactersInDocument = Limit,
            CloseInput = true,
        };

        try
        {
            using LimitedXmlReader reader = new(XmlReader.Create(new MemoryStream(data, writable: false), settings), _nodes);
            XDocument xml = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
            return xml.Root ?? throw Corrupt($"{name} has no root element.");
        }
        catch (XmlException e)
        {
            throw Corrupt($"{name} is not well-formed XML: {e.Message}", e);
        }
    }

    /// <summary>A corrupt-data exception for the drawing.</summary>
    public static CorruptDataException Corrupt(string problem, Exception? inner = null) => new(FormatName, -1, problem, inner);

    private void ReadZip(byte[] bytes, string? password, bool inner)
    {
        try
        {
            using ZipArchive zip = new(new MemoryStream(bytes, writable: false), ZipArchiveMode.Read);
            if (zip.Entries.Count > MaxEntries)
            {
                throw new LimitExceededException("MaxEntries", MaxEntries, zip.Entries.Count);
            }

            CheckClaimedLengths(zip, Limit);
            long total = 0;
            foreach (ZipArchiveEntry entry in zip.Entries)
            {
                if (entry.FullName.EndsWith('/'))
                {
                    continue;
                }

                if (entry.Length > 1024 * 1024 && entry.CompressedLength > 0 && (double)entry.Length / entry.CompressedLength > MaxCompressionRatio)
                {
                    throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), (long)(entry.CompressedLength * MaxCompressionRatio), entry.Length);
                }

                byte[] data = ReadEntry(entry, Limit - total);
                total += data.Length;
                _files.TryAdd(NormalizePath(entry.FullName), data);
            }
        }
        catch (InvalidDataException e)
        {
            throw Corrupt("the file is not a valid ZIP package: " + e.Message, e);
        }

        XElement? manifestRoot = GetFile("META-INF/manifest.xml") is { } manifestBytes ? LoadXml(manifestBytes, "META-INF/manifest.xml") : null;
        if (manifestRoot is not null && OdfEncryption.IsEncrypted(manifestRoot))
        {
            if (inner)
            {
                throw Corrupt("the encrypted package holds another encrypted package.");
            }

            OdfEncryption.Decrypt(_files, manifestRoot, password, Limit);
            WasEncrypted = true;

            // LibreOffice's whole-package encryption holds the real package, with its own manifest, in one file.
            if (_files.TryGetValue(OdfEncryption.EncryptedPackage, out byte[]? package))
            {
                _files.Clear();
                ReadZip(package, null, inner: true);
                return;
            }
        }

        if (_files.TryGetValue("mimetype", out byte[]? mimetype))
        {
            MediaType = Encoding.ASCII.GetString(mimetype).Trim();
        }
        else if (manifestRoot?.Elements(ManifestNs + "file-entry").FirstOrDefault(e => e.Attr(ManifestNs, "full-path") == "/") is { } root)
        {
            MediaType = root.Attr(ManifestNs, "media-type");
        }

        if (!IsDrawing(MediaType))
        {
            throw Corrupt(MediaType is null
                ? "the file is not an OpenDocument package: it has no mimetype."
                : $"the file is an OpenDocument package of type {MediaType}, not a drawing.");
        }

        Content = (GetFile("content.xml") is { } content ? LoadXml(content, "content.xml") : null)
            ?? throw Corrupt("the OpenDocument package has no content.xml.");
        Styles = GetFile("styles.xml") is { } styles ? LoadXml(styles, "styles.xml") : null;
        Settings = GetFile("settings.xml") is { } settings ? LoadXml(settings, "settings.xml") : null;
    }

    /// <summary>
    /// Refuses a package whose entries' headers claim more than <paramref name="room"/> bytes together: room is made for each
    /// entry by its claim before it is read, so the claims count, not only what the entries turn out to hold.
    /// </summary>
    internal static void CheckClaimedLengths(ZipArchive zip, long room)
    {
        long claimed = 0;
        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            if (!entry.FullName.EndsWith('/'))
            {
                claimed += Math.Min(entry.Length, long.MaxValue - claimed);
                if (claimed > room)
                {
                    throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), room, claimed);
                }
            }
        }
    }

    /// <summary>Inflates one entry, refusing more than <paramref name="room"/> bytes whatever its header claims.</summary>
    internal static byte[] ReadEntry(ZipArchiveEntry entry, long room)
    {
        if (entry.Length > room)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), room, entry.Length);
        }

        using Stream stream = entry.Open();
        using MemoryStream output = new((int)Math.Min(entry.Length, 64 * 1024 * 1024));
        byte[] buffer = new byte[81920];
        int read;
        while ((read = stream.Read(buffer)) > 0)
        {
            if (output.Length + read > room)
            {
                throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), room, output.Length + read);
            }

            output.Write(buffer, 0, read);
        }

        return output.ToArray();
    }

    private void ReadFlat(byte[] bytes)
    {
        if (bytes.LongLength > Limit)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), Limit, bytes.LongLength);
        }

        XElement root = LoadXml(bytes, "the flat document");
        if (root.Name != OfficeNs + "document")
        {
            throw Corrupt("the file is not an OpenDocument file: its root is not office:document.");
        }

        MediaType = root.Attr(OfficeNs, "mimetype");
        if (!IsDrawing(MediaType))
        {
            throw Corrupt($"the flat OpenDocument file is of type {MediaType ?? "(none)"}, not a drawing.");
        }

        IsFlat = true;
        Content = root;
        Styles = root;
        Settings = root;
    }
}

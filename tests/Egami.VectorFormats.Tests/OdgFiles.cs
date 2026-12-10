using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

using Egami.VectorFormats.Odf;

namespace Egami.VectorFormats.Tests;

/// <summary>How <see cref="OdgFiles.Encrypt"/> encrypts a package's files.</summary>
public enum OdgCipher
{
    /// <summary>AES-256-CBC, a SHA-256 start key and PBKDF2, as LibreOffice writes ODF 1.2 and later.</summary>
    AesCbc,

    /// <summary>Blowfish CFB with 64-bit feedback, a SHA-1 start key and PBKDF2, as OpenOffice.org wrote.</summary>
    Blowfish,

    /// <summary>AES-256-GCM over the whole package with Argon2id, as LibreOffice writes from 24.2.</summary>
    AesGcmArgon2id,
}

/// <summary>OpenDocument drawings built in code for the tests: flat files, packages, and encrypted packages.</summary>
internal static class OdgFiles
{
    /// <summary>The namespace declarations every test file's root carries.</summary>
    public const string Namespaces =
        "xmlns:office=\"urn:oasis:names:tc:opendocument:xmlns:office:1.0\" "
        + "xmlns:style=\"urn:oasis:names:tc:opendocument:xmlns:style:1.0\" "
        + "xmlns:text=\"urn:oasis:names:tc:opendocument:xmlns:text:1.0\" "
        + "xmlns:draw=\"urn:oasis:names:tc:opendocument:xmlns:drawing:1.0\" "
        + "xmlns:fo=\"urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0\" "
        + "xmlns:xlink=\"http://www.w3.org/1999/xlink\" "
        + "xmlns:svg=\"urn:oasis:names:tc:opendocument:xmlns:svg-compatible:1.0\" "
        + "xmlns:presentation=\"urn:oasis:names:tc:opendocument:xmlns:presentation:1.0\" "
        + "xmlns:dr3d=\"urn:oasis:names:tc:opendocument:xmlns:dr3d:1.0\" "
        + "xmlns:table=\"urn:oasis:names:tc:opendocument:xmlns:table:1.0\" "
        + "xmlns:loext=\"urn:org:documentfoundation:names:experimental:office:xmlns:loext:1.0\"";

    /// <summary>A page layout of 100 by 50 mm and a master page using it, for small test pages.</summary>
    public const string SmallPage =
        "<office:automatic-styles><style:page-layout style:name=\"PM1\"><style:page-layout-properties fo:page-width=\"100mm\" fo:page-height=\"50mm\" fo:margin-left=\"0mm\" fo:margin-top=\"0mm\" fo:margin-right=\"0mm\" fo:margin-bottom=\"0mm\"/></style:page-layout></office:automatic-styles>"
        + "<office:master-styles><style:master-page style:name=\"Default\" style:page-layout-name=\"PM1\"/></office:master-styles>";

    /// <summary>A flat drawing (.fodg) with <paramref name="pages"/> as the office:drawing's content.</summary>
    public static byte[] Flat(string pages, string styles = "", string automatic = "", string masters = "")
    {
        string xml = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>"
            + $"<office:document {Namespaces} office:version=\"1.3\" office:mimetype=\"application/vnd.oasis.opendocument.graphics\">"
            + $"<office:styles>{styles}</office:styles>"
            + "<office:automatic-styles><style:page-layout style:name=\"PM1\"><style:page-layout-properties fo:page-width=\"100mm\" fo:page-height=\"50mm\" fo:margin-left=\"0mm\" fo:margin-top=\"0mm\" fo:margin-right=\"0mm\" fo:margin-bottom=\"0mm\"/></style:page-layout>"
            + automatic + "</office:automatic-styles>"
            + $"<office:master-styles><style:master-page style:name=\"Default\" style:page-layout-name=\"PM1\">{masters}</style:master-page></office:master-styles>"
            + $"<office:body><office:drawing>{pages}</office:drawing></office:body></office:document>";
        return Encoding.UTF8.GetBytes(xml);
    }

    /// <summary>A flat drawing with one page holding <paramref name="shapes"/>, and graphic styles in <paramref name="automatic"/>.</summary>
    public static byte[] FlatPage(string shapes, string automatic = "", string styles = "") =>
        Flat($"<draw:page draw:name=\"page1\" draw:master-page-name=\"Default\">{shapes}</draw:page>", styles, automatic);

    /// <summary>
    /// An .odg package: content.xml with <paramref name="pages"/>, styles.xml with the small page layout and
    /// <paramref name="styles"/>, and more files.
    /// </summary>
    public static byte[] Package(string pages, string styles = "", string automatic = "", IReadOnlyDictionary<string, byte[]>? files = null, string mediaType = OdfNames.GraphicsMediaType, string layers = "")
    {
        Dictionary<string, byte[]> all = new(StringComparer.Ordinal)
        {
            ["content.xml"] = Encoding.UTF8.GetBytes(
                $"<?xml version=\"1.0\" encoding=\"UTF-8\"?><office:document-content {Namespaces} office:version=\"1.3\">"
                + $"<office:automatic-styles>{automatic}</office:automatic-styles>"
                + $"<office:body><office:drawing>{pages}</office:drawing></office:body></office:document-content>"),
            ["styles.xml"] = Encoding.UTF8.GetBytes(
                $"<?xml version=\"1.0\" encoding=\"UTF-8\"?><office:document-styles {Namespaces} office:version=\"1.3\">"
                + $"<office:styles>{styles}</office:styles>"
                + "<office:automatic-styles><style:page-layout style:name=\"PM1\"><style:page-layout-properties fo:page-width=\"100mm\" fo:page-height=\"50mm\" fo:margin-left=\"0mm\" fo:margin-top=\"0mm\" fo:margin-right=\"0mm\" fo:margin-bottom=\"0mm\"/></style:page-layout></office:automatic-styles>"
                + $"<office:master-styles>{layers}<style:master-page style:name=\"Default\" style:page-layout-name=\"PM1\"/></office:master-styles></office:document-styles>"),
        };

        if (files is not null)
        {
            foreach ((string name, byte[] data) in files)
            {
                all[name] = data;
            }
        }

        return Zip(mediaType, all);
    }

    /// <summary>A ZIP package: the stored mimetype first, then a manifest listing the files, then the files.</summary>
    public static byte[] Zip(string mediaType, IReadOnlyDictionary<string, byte[]> files, string? manifest = null)
    {
        using MemoryStream output = new();
        using (ZipArchive zip = new(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write(zip, "mimetype", Encoding.ASCII.GetBytes(mediaType), CompressionLevel.NoCompression);
            manifest ??= "<?xml version=\"1.0\" encoding=\"UTF-8\"?><manifest:manifest xmlns:manifest=\"urn:oasis:names:tc:opendocument:xmlns:manifest:1.0\" manifest:version=\"1.3\">"
                + $"<manifest:file-entry manifest:full-path=\"/\" manifest:media-type=\"{mediaType}\"/>"
                + string.Concat(files.Keys.Select(k => $"<manifest:file-entry manifest:full-path=\"{k}\" manifest:media-type=\"\"/>"))
                + "</manifest:manifest>";
            Write(zip, "META-INF/manifest.xml", Encoding.UTF8.GetBytes(manifest), CompressionLevel.Optimal);
            foreach ((string name, byte[] data) in files)
            {
                Write(zip, name, data, CompressionLevel.Optimal);
            }
        }

        return output.ToArray();
    }


    /// <summary>Encrypts the content and styles of a package made by <see cref="Package"/>.</summary>
    public static byte[] Encrypt(IReadOnlyDictionary<string, byte[]> files, string password, OdgCipher cipher, string mediaType = OdfNames.GraphicsMediaType)
    {
        if (cipher == OdgCipher.AesGcmArgon2id)
        {
            return EncryptWhole(Zip(mediaType, files), password, mediaType);
        }

        StringBuilder manifest = new();
        manifest.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?><manifest:manifest xmlns:manifest=\"urn:oasis:names:tc:opendocument:xmlns:manifest:1.0\" manifest:version=\"1.3\">");
        manifest.Append(CultureInfo.InvariantCulture, $"<manifest:file-entry manifest:full-path=\"/\" manifest:media-type=\"{mediaType}\"/>");
        Dictionary<string, byte[]> encrypted = new(StringComparer.Ordinal);
        foreach ((string name, byte[] data) in files)
        {
            byte[] compressed = Deflate(data);
            byte[] salt = RandomNumberGenerator.GetBytes(16);
            if (cipher == OdgCipher.AesCbc)
            {
                byte[] iv = RandomNumberGenerator.GetBytes(16);
                byte[] key = Rfc2898DeriveBytes.Pbkdf2(SHA256.HashData(Encoding.UTF8.GetBytes(password)), salt, 1000, HashAlgorithmName.SHA1, 32);
                using Aes aes = Aes.Create();
                aes.Key = key;
                encrypted[name] = aes.EncryptCbc(compressed, iv, PaddingMode.PKCS7);
                manifest.Append($"<manifest:file-entry manifest:full-path=\"{name}\" manifest:media-type=\"text/xml\" manifest:size=\"{data.Length}\">"
                    + $"<manifest:encryption-data manifest:checksum-type=\"urn:oasis:names:tc:opendocument:xmlns:manifest:1.0#sha256-1k\" manifest:checksum=\"{Convert.ToBase64String(SHA256.HashData(compressed.AsSpan(0, Math.Min(1024, compressed.Length))))}\">"
                    + $"<manifest:algorithm manifest:algorithm-name=\"http://www.w3.org/2001/04/xmlenc#aes256-cbc\" manifest:initialisation-vector=\"{Convert.ToBase64String(iv)}\"/>"
                    + "<manifest:start-key-generation manifest:start-key-generation-name=\"http://www.w3.org/2000/09/xmldsig#sha256\" manifest:key-size=\"32\"/>"
                    + $"<manifest:key-derivation manifest:key-derivation-name=\"PBKDF2\" manifest:key-size=\"32\" manifest:iteration-count=\"1000\" manifest:salt=\"{Convert.ToBase64String(salt)}\"/>"
                    + "</manifest:encryption-data></manifest:file-entry>");
            }
            else
            {
                byte[] iv = RandomNumberGenerator.GetBytes(8);
#pragma warning disable CA5350 // ODF's legacy encryption: this builds old files to read.
                byte[] key = Rfc2898DeriveBytes.Pbkdf2(SHA1.HashData(Encoding.UTF8.GetBytes(password)), salt, 1024, HashAlgorithmName.SHA1, 16);
                byte[] checksum = SHA1.HashData(compressed.AsSpan(0, Math.Min(1024, compressed.Length)));
#pragma warning restore CA5350
                byte[] cipherText = (byte[])compressed.Clone();
                new Blowfish(key).EncryptCfb64(iv, cipherText);
                encrypted[name] = cipherText;
                manifest.Append($"<manifest:file-entry manifest:full-path=\"{name}\" manifest:media-type=\"text/xml\" manifest:size=\"{data.Length}\">"
                    + $"<manifest:encryption-data manifest:checksum-type=\"SHA1/1K\" manifest:checksum=\"{Convert.ToBase64String(checksum)}\">"
                    + $"<manifest:algorithm manifest:algorithm-name=\"Blowfish CFB\" manifest:initialisation-vector=\"{Convert.ToBase64String(iv)}\"/>"
                    + $"<manifest:key-derivation manifest:key-derivation-name=\"PBKDF2\" manifest:iteration-count=\"1024\" manifest:salt=\"{Convert.ToBase64String(salt)}\"/>"
                    + "</manifest:encryption-data></manifest:file-entry>");
            }
        }

        manifest.Append("</manifest:manifest>");
        return ZipRaw(mediaType, encrypted, manifest.ToString());
    }

    /// <summary>The files of a package made by <see cref="Package"/>, to encrypt.</summary>
    public static Dictionary<string, byte[]> Unzip(byte[] package)
    {
        Dictionary<string, byte[]> files = new(StringComparer.Ordinal);
        using ZipArchive zip = new(new MemoryStream(package), ZipArchiveMode.Read);
        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            if (entry.FullName is "mimetype" or "META-INF/manifest.xml")
            {
                continue;
            }

            using Stream stream = entry.Open();
            using MemoryStream copy = new();
            stream.CopyTo(copy);
            files[entry.FullName] = copy.ToArray();
        }

        return files;
    }

    private static byte[] EncryptWhole(byte[] package, string password, string mediaType)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        byte[] iv = RandomNumberGenerator.GetBytes(12);

        // Small Argon2id costs, so the test runs fast; LibreOffice asks for 64 MiB three times.
        byte[] key = Argon2id.Hash(SHA256.HashData(Encoding.UTF8.GetBytes(password)), salt, 1, 64, 1, 32);
        byte[] compressed = Deflate(package);
        byte[] encrypted = new byte[12 + compressed.Length + 16];
        iv.CopyTo(encrypted, 0);
        using (AesGcm gcm = new(key, 16))
        {
            gcm.Encrypt(iv, compressed, encrypted.AsSpan(12, compressed.Length), encrypted.AsSpan(12 + compressed.Length));
        }

        string manifest = "<?xml version=\"1.0\" encoding=\"UTF-8\"?><manifest:manifest xmlns:manifest=\"urn:oasis:names:tc:opendocument:xmlns:manifest:1.0\" xmlns:loext=\"urn:org:documentfoundation:names:experimental:office:xmlns:loext:1.0\" manifest:version=\"1.4\">"
            + $"<manifest:file-entry manifest:full-path=\"encrypted-package\" manifest:media-type=\"{mediaType}\" manifest:size=\"{package.Length}\"><manifest:encryption-data>"
            + $"<manifest:algorithm manifest:algorithm-name=\"http://www.w3.org/2009/xmlenc11#aes256-gcm\" manifest:initialisation-vector=\"{Convert.ToBase64String(iv)}\"/>"
            + "<manifest:start-key-generation manifest:start-key-generation-name=\"http://www.w3.org/2001/04/xmlenc#sha256\" manifest:key-size=\"32\"/>"
            + $"<manifest:key-derivation manifest:key-derivation-name=\"urn:org:documentfoundation:names:experimental:office:manifest:argon2id\" loext:argon2-iterations=\"1\" loext:argon2-memory=\"64\" loext:argon2-lanes=\"1\" manifest:salt=\"{Convert.ToBase64String(salt)}\" manifest:key-size=\"32\"/>"
            + "</manifest:encryption-data></manifest:file-entry></manifest:manifest>";
        return ZipRaw(mediaType, new Dictionary<string, byte[]> { ["encrypted-package"] = encrypted }, manifest);
    }

    private static byte[] ZipRaw(string mediaType, Dictionary<string, byte[]> files, string manifest)
    {
        using MemoryStream output = new();
        using (ZipArchive zip = new(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write(zip, "mimetype", Encoding.ASCII.GetBytes(mediaType), CompressionLevel.NoCompression);
            Write(zip, "META-INF/manifest.xml", Encoding.UTF8.GetBytes(manifest), CompressionLevel.Optimal);
            foreach ((string name, byte[] data) in files)
            {
                Write(zip, name, data, CompressionLevel.NoCompression);
            }
        }

        return output.ToArray();
    }

    private static byte[] Deflate(byte[] data)
    {
        using MemoryStream output = new();
        using (DeflateStream deflate = new(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            deflate.Write(data);
        }

        return output.ToArray();
    }

    private static void Write(ZipArchive zip, string name, byte[] data, CompressionLevel level)
    {
        using Stream stream = zip.CreateEntry(name, level).Open();
        stream.Write(data);
    }
}

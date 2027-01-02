using System.Text;

namespace Egami.Svg.Resolving;

/// <summary>
/// Opens what a document refers to (question 6): data: URIs (base64 or percent-encoded) always; any other URI, resolved
/// against the base URI, only through <see cref="SvgLoadOptions.Resolver"/>. Egami never opens a file or a connection itself.
/// What a resolver returns is read up to the context's MaxTotalBytes.
/// </summary>
internal static class SvgResources
{
    public static byte[]? Open(string href, SvgLoadOptions options, out Uri? location, out string? problem)
    {
        location = null;
        problem = null;
        string trimmed = href.Trim();
        if (trimmed.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            byte[]? data = DataUri(trimmed, options.EffectiveContext.Limits.MaxTotalBytes);
            problem = data is null ? "the data: URI cannot be read" : null;
            return data;
        }

        if (options.Resolver is not Func<Uri, Stream?> resolver)
        {
            problem = "no resolver allows files outside the document (SvgLoadOptions.Resolver)";
            return null;
        }

        if (!Uri.TryCreate(trimmed, UriKind.RelativeOrAbsolute, out Uri? uri))
        {
            problem = "it is not a URI";
            return null;
        }

        if (!uri.IsAbsoluteUri)
        {
            if (options.BaseUri is not Uri baseUri || !Uri.TryCreate(baseUri, uri, out uri))
            {
                problem = "it is relative and the document has no base URI";
                return null;
            }
        }

        location = uri;
        Stream? stream;
        try
        {
            stream = resolver(uri);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            problem = "the resolver could not open it: " + e.Message;
            return null;
        }

        if (stream is null)
        {
            problem = "the resolver refused it";
            return null;
        }

        using (stream)
        {
            long limit = options.EffectiveContext.Limits.MaxTotalBytes;
            using MemoryStream copy = new();
            byte[] buffer = new byte[81920];
            int n;
            while ((n = stream.Read(buffer)) > 0)
            {
                if (copy.Length + n > limit)
                {
                    throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), limit, copy.Length + n);
                }

                copy.Write(buffer, 0, n);
            }

            return copy.ToArray();
        }
    }

    /// <summary>Decodes a data: URI's bytes: base64 when marked so (whitespace allowed), else percent-encoded text.</summary>
    public static byte[]? DataUri(string uri, long limit)
    {
        int comma = uri.IndexOf(',', StringComparison.Ordinal);
        if (comma < 0)
        {
            return null;
        }

        ReadOnlySpan<char> header = uri.AsSpan(5, comma - 5);
        ReadOnlySpan<char> body = uri.AsSpan(comma + 1);
        if (body.Length > limit * 2)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), limit, body.Length / 2);
        }

        if (header.EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
        {
            // Percent-escaped base64 (%2B for +) shows up in some files. White space may fold a line anywhere, inside an
            // escape too, and may itself be escaped (%0A).
            string text = WithoutSpaces(body);
            if (text.Contains('%', StringComparison.Ordinal))
            {
                text = WithoutSpaces(Uri.UnescapeDataString(text));
            }

            int padding = text.Length % 4;
            if (padding != 0)
            {
                text += new string('=', 4 - padding);
            }

            byte[] result = new byte[text.Length * 3 / 4];
            return Convert.TryFromBase64String(text, result, out int written) ? result[..written] : null;
        }

        return PercentDecode(body);
    }

    private static string WithoutSpaces(ReadOnlySpan<char> text)
    {
        StringBuilder clean = new(text.Length);
        foreach (char c in text)
        {
            if (!char.IsWhiteSpace(c))
            {
                clean.Append(c);
            }
        }

        return clean.ToString();
    }

    /// <summary>
    /// The bytes of percent-encoded text (RFC 3986 section 2.1): each %XX is that byte, whatever it is, and other characters are
    /// their UTF-8 bytes. A % that starts no escape stays as it is.
    /// </summary>
    private static byte[] PercentDecode(ReadOnlySpan<char> body)
    {
        byte[] bytes = new byte[Encoding.UTF8.GetByteCount(body)];
        int n = Encoding.UTF8.GetBytes(body, bytes);
        int write = 0;
        for (int read = 0; read < n; read++)
        {
            byte b = bytes[read];
            if (b == '%' && read + 2 < n && char.IsAsciiHexDigit((char)bytes[read + 1]) && char.IsAsciiHexDigit((char)bytes[read + 2]))
            {
                b = (byte)((HexValue((char)bytes[read + 1]) << 4) | HexValue((char)bytes[read + 2]));
                read += 2;
            }

            bytes[write++] = b;
        }

        return write == bytes.Length ? bytes : bytes[..write];
    }

    private static int HexValue(char c) => c <= '9' ? c - '0' : (c | 0x20) - 'a' + 10;

    /// <summary>Whether bytes look like SVG (markup, or gzip, which raster formats never start with) rather than a raster.</summary>
    public static bool LooksLikeSvg(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 2 && data[0] == 0x1F && data[1] == 0x8B)
        {
            return true;
        }

        // UTF-16 with a byte order mark: the first unit that is not white space, in its byte order.
        bool little = data.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]);
        if (little || data.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
        {
            for (int i = 2; i + 1 < data.Length; i += 2)
            {
                int unit = little ? data[i] | (data[i + 1] << 8) : (data[i] << 8) | data[i + 1];
                if (unit is not (' ' or '\t' or '\r' or '\n'))
                {
                    return unit == '<';
                }
            }

            return false;
        }

        if (data.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            data = data[3..];
        }

        foreach (byte b in data)
        {
            if (b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            {
                continue;
            }

            return b == (byte)'<';
        }

        return false;
    }
}

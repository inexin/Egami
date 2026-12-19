namespace Egami.Formats.Extended.Sixel;

/// <summary>
/// Recognizes Sixel: after up to 4 KB of white space and other escape sequences (cursor moves, modes, window titles, which a
/// terminal capture carries), a device control string whose parameters end in <c>q</c>.
/// </summary>
internal static class SixelSignature
{
    private static readonly System.Buffers.SearchValues<byte> StringEnds = System.Buffers.SearchValues.Create((byte)0x07, (byte)0x9C, (byte)0x1B);

    private static readonly System.Buffers.SearchValues<byte> ParameterBytes = System.Buffers.SearchValues.Create("0123456789;"u8);

    /// <summary>The bytes that may come before the string, and room for its introducer and parameters.</summary>
    internal const int Length = 4096 + 64;

    internal static bool Matches(ReadOnlySpan<byte> header)
    {
        int i = 0;
        while (i < header.Length && i <= 4096)
        {
            byte b = header[i];
            if (b == 0x90)
            {
                return IsSixel(header[(i + 1)..]);
            }

            if (b is 0x20 or (>= 0x09 and <= 0x0D))
            {
                i++;
            }
            else if (b == 0x9B)
            {
                i = EndOfControlSequence(header, i + 1);
            }
            else if (b == 0x9D)
            {
                i = EndOfString(header, i + 1);
            }
            else if (b == 0x1B && i + 1 < header.Length)
            {
                byte next = header[i + 1];
                if (next == 'P')
                {
                    if (IsSixel(header[(i + 2)..]))
                    {
                        return true;
                    }

                    i = EndOfString(header, i + 2);
                }
                else if (next is (byte)']' or (byte)'_' or (byte)'^' or (byte)'X')
                {
                    i = EndOfString(header, i + 2);
                }
                else if (next == '[')
                {
                    i = EndOfControlSequence(header, i + 2);
                }
                else
                {
                    // ESC, any intermediates (0x20-0x2F), then one final byte; a string terminator is one of these.
                    int at = i + 1;
                    while (at < header.Length && header[at] is >= 0x20 and <= 0x2F)
                    {
                        at++;
                    }

                    i = at + 1;
                }
            }
            else
            {
                return false;
            }
        }

        return false;
    }

    private static bool IsSixel(ReadOnlySpan<byte> parameters)
    {
        int end = parameters.IndexOfAnyExcept(ParameterBytes);
        return end >= 0 && parameters[end] == 'q';
    }

    private static int EndOfControlSequence(ReadOnlySpan<byte> header, int i)
    {
        while (i < header.Length && header[i] is >= 0x20 and <= 0x3F)
        {
            i++;
        }

        return i + 1;
    }

    /// <summary>Returns where an operating system command or another string ends: after BEL or 0x9C, or at an ESC.</summary>
    private static int EndOfString(ReadOnlySpan<byte> header, int i)
    {
        int end = header[Math.Min(i, header.Length)..].IndexOfAny(StringEnds);
        if (end < 0)
        {
            return header.Length;
        }

        int at = i + end;
        return header[at] == 0x1B ? at : at + 1;
    }
}

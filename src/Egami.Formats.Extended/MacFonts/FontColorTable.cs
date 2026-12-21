using System;
using System.Collections.Generic;

using Egami.Formats.Extended.MacGraphics;

namespace Egami.Formats.Extended.MacFonts;

/// <summary>A colour entry in a font colour table (<c>'fctb'</c>).</summary>
/// <param name="Value">The pixel value this colour represents.</param>
/// <param name="Red">The red component, 16 bits per channel.</param>
/// <param name="Green">The green component, 16 bits per channel.</param>
/// <param name="Blue">The blue component, 16 bits per channel.</param>
internal readonly record struct FontColorEntry(int Value, ushort Red, ushort Green, ushort Blue);

/// <summary>Reads a font colour table (<c>'fctb'</c>, of the same ID as its <c>'NFNT'</c>).</summary>
internal static class FontColorTable
{
    /// <summary>The (pixel value, red, green, blue) entries, 16 bits per component; empty under 8 bytes.</summary>
    public static IReadOnlyList<FontColorEntry> Read(ReadOnlyMemory<byte> data)
    {
        var reader = new BigEndianReader(data);
        return Read(reader);
    }

    /// <summary>Reads entries from the reader's current position and advances it past the table.</summary>
    public static IReadOnlyList<FontColorEntry> Read(BigEndianReader reader)
    {
        var entries = new List<FontColorEntry>();
        if (reader.Remaining < 8)
        {
            return entries;
        }

        reader.Skip(6);
        var count = reader.ReadInt16() + 1;
        for (var i = 0; i < count && reader.Remaining >= 8; i++)
        {
            entries.Add(new FontColorEntry(reader.ReadInt16(), reader.ReadUInt16(), reader.ReadUInt16(), reader.ReadUInt16()));
        }
        return entries;
    }
}

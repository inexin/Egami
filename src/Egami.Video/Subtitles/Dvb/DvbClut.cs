using Egami.Pixels;

namespace Egami.Video.Subtitles.Dvb;

/// <summary>
/// A CLUT family (EN 300 743 7.2.4): the 4, 16 and 256 entry tables a region's pixels index, each with its default contents
/// (clause 10) until a CLUT definition segment changes entries.
/// </summary>
internal sealed class DvbClut
{
    private readonly Rgba8[]?[] _tables = new Rgba8[]?[3];

    // The alternative CLUTs (7.2.8) for HDR video, PQ then HLG: 256 entries each, replaced and never changed.
    private Rgba16[]? _pq, _hlg;

    // Which tables a cue already draws with: they are copied before they change.
    private int _shared;

    /// <summary>Gets the table of a region depth, 1 (4 entries), 2 (16) or 3 (256), for a cue to keep.</summary>
    public Rgba8[] Share(int depth)
    {
        _shared |= 1 << (depth - 1);
        return Table(depth);
    }

    /// <summary>Gets the alternative table for a transfer characteristics code point, 16 (PQ) or 18 (HLG), if one was sent.</summary>
    public Rgba16[]? Alternative(int transfer) => transfer == 16 ? _pq : _hlg;

    public void SetAlternative(int transfer, Rgba16[] table)
    {
        Rgba16[]? before = Alternative(transfer);
        if (before is not null && before.AsSpan().SequenceEqual(table))
        {
            return;
        }

        if (transfer == 16)
        {
            _pq = table;
        }
        else
        {
            _hlg = table;
        }
    }

    public void Set(int depth, int entry, Rgba8 color)
    {
        Rgba8[] table = Table(depth);
        if (entry >= table.Length || table[entry] == color)
        {
            return;
        }

        if ((_shared & 1 << (depth - 1)) != 0)
        {
            _tables[depth - 1] = table = [.. table];
            _shared &= ~(1 << (depth - 1));
        }

        table[entry] = color;
    }

    private Rgba8[] Table(int depth) => _tables[depth - 1] ??= Defaults(depth);

    private static Rgba8[] Defaults(int depth)
    {
        if (depth == 1)
        {
            return [default, new Rgba8(255, 255, 255, 255), new Rgba8(0, 0, 0, 255), new Rgba8(128, 128, 128, 255)];
        }

        Rgba8[] table = new Rgba8[depth == 2 ? 16 : 256];
        for (int i = 1; i < table.Length; i++)
        {
            // Bits 0 to 2 are red, green and blue (b4..b2, or b8..b6 of clause 10's tables, first bit b1).
            int r = i & 1, g = i >> 1 & 1, b = i >> 2 & 1;
            if (depth == 2)
            {
                int level = i < 8 ? 255 : 128;
                table[i] = new Rgba8((byte)(r * level), (byte)(g * level), (byte)(b * level), 255);
                continue;
            }

            int highR = i >> 4 & 1, highG = i >> 5 & 1, highB = i >> 6 & 1;
            table[i] = (i & 0x88) switch
            {
                // The first eight are primaries at a quarter opacity; the rest of the block is opaque thirds.
                0x00 when i < 8 => new Rgba8((byte)(r * 255), (byte)(g * 255), (byte)(b * 255), 64),
                0x00 => Thirds(255),
                0x08 => Thirds(128),
                0x80 => Sixths(3),
                _ => Sixths(0),
            };

            Rgba8 Thirds(int alpha) =>
                new((byte)((r * 85) + (highR * 170)), (byte)((g * 85) + (highG * 170)), (byte)((b * 85) + (highB * 170)), (byte)alpha);

            // Steps of 16.7 % and 33.3 %, above 50 % white or above black.
            Rgba8 Sixths(int above) =>
                new(Sixth(above + r + (2 * highR)), Sixth(above + g + (2 * highG)), Sixth(above + b + (2 * highB)), 255);

            static byte Sixth(int count) => (byte)(((count * 255) + 3) / 6);
        }

        return table;
    }
}

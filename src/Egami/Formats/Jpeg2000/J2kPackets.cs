using System.Numerics;
using System.Runtime.InteropServices;

namespace Egami.Formats.Jpeg2000;

/// <summary>Reads packet header bits (T.800 B.10.1): most significant first, with a 0 bit stuffed after every 0xFF byte.</summary>
internal ref struct J2kBitReader
{
    private readonly ReadOnlySpan<byte> _data;
    private int _position;
    private int _byte;
    private int _bits;
    private bool _afterFF;

    internal J2kBitReader(ReadOnlySpan<byte> data, int position)
    {
        _data = data;
        _position = position;
    }

    /// <summary>Gets the offset of the next whole byte.</summary>
    internal readonly int Position => _position;

    /// <summary>Gets whether a bit was asked for past the end of the data.</summary>
    internal bool Overrun { get; private set; }

    internal int Bit()
    {
        if (_bits == 0)
        {
            int b;
            if (_position < _data.Length)
            {
                b = _data[_position];
            }
            else
            {
                b = 0;
                Overrun = true;
            }

            _position++;
            _bits = _afterFF ? 7 : 8;
            _afterFF = b == 0xFF;
            _byte = b;
        }

        _bits--;
        return (_byte >> _bits) & 1;
    }

    internal int Bits(int count)
    {
        int value = 0;
        for (int i = 0; i < count; i++)
        {
            value = (value << 1) | Bit();
        }

        return value;
    }

    /// <summary>Skips to the byte boundary that ends a packet header, taking the byte after a final 0xFF, which holds its stuffed bit.</summary>
    internal void Align()
    {
        _bits = 0;
        if (_afterFF)
        {
            _position++;
            _afterFF = false;
        }
    }
}

/// <summary>
/// Tier 2 of the JPEG 2000 decoder (T.800 Annex B): builds a tile's resolutions, subbands, precincts and code-blocks, walks its
/// packets in progression order and hands each code-block the bytes of its coding passes.
/// </summary>
internal sealed class J2kTier2
{
    private readonly J2kCodestream _stream;
    private readonly J2kTileData _tile;
    private readonly J2kTileComponent[] _components;
    private readonly int _keepLayers;
    private readonly int _tx0;
    private readonly int _ty0;
    private readonly int _tx1;
    private readonly int _ty1;

    private ReadOnlyMemory<byte> _data;
    private int _position;
    private ReadOnlyMemory<byte> _headers;
    private int _headerPosition;
    private bool _packed;

    // Per packet: each included code-block's new segment pieces, as block, segment, passes and length.
    private readonly List<(J2kCodeBlock Block, int Segment, int Passes, int Length)> _pending = [];

    internal J2kTier2(J2kCodestream stream, J2kTileData tile, int keepLayers)
    {
        _stream = stream;
        _tile = tile;
        _keepLayers = keepLayers;
        (_tx0, _ty0, _tx1, _ty1) = stream.TileRect(tile.Index);
        _components = new J2kTileComponent[stream.Components.Length];
        for (int c = 0; c < _components.Length; c++)
        {
            _components[c] = Build(c);
        }
    }

    internal J2kTileComponent[] Components => _components;

    /// <summary>Gets whether the tile's data ended before its last packet.</summary>
    internal bool Truncated { get; private set; }

    /// <summary>Gets the number of packets read.</summary>
    internal int PacketCount { get; private set; }

    private J2kTileComponent Build(int c)
    {
        J2kComponent component = _stream.Components[c];
        J2kCodingStyle style = _stream.CodingStyle(_tile, c);
        J2kQuantization quantization = _stream.Quantization(_tile, c);
        J2kTileComponent tc = new()
        {
            X0 = CeilDiv(_tx0, component.Dx),
            Y0 = CeilDiv(_ty0, component.Dy),
            X1 = CeilDiv(_tx1, component.Dx),
            Y1 = CeilDiv(_ty1, component.Dy),
            Style = style,
            Quantization = quantization,
            RoiShift = _stream.RoiShift(_tile, c),
        };
        int levels = style.Levels;
        if (quantization.Style != 1 && quantization.Bands.Length < 1 + (3 * levels))
        {
            throw new InvalidDataException($"The quantization of component {c} gives {quantization.Bands.Length} step sizes for {1 + (3 * levels)} subbands.");
        }

        tc.Resolutions = new J2kResolution[levels + 1];
        for (int r = 0; r <= levels; r++)
        {
            int nb = levels - r;
            J2kResolution res = new()
            {
                X0 = CeilShift(tc.X0, nb),
                Y0 = CeilShift(tc.Y0, nb),
                X1 = CeilShift(tc.X1, nb),
                Y1 = CeilShift(tc.Y1, nb),
            };
            (res.PrecinctWidth, res.PrecinctHeight) = style.PrecinctSizes[r];
            if (res.Width > 0 && res.Height > 0)
            {
                res.PrecinctsWide = CeilShift(res.X1, res.PrecinctWidth) - (res.X0 >> res.PrecinctWidth);
                res.PrecinctsHigh = CeilShift(res.Y1, res.PrecinctHeight) - (res.Y0 >> res.PrecinctHeight);
            }

            if (r == 0)
            {
                res.Bands = [Band(tc, component, 0, levels, 0, levels)];
            }
            else
            {
                J2kResolution lower = tc.Resolutions[r - 1];
                res.Bands = new J2kBand[3];
                for (int o = 1; o <= 3; o++)
                {
                    J2kBand band = Band(tc, component, o, nb + 1, (3 * (r - 1)) + o, levels);
                    band.BufferX = (o & 1) != 0 ? lower.Width : 0;
                    band.BufferY = o >= 2 ? lower.Height : 0;
                    res.Bands[o - 1] = band;
                }
            }

            tc.Resolutions[r] = res;
        }

        return tc;
    }

    /// <summary>Builds subband <paramref name="orientation"/> at decomposition level <paramref name="level"/> (B-15).</summary>
    private static J2kBand Band(J2kTileComponent tc, J2kComponent component, int orientation, int level, int index, int levels)
    {
        int xob = orientation & 1;
        int yob = orientation >> 1;
        J2kBand band = new()
        {
            Orientation = orientation,
            Index = index,
        };
        if (orientation == 0)
        {
            band.X0 = CeilShift(tc.X0, level);
            band.Y0 = CeilShift(tc.Y0, level);
            band.X1 = CeilShift(tc.X1, level);
            band.Y1 = CeilShift(tc.Y1, level);
        }
        else
        {
            long half = 1L << (level - 1);
            band.X0 = (int)CeilDiv(tc.X0 - (half * xob), 1L << level);
            band.Y0 = (int)CeilDiv(tc.Y0 - (half * yob), 1L << level);
            band.X1 = (int)CeilDiv(tc.X1 - (half * xob), 1L << level);
            band.Y1 = (int)CeilDiv(tc.Y1 - (half * yob), 1L << level);
        }

        (int exponent, int mantissa) = tc.Quantization.Band(index, levels);
        band.MagnitudePlanes = tc.Quantization.GuardBits + exponent - 1;
        if (tc.Style.Reversible)
        {
            band.Step = 1;
        }
        else
        {
            int gain = orientation == 0 ? 0 : orientation == 3 ? 2 : 1;
            band.Step = (float)(Math.Pow(2, component.Precision + gain - exponent) * (1 + (mantissa / 2048.0)));
        }

        return band;
    }

    /// <summary>Builds precinct <paramref name="k"/>'s code-block grids and tag trees in each band of a resolution.</summary>
    private static J2kPrecinctBand[] Precinct(J2kTileComponent tc, int r, int k)
    {
        J2kPrecinctBand[] bands = new J2kPrecinctBand[tc.Resolutions[r].Bands.Length];
        for (int b = 0; b < bands.Length; b++)
        {
            (long x0, long y0, long x1, long y1, int xcb, int ycb) = PrecinctRect(tc, r, k, b);
            bands[b] = x0 >= x1 || y0 >= y1
                ? new J2kPrecinctBand(0, 0)
                : new J2kPrecinctBand((int)(((x1 - 1) >> xcb) - (x0 >> xcb) + 1), (int)(((y1 - 1) >> ycb) - (y0 >> ycb) + 1));
        }

        return bands;
    }

    /// <summary>Returns precinct <paramref name="k"/>'s rectangle in band <paramref name="b"/> and the code-block exponents (B.6 and B.7).</summary>
    private static (long X0, long Y0, long X1, long Y1, int Xcb, int Ycb) PrecinctRect(J2kTileComponent tc, int r, int k, int b)
    {
        J2kResolution res = tc.Resolutions[r];
        J2kBand band = res.Bands[b];
        int ppx = r == 0 ? res.PrecinctWidth : res.PrecinctWidth - 1;
        int ppy = r == 0 ? res.PrecinctHeight : res.PrecinctHeight - 1;
        long startX = ((long)(res.X0 >> res.PrecinctWidth) + (k % res.PrecinctsWide)) << ppx;
        long startY = ((long)(res.Y0 >> res.PrecinctHeight) + (k / res.PrecinctsWide)) << ppy;
        return (
            Math.Max(startX, band.X0),
            Math.Max(startY, band.Y0),
            Math.Min(startX + (1L << ppx), band.X1),
            Math.Min(startY + (1L << ppy), band.Y1),
            Math.Min(tc.Style.BlockWidth, ppx),
            Math.Min(tc.Style.BlockHeight, ppy));
    }

    /// <summary>Makes code-block <paramref name="index"/> of that rectangle, clipped to it.</summary>
    private static J2kCodeBlock CodeBlock(J2kTileComponent tc, int r, int k, int b, int index, int blocksWide)
    {
        (long x0, long y0, long x1, long y1, int xcb, int ycb) = PrecinctRect(tc, r, k, b);
        long x = ((x0 >> xcb) + (index % blocksWide)) << xcb;
        long y = ((y0 >> ycb) + (index / blocksWide)) << ycb;
        return new J2kCodeBlock
        {
            X0 = (int)Math.Max(x, x0),
            Y0 = (int)Math.Max(y, y0),
            X1 = (int)Math.Min(x + (1L << xcb), x1),
            Y1 = (int)Math.Min(y + (1L << ycb), y1),
        };
    }

    /// <summary>Reads every packet of the tile in its progression order, then those any progression order change left out.</summary>
    internal void ReadPackets(CancellationToken cancellationToken)
    {
        _data = Join(_tile.Parts);
        _position = 0;
        _packed = _tile.PacketHeaders.Count > 0;
        if (_packed)
        {
            _headers = Join(_tile.PacketHeaders);
            _headerPosition = 0;
        }

        J2kCodingStyle cod = _components[0].Style;
        int layers = cod.Layers;
        int maxResolutions = 0;
        foreach (J2kTileComponent tc in _components)
        {
            maxResolutions = Math.Max(maxResolutions, tc.Resolutions.Length);
        }

        List<J2kProgressionChange> changes = _tile.ProgressionChanges.Count > 0 ? _tile.ProgressionChanges : _stream.ProgressionChanges;
        try
        {
            foreach (J2kProgressionChange change in changes)
            {
                Progress(change.Order, change.LayerEnd, change.ResolutionStart, change.ResolutionEnd, change.ComponentStart, change.ComponentEnd, cancellationToken);
            }

            Progress(cod.Progression, layers, 0, maxResolutions, 0, _components.Length, cancellationToken);
        }
        catch (EndOfDataException)
        {
            Truncated = true;
        }
    }

    private static ReadOnlyMemory<byte> Join(List<ReadOnlyMemory<byte>> parts)
    {
        if (parts.Count == 1)
        {
            return parts[0];
        }

        byte[] joined = new byte[parts.Sum(p => p.Length)];
        int at = 0;
        foreach (ReadOnlyMemory<byte> part in parts)
        {
            part.Span.CopyTo(joined.AsSpan(at));
            at += part.Length;
        }

        return joined;
    }

    /// <summary>Walks one progression (B.12) over layers below <paramref name="le"/>, resolutions and components in range.</summary>
    private void Progress(int order, int le, int rs, int re, int cs, int ce, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        le = Math.Min(le, _components[0].Style.Layers);
        ce = Math.Min(ce, _components.Length);

        // The component and resolution pairs with packets left below layer le.
        List<(int C, int R)> pairs = [];
        for (int c = cs; c < ce; c++)
        {
            J2kResolution[] resolutions = _components[c].Resolutions;
            for (int r = rs; r < Math.Min(re, resolutions.Length); r++)
            {
                if (resolutions[r].PrecinctCount > 0 && resolutions[r].LayersRead < le)
                {
                    pairs.Add((c, r));
                }
            }
        }

        if (order <= 2)
        {
            pairs.Sort(static (a, b) => a.R != b.R ? a.R.CompareTo(b.R) : a.C.CompareTo(b.C));
        }

        Span<(int C, int R)> all = CollectionsMarshal.AsSpan(pairs);
        switch (order)
        {
            case 0:
                // Layer, resolution, component, position.
                ByLayer(all, le, cancellationToken);
                break;
            case 1:
            case 2:
                // Resolution, then layer, component, position, or position, component, layer.
                for (int from = 0, to = 0; from < all.Length; from = to)
                {
                    while (to < all.Length && all[to].R == all[from].R)
                    {
                        to++;
                    }

                    if (order == 1)
                    {
                        ByLayer(all[from..to], le, cancellationToken);
                    }
                    else
                    {
                        ByPosition(all[from..to], le, cancellationToken);
                    }
                }

                break;
            case 3:
                // Position, component, resolution, layer.
                ByPosition(all, le, cancellationToken);
                break;
            case 4:
                // Component, position, resolution, layer.
                for (int from = 0, to = 0; from < all.Length; from = to)
                {
                    while (to < all.Length && all[to].C == all[from].C)
                    {
                        to++;
                    }

                    ByPosition(all[from..to], le, cancellationToken);
                }

                break;
        }

        foreach ((int c, int r) in all)
        {
            _components[c].Resolutions[r].LayersRead = le;
        }
    }

    /// <summary>Reads the pairs' packets below layer <paramref name="le"/> a layer at a time.</summary>
    private void ByLayer(ReadOnlySpan<(int C, int R)> pairs, int le, CancellationToken cancellationToken)
    {
        int first = le;
        foreach ((int c, int r) in pairs)
        {
            first = Math.Min(first, _components[c].Resolutions[r].LayersRead);
        }

        for (int l = first; l < le; l++)
        {
            foreach ((int c, int r) in pairs)
            {
                J2kTileComponent tc = _components[c];
                J2kResolution res = tc.Resolutions[r];
                if (res.LayersRead > l)
                {
                    continue;
                }

                for (int k = 0; k < res.PrecinctCount; k++)
                {
                    Packet(l, tc, r, k);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    /// <summary>
    /// Reads the pairs' packets below layer <paramref name="le"/> by the reference grid position each precinct starts at
    /// (B.12.1.3), top to bottom and left to right, and at one position by component and then resolution. A pair's precincts
    /// start in raster order, so the pairs are merged: the work follows the number of precincts, not of positions.
    /// </summary>
    private void ByPosition(ReadOnlySpan<(int C, int R)> pairs, int le, CancellationToken cancellationToken)
    {
        PriorityQueue<(int C, int R, int K), (long Y, long X, int C, int R)> next = new(pairs.Length);
        foreach ((int c, int r) in pairs)
        {
            next.Enqueue((c, r, 0), Position(c, r, 0));
        }

        int read = 0;
        while (next.TryDequeue(out (int C, int R, int K) precinct, out _))
        {
            (int c, int r, int k) = precinct;
            J2kTileComponent tc = _components[c];
            J2kResolution res = tc.Resolutions[r];
            for (int l = res.State(k).NextLayer; l < le; l++)
            {
                Packet(l, tc, r, k);
            }

            if (k + 1 < res.PrecinctCount)
            {
                next.Enqueue((c, r, k + 1), Position(c, r, k + 1));
            }

            if ((++read & 1023) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
        }
    }

    /// <summary>Returns where precinct <paramref name="k"/> of a component's resolution starts on the reference grid, and the pair.</summary>
    private (long Y, long X, int C, int R) Position(int c, int r, int k)
    {
        J2kTileComponent tc = _components[c];
        J2kResolution res = tc.Resolutions[r];
        J2kComponent component = _stream.Components[c];
        int down = tc.Resolutions.Length - 1 - r;
        return (
            Start(_ty0, res.Y0, res.PrecinctHeight, down, component.Dy, k / res.PrecinctsWide),
            Start(_tx0, res.X0, res.PrecinctWidth, down, component.Dx, k % res.PrecinctsWide),
            c,
            r);

        static long Start(int tileStart, int corner, int exponent, int down, int step, int index)
        {
            // The first precinct starts at the tile's edge when the resolution's corner is not on a precinct boundary.
            int shift = Math.Min(exponent + down, 40);
            return index == 0 && (((long)corner << down) & ((1L << shift) - 1)) != 0
                ? tileStart
                : ((long)(corner >> exponent) + index) * ((long)step << shift);
        }
    }

    /// <summary>Reads packet (l, r, k) of a tile-component (B.9 and B.10), unless an earlier progression read it.</summary>
    private void Packet(int l, J2kTileComponent tc, int r, int k)
    {
        J2kResolution res = tc.Resolutions[r];
        ref J2kPrecinct state = ref res.State(k);
        if (state.NextLayer != l)
        {
            return;
        }

        state.NextLayer = l + 1;
        PacketCount++;
        ReadOnlySpan<byte> data = _data.Span;
        J2kCodingStyle style = tc.Style;
        if (style.Sop && _position + 6 <= data.Length && data[_position] == 0xFF && data[_position + 1] == 0x91)
        {
            _position += 6;
        }

        if (!_packed && _position >= data.Length)
        {
            throw new EndOfDataException();
        }

        ReadOnlySpan<byte> headers = _packed ? _headers.Span : data;
        int start = _packed ? _headerPosition : _position;
        J2kBitReader bits = new(headers, start);
        _pending.Clear();
        bool ht = (style.BlockStyle & 0x40) != 0;

        // An empty packet, one 0 bit, builds nothing.
        if (bits.Bit() != 0)
        {
            J2kPrecinctBand[] precinct = state.Bands ??= Precinct(tc, r, k);
            for (int b = 0; b < precinct.Length; b++)
            {
                J2kPrecinctBand band = precinct[b];
                for (int i = 0; i < band.Blocks.Length; i++)
                {
                    J2kCodeBlock? block = band.Blocks[i];
                    bool included = block is not null ? bits.Bit() != 0 : band.Inclusion.Decode(ref bits, i, l + 1);
                    if (!included)
                    {
                        continue;
                    }

                    if (block is null)
                    {
                        int threshold = 1;
                        while (!band.ZeroPlanes.Decode(ref bits, i, threshold))
                        {
                            if (++threshold > 80 || bits.Overrun)
                            {
                                throw new InvalidDataException("A code-block's zero bit-plane count is impossibly large.");
                            }
                        }

                        block = band.Blocks[i] = CodeBlock(tc, r, k, b, i, band.BlocksWide);
                        block.ZeroPlanes = band.ZeroPlanes.Value(i);
                    }

                    int passes = PassCount(ref bits);
                    while (bits.Bit() != 0)
                    {
                        if (++block.Lblock > 32 || bits.Overrun)
                        {
                            throw new InvalidDataException("A code-block's length indicator grows past 32 bits.");
                        }
                    }

                    if (ht && block.Kind != J2kBlockKind.Legacy)
                    {
                        passes = HtFirstPieces(block, passes, ref bits, (style.BlockStyle & 0x80) != 0, l < _keepLayers);
                    }

                    while (passes > 0)
                    {
                        List<J2kSegment> segments = block.Segments;
                        if (segments.Count == 0 || segments[^1].Passes == segments[^1].MaxPasses)
                        {
                            int max = block.Kind == J2kBlockKind.Ht ? HtMaxPasses(segments.Count) : MaxPasses(style.BlockStyle, segments.Count);
                            segments.Add(new J2kSegment { MaxPasses = max });
                        }

                        J2kSegment segment = segments[^1];
                        int n = Math.Min(passes, segment.MaxPasses - segment.Passes);
                        int lengthBits = block.Lblock + BitOperations.Log2((uint)n);
                        if (lengthBits > 31)
                        {
                            throw new InvalidDataException("A code-block segment length takes more than 31 bits.");
                        }

                        int length = bits.Bits(lengthBits);
                        segment.Passes += n;
                        segments[^1] = segment;
                        block.Passes += n;
                        _pending.Add((block, segments.Count - 1, n, length));
                        passes -= n;
                    }

                    if (bits.Overrun)
                    {
                        throw new EndOfDataException();
                    }
                }
            }
        }

        bits.Align();
        if (bits.Overrun)
        {
            throw new EndOfDataException();
        }

        int end = bits.Position;
        if (style.Eph && end + 2 <= headers.Length && headers[end] == 0xFF && headers[end + 1] == 0x92)
        {
            end += 2;
        }

        if (_packed)
        {
            _headerPosition = end;
        }
        else
        {
            _position = end;
        }

        bool keep = l < _keepLayers;
        foreach ((J2kCodeBlock block, int segment, int passes, int length) in _pending)
        {
            int take = Math.Min(length, Math.Max(0, data.Length - _position));
            if (keep && take > 0)
            {
                block.Chunks.Add(_data.Slice(_position, take));
                block.Bytes += take;
                J2kSegment s = block.Segments[segment];
                s.Length += take;
                s.KeptPasses += passes;
                block.Segments[segment] = s;
            }
            else if (keep)
            {
                J2kSegment s = block.Segments[segment];
                s.KeptPasses += passes;
                block.Segments[segment] = s;
            }

            _position += take;
            if (take < length)
            {
                Truncated = true;
            }
        }

        if (Truncated)
        {
            throw new EndOfDataException();
        }
    }

    /// <summary>
    /// Reads the first pieces of an HT code-block's contribution while its first HT cleanup pass has not come (T.814 B.1 to B.3):
    /// a contribution of placeholder passes only is one empty codeword segment; the one with the cleanup pass ends its first
    /// codeword segment there, after the rest of the placeholders. In a tile-component that mixes HT and T.800 code-blocks, the
    /// first codeword segment with bytes tells them apart (A.4): an HT one's length starts with a 0 bit and Lblock is above 3.
    /// Returns the passes left for the code-block's later segments.
    /// </summary>
    private int HtFirstPieces(J2kCodeBlock block, int passes, ref J2kBitReader bits, bool mixed, bool keep)
    {
        if (block.Kind == J2kBlockKind.Ht && block.Segments.Count > 0)
        {
            return passes;
        }

        int lengthBits = block.Lblock + BitOperations.Log2((uint)passes);
        if (lengthBits > 31)
        {
            throw new InvalidDataException("A code-block segment length takes more than 31 bits.");
        }

        J2kBitReader probe = bits;
        if (probe.Bits(lengthBits) == 0)
        {
            bits = probe;
            if (block.Placeholders + passes > ushort.MaxValue)
            {
                throw new InvalidDataException("An HT code-block has more placeholder passes than it has bit-planes.");
            }

            block.Placeholders += (ushort)passes;
            block.PlaceholdersKept += (ushort)(keep ? passes : 0);
            block.Passes += passes;
            return 0;
        }

        if (mixed && block.Kind == J2kBlockKind.Unknown)
        {
            probe = bits;
            if (probe.Bit() != 0 || block.Lblock <= 3)
            {
                // A T.800 code-block: its empty passes so far open its one codeword segment (no bypass or termination, A.4).
                block.Kind = J2kBlockKind.Legacy;
                if (block.Placeholders > 0)
                {
                    block.Segments.Add(new J2kSegment { MaxPasses = int.MaxValue, Passes = block.Placeholders, KeptPasses = block.PlaceholdersKept });
                }

                return passes;
            }
        }

        block.Kind = J2kBlockKind.Ht;
        int total = block.Placeholders + passes;
        int placeholders = 3 * ((total - 1) / 3);
        int before = placeholders - block.Placeholders;
        if (before < 0 || placeholders > ushort.MaxValue)
        {
            throw new InvalidDataException("An HT code-block's placeholder passes do not come in threes.");
        }

        block.Placeholders = (ushort)placeholders;
        lengthBits = block.Lblock + BitOperations.Log2((uint)(before + 1));
        int length = bits.Bits(lengthBits);
        block.Segments.Add(new J2kSegment { MaxPasses = 1, Passes = 1 });
        block.Passes += before + 1;
        _pending.Add((block, 0, 1, length));
        return passes - before - 1;
    }

    /// <summary>
    /// Returns the most coding passes an HT code-block's segment <paramref name="index"/> holds, counting from its first HT
    /// cleanup segment (T.814 B.2): cleanup segments hold one pass, refinement segments the SigProp and MagRef passes.
    /// </summary>
    internal static int HtMaxPasses(int index) => (index & 1) != 0 ? 2 : 1;

    /// <summary>Reads a number of coding passes (Table B.4).</summary>
    private static int PassCount(ref J2kBitReader bits)
    {
        if (bits.Bit() == 0)
        {
            return 1;
        }

        if (bits.Bit() == 0)
        {
            return 2;
        }

        int v = bits.Bits(2);
        if (v != 3)
        {
            return 3 + v;
        }

        v = bits.Bits(5);
        return v != 31 ? 6 + v : 37 + bits.Bits(7);
    }

    /// <summary>
    /// Returns the most coding passes segment <paramref name="index"/> holds (D.4.1): one with termination on each pass; with
    /// arithmetic bypass, the first ten, then two raw passes and one arithmetic pass in turn; otherwise all of them.
    /// </summary>
    internal static int MaxPasses(int blockStyle, int index)
    {
        if ((blockStyle & 4) != 0)
        {
            return 1;
        }

        if ((blockStyle & 1) != 0)
        {
            return index == 0 ? 10 : (index & 1) != 0 ? 2 : 1;
        }

        return int.MaxValue;
    }

    internal static int CeilDiv(int a, int b) => (int)CeilDiv((long)a, b);

    internal static long CeilDiv(long a, long b) => a >= 0 ? (a + b - 1) / b : -(-a / b);

    internal static int CeilShift(int a, int shift) => shift >= 31 ? (a > 0 ? 1 : 0) : (int)(((long)a + (1L << shift) - 1) >> shift);

    /// <summary>Thrown inside tier 2 when the tile's data ends; the packets read so far still decode.</summary>
    private sealed class EndOfDataException : Exception
    {
    }
}

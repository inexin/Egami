using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace Egami.Formats.Extended.DjVu;

/// <summary>
/// An IW44 wavelet image (DjVu v3 specification, appendix 1, "IW44 image data"), as BG44, FG44, TH44, PM44 and BM44 chunks
/// carry it: one gray or three YCbCr components of coefficients in 32 by 32 blocks, refined slice by slice across the chunks,
/// then rebuilt with the interpolating lifting wavelet. Where the appendix leaves the arithmetic open or gets it wrong, the
/// choices are those that decode files DjVuLibre's c44 made exactly as its ddjvu renders them, run as black boxes; each is noted
/// where it is made.
/// </summary>
internal sealed class Iw44Image
{
    // The coefficients of each band (10.4.2): band 0 is bucket 0 (coefficients 0-15), the others run of buckets of 16.
    private static readonly byte[] BandStart = [0, 1, 2, 3, 4, 8, 12, 16, 32, 48];
    private static readonly byte[] BandEnd = [1, 2, 3, 4, 8, 12, 16, 32, 48, 64];

    // The initial quantization steps (table 10 of the appendix): 0-6 for band 0's coefficients, 7-15 for bands 1-9.
    private static readonly int[] InitialSteps = [0x4000, 0x8000, 0x8000, 0x10000, 0x10000, 0x10000, 0x20000, 0x20000, 0x20000, 0x40000, 0x40000, 0x40000, 0x80000, 0x40000, 0x40000, 0x80000];

    // Band 0's coefficients' steps: 0-3 have one each, 4-15 share 4, 5 and 6 by fours.
    private static readonly byte[] Band0Step = [0, 1, 2, 3, 4, 4, 4, 4, 5, 5, 5, 5, 6, 6, 6, 6];

    /// <summary>Each coefficient's place in its block: row (bits 1, 3, 5, 7, 9) above column (bits 0, 2, 4, 6, 8), as row * 32 + column.</summary>
    private static readonly ushort[] Place = MakePlaces();

    private readonly DjVuBudget _budget;
    private readonly byte[] _flags = new byte[1024];
    private Component[]? _components;
    private int _delay;
    private int _chunks;
    private int _blocksWide;

    public Iw44Image(DjVuBudget budget)
    {
        _budget = budget;
    }

    /// <summary>Gets the image's width, once the first chunk is read.</summary>
    public int Width { get; private set; }

    /// <summary>Gets the image's height, once the first chunk is read.</summary>
    public int Height { get; private set; }

    /// <summary>Gets whether the image has three components (Y, Cb and Cr) rather than one gray.</summary>
    public bool Color { get; private set; }

    /// <summary>Gets whether the chroma is coded at half resolution: the delay byte's high bit clear.</summary>
    public bool HalfChroma { get; private set; }

    /// <summary>Gets whether the first chunk has been read.</summary>
    public bool Started => _components is not null;

    /// <summary>Gets the problem that stopped decoding, if one did; the image keeps what decoded.</summary>
    public string? Problem { get; private set; }

    /// <summary>Gets the bytes the coefficients hold.</summary>
    public long Bytes { get; private set; }

    /// <summary>Reads the header of an IW44 image's first chunk: whether it is colour, and its size; false when it is not a first chunk.</summary>
    public static bool TryReadHeader(ReadOnlySpan<byte> data, out bool color, out int width, out int height)
    {
        color = false;
        width = height = 0;
        if (data.Length < 9 || data[0] != 0)
        {
            return false;
        }

        color = (data[2] & 0x80) == 0;
        width = BinaryPrimitives.ReadUInt16BigEndian(data[4..]);
        height = BinaryPrimitives.ReadUInt16BigEndian(data[6..]);
        return width > 0 && height > 0;
    }

    /// <summary>
    /// Decodes one chunk's slices into the coefficients. Returns false once the image can take no more: a chunk out of order, a
    /// bad header, or data cut short, which <see cref="Problem"/> describes.
    /// </summary>
    public bool Add(byte[] data, int offset, int length)
    {
        if (Problem is not null)
        {
            return false;
        }

        if (length < 2)
        {
            return Fail("An IW44 chunk is cut short before its header.");
        }

        int serial = data[offset];
        int slices = data[offset + 1];
        int at = 2;
        if (serial != _chunks)
        {
            return Fail($"IW44 chunk {serial} comes where chunk {_chunks} should.");
        }

        if (serial == 0)
        {
            if (length < 9)
            {
                return Fail("The first IW44 chunk is cut short before its header ends.");
            }

            int major = data[offset + 2];
            if ((major & 0x7F) > 1)
            {
                return Fail($"The IW44 chunk is of major version {major & 0x7F}; version 1 is read.");
            }

            Color = (major & 0x80) == 0;
            Width = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset + 4));
            Height = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset + 6));
            if (Width == 0 || Height == 0)
            {
                return Fail($"The IW44 image is {Width} by {Height} pixels.");
            }

            _budget.Input.CheckFrameSize(Width, Height);
            byte delay = data[offset + 8];
            _delay = delay & 0x7F;
            HalfChroma = Color && (delay & 0x80) == 0;
            at = 9;
            _blocksWide = (Width + 31) / 32;
            int blocks = _blocksWide * ((Height + 31) / 32);
            int count = Color ? 3 : 1;
            Bytes = (long)blocks * 1024 * sizeof(int) * count;
            _budget.Take(Bytes);
            _components = new Component[count];
            for (int i = 0; i < count; i++)
            {
                _components[i] = new Component(blocks);
            }
        }
        else if (_components is null)
        {
            return Fail("The IW44 image's first chunk is missing.");
        }

        // Encoders end a chunk as soon as its last slice's bits are out, and the coder reads past the end as 0xFF: the last
        // slices of a chunk often have no bytes of their own, so running past the end is not damage.
        _chunks++;
        ZpDecoder zp = new(data, offset + at, length - at);
        Component[] components = _components!;
        for (int slice = 0; slice < slices; slice++)
        {
            _budget.Input.CancellationToken.ThrowIfCancellationRequested();
            int present = Color && _delay == 0 ? 3 : 1;
            for (int c = 0; c < present; c++)
            {
                DecodeSlice(zp, components[c]);
            }

            for (int c = 0; c < present; c++)
            {
                components[c].NextBand();
            }

            if (_delay > 0)
            {
                _delay--;
            }
        }

        return true;
    }

    /// <summary>
    /// Rebuilds the image at 1 / <paramref name="scale"/> of its size (a power of two up to 32: the lifting stops that many
    /// steps early), as 8-bit pixels with the bottom row first: gray, or RGB when <see cref="Color"/>.
    /// </summary>
    public byte[] Render(int scale, out int width, out int height)
    {
        Component[] components = _components ?? throw new InvalidOperationException("The IW44 image has no data.");
        width = (Width + scale - 1) / scale;
        height = (Height + scale - 1) / scale;
        int channels = Color ? 3 : 1;
        long planeBytes = (long)width * height * sizeof(int);
        _budget.Take(((long)width * height * channels) + planeBytes);
        byte[] pixels = new byte[(long)width * height * channels];
        int[] plane = new int[(long)width * height];
        if (!Color)
        {
            Rebuild(components[0], plane, scale, width, height);
            for (int i = 0; i < plane.Length; i++)
            {
                // A gray component is stored inverted: 127 less the sample (found against ddjvu).
                pixels[i] = (byte)(127 - Sample(plane[i]));
            }

            _budget.Release(planeBytes);
            return pixels;
        }

        Rebuild(components[0], plane, scale, width, height);
        for (int i = 0; i < plane.Length; i++)
        {
            pixels[3 * i] = (byte)(Sample(plane[i]) + 128);
        }

        // Half-resolution chroma rebuilds no finer than half size, each sample serving a 2 by 2 square.
        int chromaScale = HalfChroma ? Math.Max(scale, 2) : scale;
        int chromaWidth = (Width + chromaScale - 1) / chromaScale;
        int chromaHeight = (Height + chromaScale - 1) / chromaScale;
        int shift = chromaScale == scale ? 0 : 1;
        int[] chroma = chromaScale == scale ? plane : new int[(long)chromaWidth * chromaHeight];
        for (int c = 1; c < 3; c++)
        {
            Array.Clear(chroma);
            Rebuild(components[c], chroma, chromaScale, chromaWidth, chromaHeight);
            for (int y = 0; y < height; y++)
            {
                int source = (y >> shift) * chromaWidth;
                int target = y * width;
                for (int x = 0; x < width; x++)
                {
                    pixels[(3 * (target + x)) + c] = (byte)Sample(chroma[source + (x >> shift)]);
                }
            }
        }

        // YCbCr to RGB (10.5): the shifts are those ddjvu's output matches exactly.
        for (int i = 0; i < pixels.Length; i += 3)
        {
            int y = pixels[i];
            int cb = (sbyte)pixels[i + 1];
            int cr = (sbyte)pixels[i + 2];
            pixels[i] = Clamp(y + cr + (cr >> 1));
            pixels[i + 1] = Clamp(y - (cb >> 2) - ((3 * cr) >> 2));
            pixels[i + 2] = Clamp(y + (2 * cb) - (cb >> 2));
        }

        _budget.Release(planeBytes);
        return pixels;
    }

    /// <summary>Lets go of the coefficients' bytes in the budget, once the image is rendered.</summary>
    public void Release() => _budget.Release(Bytes);

    private bool Fail(string problem)
    {
        Problem = problem;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Sample(int value) => Math.Clamp((value + 32) >> 6, -128, 127);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte Clamp(int value) => (byte)Math.Clamp(value, 0, 255);

    /// <summary>Decodes one slice of a component: its current band in every block (10.4.3).</summary>
    private void DecodeSlice(ZpDecoder zp, Component component)
    {
        int band = component.Band;
        int[] steps = component.Steps;
        int bandStep = band == 0 ? 0 : steps[6 + band];
        if (band == 0)
        {
            bool any = false;
            for (int i = 0; i < 7; i++)
            {
                any |= steps[i] is > 0 and < 0x8000;
            }

            if (!any)
            {
                return;
            }
        }
        else if (bandStep is 0 or >= 0x8000)
        {
            // Every coefficient of the band is ZERO: nothing is coded.
            return;
        }

        int first = BandStart[band];
        int buckets = BandEnd[band] - first;
        byte[] flags = _flags;
        Span<byte> bucketFlags = stackalloc byte[16];
        Span<bool> coded = stackalloc bool[16];
        int[] coefficients = component.Coefficients;
        for (int block = 0, offset = 0; offset < coefficients.Length; block++, offset += 1024)
        {
            // Pass 1: each coefficient's state, 1 ACTIVE (already nonzero) or 2 POTENTIAL, and each bucket's and the band's.
            int blockFlags = 0;
            for (int j = 0; j < buckets; j++)
            {
                int start = (first + j) * 16;
                int bucket = 0;
                for (int i = start; i < start + 16; i++)
                {
                    int step = band == 0 ? steps[Band0Step[i]] : bandStep;
                    int flag = step is 0 or >= 0x8000 ? 0 : coefficients[offset + i] != 0 ? 1 : 2;
                    flags[i] = (byte)flag;
                    bucket |= flag;
                }

                bucketFlags[j] = (byte)bucket;
                blockFlags |= bucket;
            }

            bool active = (blockFlags & 1) != 0;
            if ((blockFlags & 2) != 0 && (buckets < 16 || active || zp.Decode(ref component.BlockState) != 0))
            {
                // Pass 2: which buckets have a coefficient that becomes ACTIVE. The context counts the nonzero coefficients of
                // the bucket's parent four (the appendix says those of value 0; files decode with the nonzero ones).
                for (int j = 0; j < buckets; j++)
                {
                    coded[j] = false;
                    if ((bucketFlags[j] & 2) == 0)
                    {
                        continue;
                    }

                    int n0 = 0;
                    if (band != 0)
                    {
                        int parent = offset + ((first + j) * 4);
                        for (int i = parent; i < parent + 4; i++)
                        {
                            n0 += coefficients[i] != 0 ? 1 : 0;
                        }

                        n0 = Math.Min(n0, 3);
                    }

                    coded[j] = zp.Decode(ref component.BucketStates[(band * 8) + (active ? 4 : 0) + n0]) != 0;
                }

                // Pass 3: which coefficients of those buckets become ACTIVE, and their signs. The context counts the bucket's
                // POTENTIAL coefficients still to come, and is split by whether the bucket (not the band) has ACTIVE ones.
                for (int j = 0; j < buckets; j++)
                {
                    if (!coded[j])
                    {
                        continue;
                    }

                    int start = (first + j) * 16;
                    int potential = 0;
                    for (int i = start; i < start + 16; i++)
                    {
                        potential += flags[i] == 2 ? 1 : 0;
                    }

                    int context = (bucketFlags[j] & 1) != 0 ? 8 : 0;
                    for (int i = start; i < start + 16; i++)
                    {
                        if (flags[i] != 2)
                        {
                            continue;
                        }

                        if (zp.Decode(ref component.ActivationStates[context + Math.Min(7, potential)]) != 0)
                        {
                            int step = band == 0 ? steps[Band0Step[i]] : bandStep;
                            int value = step + (step >> 1) - (step >> 3);
                            coefficients[offset + i] = zp.DecodePassThrough() != 0 ? -value : value;
                            potential = 0;
                        }

                        if (potential > 0)
                        {
                            potential--;
                        }
                    }
                }
            }

            if (!active)
            {
                continue;
            }

            // Pass 4: one more bit of each coefficient ACTIVE before this slice. Within three steps of zero the bit is coded
            // with a context, beyond in pass-through mode.
            for (int j = 0; j < buckets; j++)
            {
                if ((bucketFlags[j] & 1) == 0)
                {
                    continue;
                }

                int start = (first + j) * 16;
                for (int i = start; i < start + 16; i++)
                {
                    if (flags[i] != 1)
                    {
                        continue;
                    }

                    int step = band == 0 ? steps[Band0Step[i]] : bandStep;
                    int value = coefficients[offset + i];
                    int magnitude = Math.Abs(value);
                    int bit = magnitude <= 3 * step ? zp.Decode(ref component.RefinementState) : zp.DecodePassThrough();
                    magnitude = (magnitude & ~((2 * step) - 1)) + (bit != 0 ? step : 0) + (step >> 1);
                    coefficients[offset + i] = value > 0 ? magnitude : -magnitude;
                }
            }
        }
    }

    /// <summary>
    /// Places a component's coefficients at the plane's samples (every <paramref name="scale"/>th of the image's, bottom row
    /// first) and runs the inverse transform down to that scale.
    /// </summary>
    private void Rebuild(Component component, int[] plane, int scale, int width, int height)
    {
        int[] coefficients = component.Coefficients;
        int mask = scale - 1;
        int blocks = coefficients.Length / 1024;
        for (int block = 0; block < blocks; block++)
        {
            int top = (block / _blocksWide) * 32;
            int left = (block % _blocksWide) * 32;
            int offset = block * 1024;
            for (int i = 0; i < 1024; i++)
            {
                int place = Place[i];
                int row = place >> 5;
                int column = place & 31;
                if (((row | column) & mask) != 0)
                {
                    continue;
                }

                int y = (top + row) / scale;
                int x = (left + column) / scale;
                if (y < height && x < width)
                {
                    plane[(y * width) + x] = coefficients[offset + i];
                }
            }
        }

        // Columns then rows at each scale from the coarsest, 16, to the one asked for (10.5).
        for (int step = 16 / scale; step >= 1; step >>= 1)
        {
            Iw44Lifting.Columns(plane, width, height, step);
            Iw44Lifting.Rows(plane, width, height, step);
        }
    }

    private static ushort[] MakePlaces()
    {
        ushort[] places = new ushort[1024];
        for (int i = 0; i < 1024; i++)
        {
            int row = 0, column = 0;
            for (int j = 0; j < 5; j++)
            {
                row = (row << 1) | ((i >> (1 + (2 * j))) & 1);
                column = (column << 1) | ((i >> (2 * j)) & 1);
            }

            places[i] = (ushort)((row << 5) | column);
        }

        return places;
    }

    /// <summary>One component's coefficients and coding state.</summary>
    private sealed class Component(int blocks)
    {
        public int[] Coefficients { get; } = new int[blocks * 1024];

        public int[] Steps { get; } = [.. InitialSteps];

        public int Band { get; private set; }

#pragma warning disable SA1401 // Contexts are passed by reference to the coder.
        public byte BlockState;
        public byte RefinementState;
        public byte[] BucketStates = new byte[80];
        public byte[] ActivationStates = new byte[16];
#pragma warning restore SA1401

        /// <summary>Halves the steps of the band just coded and moves to the next (10.4.3).</summary>
        public void NextBand()
        {
            if (Band == 0)
            {
                for (int i = 0; i < 7; i++)
                {
                    Steps[i] >>= 1;
                }
            }
            else
            {
                Steps[6 + Band] >>= 1;
            }

            Band = (Band + 1) % 10;
        }
    }
}

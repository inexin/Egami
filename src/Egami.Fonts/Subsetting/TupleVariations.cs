using Egami.Fonts.Parsing;
using Egami.Fonts.Variations;

namespace Egami.Fonts.Subsetting;

/// <summary>One tuple variation of a glyph (gvar) or of the cvt (cvar), its peak and range in F2Dot14 units, one per axis.</summary>
internal sealed class TupleVariation(short[] peak, short[] start, short[] end, bool intermediate, int[]? points, int[] x, int[]? y)
{
    /// <summary>Gets the peak, one per axis.</summary>
    public short[] Peak { get; } = peak;

    /// <summary>Gets the start of the range, one per axis; without an intermediate region, the peak or 0, whichever is lower.</summary>
    public short[] Start { get; } = start;

    /// <summary>Gets the end of the range, one per axis; without an intermediate region, the peak or 0, whichever is higher.</summary>
    public short[] End { get; } = end;

    /// <summary>Gets whether the tuple has an explicit intermediate region.</summary>
    public bool Intermediate { get; } = intermediate;

    /// <summary>Gets the point numbers the deltas are for, ascending, or null for every point.</summary>
    public int[]? Points { get; } = points;

    /// <summary>Gets the x deltas (cvar's only deltas), one per point number.</summary>
    public int[] X { get; } = x;

    /// <summary>Gets the y deltas, or null for cvar.</summary>
    public int[]? Y { get; } = y;
}

/// <summary>One packed tuple's header: its data's size, flags, peak and, for an intermediate region, start and end.</summary>
internal readonly record struct PackedTuple(int Size, int Flags, short[] Peak, short[]? Start, short[]? End);

/// <summary>A tuple variation store with its data packed (<see cref="TupleVariations.Encode"/>).</summary>
internal sealed record PackedTuples(PackedTuple[] Tuples, bool SharedPoints, byte[] Data);

/// <summary>
/// Reads and writes tuple variation stores (OpenType 1.9.1, "The TrueType tuple variation common format"): a glyph's variation
/// data in gvar, and cvar.
/// </summary>
internal static class TupleVariations
{
    private const int SharedPointNumbers = 0x8000;
    private const int CountMask = 0x0FFF;
    private const int EmbeddedPeak = 0x8000;
    private const int IntermediateRegion = 0x4000;
    private const int PrivatePointNumbers = 0x2000;
    private const int TupleIndexMask = 0x0FFF;

    // A tuple's deltas are read into an array of the glyph's points, and a few bytes of packed zeros fill one: the tuples times
    // the points of one store are bounded, many times what real fonts have.
    private const long MaxStoreDeltas = 16_000_000;

    /// <summary>
    /// Reads the tuples of a store whose count and data offset are at <paramref name="at"/> of <paramref name="data"/> (the data
    /// offset counting from the start of <paramref name="data"/>), with <paramref name="shared"/> gvar's shared peaks (axis by axis).
    /// </summary>
    public static List<TupleVariation> Read(ReadOnlySpan<byte> data, int at, int axisCount, short[] shared, int pointCount, bool hasY, long fileOffset)
    {
        var header = new FontReader(data, fileOffset);
        header.Skip(at);
        int tupleCount = header.ReadUInt16();
        int serializedAt = header.ReadUInt16();
        if (serializedAt > data.Length)
        {
            throw FontErrors.Corrupt(fileOffset, "A tuple variation store's data starts past its end.");
        }

        var serialized = new FontReader(data[serializedAt..], fileOffset + serializedAt);
        int[]? sharedPoints = (tupleCount & SharedPointNumbers) != 0 ? GvarTable.ReadPoints(ref serialized, pointCount) : null;
        if ((long)(tupleCount & CountMask) * pointCount > MaxStoreDeltas)
        {
            throw FontErrors.Corrupt(fileOffset, "A tuple variation store has too many tuples for its points.");
        }

        var tuples = new List<TupleVariation>();
        for (int t = 0; t < (tupleCount & CountMask); t++)
        {
            int size = header.ReadUInt16();
            int index = header.ReadUInt16();
            short[] peak = new short[axisCount], start = new short[axisCount], end = new short[axisCount];
            if ((index & EmbeddedPeak) != 0)
            {
                for (int a = 0; a < axisCount; a++)
                {
                    peak[a] = header.ReadInt16();
                }
            }
            else
            {
                int s = index & TupleIndexMask;
                if ((s + 1) * axisCount > shared.Length)
                {
                    throw FontErrors.Corrupt(fileOffset, $"A tuple names shared tuple {s} of {shared.Length / Math.Max(1, axisCount)}.");
                }

                shared.AsSpan(s * axisCount, axisCount).CopyTo(peak);
            }

            bool intermediate = (index & IntermediateRegion) != 0;
            for (int a = 0; a < axisCount; a++)
            {
                start[a] = intermediate ? header.ReadInt16() : Math.Min(peak[a], (short)0);
            }

            for (int a = 0; a < axisCount; a++)
            {
                end[a] = intermediate ? header.ReadInt16() : Math.Max(peak[a], (short)0);
            }

            if (size > serialized.Remaining)
            {
                throw FontErrors.Corrupt(fileOffset, "A tuple's data runs past the end of its store.");
            }

            var tuple = new FontReader(serialized.Data.Slice(serialized.Position, size), fileOffset + serializedAt + serialized.Position);
            serialized.Skip(size);
            int[]? points = (index & PrivatePointNumbers) != 0 ? GvarTable.ReadPoints(ref tuple, pointCount) : sharedPoints;
            int n = points?.Length ?? pointCount;
            int[] x = new int[n];
            GvarTable.ReadDeltas(ref tuple, x);
            int[]? y = null;
            if (hasY)
            {
                y = new int[n];
                GvarTable.ReadDeltas(ref tuple, y);
            }

            // Point numbers past the glyph's points are dropped, as readers ignore them; repeats keep the last delta.
            if (points is not null)
            {
                (points, x, y) = Clean(points, x, y, pointCount);
            }

            tuples.Add(new TupleVariation(peak, start, end, intermediate, points, x, y));
        }

        return tuples;
    }

    private static (int[] Points, int[] X, int[]? Y) Clean(int[] points, int[] x, int[]? y, int pointCount)
    {
        bool sorted = true;
        for (int i = 0; i < points.Length && sorted; i++)
        {
            sorted = (uint)points[i] < (uint)pointCount && (i == 0 || points[i] > points[i - 1]);
        }

        if (sorted)
        {
            return (points, x, y);
        }

        var byPoint = new SortedDictionary<int, (int X, int Y)>();
        for (int i = 0; i < points.Length; i++)
        {
            if ((uint)points[i] < (uint)pointCount)
            {
                byPoint[points[i]] = (x[i], y?[i] ?? 0);
            }
        }

        return ([.. byPoint.Keys], [.. byPoint.Values.Select(v => v.X)], y is null ? null : [.. byPoint.Values.Select(v => v.Y)]);
    }

    /// <summary>
    /// Writes a store: its count and data offset (after <paramref name="prefix"/>, cvar's version), the headers with each peak
    /// shared where <paramref name="sharedIndex"/> has it, then the data, with the point numbers most tuples use shared.
    /// </summary>
    public static byte[] Write(List<TupleVariation> tuples, Dictionary<string, int>? sharedIndex, ReadOnlySpan<byte> prefix) =>
        Assemble(Encode(tuples), sharedIndex, prefix);

    /// <summary>
    /// A store's deltas and point numbers packed, and what its headers need: a byte or two for what <see cref="TupleVariation"/>
    /// holds in 4 or more, so many glyphs' stores can wait for the shared peaks to be chosen.
    /// </summary>
    public static PackedTuples Encode(List<TupleVariation> tuples)
    {
        // The point set two or more tuples have, the most, is shared.
        Dictionary<string, int> counts = [];
        string? sharedKey = null;
        int best = 1;
        foreach (TupleVariation t in tuples)
        {
            if (t.Points is null)
            {
                continue;
            }

            string key = string.Join(',', t.Points);
            int count = counts[key] = counts.GetValueOrDefault(key) + 1;
            if (count > best)
            {
                (best, sharedKey) = (count, key);
            }
        }

        int[]? sharedPoints = sharedKey is null ? null : tuples.First(t => t.Points is not null && string.Join(',', t.Points) == sharedKey).Points;
        var data = new ByteWriter();
        if (sharedPoints is not null)
        {
            Points(data, sharedPoints);
        }

        var headers = new PackedTuple[tuples.Count];
        for (int i = 0; i < headers.Length; i++)
        {
            TupleVariation t = tuples[i];
            int dataStart = data.Length;
            bool shared = sharedPoints is not null && t.Points is not null && t.Points.AsSpan().SequenceEqual(sharedPoints);
            if (!shared)
            {
                if (t.Points is null)
                {
                    data.U8(0);
                }
                else
                {
                    Points(data, t.Points);
                }
            }

            Deltas(data, t.X);
            if (t.Y is not null)
            {
                Deltas(data, t.Y);
            }

            int size = data.Length - dataStart;
            if (size > ushort.MaxValue)
            {
                throw new NotSupportedException("A partly instanced tuple's deltas take more than 65,535 bytes.");
            }

            int flags = !shared ? PrivatePointNumbers : 0;
            flags |= t.Intermediate ? IntermediateRegion : 0;
            headers[i] = new PackedTuple(size, flags, t.Peak, t.Intermediate ? t.Start : null, t.Intermediate ? t.End : null);
        }

        return new PackedTuples(headers, sharedPoints is not null, data.ToArray());
    }

    /// <summary>The store <see cref="Encode"/> packed, each peak shared where <paramref name="sharedIndex"/> has it.</summary>
    public static byte[] Assemble(PackedTuples packed, Dictionary<string, int>? sharedIndex, ReadOnlySpan<byte> prefix)
    {
        var headers = new ByteWriter();
        foreach (PackedTuple t in packed.Tuples)
        {
            int index = t.Flags;
            int peakIndex = sharedIndex is not null && sharedIndex.TryGetValue(string.Join(',', t.Peak), out int s) ? s : -1;
            index |= peakIndex >= 0 ? peakIndex : EmbeddedPeak;
            headers.U16(t.Size);
            headers.U16(index);
            if (peakIndex < 0)
            {
                foreach (short p in t.Peak)
                {
                    headers.U16(p);
                }
            }

            if (t.Start is not null)
            {
                foreach (short v in t.Start)
                {
                    headers.U16(v);
                }

                foreach (short v in t.End!)
                {
                    headers.U16(v);
                }
            }
        }

        var w = new ByteWriter(prefix.Length + 4 + headers.Length + packed.Data.Length);
        w.Bytes(prefix);
        w.U16(packed.Tuples.Length | (packed.SharedPoints ? SharedPointNumbers : 0));
        w.U16(prefix.Length + 4 + headers.Length);
        w.Bytes(headers.Written);
        w.Bytes(packed.Data);
        return w.ToArray();
    }

    /// <summary>Packed point numbers: the count, then runs of up to 128 byte or word increments.</summary>
    /// <summary>
    /// The bytes a tuple's serialized data takes with its deltas scaled and rounded: the points' numbers and deltas, or with
    /// <paramref name="points"/> null every point's deltas without numbers.
    /// </summary>
    public static int Size(float[] dx, float[] dy, float scalar, int[]? points)
    {
        int count = points?.Length ?? dx.Length;
        int[] x = new int[count], y = new int[count];
        for (int i = 0; i < count; i++)
        {
            int p = points?[i] ?? i;
            (x[i], y[i]) = (Round(scalar * dx[p]), Round(scalar * dy[p]));
        }

        var w = new ByteWriter(count * 2);
        if (points is not null)
        {
            Points(w, points);
        }

        Deltas(w, x);
        Deltas(w, y);
        return w.Length;
    }

    private static void Points(ByteWriter w, int[] points)
    {
        if (points.Length < 0x80)
        {
            w.U8(points.Length);
        }
        else
        {
            w.U16(points.Length | 0x8000);
        }

        int i = 0, last = 0;
        while (i < points.Length)
        {
            bool words = points[i] - last > byte.MaxValue;
            int run = 1;
            int previous = points[i];
            while (i + run < points.Length && run < 128 && (points[i + run] - previous > byte.MaxValue) == words)
            {
                previous = points[i + run];
                run++;
            }

            w.U8((run - 1) | (words ? 0x80 : 0));
            for (int k = 0; k < run; k++)
            {
                int increment = points[i + k] - last;
                last = points[i + k];
                if (words)
                {
                    w.U16(increment);
                }
                else
                {
                    w.U8(increment);
                }
            }

            i += run;
        }
    }

    /// <summary>Packed deltas: runs of up to 64 zeros, bytes, words or longs; a lone zero or byte inside a run stays in it.</summary>
    private static void Deltas(ByteWriter w, int[] deltas)
    {
        static bool Byte(int v) => v is >= sbyte.MinValue and <= sbyte.MaxValue;
        static bool Word(int v) => v is >= short.MinValue and <= short.MaxValue;
        int i = 0;
        while (i < deltas.Length)
        {
            int v = deltas[i];
            int run = 1;
            if (v == 0)
            {
                while (i + run < deltas.Length && run < 64 && deltas[i + run] == 0)
                {
                    run++;
                }

                w.U8(0x80 | (run - 1));
            }
            else if (Byte(v))
            {
                // A zero ends the run only when the next is one too.
                while (i + run < deltas.Length && run < 64 && Byte(deltas[i + run]) &&
                    !(deltas[i + run] == 0 && (i + run + 1 >= deltas.Length || deltas[i + run + 1] == 0)))
                {
                    run++;
                }

                w.U8(run - 1);
                for (int k = 0; k < run; k++)
                {
                    w.U8(deltas[i + k]);
                }
            }
            else if (Word(v))
            {
                // A byte value ends the run only when the next fits a byte too.
                while (i + run < deltas.Length && run < 64 && deltas[i + run] != 0 && Word(deltas[i + run]) &&
                    !(Byte(deltas[i + run]) && (i + run + 1 >= deltas.Length || Byte(deltas[i + run + 1]))))
                {
                    run++;
                }

                w.U8(0x40 | (run - 1));
                for (int k = 0; k < run; k++)
                {
                    w.U16(deltas[i + k]);
                }
            }
            else
            {
                while (i + run < deltas.Length && run < 64 && !Word(deltas[i + run]))
                {
                    run++;
                }

                w.U8(0xC0 | (run - 1));
                for (int k = 0; k < run; k++)
                {
                    w.U32((uint)deltas[i + k]);
                }
            }

            i += run;
        }
    }

    /// <summary>
    /// A tuple partly instanced at <paramref name="pins"/>: null when its scalar there is 0 or it no longer varies along an axis
    /// left (its part folds into the default values), otherwise its region over the axes left and its deltas scaled by the scalar,
    /// rounded; <paramref name="dense"/> gives deltas for every point in place of its own, before scaling.
    /// </summary>
    public static TupleVariation? Pin(TupleVariation t, AxisPins pins, float scalar, (float[] X, float[]? Y)? dense, int[]? points)
    {
        int left = pins.Remaining;
        short[] peak = new short[left], start = new short[left], end = new short[left];
        bool intermediate = false;
        for (int a = 0; a < pins.AxisCount; a++)
        {
            if (pins.NewIndex[a] is int n and >= 0)
            {
                (peak[n], start[n], end[n]) = (t.Peak[a], t.Start[a], t.End[a]);
                intermediate |= t.Intermediate && (start[n] != Math.Min(peak[n], (short)0) || end[n] != Math.Max(peak[n], (short)0));
            }
        }

        int[] x, y;
        int[]? kept = t.Points;
        if (dense is ({ } dx, var dy))
        {
            kept = points;
            int count = points?.Length ?? dx.Length;
            x = new int[count];
            y = dy is null ? [] : new int[count];
            for (int i = 0; i < count; i++)
            {
                int p = points?[i] ?? i;
                x[i] = Round(scalar * dx[p]);
                if (dy is not null)
                {
                    y[i] = Round(scalar * dy[p]);
                }
            }
        }
        else if (scalar == 1)
        {
            (x, y) = (t.X, t.Y ?? []);
        }
        else
        {
            x = [.. t.X.Select(v => Round(scalar * v))];
            y = t.Y is null ? [] : [.. t.Y.Select(v => Round(scalar * v))];
        }

        if (Array.TrueForAll(x, v => v == 0) && Array.TrueForAll(y, v => v == 0))
        {
            return null;
        }

        return new TupleVariation(peak, start, end, intermediate, kept, x, t.Y is null ? null : y);
    }

    private static int Round(float v) => (int)MathF.Floor(v + 0.5f);
}

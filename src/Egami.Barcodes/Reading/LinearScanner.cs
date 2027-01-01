using System.Numerics;
using System.Runtime.InteropServices;

namespace Egami.Barcodes.Reading;

/// <summary>
/// Finds linear symbols by scanning lines across the image: rows, and at higher efforts columns and diagonals. Each line is
/// thresholded by its own histogram, cut into runs and read both ways; a symbol counts once two lines agree on it.
/// </summary>
internal static class LinearScanner
{
    // The longest list of candidates that is searched through rather than indexed, and the most that wait for a second read
    // without the lines read being remembered.
    private const int SearchedList = 32;

    /// <summary>
    /// Scans the image; with <paramref name="inverted"/> each line is also read with light and dark swapped (its runs shifted by
    /// one), for light bars on a dark background, and those reads come back apart.
    /// </summary>
    public static (List<Found> Normal, List<Found> Inverted) Scan(LuminanceImage image, BitImage? local, BarcodeFormat formats, int effort, bool inverted, bool code39FullAscii)
    {
        formats &= BarcodeFormat.Linear;
        if (formats == 0)
        {
            return ([], []);
        }

        var normal = new Reads(false, image);
        Reads? swapped = inverted ? new Reads(true, image) : null;
        var line = new LineBuffers { Code39FullAscii = code39FullAscii };

        // Angles in degrees: rows always, columns from effort 3, diagonals from effort 7.
        int[] angles = effort < 3 ? [0] : effort < 7 ? [0, 90] : [0, 90, 45, 135];
        foreach (int angle in angles)
        {
            foreach ((Vector2 start, Vector2 step, int length) in Lines(image.Width, image.Height, angle, effort))
            {
                ReadOnlySpan<byte> samples = Sample(image, start, step, length, line);
                ReadLine(samples, start, step, formats, line, normal, swapped);
                if (local is not null && angle == 0 && effort >= 5)
                {
                    // The local binarization of the same row, for uneven light.
                    Binarizer.BitRuns(local.Row((int)start.Y), line.Runs, line.Offsets);
                    ReadRuns(line, length, start, step, formats, normal, swapped);
                }
            }
        }

        // A symbol read on one line only: the lines next to it, where small or glary symbols often read, get a look before it
        // is given up (the scan lines can be further apart than such a symbol is tall). With many symbols waiting, a line is read
        // once however many of them are next to it: reading it reads all of them.
        foreach (Reads reads in swapped is null ? [normal] : (Reads[])[normal, swapped])
        {
            List<Candidate> waiting = reads.Votes.Values.SelectMany(v => v).Where(c => !c.Reported).ToList();
            // A few are cheaper to read again than to remember the lines for.
            HashSet<(Vector2 Start, Vector2 Step, int Length)>? looked = waiting.Count > SearchedList ? [] : null;
            foreach (Candidate candidate in waiting)
            {
                var across = new Vector2(-candidate.LineStep.Y, candidate.LineStep.X);
                for (int d = 1; d <= 16 && !candidate.Reported; d++)
                {
                    Vector2 start = candidate.LineStart + (across * ((d + 1) / 2 * (d % 2 == 0 ? -1 : 1)));
                    if (start.X < 0 || start.Y < 0 || start.X >= image.Width || start.Y >= image.Height || looked?.Add((start, candidate.LineStep, candidate.LineLength)) == false)
                    {
                        continue;
                    }

                    ReadOnlySpan<byte> samples = Sample(image, start, candidate.LineStep, candidate.LineLength, line);
                    ReadLine(samples, start, candidate.LineStep, formats, line, reads.Swapped ? null : reads, reads.Swapped ? reads : null);
                }
            }
        }

        // Offset to the source image.
        var offset = new Vector2(image.Left, image.Top);
        return (Results(normal, offset), swapped is null ? [] : Results(swapped, offset));
    }

    /// <summary>The symbols two lines agreed on, with corners at the ends of the lines furthest apart, offset to the source image.</summary>
    private static List<Found> Results(Reads reads, Vector2 offset) =>
        [.. reads.Reported.Select(c =>
        {
            // Reads in two directions only, such as a row and a diagonal: the other one gives the symbol its height.
            (Vector2 From, Vector2 To) bottom = c.HasOther && c.Top == c.Bottom ? c.Other : c.Bottom;
            return new Found(c.Data, [c.Top.From + offset, c.Top.To + offset, bottom.To + offset, bottom.From + offset]);
        })];

    /// <summary>The votes and results of one way of reading the colors: as seen, or with light and dark swapped.</summary>
    private sealed class Reads(bool swapped, LuminanceImage image)
    {
        public bool Swapped { get; } = swapped;

        public LuminanceImage Image { get; } = image;

        public Dictionary<(BarcodeFormat, string), List<Candidate>> Votes { get; } = [];

        public List<Candidate> Reported { get; } = [];

        /// <summary>Gets the lists of candidates too long to search through, each with its index by place.</summary>
        public Dictionary<List<Candidate>, PlaceIndex> Places => field ??= [];

        /// <summary>Gets the DataBar pairs and segments seen so far, made when first needed (its tables are large).</summary>
        public DataBarCollector DataBar => field ??= new();

        public List<(DecodedData Data, Vector2 From, Vector2 To)> DataBarFound { get; } = [];
    }

    /// <summary>Buffers reused from line to line.</summary>
    private sealed class LineBuffers
    {
        public bool Code39FullAscii;
        public byte[] Samples = [];
        public byte[] Work = [];
        public int[] Prefix = [];
        public float[] Shifted = [], ShiftedOffsets = [], Back = [], BackOffsets = [];
        public readonly List<float> Runs = [], Offsets = [];

        /// <summary>Returns the first <paramref name="length"/> items of the buffer, grown when it is shorter.</summary>
        public static Span<float> Grow(ref float[] buffer, int length)
        {
            if (buffer.Length < length)
            {
                buffer = new float[Math.Max(length, buffer.Length * 2)];
            }

            return buffer.AsSpan(0, length);
        }
    }

    private sealed class Candidate
    {
        public int Count;
        public required DecodedData Data;

        // The ends of the reads furthest up and down the symbol, among those read in the direction of the first, and of the first
        // read in any other direction.
        public (Vector2 From, Vector2 To) Top, Bottom, Other;
        public bool Reported, HasOther;

        // The scan line of the first read, and of the last.
        public Vector2 LineStart, LineStep, LastLine, LastStep;
        public int LineLength;

        // The cells of a PlaceIndex that hold the candidate.
        public (int Level, int Left, int Top, int Right, int Bottom) Cells;

        /// <summary>A box around every middle that <see cref="IsAt"/> takes.</summary>
        public (Vector2 Min, Vector2 Max) Reach()
        {
            // Half a length along and a whole one down from a point between the two middles: at most 1.12 lengths away.
            var around = new Vector2((1.12f * (Top.To - Top.From).Length()) + 1);
            Vector2 top = (Top.From + Top.To) / 2, bottom = (Bottom.From + Bottom.To) / 2;
            return (Vector2.Min(top, bottom) - around, Vector2.Max(top, bottom) + around);
        }

        /// <summary>
        /// Whether a read is of the symbol these lines cross: its middle no further along the symbol than half the symbol's
        /// length from theirs, and no further from the lines than that length.
        /// </summary>
        public bool IsAt(Vector2 from, Vector2 to)
        {
            Vector2 along = Top.To - Top.From, middle = (from + to) / 2;
            float length = along.Length();
            along /= length;
            var down = new Vector2(-along.Y, along.X);
            Vector2 top = (Top.From + Top.To) / 2, bottom = (Bottom.From + Bottom.To) / 2;
            float a = Vector2.Dot(top, down), b = Vector2.Dot(bottom, down);
            Vector2 nearest = Vector2.Lerp(top, bottom, b > a ? Math.Clamp((Vector2.Dot(middle, down) - a) / (b - a), 0, 1) : 0);
            return MathF.Abs(Vector2.Dot(middle - nearest, along)) <= length / 2 && MathF.Abs(Vector2.Dot(middle - nearest, down)) <= length;
        }

        /// <summary>Whether a read that <see cref="IsAt"/> takes is of a symbol of its own: see <see cref="Apart"/>.</summary>
        public bool IsApart(Reads reads, Vector2 from, Vector2 to)
        {
            // A read as far off as one already found apart, on the same side, has the same light band between: it is not looked
            // for again, as every line of the other symbol would ask.
            Vector2 down = Vector2.Normalize(new Vector2(Top.From.Y - Top.To.Y, Top.To.X - Top.From.X));
            float at = Vector2.Dot((from + to) / 2, down);
            if (at >= _apartBelow || at <= _apartAbove)
            {
                return true;
            }

            if (!Apart(reads.Image, reads.Swapped, Top, Bottom, (from, to), ref _light))
            {
                return false;
            }

            if (at > Vector2.Dot((Top.From + Top.To) / 2, down))
            {
                _apartBelow = at;
            }
            else
            {
                _apartAbove = at;
            }

            return true;
        }

        // The nearest places found apart to either side, measured across the lines.
        private float _apartBelow = float.PositiveInfinity, _apartAbove = float.NegativeInfinity;

        // The level from which the picture counts as light beside this symbol, once read: every line of it says the same.
        private int _light = -1;

        /// <summary>Widens the lines the symbol was read on with another read.</summary>
        public void Cover(Vector2 from, Vector2 to)
        {
            Vector2 along = Top.To - Top.From;
            if (Vector2.Dot(Vector2.Normalize(along), Vector2.Normalize(to - from)) < 0.99f)
            {
                if (!HasOther)
                {
                    (Other, HasOther) = ((from, to), true);
                }

                return;
            }

            var down = new Vector2(-along.Y, along.X);
            if (Vector2.Dot(from - Top.From, down) < 0)
            {
                Top = (from, to);
            }

            if (Vector2.Dot(from - Bottom.From, down) > 0)
            {
                Bottom = (from, to);
            }
        }
    }

    /// <summary>
    /// The candidates of one content by where they are, as a grid for each size of candidate: a candidate is in the four cells at
    /// most that its reach touches, of cells no smaller than that reach.
    /// </summary>
    private sealed class PlaceIndex
    {
        private readonly Dictionary<(int Level, int X, int Y), List<int>> _cells = [];
        private uint _levels;

        /// <summary>Puts the candidate at <paramref name="at"/> where it now reaches; its earlier cells keep it too.</summary>
        public void Add(List<Candidate> candidates, int at)
        {
            Candidate candidate = candidates[at];
            (Vector2 min, Vector2 max) = candidate.Reach();
            float extent = MathF.Max(max.X - min.X, max.Y - min.Y);
            int level = BitOperations.Log2(BitOperations.RoundUpToPowerOf2((uint)extent + 1));
            float size = 1 << level;
            (int Level, int Left, int Top, int Right, int Bottom) cells =
                (level, (int)MathF.Floor(min.X / size), (int)MathF.Floor(min.Y / size), (int)MathF.Floor(max.X / size), (int)MathF.Floor(max.Y / size));
            if (cells == candidate.Cells)
            {
                return;
            }

            candidate.Cells = cells;
            _levels |= 1u << level;
            for (int y = cells.Top; y <= cells.Bottom; y++)
            {
                for (int x = cells.Left; x <= cells.Right; x++)
                {
                    ref List<int>? held = ref CollectionsMarshal.GetValueRefOrAddDefault(_cells, (level, x, y), out _);
                    (held ??= []).Add(at);
                }
            }
        }

        /// <summary>The first candidate in the list that the read is at, or -1.</summary>
        public int Find(List<Candidate> candidates, Reads reads, Vector2 from, Vector2 to)
        {
            Vector2 middle = (from + to) / 2;
            int first = int.MaxValue;
            for (uint levels = _levels; levels != 0; levels &= levels - 1)
            {
                int level = BitOperations.TrailingZeroCount(levels);
                float size = 1 << level;
                if (!_cells.TryGetValue((level, (int)MathF.Floor(middle.X / size), (int)MathF.Floor(middle.Y / size)), out List<int>? held))
                {
                    continue;
                }

                foreach (int at in held)
                {
                    if (at < first && candidates[at].IsAt(from, to) && !candidates[at].IsApart(reads, from, to))
                    {
                        first = at;
                    }
                }
            }

            return first == int.MaxValue ? -1 : first;
        }
    }

    /// <summary>
    /// Whether the picture between a symbol, read from its line <paramref name="top"/> to its line <paramref name="bottom"/>,
    /// and a read beside it says they are two symbols: some band between them is light along the whole symbol, as the space
    /// between two labels is. A band thinner than a scratch, or one that leaves a bar dark, does not. The level that counts as
    /// light is taken from the read when <paramref name="light"/> is negative, and kept there.
    /// </summary>
    internal static bool Apart(LuminanceImage image, bool inverted, (Vector2 From, Vector2 To) top, (Vector2 From, Vector2 To) bottom, (Vector2 From, Vector2 To) read, ref int light)
    {
        Vector2 along = top.To - top.From;
        float length = along.Length();
        if (length < 1)
        {
            return false;
        }

        along /= length;
        var down = new Vector2(-along.Y, along.X);
        float at = Vector2.Dot((read.From + read.To) / 2, down);
        float a = Vector2.Dot((top.From + top.To) / 2, down), b = Vector2.Dot((bottom.From + bottom.To) / 2, down);
        if (at >= MathF.Min(a, b) && at <= MathF.Max(a, b))
        {
            return false;
        }

        (Vector2 From, Vector2 To) edge = MathF.Abs(at - a) < MathF.Abs(at - b) ? top : bottom;
        float distance = at - Vector2.Dot((edge.From + edge.To) / 2, down);
        int steps = (int)MathF.Abs(distance), band = Math.Max(3, (int)(length / 96));
        if (steps <= band)
        {
            return false;
        }

        // The read may run the other way (the symbol upside down to it), or at an angle to the lines before.
        if (Vector2.Dot(read.To - read.From, along) < 0)
        {
            read = (read.To, read.From);
        }

        bool sameWay = Vector2.Dot(Vector2.Normalize(read.To - read.From), along) >= 0.99f;
        int invert = inverted ? 255 : 0, run = 0;
        int samples = (int)MathF.Ceiling(length);
        if (light < 0)
        {
            int low = 255, high = 0;
            for (int i = 0; i < samples; i++)
            {
                int value = At(image, Vector2.Lerp(read.From, read.To, (i + 0.5f) / samples)) ^ invert;
                (low, high) = (Math.Min(low, value), Math.Max(high, value));
            }

            light = high - ((high - low) / 4);
        }

        Vector2 shift = down * MathF.Sign(distance);
        for (int t = 1; t < steps; t++)
        {
            float share = t / MathF.Abs(distance);
            Vector2 from = sameWay ? Vector2.Lerp(edge.From, read.From, share) : edge.From + (shift * t);
            Vector2 to = sameWay ? Vector2.Lerp(edge.To, read.To, share) : edge.To + (shift * t);

            // A line through bars meets one at once, so only the light lines are read to their end.
            int i = 0;
            while (i < samples && (At(image, Vector2.Lerp(from, to, (i + 0.5f) / samples)) ^ invert) >= light)
            {
                i++;
            }

            run = i == samples ? run + 1 : 0;
            if (run >= band)
            {
                return true;
            }
        }

        return false;

        // Outside the image counts as white, as on the scan lines.
        int At(LuminanceImage image, Vector2 point)
        {
            int x = (int)(point.X + 0.01f), y = (int)(point.Y + 0.01f);
            return (uint)x < (uint)image.Width && (uint)y < (uint)image.Height ? image[x, y] : 255 ^ invert;
        }
    }

    /// <summary>The scan lines for an angle: start point, unit step along the line, and length in samples.</summary>
    private static IEnumerable<(Vector2 Start, Vector2 Step, int Length)> Lines(int width, int height, int angle, int effort)
    {
        // Lines from the middle outwards; more of them at higher effort.
        int count = effort <= 2 ? 9 : effort <= 5 ? 29 : effort <= 8 ? 61 : 151;
        if (angle is 0 or 90)
        {
            int across = angle == 0 ? height : width, along = angle == 0 ? width : height;
            int lines = Math.Min(count, across);
            float spacing = (float)across / (lines + 1);
            foreach (int k in Outward(lines))
            {
                float position = spacing * (k + 1);
                yield return angle == 0
                    ? (new Vector2(0, MathF.Floor(position)), new Vector2(1, 0), along)
                    : (new Vector2(MathF.Floor(position), 0), new Vector2(0, 1), along);
            }

            yield break;
        }

        // Diagonals at 45 and 135 degrees, spaced across the image.
        float diagonal = MathF.Sqrt((width * width) + (height * height));
        var direction = angle == 45 ? Vector2.Normalize(new Vector2(1, 1)) : Vector2.Normalize(new Vector2(1, -1));
        var normal = new Vector2(-direction.Y, direction.X);
        var center = new Vector2(width / 2f, height / 2f);
        int diagonals = Math.Min(count, (int)diagonal);
        float gap = diagonal / (diagonals + 1);
        foreach (int k in Outward(diagonals))
        {
            Vector2 middle = center + (normal * ((k + 1) * gap - (diagonal / 2)));
            Vector2 start = middle - (direction * (diagonal / 2));
            yield return (start, direction, (int)diagonal);
        }
    }

    /// <summary>Indices 0 to n - 1 from the middle outwards.</summary>
    private static IEnumerable<int> Outward(int n)
    {
        int middle = n / 2;
        yield return middle;
        for (int d = 1; d <= n; d++)
        {
            if (middle + d < n)
            {
                yield return middle + d;
            }

            if (middle - d >= 0)
            {
                yield return middle - d;
            }
        }
    }

    /// <summary>Luminance along a line, nearest sample; outside the image counts as white.</summary>
    private static ReadOnlySpan<byte> Sample(LuminanceImage image, Vector2 start, Vector2 step, int length, LineBuffers line)
    {
        if (step == new Vector2(1, 0))
        {
            return image.Row((int)start.Y)[..length];
        }

        if (line.Samples.Length < length)
        {
            line.Samples = new byte[length];
        }

        Span<byte> samples = line.Samples.AsSpan(0, length);
        if (step == new Vector2(0, 1) && start.X == MathF.Floor(start.X) && start.Y == MathF.Floor(start.Y) && start.Y >= 0 && start.Y + length < 1 << 24
            && start.X >= 0 && start.X < image.Width)
        {
            // A column: the same samples as below, without the arithmetic per sample.
            int column = (int)start.X, top = (int)start.Y, inside = Math.Clamp(image.Height - top, 0, length);
            for (int i = 0; i < inside; i++)
            {
                samples[i] = image[column, top + i];
            }

            samples[inside..].Fill(255);
            return samples;
        }

        for (int i = 0; i < length; i++)
        {
            int x = (int)(start.X + (step.X * i)), y = (int)(start.Y + (step.Y * i));
            samples[i] = (uint)x < (uint)image.Width && (uint)y < (uint)image.Height ? image[x, y] : (byte)255;
        }

        return samples;
    }

    private static void ReadLine(ReadOnlySpan<byte> samples, Vector2 start, Vector2 step, BarcodeFormat formats, LineBuffers line, Reads? normal, Reads? swapped)
    {
        Binarizer.RowRuns(samples, line.Runs, line.Offsets, ref line.Work);
        ReadRuns(line, samples.Length, start, step, formats, normal, swapped);
        Binarizer.AdaptiveRowRuns(samples, line.Runs, line.Offsets, ref line.Work, ref line.Prefix);
        ReadRuns(line, samples.Length, start, step, formats, normal, swapped);
    }

    /// <summary>Reads a line's runs as seen and, when asked, with light and dark swapped: the runs behind an empty light run.</summary>
    private static void ReadRuns(LineBuffers line, int length, Vector2 start, Vector2 step, BarcodeFormat formats, Reads? normal, Reads? swapped)
    {
        ReadOnlySpan<float> runs = CollectionsMarshal.AsSpan(line.Runs), offsets = CollectionsMarshal.AsSpan(line.Offsets);
        if (normal is not null)
        {
            ReadRuns(line, runs, offsets, length, start, step, formats, normal);
        }

        if (swapped is not null)
        {
            Span<float> shifted = LineBuffers.Grow(ref line.Shifted, runs.Length + 1), shiftedOffsets = LineBuffers.Grow(ref line.ShiftedOffsets, offsets.Length + 1);
            shifted[0] = 0;
            shiftedOffsets[0] = 0;
            runs.CopyTo(shifted[1..]);
            offsets.CopyTo(shiftedOffsets[1..]);
            ReadRuns(line, shifted, shiftedOffsets, length, start, step, formats, swapped);
        }
    }

    /// <summary>Reads the runs left to right, then right to left (the symbol upside down).</summary>
    private static void ReadRuns(LineBuffers line, ReadOnlySpan<float> runs, ReadOnlySpan<float> offsets, int length, Vector2 start, Vector2 step, BarcodeFormat formats, Reads reads)
    {
        for (int from = 1; LinearDecoder.Read(runs, offsets, formats, line.Code39FullAscii, from) is LinearRead read; from = After(offsets, from, read.End))
        {
            Vote(read, start + (step * read.Start), start + (step * read.End), (start, step, length), reads);
        }

        if ((formats & DataBarCollector.Formats) != 0)
        {
            reads.DataBar.Add(runs, offsets, start, step, formats, reads.DataBarFound);
        }

        // Reversed: the runs backwards, light first again; positions measured from the far end.
        int lead = runs.Length % 2 == 0 ? 1 : 0, count = runs.Length + lead;
        Span<float> back = LineBuffers.Grow(ref line.Back, count), backPositions = LineBuffers.Grow(ref line.BackOffsets, count + 1);
        if (lead == 1)
        {
            back[0] = 0;
        }

        for (int i = 0; i < runs.Length; i++)
        {
            back[lead + i] = runs[runs.Length - 1 - i];
        }

        float at = 0;
        for (int i = 0; i < count; i++)
        {
            backPositions[i] = at;
            at += back[i];
        }

        backPositions[count] = length;
        for (int from = 1; LinearDecoder.Read(back, backPositions, formats, line.Code39FullAscii, from) is LinearRead reversed; from = After(backPositions, from, reversed.End))
        {
            Vote(reversed, start + (step * (length - reversed.Start)), start + (step * (length - reversed.End)), (start, step, length), reads);
        }

        if ((formats & DataBarCollector.Formats) != 0)
        {
            reads.DataBar.Add(back, backPositions, start + (step * length), -step, formats, reads.DataBarFound);
            foreach ((DecodedData data, Vector2 from, Vector2 to) in reads.DataBarFound)
            {
                Vote(new LinearRead(data, 0, 0), from, to, (start, step, length), reads);
            }

            reads.DataBarFound.Clear();
        }
    }

    /// <summary>The first dark run past a symbol that ends at <paramref name="end"/>, and past <paramref name="from"/>.</summary>
    private static int After(ReadOnlySpan<float> offsets, int from, float end)
    {
        int next = from + 2;
        while (next < offsets.Length - 1 && offsets[next] < end)
        {
            next += 2;
        }

        return next;
    }

    private static void Vote(LinearRead read, Vector2 from, Vector2 to, (Vector2 Start, Vector2 Step, int Length) line, Reads reads)
    {
        var key = (read.Data.Format, read.Data.Text);
        if (!reads.Votes.TryGetValue(key, out List<Candidate>? same))
        {
            reads.Votes[key] = same = [];
        }

        // The same content elsewhere in the picture is another symbol (a stacked DataBar is read from pieces, anywhere).
        bool anywhere = (read.Data.Format & DataBarCollector.Formats) != 0;
        int at = -1;
        PlaceIndex? places = null;
        if (anywhere)
        {
            at = same.Count > 0 ? 0 : -1;
        }
        else if (same.Count <= SearchedList)
        {
            for (int i = 0; i < same.Count && at < 0; i++)
            {
                if (same[i].IsAt(from, to) && !same[i].IsApart(reads, from, to))
                {
                    at = i;
                }
            }
        }
        else
        {
            if (!reads.Places.TryGetValue(same, out places))
            {
                reads.Places.Add(same, places = new PlaceIndex());
                for (int i = 0; i < same.Count; i++)
                {
                    places.Add(same, i);
                }
            }

            at = places.Find(same, reads, from, to);
        }

        if (at < 0)
        {
            same.Add(new Candidate { Count = 1, Data = read.Data, Top = (from, to), Bottom = (from, to), LineStart = line.Start, LineStep = line.Step, LineLength = line.Length, LastLine = line.Start, LastStep = line.Step });
            places?.Add(same, same.Count - 1);
            return;
        }

        Candidate candidate = same[at];

        // The two thresholds of one line are one reading of it: votes come from different lines.
        if (line.Start == candidate.LastLine && line.Step == candidate.LastStep)
        {
            return;
        }

        (candidate.LastLine, candidate.LastStep) = (line.Start, line.Step);

        // A line that also read the add-on wins over one that did not.
        if (candidate.Data.AddOn is null && read.Data.AddOn is not null)
        {
            candidate.Data = read.Data;
        }

        candidate.Count++;
        candidate.Cover(from, to);
        places?.Add(same, at);
        if (!candidate.Reported && candidate.Count >= 2)
        {
            candidate.Reported = true;
            reads.Reported.Add(candidate);
        }
    }
}

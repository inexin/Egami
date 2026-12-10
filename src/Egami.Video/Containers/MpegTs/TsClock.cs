namespace Egami.Video.Containers.MpegTs;

/// <summary>
/// Turns a program's 33-bit, 90 kHz PES timestamps (H.222.0 2.4.3.7) into one 64-bit time line for all of its streams. Each
/// timestamp is placed nearest the stream's last one, so wraps at 2^33 ticks (about 26.5 hours) carry on upwards. A stream
/// whose decoding times go backwards, or forwards by more than <see cref="MaxGap"/>, has met a jump, such as a splice or a
/// restarted encoder: the new times are mapped to continue where the program's packets so far end. Each stream follows
/// the mappings in turn, so streams that reach the jump later, interleaved as they are, take the same mapping.
/// </summary>
internal sealed class TsClock
{
    /// <summary>The ticks in a second.</summary>
    public const int Rate = 90000;

    /// <summary>How far forward a stream's timestamps may move before a jump is assumed, in ticks: 10 seconds.</summary>
    public const long MaxGap = 10L * Rate;

    private const long Wrap = 1L << 33;

    // Mapping i places a raw timestamp at raw + _offsets[i], moved by whole wraps. Mappings are only added, so a state saved
    // before a jump stays valid when the jump is read again.
    private readonly List<long> _offsets = [0];
    private State _state;

    public TsClock(int streams) => _state = new State(new int[streams], new long[streams], new bool[streams], 0, false, 0);

    /// <summary>Gets how many jumps were stitched.</summary>
    public int Jumps => _state.Jumps;

    /// <summary>Places a stream's 33-bit decoding (or presentation) timestamp on the time line.</summary>
    public long Place(int stream, long raw)
    {
        raw &= Wrap - 1;
        State s = _state;
        if (!s.Started)
        {
            s.Started = true;
            s.Last = raw;
        }

        int m = s.Mapping[stream];
        bool known = s.Has[stream];
        long near = known ? s.StreamLast[stream] : s.Last;
        long time = Nearest(raw + _offsets[m], near);
        if (known && Jumped(time, near))
        {
            bool placed = false;
            while (m + 1 < _offsets.Count)
            {
                m++;
                time = Nearest(raw + _offsets[m], near);
                if (!Jumped(time, near))
                {
                    placed = true;
                    break;
                }
            }

            if (!placed)
            {
                s.Jumps++;
                time = s.Last;
                _offsets.Add(time - raw);
                m = _offsets.Count - 1;
            }
        }

        s.Mapping[stream] = m;
        s.StreamLast[stream] = time;
        s.Has[stream] = true;
        s.Last = Math.Max(s.Last, time);
        _state = s;
        return time;
    }

    /// <summary>Notes where a packet made from placed times ends, so that times after a jump follow it.</summary>
    public void Extend(long end) => _state.Last = Math.Max(_state.Last, end);

    /// <summary>Places a PES packet's PTS beside its DTS, once that is placed: as far from it as the raw values are, across a wrap too.</summary>
    public static long Beside(long rawPts, long rawDts, long placedDts) => placedDts + Nearest((rawPts - rawDts) & (Wrap - 1), 0);

    /// <summary>Saves the state, for a seek back to this point.</summary>
    public State Save() => Copy(_state);

    /// <summary>Saves the state into <paramref name="target"/>'s arrays, made by <see cref="NewState"/>, without allocating.</summary>
    public void SaveInto(ref State target)
    {
        _state.Mapping.CopyTo(target.Mapping, 0);
        _state.StreamLast.CopyTo(target.StreamLast, 0);
        _state.Has.CopyTo(target.Has, 0);
        target.Last = _state.Last;
        target.Started = _state.Started;
        target.Jumps = _state.Jumps;
    }

    /// <summary>Makes a state with arrays of the right size, for <see cref="SaveInto"/>.</summary>
    public State NewState() => new(new int[_state.Mapping.Length], new long[_state.Mapping.Length], new bool[_state.Mapping.Length], 0, false, 0);

    /// <summary>Copies a saved state.</summary>
    public static State Copy(State state) => state with { Mapping = (int[])state.Mapping.Clone(), StreamLast = (long[])state.StreamLast.Clone(), Has = (bool[])state.Has.Clone() };

    /// <summary>Goes back to a saved state.</summary>
    public void Restore(State state) => _state = Copy(state);

    /// <summary>
    /// Starts the time line afresh where a raw timestamp is known to belong, after a seek into the middle of the file: every
    /// stream maps raw timestamps as that one is, and nothing is known of their last times.
    /// </summary>
    public void Anchor(long raw, long placed)
    {
        long offset = placed - (raw & (Wrap - 1));
        int m = _offsets.IndexOf(offset);
        if (m < 0)
        {
            _offsets.Add(offset);
            m = _offsets.Count - 1;
        }

        int count = _state.Mapping.Length;
        int[] mapping = new int[count];
        Array.Fill(mapping, m);
        _state = new State(mapping, new long[count], new bool[count], placed, true, _state.Jumps);
    }

    /// <summary>Forgets every stream's place, as at the start of the file.</summary>
    public void Clear() => _state = new State(new int[_state.Mapping.Length], new long[_state.Mapping.Length], new bool[_state.Mapping.Length], 0, false, _state.Jumps);

    private static bool Jumped(long time, long last) => time < last || time > last + MaxGap;

    /// <summary>Moves <paramref name="time"/> by whole wraps to the value nearest <paramref name="near"/>.</summary>
    private static long Nearest(long time, long near)
    {
        long delta = (time - near) % Wrap;
        if (delta >= Wrap / 2)
        {
            delta -= Wrap;
        }
        else if (delta < -Wrap / 2)
        {
            delta += Wrap;
        }

        return near + delta;
    }

    /// <summary>Each stream's mapping and last time, the program's latest time and the jumps so far.</summary>
    internal record struct State(int[] Mapping, long[] StreamLast, bool[] Has, long Last, bool Started, int Jumps);
}

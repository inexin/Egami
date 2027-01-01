using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Egami.VectorFormats.Lottie;

/// <summary>How a property goes on outside its keyframes.</summary>
internal enum LoopType
{
    Cycle,
    PingPong,
    Offset,
    Continue,
}

/// <summary>Where the keyframes are read for a frame, and what is added: the value at <c>At</c> plus <c>Times</c> times what changed from <c>From</c> to <c>To</c>.</summary>
internal readonly record struct LoopSample(double At, double From = 0, double To = 0, double Times = 0)
{
    /// <summary>Gets which run through a cycle the frame is in, 0 outside them: the value jumps where it changes.</summary>
    public double Lap { get; init; }

    /// <summary>Gets whether the keyframes are read backwards as the frames go on, as every other run of a ping-pong does.</summary>
    public bool Backwards { get; init; }
}

/// <summary>
/// After Effects' <c>loopOut</c> and <c>loopIn</c>, the two expressions played without running a script: a property repeats
/// some of its keyframes after the last one, or before the first.
/// </summary>
internal sealed class Loop
{
    /// <summary>Scripts longer than this are not one of the two calls.</summary>
    internal const int MaxLength = 500;

    // One of the two calls, or its Duration form, with the kind of loop and the length.
    private static readonly Regex Call = new(
        """^(?:var\$bm_rt;)?(?:\$bm_rt=)?(?:thisProperty\.)?loop_?(?<way>Out|In|out|in)(?<duration>Duration)?\((?:(?:'(?<type>[A-Za-z]*)'|"(?<type>[A-Za-z]*)")(?:,(?<length>[0-9]{1,6}(?:\.[0-9]{1,6})?))?)?\);?$""",
        RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    // The step over which the rate of change is taken for "continue", in frames.
    private const double Step = 0.01;

    private bool _after;
    private LoopType _type;

    // The keyframes of the looped stretch less one, or with _byDuration the stretch in frames; 0 for all of it.
    private double _length;
    private bool _byDuration;
    private float _layerIn, _layerOut;

    /// <summary>Gets whether the loop adds to the keyframes' values, as offset and continue do, rather than only repeating them.</summary>
    public bool Adds => _type is LoopType.Offset or LoopType.Continue;

    /// <summary>Gets whether the loop goes on by a rate of change rather than repeating keyframes.</summary>
    public bool Continues => _type == LoopType.Continue;

    /// <summary>Gets whether the loop goes on by the rate of change after the last keyframe.</summary>
    public bool ContinuesAfter => _type == LoopType.Continue && _after;

    /// <summary>
    /// Reads a script that is nothing but a call of <c>loopOut</c>, <c>loopIn</c> or their <c>Duration</c> forms, as exporters
    /// write it; <see langword="null"/> for any other.
    /// </summary>
    public static Loop? Parse(string script, double frameRate, float layerIn, float layerOut)
    {
        if (script.Length > MaxLength)
        {
            return null;
        }

        StringBuilder code = new(script.Length);
        foreach (string line in script.Split('\n'))
        {
            int comment = line.IndexOf("//", StringComparison.Ordinal);
            foreach (char c in comment < 0 ? line : line[..comment])
            {
                if (!char.IsWhiteSpace(c))
                {
                    code.Append(c);
                }
            }
        }

        Match call = Call.Match(code.ToString());
        if (!call.Success)
        {
            return null;
        }

        double length = 0;
        if (call.Groups["length"].Success && !double.TryParse(call.Groups["length"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out length))
        {
            return null;
        }

        bool byDuration = call.Groups["duration"].Success;
        return new Loop
        {
            _after = string.Equals(call.Groups["way"].Value, "out", StringComparison.OrdinalIgnoreCase),
            _type = call.Groups["type"].Value.ToLowerInvariant() switch
            {
                "pingpong" => LoopType.PingPong,
                "offset" => LoopType.Offset,
                "continue" => LoopType.Continue,
                _ => LoopType.Cycle,
            },
            _length = double.IsFinite(length) ? Math.Max(0, byDuration ? length * frameRate : Math.Floor(length)) : 0,
            _byDuration = byDuration,
            _layerIn = layerIn,
            _layerOut = layerOut,
        };
    }

    /// <summary>The sample for a frame of a property whose keyframes, two or more, are at the times <paramref name="time"/> reads from <paramref name="of"/>.</summary>
    public LoopSample At<T>(double frame, int keys, T of, Func<T, int, double> time)
    {
        double first = time(of, 0), last = time(of, keys - 1);
        if (_after ? !(frame > last) : !(frame < first))
        {
            return new LoopSample(frame);
        }

        if (_type == LoopType.Continue)
        {
            return _after
                ? new LoopSample(last, last - Step, last, (frame - last) / Step)
                : new LoopSample(first, first + Step, first, (first - frame) / Step);
        }

        // The stretch that repeats: the last keyframes for loopOut, the first for loopIn.
        double start = first, end = last;
        if (_byDuration)
        {
            if (_after)
            {
                start = _length > 0 ? last - _length : _layerIn;
            }
            else
            {
                end = _length > 0 ? first + _length : _layerOut;
            }
        }
        else if (_length > 0 && _length < keys - 1)
        {
            if (_after)
            {
                start = time(of, keys - 1 - (int)_length);
            }
            else
            {
                end = time(of, (int)_length);
            }
        }

        double length = end - start;
        // A stretch far shorter than a frame holds nothing to repeat, and its repeats would be past any count.
        if (!(length >= Step))
        {
            return new LoopSample(frame);
        }

        // How far past the stretch's end, or before its start, and how many whole stretches that is.
        double past = _after ? frame - start : start - frame;
        double whole = Math.Floor(past / length), rest = past - (whole * length);
        double forward = _after ? start + rest : end - rest;
        return _type switch
        {
            LoopType.Offset => new LoopSample(forward, start, end, _after ? whole : -(whole + 1)),

            // Every other stretch runs backwards.
            LoopType.PingPong => new LoopSample(whole % 2 == 0 ? start + rest : end - rest, start, end) { Backwards = (whole % 2 != 0) == _after },
            _ => new LoopSample(forward, start, end) { Lap = _after ? whole + 1 : -(whole + 1) },
        };
    }
}

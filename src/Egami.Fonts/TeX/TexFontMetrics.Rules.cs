namespace Egami.Fonts.TeX;

// The ligature and kern program as pairs, for writing it as OpenType layout tables.
public sealed partial class TexFontMetrics
{
    // Whether words have a left boundary program.
    internal bool HasLeftBoundaryProgram => _leftProgram >= 0;

    // The right boundary character's code, or -1.
    internal int RightBoundaryCode => _boundaryChar < NonChar ? _boundaryChar : -1;

    // The first instruction for each next character in a character's program, which is the one TeX obeys. A next character the
    // font lacks (a boundary character that is none) is listed like any other.
    internal Dictionary<int, TexLigKernRule> Rules(int code)
    {
        var rules = new Dictionary<int, TexLigKernRule>();
        for (int step = _programs[code]; step >= 0;)
        {
            int at = _ligStart + (4 * step);
            int skip = _tfm[at];
            if (skip <= StopFlag)
            {
                int op = _tfm[at + 2], remainder = _tfm[at + 3];
                int index = (256 * (op - KernFlag)) + remainder;
                rules.TryAdd(_tfm[at + 1], op >= KernFlag
                    ? new TexLigKernRule(-1, 0, index < _nk ? (int)Word(_kernStart + (4 * index)) : 0)
                    : new TexLigKernRule(op, (byte)remainder, 0));
            }

            step = skip >= StopFlag ? -1 : step + skip + 1;
        }

        return rules;
    }
}

// Op is -1 for a kern, else TeX's op byte of a ligature, which puts Character in; Kern is a fix_word.
internal readonly record struct TexLigKernRule(int Op, byte Character, int Kern)
{
    public bool IsKern => Op < 0;
}

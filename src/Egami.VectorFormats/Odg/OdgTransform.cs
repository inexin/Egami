using System.Numerics;

using Egami.VectorFormats.Odf;

namespace Egami.VectorFormats.Odg;

/// <summary>
/// draw:transform (ODF 1.3 Part 3, 19.228): rotate, translate, scale, skewX, skewY and matrix, applied in the order written.
/// Angles are radians, counter-clockwise on the page; translations are lengths. Moved from Egap's ODP reader (same
/// maintainer, MIT).
/// </summary>
internal static class OdgTransform
{
    /// <summary>The largest element of a transform; with it a shape's matrix times a page's stays finite.</summary>
    private const float MaxElement = 1e9f;

    /// <summary>The transform of a draw:transform value, or null when it cannot be read.</summary>
    public static Matrix3x2? Parse(string value)
    {
        // Doubles while composing, as the file's lengths and angles are.
        (double A, double B, double C, double D, double E, double F) result = (1, 0, 0, 1, 0, 0);
        int i = 0;
        int count = 0;
        while (i < value.Length)
        {
            while (i < value.Length && (char.IsWhiteSpace(value[i]) || value[i] == ','))
            {
                i++;
            }

            if (i >= value.Length)
            {
                break;
            }

            int nameStart = i;
            while (i < value.Length && char.IsAsciiLetter(value[i]))
            {
                i++;
            }

            string name = value[nameStart..i];
            int open = value.IndexOf('(', i);
            int close = open < 0 ? -1 : value.IndexOf(')', open);
            if (name.Length == 0 || open < 0 || close < 0 || ++count > 64)
            {
                return null;
            }

            string[] parts = value[(open + 1)..close].Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
            i = close + 1;
            (double A, double B, double C, double D, double E, double F) step;
            switch (name)
            {
                case "rotate" when parts.Length >= 1 && OdfUnits.Number(parts[0]) is { } angle:
                    {
                        // Counter-clockwise on the page, whose y axis points down.
                        double cos = Math.Cos(angle), sin = Math.Sin(angle);
                        step = (cos, -sin, sin, cos, 0, 0);
                        break;
                    }

                case "translate" when parts.Length >= 1 && OdfUnits.Length(parts[0]) is { } tx:
                    step = (1, 0, 0, 1, tx, parts.Length > 1 ? OdfUnits.Length(parts[1]) ?? 0 : 0);
                    break;
                case "scale" when parts.Length >= 1 && OdfUnits.Number(parts[0]) is { } sx:
                    step = (sx, 0, 0, parts.Length > 1 ? OdfUnits.Number(parts[1]) ?? sx : sx, 0, 0);
                    break;
                case "skewX" when parts.Length >= 1 && OdfUnits.Number(parts[0]) is { } skewX:
                    step = (1, 0, Math.Tan(skewX), 1, 0, 0);
                    break;
                case "skewY" when parts.Length >= 1 && OdfUnits.Number(parts[0]) is { } skewY:
                    step = (1, Math.Tan(skewY), 0, 1, 0, 0);
                    break;
                case "matrix" when parts.Length == 6:
                    {
                        double?[] m = [.. parts.Select((p, k) => k < 4 ? OdfUnits.Number(p) : OdfUnits.Length(p))];
                        if (Array.Exists(m, v => v is null))
                        {
                            return null;
                        }

                        step = (m[0]!.Value, m[1]!.Value, m[2]!.Value, m[3]!.Value, m[4]!.Value, m[5]!.Value);
                        break;
                    }

                default:
                    return null;
            }

            // This step after what came before.
            result = (
                (step.A * result.A) + (step.C * result.B),
                (step.B * result.A) + (step.D * result.B),
                (step.A * result.C) + (step.C * result.D),
                (step.B * result.C) + (step.D * result.D),
                (step.A * result.E) + (step.C * result.F) + step.E,
                (step.B * result.E) + (step.D * result.F) + step.F);
        }

        Matrix3x2 matrix = new((float)result.A, (float)result.B, (float)result.C, (float)result.D, (float)result.E, (float)result.F);
        return InRange(matrix.M11) && InRange(matrix.M12) && InRange(matrix.M21) && InRange(matrix.M22)
            && InRange(matrix.M31) && InRange(matrix.M32) ? matrix : null;

        static bool InRange(float v) => Math.Abs(v) <= MaxElement; // false for NaN too
    }
}

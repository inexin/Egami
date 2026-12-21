using System.Diagnostics.CodeAnalysis;

namespace Egami.Formats.Extended.Raw;

/// <summary>
/// The tone curve of a Nikon small raw (sNEF): its samples are the camera's tone-mapped values, and Adobe DNG Converter's DNG of
/// the file linearizes them with one fixed table (the same for every body measured, whatever the picture control). The curve is
/// kept as 257 measured knots, one per 256 input values, and the table is cubic Hermite through them with central-difference
/// tangents, which lands within 3 of 65535 of Adobe's table everywhere.
/// </summary>
internal static class NikonSmallCurve
{
    /// <summary>The distance between two knots; the last interval is one shorter, ending at 65535.</summary>
    private const int Step = 256;

    /// <summary>Adobe's table at every 256th input and at 65535.</summary>
    private static readonly ushort[] Knots =
    [
        0, 44, 88, 131, 175, 219, 264, 308, 353, 398, 443, 488, 534, 580, 627, 674,
        722, 770, 819, 868, 918, 968, 1019, 1071, 1124, 1177, 1231, 1286, 1341, 1398, 1456, 1514,
        1573, 1634, 1695, 1758, 1821, 1886, 1951, 2018, 2086, 2156, 2226, 2298, 2371, 2445, 2521, 2598,
        2676, 2756, 2837, 2920, 3004, 3090, 3177, 3266, 3356, 3448, 3541, 3636, 3733, 3831, 3931, 4033,
        4137, 4242, 4349, 4458, 4568, 4681, 4795, 4911, 5029, 5148, 5270, 5393, 5519, 5646, 5775, 5906,
        6040, 6175, 6312, 6451, 6592, 6735, 6880, 7028, 7177, 7328, 7481, 7637, 7794, 7954, 8115, 8279,
        8445, 8613, 8783, 8955, 9129, 9305, 9484, 9664, 9847, 10032, 10219, 10408, 10599, 10792, 10988, 11185,
        11385, 11587, 11791, 11997, 12205, 12416, 12628, 12843, 13060, 13279, 13500, 13723, 13948, 14175, 14405, 14636,
        14870, 15106, 15344, 15584, 15826, 16070, 16316, 16564, 16814, 17067, 17321, 17578, 17836, 18097, 18359, 18624,
        18891, 19160, 19430, 19703, 19978, 20255, 20534, 20814, 21097, 21382, 21669, 21958, 22249, 22542, 22836, 23133,
        23432, 23733, 24036, 24341, 24648, 24957, 25268, 25581, 25896, 26213, 26532, 26853, 27176, 27501, 27828, 28158,
        28489, 28823, 29159, 29496, 29836, 30178, 30523, 30869, 31218, 31569, 31922, 32278, 32635, 32996, 33358, 33723,
        34090, 34460, 34832, 35207, 35584, 35964, 36347, 36732, 37120, 37510, 37904, 38300, 38699, 39101, 39506, 39915,
        40326, 40740, 41158, 41579, 42004, 42431, 42863, 43298, 43736, 44179, 44625, 45075, 45529, 45988, 46450, 46917,
        47388, 47863, 48343, 48828, 49318, 49812, 50312, 50817, 51326, 51842, 52363, 52889, 53422, 53960, 54505, 55055,
        55612, 56176, 56747, 57324, 57908, 58500, 59099, 59705, 60319, 60942, 61572, 62211, 62858, 63514, 64180, 64854,
        65535,
    ];

    private static readonly Lazy<ushort[]> Shared = new(Build);

    /// <summary>Gets the 65536-entry linearization table. Callers must not change it.</summary>
    [SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "Shared read-only table.")]
    public static ushort[] Table => Shared.Value;

    private static ushort[] Build()
    {
        ushort[] table = new ushort[65536];
        int n = Knots.Length;
        double[] at = new double[n];
        for (int i = 0; i < n; i++)
        {
            at[i] = i == n - 1 ? 65535 : i * Step;
        }

        double[] slope = new double[n];
        for (int i = 0; i < n; i++)
        {
            int lo = Math.Max(i - 1, 0), hi = Math.Min(i + 1, n - 1);
            slope[i] = (Knots[hi] - Knots[lo]) / (at[hi] - at[lo]);
        }

        for (int i = 0; i < n - 1; i++)
        {
            double x0 = at[i], width = at[i + 1] - x0;
            double y0 = Knots[i], y1 = Knots[i + 1], m0 = slope[i] * width, m1 = slope[i + 1] * width;
            int last = i == n - 2 ? 65535 : (int)at[i + 1] - 1;
            for (int x = (int)x0; x <= last; x++)
            {
                double t = (x - x0) / width, t2 = t * t, t3 = t2 * t;
                double v = (((2 * t3) - (3 * t2) + 1) * y0) + ((t3 - (2 * t2) + t) * m0) + (((-2 * t3) + (3 * t2)) * y1) + ((t3 - t2) * m1);
                table[x] = (ushort)Math.Clamp(Math.Round(v), 0, 65535);
            }
        }

        table[65535] = Knots[n - 1];
        return table;
    }
}

using System.Globalization;

namespace Egami.Formats.Extended.Dicom;

/// <summary>The actions of PS3.15 table E.1-1a.</summary>
internal enum DicomAction
{
    /// <summary>D: a dummy value of the VR, not empty.</summary>
    Dummy,

    /// <summary>Z: an empty value.</summary>
    Zero,

    /// <summary>X: removed.</summary>
    Remove,

    /// <summary>K: kept (a sequence with the profile applied to its items).</summary>
    Keep,

    /// <summary>C: cleaned.</summary>
    Clean,

    /// <summary>U: a new UID, the same for the same old UID.</summary>
    Uid,

    /// <summary>X/Z: removed unless the IOD needs it present.</summary>
    RemoveOrZero,

    /// <summary>X/D: removed unless the IOD needs a value.</summary>
    RemoveOrDummy,

    /// <summary>Z/D: empty unless the IOD needs a value.</summary>
    ZeroOrDummy,

    /// <summary>X/Z/D: removed unless the IOD needs it present or a value.</summary>
    RemoveOrZeroOrDummy,

    /// <summary>X/Z/U*: removed unless the IOD needs the sequence, whose instance UIDs are then replaced.</summary>
    RemoveOrZeroOrUid,
}

/// <summary>The option columns of PS3.15 table E.1-1, in its order.</summary>
internal enum DicomProfileOption
{
    SafePrivate,
    Uids,
    DeviceIdentity,
    InstitutionIdentity,
    PatientCharacteristics,
    FullDates,
    ModifiedDates,
    Descriptors,
    StructuredContent,
    Graphics,
}

/// <summary>One row of PS3.15 table E.1-1: the basic profile's action and what each option makes of it (K, C or nothing).</summary>
internal sealed record DicomDeidentificationRow(string Name, DicomAction Basic, string Options)
{
    /// <summary>Returns the option's action: <c>K</c>, <c>C</c> or <c>-</c>.</summary>
    public char Option(DicomProfileOption option) => Options[(int)option];
}

/// <summary>
/// PS3.15 tables E.1-1 (the Application Level Confidentiality Profile attributes) and E.3.10-1 (safe private attributes), from
/// DicomDeidentification.txt (made by tools/make-dicom-deidentification.py), read on first use.
/// </summary>
internal static class DicomDeidentification
{
    private static readonly Lazy<Tables> Data = new(Load);

    /// <summary>Gets the PS3.15 edition the tables were made from, such as <c>DICOM PS3.15 2026e</c>.</summary>
    public static string Edition => Data.Value.Edition;

    /// <summary>Gets the row every private attribute falls under.</summary>
    public static DicomDeidentificationRow Private => Data.Value.Private!;

    /// <summary>Returns the row of a public tag, matching the repeating groups (50xx,xxxx) and (60xx,eeee), or null.</summary>
    public static DicomDeidentificationRow? Find(DicomTag tag)
    {
        Tables tables = Data.Value;
        if (tables.Exact.TryGetValue(tag.Value, out DicomDeidentificationRow? row))
        {
            return row;
        }

        foreach ((uint mask, uint value, DicomDeidentificationRow masked) in tables.Masked)
        {
            if ((tag.Value & mask) == value)
            {
                return masked;
            }
        }

        return null;
    }

    /// <summary>Returns whether table E.3.10-1 lists element <c>xx</c><paramref name="element"/> of a private block of <paramref name="creator"/> in a group as safe.</summary>
    public static bool IsSafe(ushort group, byte element, string creator)
    {
        return Data.Value.Safe.Contains((group, element, creator));
    }

    /// <summary>Returns whether table E.3.10-1 lists a safe attribute as a sequence.</summary>
    public static bool IsSafeSequence(ushort group, byte element, string creator)
    {
        return Data.Value.SafeSequences.Contains((group, element, creator));
    }

    private static Tables Load()
    {
        Tables tables = new();
        using Stream stream = typeof(DicomDeidentification).Assembly.GetManifestResourceStream("Egami.Formats.Extended.Dicom.DicomDeidentification.txt")
            ?? throw new InvalidOperationException("The resource DicomDeidentification.txt is missing.");
        using StreamReader reader = new(stream);
        while (reader.ReadLine() is string line)
        {
            if (line.StartsWith('#'))
            {
                tables.Edition = line[2..].Split(',')[0];
                continue;
            }

            string[] f = line.Split('\t');
            if (f[0] == "S")
            {
                ushort group = ushort.Parse(f[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                byte element = byte.Parse(f[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                tables.Safe.Add((group, element, f[4]));
                if (f[3] == "SQ")
                {
                    tables.SafeSequences.Add((group, element, f[4]));
                }

                continue;
            }

            if (f[0] != "E")
            {
                continue;
            }

            DicomDeidentificationRow row = new(f[13], Action(f[2]), string.Concat(f[3..13].Select(o => o[0])));
            string tag = f[1];
            if (tag == "private")
            {
                tables.Private = row;
                continue;
            }

            uint value = uint.Parse(tag.Replace('x', '0'), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            if (tag.Contains('x', StringComparison.Ordinal))
            {
                uint mask = 0;
                for (int i = 0; i < 8; i++)
                {
                    mask = (mask << 4) | (tag[i] == 'x' ? 0u : 0xFu);
                }

                tables.Masked.Add((mask, value, row));
            }
            else
            {
                tables.Exact[value] = row;
            }
        }

        if (tables.Private is null)
        {
            throw new InvalidOperationException("DicomDeidentification.txt has no row for private attributes.");
        }

        return tables;
    }

    private static DicomAction Action(string code) => code switch
    {
        "D" => DicomAction.Dummy,
        "Z" => DicomAction.Zero,
        "X" => DicomAction.Remove,
        "K" => DicomAction.Keep,
        "C" => DicomAction.Clean,
        "U" => DicomAction.Uid,
        "X/Z" => DicomAction.RemoveOrZero,
        "X/D" => DicomAction.RemoveOrDummy,
        "Z/D" => DicomAction.ZeroOrDummy,
        "X/Z/D" => DicomAction.RemoveOrZeroOrDummy,
        "X/Z/U*" => DicomAction.RemoveOrZeroOrUid,
        _ => throw new InvalidOperationException($"DicomDeidentification.txt has an unknown action '{code}'."),
    };

    private sealed class Tables
    {
        public string Edition { get; set; } = "";

        public DicomDeidentificationRow? Private { get; set; }

        public Dictionary<uint, DicomDeidentificationRow> Exact { get; } = [];

        public List<(uint Mask, uint Value, DicomDeidentificationRow Row)> Masked { get; } = [];

        public HashSet<(ushort Group, byte Element, string Creator)> Safe { get; } = [];

        public HashSet<(ushort Group, byte Element, string Creator)> SafeSequences { get; } = [];
    }
}

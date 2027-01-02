using System.Buffers.Binary;
using System.Text;

namespace Egami.ContentCredentials;

/// <summary>One box of an ISO base media file, with the boxes inside it when its type is a container.</summary>
internal sealed class BmffBox
{
    internal required string Type { get; init; }

    internal required long Offset { get; init; }

    internal required long Size { get; init; }

    internal required int Header { get; init; }

    internal List<BmffBox> Children { get; } = [];

    internal long End => Offset + Size;
}

/// <summary>Reads the box tree of an ISO base media file, for the paths that a BMFF hash leaves out (C2PA 16.3.2, A.5).</summary>
internal static class BmffBoxes
{
    private const int MaxBoxes = 200_000;
    private const int MaxDepth = 16;

    internal static List<BmffBox> Read(AssetReader asset)
    {
        List<BmffBox> roots = [];
        int left = MaxBoxes;
        ReadInto(asset, 0, asset.Length, roots, 0, ref left);
        return roots;
    }

    /// <summary>Reads the boxes that lie one after another in a part of the file, such as the payload of a uuid box.</summary>
    internal static List<BmffBox> Read(AssetReader asset, long start, long end)
    {
        List<BmffBox> boxes = [];
        int left = MaxBoxes;
        ReadInto(asset, start, end, boxes, 0, ref left);
        return boxes;
    }

    /// <summary>
    /// Returns the boxes a path such as <c>/moov[1]/pssh</c> names: each step is a box type, with the place among the boxes of
    /// that type, counted from 1, when only one is meant.
    /// </summary>
    internal static List<BmffBox> Find(List<BmffBox> roots, string path)
    {
        if (!path.StartsWith('/'))
        {
            return [];
        }

        List<BmffBox> found = [];
        List<List<BmffBox>> parents = [roots];
        foreach (string step in path[1..].Split('/'))
        {
            string type = step;
            int index = 0;
            int bracket = step.IndexOf('[', StringComparison.Ordinal);
            if (bracket >= 0)
            {
                if (!step.EndsWith(']')
                    || !int.TryParse(step.AsSpan(bracket + 1, step.Length - bracket - 2), System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture, out index)
                    || index < 1)
                {
                    return [];
                }

                type = step[..bracket];
            }

            found = [];
            foreach (List<BmffBox> siblings in parents)
            {
                int seen = 0;
                foreach (BmffBox box in siblings)
                {
                    if (box.Type == type && (++seen == index || index == 0))
                    {
                        found.Add(box);
                    }
                }
            }

            parents = [.. found.Select(b => b.Children)];
        }

        return found;
    }

    // The bytes before the child boxes of a container: a full box's version and flags, and an entry count.
    private static int? ContainerSkip(string type) => type switch
    {
        "moov" or "trak" or "mdia" or "minf" or "stbl" or "dinf" or "edts" or "mvex" or "moof" or "traf" or "mfra" or "udta"
            or "iprp" or "ipco" or "schi" or "sinf" or "strk" or "strd" or "meco" or "ilst" => 0,
        "meta" => 4,
        "iref" => 4,
        "dref" => 8,
        _ => null,
    };

    private static void ReadInto(AssetReader asset, long position, long end, List<BmffBox> boxes, int depth, ref int left)
    {
        Span<byte> head = stackalloc byte[16];
        while (end - position >= 8 && asset.Read(position, head) >= 8)
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(head);
            int header = 8;
            if (size == 1)
            {
                size = (long)Math.Min(BinaryPrimitives.ReadUInt64BigEndian(head[8..]), long.MaxValue);
                header = 16;
            }
            else if (size == 0)
            {
                size = end - position;
            }

            if (size < header || size > end - position)
            {
                return;
            }

            if (--left < 0)
            {
                throw new CorruptDataException("C2PA", position, $"The file holds more than {MaxBoxes} boxes.");
            }

            BmffBox box = new() { Type = Encoding.Latin1.GetString(head.Slice(4, 4)), Offset = position, Size = size, Header = header };
            boxes.Add(box);
            if (depth < MaxDepth && ContainerSkip(box.Type) is int skip && size >= header + skip)
            {
                ReadInto(asset, position + header + skip, position + size, box.Children, depth + 1, ref left);
            }

            position += size;
        }
    }
}

using System.Buffers;

namespace Egami.ContentCredentials;

/// <summary>One CBOR data item as a tree, for the structures whose integer labels and exact bytes matter.</summary>
internal sealed class CborItem
{
    internal const int Unsigned = 0;
    internal const int Negative = 1;
    internal const int Bytes = 2;
    internal const int Text = 3;
    internal const int Array = 4;
    internal const int Map = 5;
    internal const int Tag = 6;
    internal const int Simple = 7;
    internal const ulong Null = 22;

    // A structure of this kind holds a few dozen items; more is hostile, and each item is an object.
    private const int MaxItems = 4096;

    private CborItem()
    {
    }

    /// <summary>Gets the major type.</summary>
    internal int Major { get; private init; }

    /// <summary>Gets the argument: the value of an integer or simple value, or the number of a tag.</summary>
    internal ulong Argument { get; private init; }

    /// <summary>Gets the item's own bytes, head included.</summary>
    internal ReadOnlyMemory<byte> Encoded { get; private set; }

    /// <summary>Gets the content of a byte or text string.</summary>
    internal ReadOnlyMemory<byte> Content { get; private set; }

    /// <summary>Gets the elements of an array, the content of a tag, or the keys and values of a map in turn.</summary>
    internal List<CborItem> Items { get; } = [];

    /// <summary>Gets the integer an item holds, when it is one that fits.</summary>
    internal long? Integer => Argument > long.MaxValue ? null
        : Major == Unsigned ? (long)Argument
        : Major == Negative ? -1 - (long)Argument
        : null;

    internal string? String => Major == Text ? System.Text.Encoding.UTF8.GetString(Content.Span) : null;

    /// <summary>Reads exactly one well-formed item, or <see langword="null"/> when the data is not that.</summary>
    internal static CborItem? TryRead(ReadOnlyMemory<byte> data)
    {
        try
        {
            if (!Cbor.IsWellFormed(data.Span))
            {
                return null;
            }
        }
        catch (CorruptDataException)
        {
            return null;
        }

        int position = 0;
        int left = MaxItems;
        return Read(data, ref position, ref left);
    }

    /// <summary>Returns the value of a map's entry with an integer label, or <see langword="null"/>.</summary>
    internal CborItem? this[long label]
    {
        get
        {
            for (int i = 0; Major == Map && i + 1 < Items.Count; i += 2)
            {
                if (Items[i].Integer == label)
                {
                    return Items[i + 1];
                }
            }

            return null;
        }
    }

    /// <summary>Returns the value of a map's entry with a text label, or <see langword="null"/>.</summary>
    internal CborItem? this[string label]
    {
        get
        {
            for (int i = 0; Major == Map && i + 1 < Items.Count; i += 2)
            {
                if (Items[i].String == label)
                {
                    return Items[i + 1];
                }
            }

            return null;
        }
    }

    /// <summary>Returns whether a map has no label twice, as COSE requires.</summary>
    internal bool HasUniqueLabels()
    {
        HashSet<string> seen = new(StringComparer.Ordinal);
        for (int i = 0; i + 1 < Items.Count; i += 2)
        {
            CborItem key = Items[i];
            string label = key.Integer is long number
                ? number.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : "\"" + (key.String ?? Convert.ToHexString(key.Encoded.Span));
            if (!seen.Add(label))
            {
                return false;
            }
        }

        return true;
    }

    // The data has passed IsWellFormed, so lengths and nesting need no further checks.
    private static CborItem? Read(ReadOnlyMemory<byte> data, ref int position, ref int left)
    {
        if (--left < 0)
        {
            return null;
        }

        int start = position;
        Cbor.ReadHead(data.Span, ref position, out int major, out int info, out ulong argument);
        bool indefinite = info == 31;
        CborItem item = new() { Major = major, Argument = argument };
        switch (major)
        {
            case Bytes or Text:
                if (!indefinite)
                {
                    item.Content = data.Slice(position, (int)argument);
                    position += (int)argument;
                }
                else
                {
                    ArrayBufferWriter<byte> joined = new();
                    while (data.Span[position] != 0xFF)
                    {
                        Cbor.ReadHead(data.Span, ref position, out _, out _, out ulong length);
                        joined.Write(data.Span.Slice(position, (int)length));
                        position += (int)length;
                    }

                    position++;
                    item.Content = joined.WrittenMemory;
                }

                break;
            case Array or Map:
                ulong count = argument * (major == Map ? 2UL : 1);
                for (ulong i = 0; indefinite ? data.Span[position] != 0xFF : i < count; i++)
                {
                    if (Read(data, ref position, ref left) is not CborItem child)
                    {
                        return null;
                    }

                    item.Items.Add(child);
                }

                position += indefinite ? 1 : 0;
                break;
            case Tag:
                if (Read(data, ref position, ref left) is not CborItem content)
                {
                    return null;
                }

                item.Items.Add(content);
                break;
            default:
                break;
        }

        item.Encoded = data[start..position];
        return item;
    }
}

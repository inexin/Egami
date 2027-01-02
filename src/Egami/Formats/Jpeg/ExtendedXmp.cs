using System.Security.Cryptography;
using System.Text;

using Egami.Metadata;

namespace Egami.Formats.Jpeg;

/// <summary>
/// Splits an XMP packet too big for one JPEG APP1 segment into the standard and extended portions of the XMP specification,
/// part 3, section 1.1.3.
/// </summary>
internal static class ExtendedXmp
{
    internal const string NoteNamespace = "http://ns.adobe.com/xmp/note/";
    internal const string LinkName = "HasExtendedXMP";
    private const string GainMapNamespace = "http://ns.adobe.com/hdr-gain-map/1.0/";
    private const string ContainerNamespace = "http://ns.google.com/photos/1.0/container/";

    /// <summary>The longest standard packet one APP1 segment holds.</summary>
    internal const int MaxStandard = 65502;

    /// <summary>
    /// Returns the packet to write in the standard segment and, when <paramref name="packet"/> is too big for it, the extended
    /// serialization to write behind it (else empty) with its GUID.
    /// </summary>
    /// <param name="packet">The packet.</param>
    /// <param name="keepThumbnails">Moves the thumbnails to the extended part instead of dropping them.</param>
    internal static (ReadOnlyMemory<byte> Standard, ReadOnlyMemory<byte> Extended, string Guid) Split(ReadOnlyMemory<byte> packet, bool keepThumbnails = false)
    {
        if (packet.Length <= MaxStandard)
        {
            return (packet, default, string.Empty);
        }

        XmpData main = XmpData.ParseHeld(packet.Span);
        if (main.IsDamaged)
        {
            throw new InvalidOperationException(
                $"The XMP packet is {packet.Length:N0} bytes, more than a JPEG segment holds, and cannot be split because it is not readable XMP.");
        }

        // Without whitespace and padding it may fit whole.
        byte[] compact = XmpWriter.Write(main, compact: true);
        if (compact.Length <= MaxStandard)
        {
            return (compact, default, string.Empty);
        }

        XmpData extended = new();
        foreach ((string ns, string prefix) in main.Prefixes)
        {
            extended.Prefixes[ns] = prefix;
        }

        // The XMP form of a thumbnail is large and JPEG has its own, so the specification drops it first.
        if (!keepThumbnails)
        {
            main.Fields.RemoveAll(f => f.Name == new XmpName(XmpNamespaces.XmpBasic, "Thumbnails"));
        }

        main.Set(new XmpName(NoteNamespace, LinkName), new string('0', 32));
        int length = XmpWriter.Write(main, compact: true).Length;

        // Then Camera Raw settings, the edit history, and whatever else is largest.
        Move(main, extended, f => f.Name.Namespace == XmpNamespaces.CameraRaw, ref length);
        if (length > MaxStandard)
        {
            Move(main, extended, f => f.Name == new XmpName(XmpNamespaces.Photoshop, "History"), ref length);
        }

        if (length > MaxStandard)
        {
            int empty = XmpWriter.Write(new XmpData(), compact: true).Length;
            List<(XmpField Field, int Size)> sized = [];
            foreach (XmpField field in main.Fields)
            {
                // Readers look for the gain map's properties in the standard packet.
                if (field.Name.Namespace is not (NoteNamespace or GainMapNamespace or ContainerNamespace))
                {
                    XmpData single = new();
                    single.AddParsed(field.Name, XmpValues.Copy(field.Value), field.Qualifiers);
                    sized.Add((field, XmpWriter.Write(single, compact: true).Length - empty));
                }
            }

            MoveLargest(main, extended, [.. sized.OrderByDescending(s => s.Size)], length);
        }

        byte[] rest = XmpWriter.Write(extended, compact: true, wrapper: false);
#pragma warning disable CA5351 // The XMP specification names MD5 for this identifier; it is not used for security.
        string guid = Convert.ToHexString(MD5.HashData(rest));
#pragma warning restore CA5351
        main.Set(new XmpName(NoteNamespace, LinkName), guid);
        byte[] standard = XmpWriter.Write(main, compact: true);
        return standard.Length <= MaxStandard
            ? (standard, rest, guid)
            : throw new InvalidOperationException("The XMP packet cannot be split into JPEG segments.");
    }

    /// <summary>
    /// <see cref="Split"/> with the thumbnails kept, or false when the packet is not readable XMP or its properties cannot be
    /// shared out between the two parts.
    /// </summary>
    internal static bool TrySplit(ReadOnlyMemory<byte> packet, out ReadOnlyMemory<byte> standard, out ReadOnlyMemory<byte> extended, out string guid)
    {
        try
        {
            (standard, extended, guid) = Split(packet, keepThumbnails: true);
            return true;
        }
        catch (InvalidOperationException)
        {
            (standard, extended, guid) = (default, default, string.Empty);
            return false;
        }
    }

    /// <summary>Returns whether a packet's bytes hold <paramref name="text"/>.</summary>
    internal static bool Contains(ReadOnlySpan<byte> packet, string text) => packet.IndexOf(Encoding.UTF8.GetBytes(text)) >= 0;

    private static void Move(XmpData from, XmpData to, Predicate<XmpField> which, ref int length)
    {
        List<XmpField> moved = from.Fields.FindAll(which);
        if (moved.Count == 0)
        {
            return;
        }

        foreach (XmpField field in moved)
        {
            to.AddParsed(field.Name, field.Value, field.Qualifiers);
        }

        from.Fields.RemoveAll(which);
        length = XmpWriter.Write(from, compact: true).Length;
    }

    // Moves properties, taken from the front of the list, until the rest fits the standard segment: the estimated sizes say how
    // many to try first, and where that is too few, the number tried doubles its step and then halves in. So the packet is
    // written a few dozen times at most, however many properties it has.
    private static void MoveLargest(XmpData main, XmpData extended, (XmpField Field, int Size)[] largest, int length)
    {
        // A property's place in the list, beside the property: by reference, as hashing a name takes as long as the name.
        Dictionary<XmpField, int> places = new(ReferenceEqualityComparer.Instance);
        int count = 0;
        for (int i = 0, estimate = length; i < largest.Length; i++)
        {
            places.Add(largest[i].Field, i);
            if (estimate > MaxStandard)
            {
                estimate -= largest[i].Size;
                count = i + 1;
            }
        }

        XmpField[] all = [.. main.Fields];
        int[] ranks = Array.ConvertAll(all, field => places.GetValueOrDefault(field, int.MaxValue));

        if (!Fits(count))
        {
            int tooFew = count;
            for (int step = 1; ; step *= 2)
            {
                count = (int)Math.Min(largest.Length, (long)tooFew + step);
                if (count == largest.Length || Fits(count))
                {
                    break;
                }

                tooFew = count;
            }

            while (count - tooFew > 1)
            {
                int middle = tooFew + ((count - tooFew) / 2);
                if (Fits(middle))
                {
                    count = middle;
                }
                else
                {
                    tooFew = middle;
                }
            }

            Keep(count);
        }

        for (int i = 0; i < count; i++)
        {
            (XmpField field, _) = largest[i];
            extended.AddParsed(field.Name, field.Value, field.Qualifiers);
        }

        void Keep(int moved)
        {
            main.Fields.Reset(all.Where((_, i) => ranks[i] >= moved));
        }

        bool Fits(int moved)
        {
            Keep(moved);
            return XmpWriter.Write(main, compact: true).Length <= MaxStandard;
        }
    }
}

using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Egami.Metadata;

/// <summary>
/// Photoshop image resource blocks (the Adobe Photoshop file format specification, "Image Resource Blocks"), as JPEG APP13, TIFF
/// and PSD carry them: a run of "8BIM" resources, each an id, a padded Pascal name and padded data. Egami parses only the IPTC
/// resource (0x0404) and keeps the rest as bytes; the IPTC digest (0x0425) is the MD5 of the IPTC bytes.
/// </summary>
internal static class PhotoshopResources
{
    public const ushort IptcId = 0x0404;
    public const ushort IptcDigestId = 0x0425;

    private static ReadOnlySpan<byte> Signature => "8BIM"u8;

    /// <summary>One resource: where it starts and ends in the block (padding included), its id and where its data is.</summary>
    public readonly record struct Resource(int Start, int End, ushort Id, int DataStart, int DataLength);

    /// <summary>Walks the block's resources. Returns false, with what came before, when a resource is damaged.</summary>
    public static bool TryWalk(ReadOnlySpan<byte> block, List<Resource> resources)
    {
        int at = 0;
        while (at < block.Length)
        {
            // Some writers pad the block's end with zeros.
            if (!block[at..].ContainsAnyExcept((byte)0))
            {
                return true;
            }

            if (block.Length - at < 12 || !block.Slice(at, 4).SequenceEqual(Signature))
            {
                return false;
            }

            ushort id = BinaryPrimitives.ReadUInt16BigEndian(block[(at + 4)..]);
            int name = 6 + ((block[at + 6] + 2) & ~1);
            if (block.Length - at < name + 4)
            {
                return false;
            }

            uint size = BinaryPrimitives.ReadUInt32BigEndian(block[(at + name)..]);
            int data = at + name + 4;
            if (size > block.Length - data)
            {
                return false;
            }

            int end = Math.Min(block.Length, data + (int)((size + 1) & ~1u));
            resources.Add(new Resource(at, end, id, data, (int)size));
            at = end;
        }

        return true;
    }

    /// <summary>Returns the IPTC resource's bytes, or empty.</summary>
    public static ReadOnlyMemory<byte> FindIptc(ReadOnlyMemory<byte> block, WarningList? warnings)
    {
        List<Resource> resources = [];
        if (!TryWalk(block.Span, resources))
        {
            warnings?.Add("Iptc.ResourceBlockDamaged", "The Photoshop resource block is damaged; it is kept as it was.");
        }

        return resources.Find(r => r.Id == IptcId) is { DataLength: > 0 } iptc ? block.Slice(iptc.DataStart, iptc.DataLength) : default;
    }

    /// <summary>
    /// Returns the block with its IPTC resource replaced by <paramref name="iim"/> (removed when empty, added at the end when the
    /// block had none) and an IPTC digest that matches (added when the block had none). Every other resource keeps its bytes. A damaged block is returned as it
    /// was, since its resources cannot be told apart.
    /// </summary>
    public static byte[] WithIptc(ReadOnlySpan<byte> block, ReadOnlySpan<byte> iim)
    {
        List<Resource> resources = [];
        if (!TryWalk(block, resources))
        {
            return block.ToArray();
        }

        // Sized for the new IPTC and digest up front, so the stream does not grow by doubling.
        using MemoryStream stream = new(block.Length + iim.Length + 64);
        bool wroteIptc = false, wroteDigest = false;
        foreach (Resource r in resources)
        {
            if (r.Id == IptcId)
            {
                if (!iim.IsEmpty && !wroteIptc)
                {
                    Write(stream, IptcId, iim);
                    wroteIptc = true;
                }
            }
            else if (r.Id == IptcDigestId)
            {
                if (!iim.IsEmpty && !wroteDigest)
                {
                    Write(stream, IptcDigestId, Digest(iim));
                    wroteDigest = true;
                }
            }
            else
            {
                Copy(stream, block, r);
            }
        }

        if (!wroteIptc && !iim.IsEmpty)
        {
            Write(stream, IptcId, iim);
        }

        // A digest that matches, so Photoshop and Lightroom trust the new IPTC; added when the block had none.
        if (!wroteDigest && !iim.IsEmpty)
        {
            Write(stream, IptcDigestId, Digest(iim));
        }

        return stream.ToArray();
    }

    /// <summary>
    /// Returns the block with each resource of <paramref name="id"/> given the data <paramref name="replace"/> returns for it, or
    /// removed when that is empty. A block without the resource, or a damaged one, is returned as it was.
    /// </summary>
    public static byte[] With(byte[] block, ushort id, Func<ReadOnlyMemory<byte>, ReadOnlyMemory<byte>> replace)
    {
        List<Resource> resources = [];
        if (!TryWalk(block, resources) || resources.TrueForAll(r => r.Id != id))
        {
            return block;
        }

        using MemoryStream stream = new(block.Length);
        foreach (Resource r in resources)
        {
            if (r.Id != id)
            {
                Copy(stream, block, r);
                continue;
            }

            ReadOnlyMemory<byte> data = replace(block.AsMemory(r.DataStart, r.DataLength));
            if (!data.IsEmpty)
            {
                Write(stream, id, data.Span, block.AsSpan(r.Start + 6, r.DataStart - r.Start - 10));
            }
        }

        return stream.ToArray();
    }

    /// <summary>
    /// Returns a ResolutionInfo resource (0x03ED) holding <paramref name="resolution"/>, keeping the display units of
    /// <paramref name="old"/>; empty for none, or for an aspect ratio with no unit, which the resource cannot say.
    /// </summary>
    public static byte[] ResolutionInfo(ReadOnlyMemory<byte> old, Resolution? resolution)
    {
        if (resolution is not { Unit: not ResolutionUnit.None } r)
        {
            return [];
        }

        byte[] data = new byte[16];
        bool metric = r.Unit is ResolutionUnit.PerCentimeter or ResolutionUnit.PerMeter;
        if (old.Length >= 16)
        {
            old.Span[..16].CopyTo(data);
        }
        else
        {
            data[5] = data[13] = (byte)(metric ? 2 : 1);
            data[7] = data[15] = (byte)(metric ? 2 : 1);
        }

        // The values are pixels per inch whatever unit they are shown in.
        double scale = r.Unit switch { ResolutionUnit.PerCentimeter => 2.54, ResolutionUnit.PerMeter => 0.0254, _ => 1 };
        BinaryPrimitives.WriteUInt32BigEndian(data, Fixed(r.X * scale));
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8), Fixed(r.Y * scale));
        return data;
    }

    private static uint Fixed(double value) => (uint)Math.Clamp(Math.Round(value * 65536), 0, uint.MaxValue);

    // A resource as it was, with the padding byte a cut-off last one lacks, so what follows starts where readers look.
    private static void Copy(MemoryStream stream, ReadOnlySpan<byte> block, Resource r)
    {
        stream.Write(block[r.Start..r.End]);
        int padded = r.DataStart + ((r.DataLength + 1) & ~1);
        for (int i = r.End; i < padded; i++)
        {
            stream.WriteByte(0);
        }
    }

    /// <summary>A new block holding the IPTC and its digest, as Photoshop writes them.</summary>
    public static byte[] Create(ReadOnlySpan<byte> iim)
    {
        using MemoryStream stream = new();
        Write(stream, IptcId, iim);
        Write(stream, IptcDigestId, Digest(iim));
        return stream.ToArray();
    }

#pragma warning disable CA5351 // Photoshop names MD5 for the IPTC digest; it is not used for security.
    public static byte[] Digest(ReadOnlySpan<byte> iim) => MD5.HashData(iim);
#pragma warning restore CA5351

    /// <summary>One resource on its own: signature, id, name, data and padding.</summary>
    public static byte[] Block(ushort id, ReadOnlySpan<byte> data, ReadOnlySpan<byte> name)
    {
        using MemoryStream stream = new(data.Length + name.Length + 16);
        Write(stream, id, data, name);
        return stream.ToArray();
    }

    // The name is a padded Pascal string; an empty one is two zeros.
    private static void Write(MemoryStream stream, ushort id, ReadOnlySpan<byte> data, ReadOnlySpan<byte> name = default)
    {
        Span<byte> number = stackalloc byte[4];
        stream.Write(Signature);
        BinaryPrimitives.WriteUInt16BigEndian(number, id);
        stream.Write(number[..2]);
        stream.Write(name.IsEmpty ? [0, 0] : name);
        BinaryPrimitives.WriteUInt32BigEndian(number, (uint)data.Length);
        stream.Write(number);
        stream.Write(data);
        if ((data.Length & 1) != 0)
        {
            stream.WriteByte(0);
        }
    }
}

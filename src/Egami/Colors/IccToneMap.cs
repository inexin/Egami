using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Egami.Colors;

/// <summary>
/// The headroomAdaptiveGainCurveTag (<c>HAGC</c>) of the ICC.1 amendment "Headroom Adaptive Gain Curve Tag and Type" (2026),
/// which holds SMPTE ST 2094-50 metadata in an ICC profile. The tag belongs in RGB input, display and color space profiles
/// only; in any other, and when its bytes are broken or need a newer version, it is as if it were absent.
/// </summary>
internal static class IccToneMap
{
    private const uint TagSignature = 0x48414743; // HAGC
    private const uint TypeSignature = 0x68616763; // hagc
    private const int HeaderSize = 128;

    /// <summary>Returns the curve in <paramref name="profile"/>, or <see langword="null"/> when it has none that reads.</summary>
    public static AdaptiveToneMap? Read(ReadOnlySpan<byte> profile)
    {
        if (!CanHold(profile))
        {
            return null;
        }

        uint count = BinaryPrimitives.ReadUInt32BigEndian(profile[HeaderSize..]);
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> entry = profile.Slice(HeaderSize + 4 + (i * 12), 12);
            if (BinaryPrimitives.ReadUInt32BigEndian(entry) != TagSignature)
            {
                continue;
            }

            uint offset = BinaryPrimitives.ReadUInt32BigEndian(entry[4..]), size = BinaryPrimitives.ReadUInt32BigEndian(entry[8..]);
            if (size < 12 || offset > (uint)profile.Length || size > (uint)profile.Length - offset)
            {
                return null;
            }

            ReadOnlySpan<byte> tag = profile.Slice((int)offset, (int)size);
            uint length = BinaryPrimitives.ReadUInt32BigEndian(tag[8..]);
            return BinaryPrimitives.ReadUInt32BigEndian(tag) == TypeSignature && length <= size - 12
                && AdaptiveToneMap.TryParse(tag.Slice(12, (int)length), out AdaptiveToneMap? toneMap) ? toneMap : null;
        }

        return null;
    }

    /// <summary>Gets whether <paramref name="profile"/> is one the tag may be in, with a tag table that fits.</summary>
    public static bool CanHold(ReadOnlySpan<byte> profile)
    {
        if (profile.Length < HeaderSize + 4 || !profile.Slice(36, 4).SequenceEqual("acsp"u8) || !profile.Slice(16, 4).SequenceEqual("RGB "u8))
        {
            return false;
        }

        ReadOnlySpan<byte> kind = profile.Slice(12, 4);
        return (kind.SequenceEqual("scnr"u8) || kind.SequenceEqual("mntr"u8) || kind.SequenceEqual("spac"u8))
            && BinaryPrimitives.ReadUInt32BigEndian(profile[HeaderSize..]) <= (uint)(profile.Length - HeaderSize - 4) / 12;
    }

    /// <summary>
    /// Returns <paramref name="profile"/> with its HAGC tag replaced by <paramref name="toneMap"/>, or taken out for
    /// <see langword="null"/>. A profile that cannot hold the tag, or whose tags point outside it, is returned unchanged. With a
    /// curve the header's flags say the profile is embedded and cannot be used apart from the image, as the amendment asks for a
    /// curve made for one image; a profile ID, when the profile has one, is computed again.
    /// </summary>
    /// <exception cref="InvalidOperationException">The curve cannot be written (see <see cref="AdaptiveToneMap.ToBytes"/>).</exception>
    public static ReadOnlyMemory<byte> With(ReadOnlyMemory<byte> profile, AdaptiveToneMap? toneMap)
    {
        ReadOnlySpan<byte> source = profile.Span;
        if (!CanHold(source))
        {
            return profile;
        }

        int count = (int)BinaryPrimitives.ReadUInt32BigEndian(source[HeaderSize..]);
        List<(uint Signature, int Offset, int Size)> tags = new(count + 1);
        bool had = false;
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> entry = source.Slice(HeaderSize + 4 + (i * 12), 12);
            uint signature = BinaryPrimitives.ReadUInt32BigEndian(entry);
            uint offset = BinaryPrimitives.ReadUInt32BigEndian(entry[4..]), size = BinaryPrimitives.ReadUInt32BigEndian(entry[8..]);
            if (signature == TagSignature)
            {
                had = true;
            }
            else if (offset > (uint)source.Length || size > (uint)source.Length - offset)
            {
                return profile;
            }
            else
            {
                tags.Add((signature, (int)offset, (int)size));
            }
        }

        if (toneMap is null && !had)
        {
            return profile;
        }

        byte[]? added = null;
        if (toneMap is not null)
        {
            ReadOnlyMemory<byte> metadata = toneMap.ToBytes();
            added = new byte[Align(12 + metadata.Length)];
            BinaryPrimitives.WriteUInt32BigEndian(added, TypeSignature);
            BinaryPrimitives.WriteUInt32BigEndian(added.AsSpan(8), (uint)metadata.Length);
            metadata.Span.CopyTo(added.AsSpan(12));
        }

        // Tags that share data keep sharing it.
        int table = HeaderSize + 4 + ((tags.Count + (added is null ? 0 : 1)) * 12);
        Dictionary<(int Offset, int Size), int> placed = [];
        long length = table;
        foreach ((_, int offset, int size) in tags)
        {
            if (placed.TryAdd((offset, size), (int)length))
            {
                // Tags that overlap without sharing would each be written out, and a hostile table of them would take far more
                // memory than the profile does.
                length += Align(size);
                if (length > table + (2L * source.Length) || length > int.MaxValue / 2)
                {
                    return profile;
                }
            }
        }

        byte[] result = new byte[length + (added?.Length ?? 0)];
        source[..HeaderSize].CopyTo(result);
        BinaryPrimitives.WriteUInt32BigEndian(result, (uint)result.Length);
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(HeaderSize), (uint)(tags.Count + (added is null ? 0 : 1)));
        int at = HeaderSize + 4;
        foreach ((uint signature, int offset, int size) in tags)
        {
            int target = placed[(offset, size)];
            Entry(result.AsSpan(at), signature, target, size);
            source.Slice(offset, size).CopyTo(result.AsSpan(target));
            at += 12;
        }

        if (added is not null)
        {
            Entry(result.AsSpan(at), TagSignature, (int)length, added.Length);
            added.CopyTo(result.AsSpan((int)length));
            result[47] |= 3; // embedded (bit 0) and not usable apart from the color data (bit 1)
        }

        if (source.Slice(84, 16).ContainsAnyExcept((byte)0))
        {
            WriteProfileId(result);
        }

        return result;

        static int Align(int size) => (size + 3) & ~3;

        static void Entry(Span<byte> entry, uint signature, int offset, int size)
        {
            BinaryPrimitives.WriteUInt32BigEndian(entry, signature);
            BinaryPrimitives.WriteUInt32BigEndian(entry[4..], (uint)offset);
            BinaryPrimitives.WriteUInt32BigEndian(entry[8..], (uint)size);
        }
    }

    // ICC.1 7.2.18: the MD5 of the profile with the flags, rendering intent and ID fields zeroed. It identifies, and guards nothing.
    private static void WriteProfileId(byte[] profile)
    {
        byte[] copy = [.. profile];
        copy.AsSpan(44, 4).Clear();
        copy.AsSpan(64, 4).Clear();
        copy.AsSpan(84, 16).Clear();
#pragma warning disable CA5351 // ICC.1 names MD5 for the profile ID.
        MD5.HashData(copy, profile.AsSpan(84, 16));
#pragma warning restore CA5351
    }
}

using System.Globalization;
using System.Text;

using Egami.Formats.Jpeg;

namespace Egami.Metadata;

// Values that EXIF, XMP and IPTC each have a place for, kept in step as the Metadata Working Group's guidelines 2.0 describe:
// EXIF and XMP are written, and IPTC-IIM only where the file already has it.
public sealed partial class RasterMetadata
{
    private static readonly ExifKey SubSecTimeOriginal = new(0x9291, ExifIfd.Exif);
    private static readonly ExifKey ExifRating = new(0x4746, ExifIfd.Primary);
    private static readonly ExifKey ExifRatingPercent = new(0x4749, ExifIfd.Primary);
    private static readonly ExifKey ThumbnailOrientation = new(0x0112, ExifIfd.Thumbnail);

    /// <summary>
    /// Sets how the stored pixels are to be turned for display, in EXIF and in any XMP copy. This changes the tag only, not the
    /// pixels.
    /// </summary>
    /// <param name="orientation">The EXIF orientation.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="orientation"/> is not one of the EXIF values 1 to 8.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/MetadataEditing.cs" region="helpers"/>
    /// </example>
    public void SetOrientation(ImageOrientation orientation)
    {
        if (orientation is < ImageOrientation.Normal or > ImageOrientation.Rotate270)
        {
            throw new ArgumentOutOfRangeException(nameof(orientation), orientation, "The orientation must be one of the EXIF values 1 to 8.");
        }

        // A file that says nothing is already upright.
        if (Exif is not null || orientation != ImageOrientation.Normal)
        {
            ExifData exif = Exif ??= new ExifData();
            exif.Set(ExifKey.Orientation, (ushort)orientation);
            if (exif.TryGet(ThumbnailOrientation, out _))
            {
                exif.Set(ThumbnailOrientation, (ushort)orientation);
            }
        }

        if (XmpData?.Orientation is ImageOrientation old && old != orientation)
        {
            JoinExtendedXmp();
            XmpData!.Orientation = orientation;
        }
    }

    /// <summary>
    /// Removes the position: EXIF's GPS tags and XMP's <c>exif:GPS</c> properties. An XMP packet that cannot be read but names GPS is
    /// removed whole. Other images in the file, such as a motion photo's video, are not changed.
    /// </summary>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/MetadataEditing.cs" region="edit-file"/>
    /// </example>
    public void RemoveGps()
    {
        Exif?.Remove(ExifKey.GpsInfo);
        JpegDetails? details = FormatDetails as JpegDetails;
        if (details is not null && NamesGps(details.ExtendedXmp.Span))
        {
            JoinExtendedXmp();
        }

        // The parsed packet says what it holds whatever its encoding; the bytes are searched only when it cannot be read.
        if (XmpData is { } xmp)
        {
            if (RemoveGps(xmp))
            {
                ((IXmpOwner)xmp).Touch();
            }
        }
        else if (NamesGps(Xmp.Span))
        {
            Xmp = default;
            WarningList.Add("Metadata.XmpRemoved", "The XMP packet could not be read and may hold a position, so it was removed whole.");
        }

        // An extended part that could not be joined to the packet goes whole.
        if (details is not null && NamesGps(details.ExtendedXmp.Span))
        {
            details.ExtendedXmp = default;
            XmpData?.Remove(new XmpName(ExtendedXmp.NoteNamespace, ExtendedXmp.LinkName));
            WarningList.Add("Metadata.XmpRemoved", "The extended XMP packet could not be read and may hold a position, so it was removed whole.");
        }
    }

    // "GPS" in UTF-8, or in UTF-16 or UTF-32 of either byte order, as XMP packets may be encoded.
    private static bool NamesGps(ReadOnlySpan<byte> packet) =>
        packet.IndexOf("GPS"u8) >= 0
        || packet.IndexOf("G\0P\0S"u8) >= 0
        || packet.IndexOf("G\0\0\0P\0\0\0S"u8) >= 0;

    /// <summary>
    /// Sets the copyright notice in EXIF, XMP (dc:rights) and, when the file has it, IPTC. <see langword="null"/> or an empty
    /// string removes it from all three. IPTC holds its first 128 bytes.
    /// </summary>
    /// <param name="notice">The notice, such as "© 2026 Ada Lovelace".</param>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/MetadataEditing.cs" region="helpers"/>
    /// </example>
    public void SetCopyright(string? notice)
    {
        notice = string.IsNullOrEmpty(notice) ? null : notice;
        SetExif(ExifKey.Copyright, notice);
        if (XmpToSet(notice is not null) is XmpData xmp)
        {
            xmp.Rights = notice;
        }

        SetIptc(IptcKey.CopyrightNotice, notice);
    }

    /// <summary>
    /// Sets who made the image, in EXIF (Artist), XMP (dc:creator) and, when the file has it, IPTC (by-line, 32 bytes each).
    /// No names, or only empty ones, removes them.
    /// </summary>
    /// <param name="names">The names, in order.</param>
    /// <exception cref="ArgumentNullException"><paramref name="names"/> is <see langword="null"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/MetadataEditing.cs" region="helpers"/>
    /// </example>
    public void SetArtist(params string[] names)
    {
        ArgumentNullException.ThrowIfNull(names);
        string[] kept = [.. names.Where(n => !string.IsNullOrEmpty(n))];
        string? joined = kept.Length == 0 ? null : string.Join("; ", kept);
        SetExif(ExifKey.Artist, joined);
        SetExifIfPresent(ExifKey.XPAuthor, joined);
        if (XmpToSet(kept.Length > 0) is XmpData xmp)
        {
            xmp.Creators = kept;
        }

        SetIptcList(IptcKey.Byline, kept);
    }

    /// <summary>
    /// Sets the description or caption, in EXIF (ImageDescription), XMP (dc:description) and, when the file has it, IPTC (caption,
    /// 2,000 bytes). <see langword="null"/> or an empty string removes it.
    /// </summary>
    /// <param name="description">The text.</param>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/MetadataEditing.cs" region="helpers"/>
    /// </example>
    public void SetDescription(string? description)
    {
        description = string.IsNullOrEmpty(description) ? null : description;
        SetExif(ExifKey.ImageDescription, description);
        if (XmpToSet(description is not null) is XmpData xmp)
        {
            xmp.Description = description;
        }

        SetIptc(IptcKey.Caption, description);
    }

    /// <summary>
    /// Sets the keywords, in XMP (dc:subject) and, when the file has them, IPTC (64 bytes each) and Windows' XPKeywords. No
    /// keywords removes them.
    /// </summary>
    /// <param name="keywords">The keywords.</param>
    /// <exception cref="ArgumentNullException"><paramref name="keywords"/> is <see langword="null"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/MetadataEditing.cs" region="helpers"/>
    /// </example>
    public void SetKeywords(params string[] keywords)
    {
        ArgumentNullException.ThrowIfNull(keywords);
        string[] kept = [.. keywords.Where(k => !string.IsNullOrEmpty(k)).Distinct(StringComparer.Ordinal)];
        SetExifIfPresent(ExifKey.XPKeywords, kept.Length == 0 ? null : string.Join(';', kept));
        if (XmpToSet(kept.Length > 0) is XmpData xmp)
        {
            xmp.Keywords = kept;
        }

        SetIptcList(IptcKey.Keywords, kept);
    }

    /// <summary>
    /// Sets the rating in XMP (xmp:Rating): -1 for rejected, 0 for unrated, 1 to 5 stars. Windows' EXIF rating tags follow when
    /// present. <see langword="null"/> removes it.
    /// </summary>
    /// <param name="rating">The rating.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="rating"/> is not -1 to 5.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/MetadataEditing.cs" region="helpers"/>
    /// </example>
    public void SetRating(int? rating)
    {
        if (rating is < -1 or > 5)
        {
            throw new ArgumentOutOfRangeException(nameof(rating), rating, "The rating must be -1 to 5.");
        }

        if (XmpToSet(rating is not null) is XmpData xmp)
        {
            xmp.Rating = rating;
        }

        if (Exif is not { } exif)
        {
            return;
        }

        foreach (ExifKey key in (ReadOnlySpan<ExifKey>)[ExifRating, ExifRatingPercent])
        {
            if (!exif.TryGet(key, out _))
            {
                continue;
            }

            if (rating is not (int stars and >= 0))
            {
                exif.Remove(key);
            }
            else
            {
                exif.Set(key, (ushort)(key == ExifRating ? stars : stars switch { 0 => 0, 1 => 1, 2 => 25, 3 => 50, 4 => 75, _ => 99 }));
            }
        }
    }

    /// <summary>
    /// Sets when the picture was taken: EXIF DateTimeOriginal and its offset, XMP photoshop:DateCreated and, when the file has
    /// IPTC, date and time created. No time zone is assumed: leave <paramref name="offset"/> out when it is unknown.
    /// <see langword="null"/> removes them.
    /// </summary>
    /// <param name="date">The local date and time; its <see cref="DateTime.Kind"/> is ignored.</param>
    /// <param name="offset">The offset from UTC there, to whole minutes, if known.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="offset"/> is more than 14 hours or has seconds.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/MetadataEditing.cs" region="helpers"/>
    /// </example>
    public void SetDateTaken(DateTime? date, TimeSpan? offset = null)
    {
        if (offset is TimeSpan o && (o.Duration() > TimeSpan.FromHours(14) || o.Ticks % TimeSpan.TicksPerMinute != 0))
        {
            throw new ArgumentOutOfRangeException(nameof(offset), offset, "The offset must be whole minutes, at most 14 hours.");
        }

        string? zone = date is null || offset is not TimeSpan z ? null
            : string.Create(CultureInfo.InvariantCulture, $"{(z < TimeSpan.Zero ? '-' : '+')}{Math.Abs(z.Hours):00}:{Math.Abs(z.Minutes):00}");
        SetExif(ExifKey.DateTimeOriginal, date?.ToString("yyyy':'MM':'dd HH':'mm':'ss", CultureInfo.InvariantCulture));
        SetExif(ExifKey.OffsetTimeOriginal, zone);
        Exif?.Remove(SubSecTimeOriginal);
        if (XmpToSet(date is not null) is XmpData xmp)
        {
            XmpName created = new(XmpNamespaces.Photoshop, "DateCreated");
            if (date is DateTime d)
            {
                xmp.Set(created, d.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture) + zone);
            }
            else
            {
                xmp.Remove(created);
            }

            // EXIF's own XMP copy would go on saying the old time.
            xmp.Remove(new XmpName(XmpNamespaces.Exif, "DateTimeOriginal"));
        }

        SetIptc(IptcKey.DateCreated, date?.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
        SetIptc(IptcKey.TimeCreated, date is DateTime t ? t.ToString("HHmmss", CultureInfo.InvariantCulture) + zone?.Replace(":", string.Empty, StringComparison.Ordinal) : null);
    }

    /// <summary>
    /// Puts a JPEG's extended XMP (XMP specification part 3) into the parsed standard packet, so it shows all of it. The packet's
    /// bytes stay as they were until something is edited.
    /// </summary>
    internal void MergeExtendedXmp()
    {
        if (FormatDetails is not JpegDetails { ExtendedXmp.IsEmpty: false } details || Xmp.IsEmpty)
        {
            return;
        }

        XmpName link = new(ExtendedXmp.NoteNamespace, ExtendedXmp.LinkName);
        if (XmpData is not { } main || main.Find(link) is null)
        {
            return;
        }

        XmpData extended = XmpData.ParseHeld(details.ExtendedXmp.Span);
        if (extended.IsDamaged)
        {
            return;
        }

        main.Fields.RemoveAll(f => f.Name == link);
        foreach (XmpField field in extended.Fields)
        {
            if (main.Find(field.Name) is null)
            {
                main.AddParsed(field.Name, field.Value, field.Qualifiers);
            }
        }

        foreach ((string ns, string prefix) in extended.Prefixes)
        {
            main.Prefixes.TryAdd(ns, prefix);
        }

        if (main.IsEdited)
        {
            ((IXmpOwner)main).Touch();
        }
    }

    // Before an XMP change: the packet takes over the extended part, so a writer does not put the old one back behind it.
    private void JoinExtendedXmp()
    {
        if (FormatDetails is not JpegDetails { ExtendedXmp.IsEmpty: false } details)
        {
            return;
        }

        MergeExtendedXmp();
        if (XmpData is { } main && main.Find(new XmpName(ExtendedXmp.NoteNamespace, ExtendedXmp.LinkName)) is null)
        {
            ((IXmpOwner)main).Touch();
            details.ExtendedXmp = default;
        }
    }

    private void SetExif(ExifKey key, string? value)
    {
        if (value is null)
        {
            Exif?.Remove(key);
        }
        else
        {
            (Exif ??= new ExifData()).Set(key, value);
        }
    }

    private void SetExifIfPresent(ExifKey key, string? value)
    {
        if (Exif?.TryGet(key, out _) == true)
        {
            SetExif(key, value);
        }
    }

    // The XMP to change: a new packet when there is none or it cannot be read and a value must go in; null when nothing to remove.
    private XmpData? XmpToSet(bool hasValue)
    {
        JoinExtendedXmp();
        if (XmpData is { } xmp)
        {
            return xmp;
        }

        if (!hasValue)
        {
            if (!Xmp.IsEmpty)
            {
                WarningList.Add("Metadata.XmpNotChanged", "The XMP packet could not be read, so the value was not removed from it.");
            }

            return null;
        }

        if (!Xmp.IsEmpty)
        {
            WarningList.Add("Metadata.XmpReplaced", "The XMP packet could not be read, so a new one replaced it.");
        }

        return XmpData = new XmpData();
    }

    private void SetIptc(IptcKey key, string? value)
    {
        if (HasIptc && Iptc is { } iptc)
        {
            if (value is null)
            {
                iptc.Remove(key);
            }
            else
            {
                iptc.Set(key, Cut(value, key));
            }
        }
    }

    private void SetIptcList(IptcKey key, string[] values)
    {
        if (HasIptc && Iptc is { } iptc)
        {
            iptc.Remove(key);
            foreach (string value in values)
            {
                iptc.Add(key, Cut(value, key));
            }
        }
    }

    // The longest start of the value IPTC has room for, never splitting a character.
    private string Cut(string value, IptcKey key)
    {
        if (key.MaxLength is not int max || Encoding.UTF8.GetByteCount(value) <= max)
        {
            return value;
        }

        int length = 0, bytes = 0;
        foreach (Rune rune in value.EnumerateRunes())
        {
            bytes += rune.Utf8SequenceLength;
            if (bytes > max)
            {
                break;
            }

            length += rune.Utf16SequenceLength;
        }

        WarningList.Add("Metadata.IptcValueCut", $"IPTC {key} holds {max} bytes, so the value was cut there; XMP has all of it.");
        return value[..length];
    }

    private static bool RemoveGps(XmpStruct structure)
    {
        bool removed = structure.Fields.RemoveAll(f => IsGps(f.Name)) > 0;
        foreach (XmpField field in structure.Fields.FindAll(static _ => true))
        {
            removed |= RemoveGps(field.Value);
            if (WithoutGps(field.Qualifiers) is XmpQualifiers cleaned)
            {
                structure.Fields.Put(field with { Qualifiers = cleaned });
                removed = true;
            }
        }

        return removed;
    }

    private static bool IsGps(XmpName name) => name.Namespace == XmpNamespaces.Exif && name.Name.StartsWith("GPS", StringComparison.Ordinal);

    // The qualifiers without any position, or null when they hold none. Copies of a value share its qualifiers, so those are
    // not changed where they are.
    private static XmpQualifiers? WithoutGps(XmpQualifiers? qualifiers)
    {
        if (qualifiers is null || qualifiers.Others.Count == 0)
        {
            return null;
        }

        bool removed = false;
        List<KeyValuePair<XmpName, object>> kept = new(qualifiers.Others.Count);
        foreach ((XmpName name, object value) in qualifiers.Others)
        {
            if (IsGps(name))
            {
                removed = true;
                continue;
            }

            object copy = XmpValues.Copy(value);
            bool changed = RemoveGps(copy);
            removed |= changed;
            kept.Add(new(name, changed ? copy : value));
        }

        return removed ? qualifiers with { Others = kept } : null;
    }

    private static bool RemoveGps(object value)
    {
        if (value is XmpStruct structure)
        {
            return RemoveGps(structure);
        }

        bool removed = false;
        if (value is XmpArray array)
        {
            for (int i = 0; i < array.Items.Count; i++)
            {
                (object item, XmpQualifiers? qualifiers) = array.Items[i];
                removed |= RemoveGps(item);
                if (WithoutGps(qualifiers) is XmpQualifiers cleaned)
                {
                    array.Items[i] = (item, cleaned);
                    removed = true;
                }
            }
        }

        return removed;
    }
}

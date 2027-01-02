using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Text;

using Egami.ContentCredentials;
using Egami.Metadata;

namespace Egami.Formats.Jpeg;

/// <summary>
/// Rewrites a JPEG's metadata segments (ITU-T T.81 B.2.4.5 and B.2.4.6; Exif, XMP part 3, Photoshop and CIPA DC-007 for what
/// they hold). The segments before the first scan are held in memory; those of unchanged blocks, and everything from the first
/// scan to the end of the file, are copied byte for byte. Without <see cref="MetadataRewrite.KeepOtherData"/> the copy stops at
/// the first image's end and leaves out the application segments that are neither metadata nor needed to decode.
/// </summary>
internal sealed class JpegRewrite : MetadataRewrite
{
    private const int MaxPayload = ushort.MaxValue - 2;
    private const int ExtendedChunk = 65400;

    private static ReadOnlySpan<byte> JfifId => "JFIF\0"u8;

    private static ReadOnlySpan<byte> ExifId => "Exif\0\0"u8;

    private static ReadOnlySpan<byte> XmpId => "http://ns.adobe.com/xap/1.0/\0"u8;

    private static ReadOnlySpan<byte> ExtendedXmpId => "http://ns.adobe.com/xmp/extension/\0"u8;

    private static ReadOnlySpan<byte> IccId => "ICC_PROFILE\0"u8;

    private static ReadOnlySpan<byte> PhotoshopId => "Photoshop 3.0\0"u8;

    private static ReadOnlySpan<byte> AdobeId => "Adobe"u8;

    // Where a new segment goes: before the first one of a higher rank.
    private enum Kind
    {
        App0,
        Exif,
        Xmp,
        Icc,
        Mpf,
        App,
        Photoshop,
        Adobe,
        Comment,
        Other,
    }

    /// <summary>
    /// One segment: its bytes as they are in the file, fill bytes included, and where its payload starts in them. A new segment
    /// has only its marker, length and identifier in <c>Raw</c>, and its data in <c>Body</c>, which is not copied.
    /// </summary>
    private sealed record Segment(Kind Kind, byte Marker, byte[] Raw, int Payload, ReadOnlyMemory<byte> Body = default)
    {
        internal ReadOnlySpan<byte> Data => Raw.AsSpan(Payload);

        internal int Length => Raw.Length + Body.Length;
    }

    private readonly EgamiInput _input;
    private readonly List<Segment> _segments;
    private readonly JpegColorSpace _colorSpace;
    private readonly ReadOnlyMemory<byte> _photoshop;
    private readonly string[] _comments;
    private readonly TextEntry[] _text;
    private readonly ReadOnlyMemory<byte> _iptc;
    private readonly bool _hadExif;
    private readonly bool _hadGainMapXmp;

    private JpegRewrite(EgamiInput input, List<Segment> segments, RasterMetadata metadata)
        : base(metadata)
    {
        _input = input;
        _segments = segments;
        JpegDetails details = (JpegDetails)metadata.FormatDetails!;
        _colorSpace = details.ColorSpace;
        _photoshop = details.PhotoshopResources;
        _text = [.. metadata.Text];
        _iptc = metadata.IptcBytes;
        _comments = [.. _text.Where(t => t.Key == "Comment").Select(t => t.Value)];
        _hadExif = metadata.Exif is not null;
        _hadGainMapXmp = ExtendedXmp.Contains(metadata.Xmp.Span, "http://ns.adobe.com/hdr-gain-map/1.0/");
    }

    /// <summary>Reads the segments before the first scan and the metadata in them.</summary>
    internal static JpegRewrite Open(EgamiInput input, ReaderOptions options)
    {
        if (input.ReadByte() != 0xFF || input.ReadByte() != JpegMarker.Soi)
        {
            throw input.Corrupt(0, "The file does not start with a JPEG start-of-image marker.");
        }

        bool strict = options.Recovery == RecoveryMode.Strict;
        List<Segment> segments = [];
        long held = 2;
        using MemoryStream raw = new();
        while (true)
        {
            raw.SetLength(0);
            byte marker = ReadMarker(input, raw, strict);
            if (marker == JpegMarker.Eoi)
            {
                throw input.Corrupt(input.Position, "The file ends before any image data (SOS).");
            }

            int payload = (int)raw.Length;
            byte[] bytes;
            if (!JpegMarker.IsStandalone(marker))
            {
                byte high = input.ReadByte();
                byte low = input.ReadByte();
                int length = ((high << 8) | low) - 2;
                if (length < 0)
                {
                    throw input.Corrupt(input.Position, $"Segment FF{marker:X2} has an invalid length.");
                }

                raw.WriteByte(high);
                raw.WriteByte(low);
                payload = (int)raw.Length;
                input.CheckMetadataBytes(held + payload + length);
                bytes = new byte[payload + length];
                raw.GetBuffer().AsSpan(0, payload).CopyTo(bytes);
                input.ReadExactly(bytes.AsSpan(payload));
            }
            else
            {
                bytes = raw.ToArray();
            }

            held += bytes.Length;
            input.CheckMetadataBytes(held);
            segments.Add(new Segment(Classify(marker, bytes.AsSpan(payload)), marker, bytes, payload));
            if (marker == JpegMarker.Sos)
            {
                break;
            }
        }

        // The reader parses the same bytes, so an edit sees what a load sees.
        using SegmentStream header = new([[0xFF, JpegMarker.Soi], .. segments.Select(s => s.Raw)]);
        EgamiInput parse = new(header, input.Context, input.CancellationToken);
        RasterMetadata metadata = new();
        try
        {
            parse.SetFormat(JpegFormat.Info);
            JpegReader.CopyMetadata(JpegSegmentReader.ReadHeader(parse, options), metadata);
        }
        finally
        {
            parse.Dispose();
        }

        return new JpegRewrite(input, segments, metadata);
    }

    internal override (long Before, long After) Write(Stream destination, RasterMetadata target, MetadataBlocks changed, WarningList warnings)
    {
        List<Segment> output = [.. _segments];
        bool Has(MetadataBlocks block) => (changed & block) != 0;

        // An edit can change Metadata in place, so EXIF left out of the edit comes from the file's own segment.
        ExifData? exif = Has(MetadataBlocks.Exif) ? target.Exif : FileExif();
        bool rewriteExif = Has(MetadataBlocks.Exif);
        if (Has(MetadataBlocks.Resolution))
        {
            WriteJfif(output, target.Resolution, warnings);
            if (exif is not null && (exif.TryGet(ExifKey.XResolution, out _) || exif.TryGet(ExifKey.YResolution, out _)))
            {
                exif = exif.Copy();
                SetExifResolution(exif, target.Resolution);
                rewriteExif = true;
            }
        }

        if (rewriteExif)
        {
            // Exif requires YCbCrPositioning in a JPEG's IFD0: a block this file did not have says it, as JFIF does (centered).
            ExifKey positioning = new(0x0213, ExifIfd.Primary);
            if (!_hadExif && exif is { Entries.Count: > 0 } && !exif.TryGet(positioning, out _))
            {
                exif = exif.Copy();
                exif.Set(positioning, (ushort)1);
            }

            WriteExif(output, exif);
        }

        if (Has(MetadataBlocks.Xmp))
        {
            WriteXmp(output, target.Xmp, warnings);
        }

        if (Has(MetadataBlocks.Icc))
        {
            WriteIcc(output, target.IccProfile);
        }

        if (Has(MetadataBlocks.Iptc))
        {
            WritePhotoshop(output, target.IptcBytes.Span, warnings);
        }

        if (Has(MetadataBlocks.Text))
        {
            WriteComments(output, target.Text, warnings);
        }

        // Before the other segments, so the store is counted as credentials taken out and not as other data.
        if (RemoveContentCredentials)
        {
            RemoveStore(output);
        }

        if (!KeepOtherData)
        {
            DropOtherSegments(output, Has(MetadataBlocks.Iptc) ? target.IptcBytes : _iptc);
        }

        long before = 2 + _segments.Sum(s => (long)s.Length);
        long after = 2 + output.Sum(s => (long)s.Length);
        MoveMultiPicture(output, after - before, warnings);

        destination.WriteByte(0xFF);
        destination.WriteByte(JpegMarker.Soi);
        foreach (Segment segment in output)
        {
            destination.Write(segment.Raw);
            destination.Write(segment.Body.Span);
        }

        long read = 0;
        long written = 0;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            if (!KeepOtherData)
            {
                (read, written) = CopyFirstImage(destination, buffer);
                if (written < read)
                {
                    DroppedOtherData = true;
                }
            }

            // What is left of the source: copied, or, after the first image's end, only counted.
            int count;
            while ((count = _input.Read(buffer)) > 0)
            {
                read += count;
                if (KeepOtherData)
                {
                    destination.Write(buffer, 0, count);
                    written += count;
                }
                else
                {
                    DroppedOtherData = true;
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        if (changed != MetadataBlocks.None)
        {
            // C2PA sits in APP11 JUMBF boxes.
            bool credentials = _segments.Any(x => x.Marker == 0xEB && x.Data.StartsWith("JP"u8) && x.Data.IndexOf("c2pa"u8) >= 0);
            WarnOfStaleData(target, changed, credentials, _segments.Any(x => x.Kind == Kind.Mpf), warnings);
        }

        return (before + read, after + written);
    }

    // The APP11 segments of each box instance whose first segment describes a C2PA manifest store (C2PA, A.1).
    private void RemoveStore(List<Segment> output)
    {
        static int Instance(Segment segment) =>
            segment.Marker == 0xEB && segment.Data.Length >= 16 && segment.Data.StartsWith("JP"u8)
                ? BinaryPrimitives.ReadUInt16BigEndian(segment.Data[2..])
                : -1;

        HashSet<int> stores = [];
        foreach (Segment segment in output)
        {
            int instance = Instance(segment);
            if (instance >= 0 && BinaryPrimitives.ReadUInt32BigEndian(segment.Data[4..]) == 1)
            {
                // A box length of 1 puts 8 more bytes of length between the type and what the box holds.
                int content = BinaryPrimitives.ReadUInt32BigEndian(segment.Data[8..]) == 1 ? 24 : 16;
                if (segment.Data.Length > content && ContentCredentialsLocator.IsStoreDescription(segment.Data[content..]))
                {
                    stores.Add(instance);
                }
            }
        }

        RemovedContentCredentials = output.RemoveAll(s => stores.Contains(Instance(s))) > 0;
    }

    private static bool IsOtherSegment(byte marker, ReadOnlySpan<byte> payload) => marker switch
    {
        JpegMarker.App0 => !payload.StartsWith(JfifId),
        JpegMarker.App14 => !payload.StartsWith(AdobeId),
        _ => Classify(marker, payload) is Kind.App or Kind.Mpf,
    };

    // Before the first scan: the segments that are neither a metadata block nor needed to decode, and of Photoshop's all but IPTC.
    private void DropOtherSegments(List<Segment> output, ReadOnlyMemory<byte> iptc)
    {
        DroppedOtherData |= output.RemoveAll(s => IsOtherSegment(s.Marker, s.Data)) > 0;
        List<PhotoshopResources.Resource> resources = [];
        if (output.Exists(s => s.Kind == Kind.Photoshop)
            && (!PhotoshopResources.TryWalk(_photoshop.Span, resources)
                || resources.Exists(r => r.Id is not (PhotoshopResources.IptcId or PhotoshopResources.IptcDigestId))))
        {
            Replace(output, Kind.Photoshop, iptc.IsEmpty ? [] : PhotoshopSegments(PhotoshopResources.Create(iptc.Span)));
            DroppedOtherData = true;
        }
    }

    // Copies from the first scan to the end of the first image byte for byte, but for the application and comment segments between
    // its scans. Stops after the EOI, or at the end of a file that has none. Returns the bytes taken from the source and written.
    private (long Read, long Written) CopyFirstImage(Stream destination, byte[] buffer)
    {
        int start = 0;
        int end = 0;
        long read = 0;
        long written = 0;

        // Makes `count` bytes available at `start`, or as many as the file still has.
        int Fill(int count)
        {
            if (end - start < count)
            {
                buffer.AsSpan(start, end - start).CopyTo(buffer);
                end -= start;
                start = 0;
                int got;
                while (end < count && (got = _input.Read(buffer.AsSpan(end))) > 0)
                {
                    end += got;
                    read += got;
                }
            }

            return end - start;
        }

        void Take(int count, bool keep = true)
        {
            if (keep)
            {
                destination.Write(buffer, start, count);
                written += count;
            }

            start += count;
        }

        while (Fill(1) > 0)
        {
            int at = buffer.AsSpan(start, end - start).IndexOf((byte)0xFF);
            if (at != 0)
            {
                Take(at < 0 ? end - start : at);
                continue;
            }

            if (Fill(2) < 2)
            {
                Take(end - start);
                break;
            }

            byte marker = buffer[start + 1];
            if (marker == JpegMarker.Eoi)
            {
                Take(2);
                break;
            }

            // A fill byte, then what carries no length: a stuffed zero, a restart marker or a stray code.
            if (marker == 0xFF)
            {
                Take(1);
                continue;
            }

            if (marker < 0xC0 || marker is >= 0xD0 and <= 0xD8 || Fill(4) < 4)
            {
                Take(2);
                continue;
            }

            int length = BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(start + 2));
            if (length < 2)
            {
                Take(2);
                continue;
            }

            int total = Math.Min(length + 2, Fill(length + 2));
            bool drop = marker == JpegMarker.Com
                || (marker is >= JpegMarker.App0 and <= JpegMarker.App15 && !(marker == JpegMarker.App14 && buffer.AsSpan(start, total)[4..].StartsWith(AdobeId)));
            Take(total, !drop);
        }

        // What was read past the end is not written.
        return (read, written);
    }

    // The header's segments read in turn as one stream, so the parser needs no joined copy of them.
    private sealed class SegmentStream(byte[][] parts) : Stream
    {
        private int _part;
        private int _at;
        private long _position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            int total = 0;
            while (total < buffer.Length && _part < parts.Length)
            {
                int count = Math.Min(buffer.Length - total, parts[_part].Length - _at);
                parts[_part].AsSpan(_at, count).CopyTo(buffer[total..]);
                total += count;
                _at += count;
                if (_at == parts[_part].Length)
                {
                    _part++;
                    _at = 0;
                }
            }

            _position += total;
            return total;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    // Returns the next marker's code, keeping every byte up to it in raw.
    private static byte ReadMarker(EgamiInput input, MemoryStream raw, bool strict)
    {
        while (true)
        {
            long at = input.Position;
            byte b = input.ReadByte();
            raw.WriteByte(b);
            if (b != 0xFF)
            {
                if (strict)
                {
                    throw input.Corrupt(at, "Expected a marker (0xFF).");
                }

                input.CheckMetadataBytes(raw.Length);
                continue;
            }

            byte marker;
            do
            {
                marker = input.ReadByte();
                raw.WriteByte(marker);
                input.CheckMetadataBytes(raw.Length);
            }
            while (marker == 0xFF);

            if (marker != 0x00)
            {
                return marker;
            }
        }
    }

    // The first EXIF segment wins, as when reading.
    private ExifData? FileExif() => _segments.Find(s => s.Kind == Kind.Exif) is Segment segment
        ? ExifData.Parse(segment.Data[ExifId.Length..], _input.Limits.MaxMetadataBytes)
        : null;

    private static Kind Classify(byte marker, ReadOnlySpan<byte> payload) => marker switch
    {
        JpegMarker.App0 => Kind.App0,
        JpegMarker.App1 when payload.StartsWith(ExifId) => Kind.Exif,
        JpegMarker.App1 when payload.StartsWith(XmpId) || payload.StartsWith(ExtendedXmpId) => Kind.Xmp,
        JpegMarker.App2 when payload.StartsWith(IccId) => Kind.Icc,
        JpegMarker.App2 when payload.StartsWith(Mpf.Id) => Kind.Mpf,
        JpegMarker.App13 when payload.StartsWith(PhotoshopId) => Kind.Photoshop,
        JpegMarker.App14 => Kind.Adobe,
        >= JpegMarker.App0 and <= JpegMarker.App15 => Kind.App,
        JpegMarker.Com => Kind.Comment,
        _ => Kind.Other,
    };

    // The data is kept, not copied: it must stay as it is until the segment is written.
    private static Segment Make(Kind kind, byte marker, ReadOnlySpan<byte> id, ReadOnlyMemory<byte> data)
    {
        byte[] raw = new byte[4 + id.Length];
        raw[0] = 0xFF;
        raw[1] = marker;
        BinaryPrimitives.WriteUInt16BigEndian(raw.AsSpan(2), (ushort)(2 + id.Length + data.Length));
        id.CopyTo(raw.AsSpan(4));
        return new Segment(kind, marker, raw, 4, data);
    }

    // Puts new segments where the first of their kind was, or else in the kind's usual place.
    private static void Replace(List<Segment> output, Kind kind, List<Segment> segments)
    {
        int at = output.FindIndex(s => s.Kind == kind);
        output.RemoveAll(s => s.Kind == kind);
        if (at < 0)
        {
            at = output.FindIndex(s => s.Kind > kind);
            at = at < 0 ? output.Count : at;
        }

        output.InsertRange(at, segments);
    }

    private void WriteJfif(List<Segment> output, Resolution? resolution, WarningList warnings)
    {
        int units = 0, x = 1, y = 1;
        if (resolution is Resolution r)
        {
            double scale = r.Unit == ResolutionUnit.PerMeter ? 0.01 : 1;
            units = r.Unit switch { ResolutionUnit.PerInch => 1, ResolutionUnit.PerCentimeter or ResolutionUnit.PerMeter => 2, _ => 0 };
            x = Density(r.X * scale);
            y = Density(r.Y * scale);
        }

        int at = output.FindIndex(s => s.Kind == Kind.App0 && s.Data.Length >= 14 && s.Data.StartsWith(JfifId));
        if (at >= 0)
        {
            byte[] raw = [.. output[at].Raw];
            Span<byte> data = raw.AsSpan(output[at].Payload);
            data[7] = (byte)units;
            BinaryPrimitives.WriteUInt16BigEndian(data[8..], (ushort)x);
            BinaryPrimitives.WriteUInt16BigEndian(data[10..], (ushort)y);
            output[at] = output[at] with { Raw = raw };
        }
        else if (resolution is not null)
        {
            // JFIF says the components are gray or YCbCr, so adding it to anything else would change how the pixels decode.
            if (_colorSpace is JpegColorSpace.Gray or JpegColorSpace.YCbCr)
            {
                byte[] data = [1, 2, (byte)units, (byte)(x >> 8), (byte)x, (byte)(y >> 8), (byte)y, 0, 0];
                output.Insert(0, Make(Kind.App0, JpegMarker.App0, JfifId, data));
            }
            else
            {
                warnings.Add("Metadata.ResolutionNotStored", $"A {_colorSpace} JPEG takes no JFIF segment, so its resolution is stored only in EXIF tags it already has.");
            }
        }
    }

    private static int Density(double value) => (int)Math.Clamp(Math.Round(value), 1, ushort.MaxValue);

    private static void WriteExif(List<Segment> output, ExifData? exif)
    {
        ReadOnlyMemory<byte> tiff = MetadataSnapshot.ExifBytes(exif);
        if (tiff.Length > MaxPayload - ExifId.Length)
        {
            throw new InvalidOperationException(
                $"The EXIF block is {tiff.Length:N0} bytes; a JPEG APP1 segment holds at most {MaxPayload - ExifId.Length:N0}. Remove the thumbnail or large tags.");
        }

        Replace(output, Kind.Exif, tiff.IsEmpty ? [] : [Make(Kind.Exif, JpegMarker.App1, ExifId, tiff)]);
    }

    private void WriteXmp(List<Segment> output, ReadOnlyMemory<byte> xmp, WarningList warnings)
    {
        List<Segment> segments = [];
        if (!xmp.IsEmpty)
        {
            (ReadOnlyMemory<byte> standard, ReadOnlyMemory<byte> extended, string guid) = ExtendedXmp.Split(xmp);
            segments.Add(Make(Kind.Xmp, JpegMarker.App1, XmpId, standard));
            // XMP part 3: each part's identifier is followed by the GUID, the whole length and this part's offset.
            byte[] id = new byte[ExtendedXmpId.Length + 40];
            ExtendedXmpId.CopyTo(id);
            Encoding.ASCII.GetBytes(guid, id.AsSpan(ExtendedXmpId.Length));
            BinaryPrimitives.WriteUInt32BigEndian(id.AsSpan(ExtendedXmpId.Length + 32), (uint)extended.Length);
            for (int at = 0; at < extended.Length; at += ExtendedChunk)
            {
                BinaryPrimitives.WriteUInt32BigEndian(id.AsSpan(ExtendedXmpId.Length + 36), (uint)at);
                segments.Add(Make(Kind.Xmp, JpegMarker.App1, id, extended.Slice(at, Math.Min(ExtendedChunk, extended.Length - at))));
            }
        }

        if (KeepOtherData && _hadGainMapXmp && !ExtendedXmp.Contains(xmp.Span, "http://ns.adobe.com/hdr-gain-map/1.0/"))
        {
            warnings.Add("Metadata.GainMapMetadataRemoved", "The XMP no longer describes the file's gain map, so readers may not apply it.");
        }

        Replace(output, Kind.Xmp, segments);
    }

    private static void WriteIcc(List<Segment> output, ReadOnlyMemory<byte> icc)
    {
        const int Chunk = MaxPayload - 14;
        int count = (icc.Length + Chunk - 1) / Chunk;
        if (count > 255)
        {
            throw new InvalidOperationException($"The ICC profile is {icc.Length:N0} bytes; JPEG holds at most {255L * Chunk:N0}.");
        }

        List<Segment> segments = [];
        Span<byte> id = stackalloc byte[14];
        IccId.CopyTo(id);
        for (int i = 0; i < count; i++)
        {
            id[12] = (byte)(i + 1);
            id[13] = (byte)count;
            segments.Add(Make(Kind.Icc, JpegMarker.App2, id, icc.Slice(i * Chunk, Math.Min(Chunk, icc.Length - (i * Chunk)))));
        }

        Replace(output, Kind.Icc, segments);
    }

    private void WritePhotoshop(List<Segment> output, ReadOnlySpan<byte> iim, WarningList warnings)
    {
        ReadOnlySpan<byte> resources = _photoshop.Span;
        List<PhotoshopResources.Resource> walked = [];
        if (!resources.IsEmpty && !PhotoshopResources.TryWalk(resources, walked))
        {
            warnings.Add("Metadata.PhotoshopDamaged", "The Photoshop resource block was damaged; what follows the damage was dropped to rewrite the IPTC.");
            resources = walked.Count > 0 ? resources[..walked[^1].End] : default;
        }

        byte[] block = !resources.IsEmpty ? PhotoshopResources.WithIptc(resources, iim)
            : iim.IsEmpty ? [] : PhotoshopResources.Create(iim);

        Replace(output, Kind.Photoshop, PhotoshopSegments(block));
    }

    private static List<Segment> PhotoshopSegments(byte[] block)
    {
        const int Part = MaxPayload - 14;
        List<Segment> segments = [];
        for (int at = 0; at < block.Length; at += Part)
        {
            segments.Add(Make(Kind.Photoshop, JpegMarker.App13, PhotoshopId, block.AsMemory(at, Math.Min(Part, block.Length - at))));
        }

        return segments;
    }

    private void WriteComments(List<Segment> output, IList<TextEntry> text, WarningList warnings)
    {
        // A comment that stays keeps its bytes, whatever encoding they were in.
        List<Segment> old = output.FindAll(s => s.Kind == Kind.Comment);
        List<(string Value, Segment Segment)> kept = old.Count == _comments.Length ? [.. _comments.Zip(old)] : [];
        List<Segment> segments = [];
        foreach (TextEntry entry in text)
        {
            if (entry.Key != "Comment")
            {
                if (!_text.Contains(entry))
                {
                    warnings.Add("Metadata.TextNotStored", string.Create(CultureInfo.InvariantCulture, $"JPEG holds only comments, so the text entry '{entry.Key}' was not stored."));
                }

                continue;
            }

            int match = kept.FindIndex(k => k.Value == entry.Value);
            if (match >= 0)
            {
                segments.Add(kept[match].Segment);
                kept.RemoveAt(match);
                continue;
            }

            byte[] bytes = Encoding.UTF8.GetBytes(entry.Value);
            for (int at = 0, length; at < bytes.Length; at += length)
            {
                length = JpegWriter.CommentPart(bytes.AsSpan(at), MaxPayload);
                segments.Add(Make(Kind.Comment, JpegMarker.Com, default, bytes.AsMemory(at, length)));
            }
        }

        Replace(output, Kind.Comment, segments);
    }

    // CIPA DC-007: the index gives the first image's size and the others' places counted from the index's own header.
    private void MoveMultiPicture(List<Segment> output, long grown, WarningList warnings)
    {
        int at = output.FindIndex(s => s.Kind == Kind.Mpf);
        if (at < 0)
        {
            return;
        }

        Segment segment = output[at];
        long moved = output.Take(at).Sum(s => (long)s.Length) - _segments.TakeWhile(s => s.Kind != Kind.Mpf).Sum(s => (long)s.Length);
        if (grown == 0 && moved == 0)
        {
            return;
        }

        byte[] raw = [.. segment.Raw];
        if (TryMove(raw.AsSpan(segment.Payload + Mpf.Id.Length), grown, moved))
        {
            output[at] = segment with { Raw = raw };
        }
        else
        {
            warnings.Add("Metadata.MultiPictureDamaged", "The Multi-Picture Format index is damaged and was not updated; readers may not find the images after the first.");
        }
    }

    private static bool TryMove(Span<byte> tiff, long grown, long moved)
    {
        if (tiff.Length < 8 || !(tiff.StartsWith("II"u8) || tiff.StartsWith("MM"u8)))
        {
            return false;
        }

        bool little = tiff[0] == 'I';
        uint ifd = U32(tiff[4..], little);
        if (ifd > tiff.Length - 2)
        {
            return false;
        }

        int count = U16(tiff[(int)ifd..], little);
        if (ifd + 2 + (count * 12L) > tiff.Length)
        {
            return false;
        }

        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> field = tiff.Slice((int)ifd + 2 + (i * 12), 12);
            if (U16(field, little) != 0xB002)
            {
                continue;
            }

            uint bytes = U32(field[4..], little);
            uint offset = U32(field[8..], little);
            if (bytes < 16 || offset + (long)bytes > tiff.Length)
            {
                return false;
            }

            for (int e = 0; e + 16 <= bytes; e += 16)
            {
                Span<byte> entry = tiff.Slice((int)offset + e, 16);
                Span<byte> value = e == 0 ? entry[4..8] : entry[8..12];
                long old = U32(value, little);
                if (e != 0 && old == 0)
                {
                    continue;
                }

                long updated = e == 0 ? old + grown : old + grown - moved;
                if (updated is < 0 or > uint.MaxValue)
                {
                    return false;
                }

                if (little)
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(value, (uint)updated);
                }
                else
                {
                    BinaryPrimitives.WriteUInt32BigEndian(value, (uint)updated);
                }
            }

            return true;
        }

        return false;
    }

    private static ushort U16(ReadOnlySpan<byte> data, bool little) =>
        little ? BinaryPrimitives.ReadUInt16LittleEndian(data) : BinaryPrimitives.ReadUInt16BigEndian(data);

    private static uint U32(ReadOnlySpan<byte> data, bool little) =>
        little ? BinaryPrimitives.ReadUInt32LittleEndian(data) : BinaryPrimitives.ReadUInt32BigEndian(data);

}

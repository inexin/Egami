using System.Buffers;

using Egami.ContentCredentials;
using Egami.Metadata;

namespace Egami.Formats;

/// <summary>A reader whose format can rewrite a file's metadata without decoding its pixels.</summary>
internal interface IMetadataEditor
{
    /// <summary>Gets whether the rewrite reads its source at offsets, so a stream that cannot seek is read into memory first.</summary>
    bool NeedsSeek => false;

    /// <summary>Reads the file's metadata, keeping what <see cref="MetadataRewrite.Write"/> needs.</summary>
    MetadataRewrite OpenForEdit(EgamiInput input, ReaderOptions options);
}

/// <summary>One file opened for a metadata edit.</summary>
internal abstract class MetadataRewrite
{
    private readonly bool _hadGps;
    private readonly bool _damagedExif;

    protected MetadataRewrite(RasterMetadata metadata)
    {
        Metadata = metadata;
        _hadGps = HasGps(metadata);
        _damagedExif = metadata.Exif is { IsDamaged: true };
    }

    /// <summary>Gets the file's metadata.</summary>
    internal RasterMetadata Metadata { get; }

    /// <summary>Gets or sets whether <see cref="Write"/> keeps data outside the main image and the metadata blocks.</summary>
    internal bool KeepOtherData { get; set; } = true;

    /// <summary>Gets whether <see cref="Write"/> left such data out. A format that always keeps it never sets this.</summary>
    internal bool DroppedOtherData { get; private protected set; }

    /// <summary>Gets or sets whether <see cref="Write"/> takes the Content Credentials out.</summary>
    internal bool RemoveContentCredentials { get; set; }

    /// <summary>Gets whether <see cref="Write"/> took a manifest store out.</summary>
    internal bool RemovedContentCredentials { get; private protected set; }

    /// <summary>Gets whether <see cref="Write"/> kept Content Credentials in a file it changed.</summary>
    internal bool KeptStaleContentCredentials { get; private protected set; }

    /// <summary>Gets the blocks the format has a place for.</summary>
    internal virtual MetadataBlocks Supported => MetadataBlocks.All;

    /// <summary>Says why <paramref name="block"/>, one the format has no place for, was not stored.</summary>
    internal virtual string WhyNotStored(MetadataBlocks block, string format, string what) => $"{format} has no place for {what}, so it was not stored.";

    /// <summary>
    /// Writes the file with the <paramref name="changed"/> blocks taken from <paramref name="target"/> and every other byte as it
    /// was. Returns the source's and the output's sizes.
    /// </summary>
    internal abstract (long Before, long After) Write(Stream destination, RasterMetadata target, MetadataBlocks changed, WarningList warnings);

    /// <summary>Puts <paramref name="resolution"/> in EXIF's resolution tags, or removes them.</summary>
    protected static void SetExifResolution(ExifData exif, Resolution? resolution)
    {
        if (resolution is not Resolution r)
        {
            exif.Remove(ExifKey.XResolution);
            exif.Remove(ExifKey.YResolution);
            exif.Remove(ExifKey.ResolutionUnit);
            return;
        }

        double scale = r.Unit == ResolutionUnit.PerMeter ? 0.01 : 1;
        exif.Set(ExifKey.XResolution, Fraction(r.X * scale));
        exif.Set(ExifKey.YResolution, Fraction(r.Y * scale));
        exif.Set(ExifKey.ResolutionUnit, (ushort)(r.Unit switch { ResolutionUnit.PerInch => 2, ResolutionUnit.None => 1, _ => 3 }));
    }

    /// <summary>Warns of what an edit leaves behind that no longer matches the file, or may still say what it removed.</summary>
    protected void WarnOfStaleData(RasterMetadata target, MetadataBlocks changed, bool contentCredentials, bool otherImages, WarningList warnings)
    {
        KeptStaleContentCredentials = contentCredentials && !DroppedOtherData && !RemoveContentCredentials;

        if (_damagedExif && (changed & MetadataBlocks.Exif) != 0)
        {
            warnings.Add("Metadata.DamagedExifRewritten", "The EXIF block was damaged; only the tags that could be read were written.");
        }

        bool others = otherImages || Contains(Metadata.Xmp, "MotionPhoto"u8) || Contains(Metadata.Xmp, "MicroVideo"u8);
        if (_hadGps && others && !DroppedOtherData && !HasGps(target))
        {
            warnings.Add("Metadata.SecondaryImagesKept", "The position was removed from the main image's metadata only; other images or video in the file were copied as they were and may still hold it.");
        }
    }

    private static bool HasGps(RasterMetadata metadata) =>
        (metadata.Exif?.Entries.Any(e => e.Key.Ifd == ExifIfd.Gps) ?? false) || Contains(metadata.Xmp, "GPSLatitude"u8);

    private static bool Contains(ReadOnlyMemory<byte> packet, ReadOnlySpan<byte> text) => packet.Span.IndexOf(text) >= 0;

    private static ExifFraction Fraction(double value)
    {
        value = Math.Clamp(value, 0, uint.MaxValue / 10_000.0);
        long whole = (long)Math.Round(value);
        return Math.Abs(value - whole) < 1e-9 ? new ExifFraction(whole, 1) : new ExifFraction((long)Math.Round(value * 10_000), 10_000);
    }
}

/// <summary>
/// What the editable blocks hold, to tell which an edit changed. Nothing is copied: a change gives a block new bytes and leaves
/// the old ones alone.
/// </summary>
internal sealed class MetadataSnapshot
{
    private ReadOnlyMemory<byte> _exif;
    private ReadOnlyMemory<byte> _xmp;
    private ReadOnlyMemory<byte> _iptc;
    private ReadOnlyMemory<byte> _icc;
    private Colors.AdaptiveToneMap? _curve;
    private TextEntry[] _text = [];
    private Resolution? _resolution;

    internal static MetadataSnapshot Of(RasterMetadata metadata) => new()
    {
        _exif = ExifBytes(metadata.Exif),
        _xmp = metadata.Xmp,
        _iptc = metadata.IptcBytes,
        _icc = metadata.IccForSave(synthesize: false),
        _curve = metadata.Hdr?.AdaptiveToneMap,
        _text = [.. metadata.Text],
        _resolution = metadata.Resolution,
    };

    /// <summary>The EXIF block to write: empty for none, or for one with nothing in it.</summary>
    internal static ReadOnlyMemory<byte> ExifBytes(ExifData? exif) =>
        exif is null || (!exif.IsDamaged && exif.Entries.Count == 0 && exif.Thumbnail.IsEmpty) ? default : exif.ToBytes();

    internal MetadataBlocks Changes(MetadataSnapshot after)
    {
        MetadataBlocks changed = MetadataBlocks.None;
        changed |= _exif.Span.SequenceEqual(after._exif.Span) ? 0 : MetadataBlocks.Exif;
        changed |= _xmp.Span.SequenceEqual(after._xmp.Span) ? 0 : MetadataBlocks.Xmp;
        changed |= _iptc.Span.SequenceEqual(after._iptc.Span) ? 0 : MetadataBlocks.Iptc;
        // The curve is saved in the profile.
        changed |= _icc.Span.SequenceEqual(after._icc.Span) && Equals(_curve, after._curve) ? 0 : MetadataBlocks.Icc;
        changed |= _text.AsSpan().SequenceEqual(after._text) ? 0 : MetadataBlocks.Text;
        changed |= _resolution == after._resolution ? 0 : MetadataBlocks.Resolution;
        return changed;
    }
}

/// <summary>The entry points behind <c>Raster.EditMetadata</c>.</summary>
internal static class MetadataEditor
{
    /// <summary>
    /// Writes <paramref name="source"/> to <paramref name="destination"/> with the metadata <paramref name="apply"/> returns,
    /// given what the source holds.
    /// </summary>
    internal static MetadataEditResult Edit(
        Stream source, Stream destination, Func<RasterMetadata, RasterMetadata> apply, MetadataEditOptions options, EgamiContext context)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        if (ReferenceEquals(source, destination))
        {
            throw new ArgumentException("The destination must not be the source.", nameof(destination));
        }

        if (options.Sign is not null)
        {
            return EditAndSign(source, destination, apply, options, context);
        }

        ReaderOptions read = new() { Recovery = options.Recovery };
        long? start = source.CanSeek ? source.Position : null;
        return FormatPipeline.Run(source, context, read, (format, input) =>
        {
            if (format.Reader is not IMetadataEditor editor)
            {
                throw new UnsupportedFormatException($"Editing {format.Name} metadata without re-encoding is not supported yet.");
            }

            using EgamiInput? held = editor.NeedsSeek && input.Length is null ? Held(input, format) : null;
            MetadataRewrite rewrite = editor.OpenForEdit(held ?? input, read);
            rewrite.KeepOtherData = options.KeepOtherData;
            rewrite.RemoveContentCredentials = options.ContentCredentials == ContentCredentialsEdit.Remove;
            RasterMetadata metadata = rewrite.Metadata;
            metadata.MergeExtendedXmp();
            MetadataSnapshot before = MetadataSnapshot.Of(metadata);
            RasterMetadata target = apply(metadata);
            target.MergeExtendedXmp();
            if (!options.KeepExifThumbnail && (options.Blocks & MetadataBlocks.Exif) != 0 && target.Exif is { Thumbnail.IsEmpty: false } exif)
            {
                exif.RemoveThumbnail();
            }

            MetadataBlocks changed = before.Changes(MetadataSnapshot.Of(target)) & options.Blocks;
            WarningList warnings = new();
            WarnOfUnsupported(changed & ~rewrite.Supported, rewrite, format.Name, warnings);
            changed &= rewrite.Supported;
            if ((changed & MetadataBlocks.Icc) != 0)
            {
                target.IccProfile = target.IccForSave(synthesize: false);
                if (target.Hdr?.AdaptiveToneMap is not null && Colors.IccToneMap.Read(target.IccProfile.Span) is null)
                {
                    warnings.Add("Metadata.ToneMapNotStored",
                        "The adaptive tone mapping curve is saved in an RGB ICC profile, and the file has none; set IccProfile to keep the curve.");
                }
            }

            (long lengthBefore, long lengthAfter) = rewrite.Write(destination, target, changed, warnings);
            if (rewrite.KeptStaleContentCredentials)
            {
                warnings.Add("Metadata.ContentCredentialsInvalid",
                    "The file's Content Credentials (C2PA) are kept but no longer verify, because the file changed. "
                    + StateBefore(source, start, context));
            }

            if (context.Diagnostics is Action<EgamiDiagnostic> handler)
            {
                metadata.WarningList.Bind(handler);
                metadata.WarningList.Flush();
                warnings.Bind(handler);
                warnings.Flush();
            }

            // What the edit found, then what reading the file and the edited blocks reported.
            List<EgamiDiagnostic> all = [.. metadata.Warnings];
            all.AddRange(warnings);
            return new MetadataEditResult(
                changed, rewrite.DroppedOtherData, rewrite.RemovedContentCredentials, lengthBefore, lengthAfter, all);
        }, CancellationToken.None);
    }

    // The edit is written once, to a temporary file with the old credentials taken out, and the file signed once from there. The
    // credentials of the source are the new manifest's parent, so what the edit changed is recorded and the old manifests are kept.
    private static MetadataEditResult EditAndSign(
        Stream source, Stream destination, Func<RasterMetadata, RasterMetadata> apply, MetadataEditOptions options, EgamiContext context)
    {
        MetadataEditSigning signing = options.Sign!;
        if (signing.Options?.Sidecar == true)
        {
            throw new ArgumentException("An edit signs the file it writes: a sidecar cannot be used.", nameof(options));
        }

        using MemoryStream? held = Raster.BufferedIfNeeded(source, context);
        Stream original = held ?? source;
        long start = original.Position;
        string path = Path.Combine(Path.GetTempPath(), $"egami-{Guid.NewGuid():N}.tmp");
        FileStreamOptions how = new()
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.ReadWrite,
            Share = FileShare.None,
            BufferSize = 81920,
            Options = FileOptions.DeleteOnClose,
        };

        // The picture and its metadata, in a folder all users share.
        if (!OperatingSystem.IsWindows())
        {
            how.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using FileStream edited = new(path, how);
        MetadataEditResult result = Edit(
            original, edited, apply, options with { Sign = null, ContentCredentials = ContentCredentialsEdit.Remove }, context);
        edited.Flush();
        edited.Position = 0;
        original.Position = start;
        long written = destination.CanSeek ? destination.Position : -1;

        // A destination that cannot report its position is counted as it is written: each format wraps the store in headers of its own.
        CountingWriter? counter = destination.CanSeek ? null : new CountingWriter(destination);

        C2paManifestBuilder manifest = (signing.Manifest ?? new C2paManifestBuilder()).Clone();
        manifest.AllActionsIncluded = manifest.AllActionsIncluded || manifest.Actions.Count == 0;
        if (!manifest.Actions.Any(a => a.Action == C2paActionName.EditedMetadata))
        {
            manifest.Actions.Add(new C2paActionEntry(C2paActionName.EditedMetadata));
        }

        C2paSigningResult signed = Raster.SignFileAsync(
            edited, original, null, counter ?? destination, signing.Signer, manifest, signing.Options, context, sync: true, null, null, CancellationToken.None)
            .GetAwaiter().GetResult().Result;
        List<EgamiDiagnostic> warnings = [.. result.Warnings.Where(w => w.Id != "Metadata.ContentCredentialsInvalid")];
        warnings.AddRange(signed.Warnings);
        return new MetadataEditResult(
            result.ChangedBlocks, result.DroppedOtherData, result.RemovedContentCredentials, result.BytesBefore,
            counter is null ? destination.Position - written : counter.Count,
            warnings, signed);
    }

    // Passes writes through and counts them, for a destination that cannot say how much it holds.
    private sealed class CountingWriter(Stream inner) : Stream
    {
        public long Count { get; private set; }

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush() => inner.Flush();

        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            inner.Write(buffer, offset, count);
            Count += count;
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            inner.Write(buffer);
            Count += buffer.Length;
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
            Count += buffer.Length;
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    // Whether the credentials the edit invalidates were good for anything. No trust list is used and nothing is fetched.
    private static string StateBefore(Stream source, long? start, EgamiContext context)
    {
        const string Unknown = "Whether they verified before the edit was not checked.";
        if (start is not long at)
        {
            return Unknown;
        }

        long end = source.Position;
        try
        {
            source.Position = at;
            C2paVerification? before = Raster.VerifyContentCredentials(source, context: context);
            return before is null ? Unknown
                : before.IsAssetValid ? "Before the edit they were valid (signer trust not checked)."
                : "Before the edit they did not verify either.";
        }
        catch (Exception e) when (e is EgamiException or IOException)
        {
            return Unknown;
        }
        finally
        {
            source.Position = end;
        }
    }

    // A source that cannot seek, read into memory for a format that is rewritten by ranges.
    private static EgamiInput Held(EgamiInput input, FormatInfo format)
    {
        MemoryStream memory = new();
        byte[] buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            int read;
            while ((read = input.Read(buffer)) > 0)
            {
                input.CancellationToken.ThrowIfCancellationRequested();
                input.Memory.Check(memory.Length + read);
                memory.Write(buffer, 0, read);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        memory.Position = 0;
        EgamiInput held = new(memory, input.Context, input.CancellationToken);
        held.SetFormat(format);
        return held;
    }

    private static void WarnOfUnsupported(MetadataBlocks blocks, MetadataRewrite rewrite, string format, WarningList warnings)
    {
        ReadOnlySpan<(MetadataBlocks Block, string Id, string What)> all =
        [
            (MetadataBlocks.Exif, "Metadata.ExifNotStored", "EXIF"),
            (MetadataBlocks.Iptc, "Metadata.IptcNotStored", "IPTC"),
            (MetadataBlocks.Icc, "Metadata.IccNotStored", "an ICC profile"),
            (MetadataBlocks.Text, "Metadata.TextNotStored", "text"),
            (MetadataBlocks.Resolution, "Metadata.ResolutionNotStored", "a resolution"),
        ];
        foreach ((MetadataBlocks block, string id, string what) in all)
        {
            if ((blocks & block) != 0)
            {
                warnings.Add(id, rewrite.WhyNotStored(block, format, what));
            }
        }
    }

    /// <summary>Returns a copy of <paramref name="given"/> to write, so the edit leaves the caller's object alone.</summary>
    internal static Func<RasterMetadata, RasterMetadata> Given(RasterMetadata given)
    {
        ArgumentNullException.ThrowIfNull(given);
        return _ => given.Copy();
    }

    /// <summary>Edits a file into a new one beside it, which then replaces it.</summary>
    internal static MetadataEditResult EditFile(string path, Action<RasterMetadata> edit, MetadataEditOptions options, EgamiContext context)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(edit);
        string full = Path.GetFullPath(path);

        // A link keeps pointing where it did: the file it names is the one replaced.
        if (File.Exists(full) && File.ResolveLinkTarget(full, returnFinalTarget: true) is FileSystemInfo target)
        {
            full = target.FullName;
        }

        string temporary = Path.Combine(Path.GetDirectoryName(full)!, $".{Path.GetFileName(full)}.{Guid.NewGuid().ToString("N")[..8]}.tmp");
        bool hadTarget = false;
        try
        {
            MetadataEditResult result;
            using (FileStream source = Raster.OpenRead(full))
            using (FileStream destination = ReplacementFile.Create(temporary, full))
            {
                result = Edit(source, destination, Apply(edit), options, context);
                destination.Flush(flushToDisk: true);
            }

            // A signed file is a new file whatever the edit did.
            if (result.ChangedBlocks != MetadataBlocks.None || result.DroppedOtherData || result.RemovedContentCredentials || result.Signing is not null)
            {
                hadTarget = File.Exists(full);
                ReplacementFile.KeepMode(temporary, full);
                File.Replace(temporary, full, destinationBackupFileName: null);
            }

            return result;
        }
        finally
        {
            // Gone already when it replaced the file. Kept when a failed replace took the file away: it is then the only one.
            if (!hadTarget || File.Exists(full))
            {
                File.Delete(temporary);
            }
        }
    }

    internal static Func<RasterMetadata, RasterMetadata> Apply(Action<RasterMetadata> edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        return metadata =>
        {
            edit(metadata);
            return metadata;
        };
    }
}

using Egami.Metadata;

namespace Egami.Formats;

/// <summary>A reader whose format can rewrite a file's metadata without decoding its pixels.</summary>
internal interface IMetadataEditor
{
    /// <summary>Reads the file's metadata, keeping what <see cref="MetadataRewrite.Write"/> needs.</summary>
    MetadataRewrite OpenForEdit(EgamiInput input, ReaderOptions options);
}

/// <summary>One file opened for a metadata edit.</summary>
internal abstract class MetadataRewrite
{
    /// <summary>Gets the file's metadata.</summary>
    internal abstract RasterMetadata Metadata { get; }

    /// <summary>
    /// Writes the file with the <paramref name="changed"/> blocks taken from <paramref name="target"/> and every other byte as it
    /// was. Returns the source's and the output's sizes.
    /// </summary>
    internal abstract (long Before, long After) Write(Stream destination, RasterMetadata target, MetadataBlocks changed, WarningList warnings);
}

/// <summary>What the editable blocks hold, to tell which an edit changed.</summary>
internal sealed class MetadataSnapshot
{
    private byte[] _exif = [];
    private byte[] _xmp = [];
    private byte[] _iptc = [];
    private byte[] _icc = [];
    private TextEntry[] _text = [];
    private Resolution? _resolution;

    internal static MetadataSnapshot Of(RasterMetadata metadata) => new()
    {
        _exif = ExifBytes(metadata.Exif).ToArray(),
        _xmp = metadata.Xmp.ToArray(),
        _iptc = metadata.IptcBytes.ToArray(),
        _icc = metadata.IccProfile.ToArray(),
        _text = [.. metadata.Text],
        _resolution = metadata.Resolution,
    };

    /// <summary>The EXIF block to write: empty for none, or for one with nothing in it.</summary>
    internal static ReadOnlyMemory<byte> ExifBytes(ExifData? exif) =>
        exif is null || (!exif.IsDamaged && exif.Entries.Count == 0 && exif.Thumbnail.IsEmpty) ? default : exif.ToBytes();

    internal MetadataBlocks Changes(MetadataSnapshot after)
    {
        MetadataBlocks changed = MetadataBlocks.None;
        changed |= _exif.AsSpan().SequenceEqual(after._exif) ? 0 : MetadataBlocks.Exif;
        changed |= _xmp.AsSpan().SequenceEqual(after._xmp) ? 0 : MetadataBlocks.Xmp;
        changed |= _iptc.AsSpan().SequenceEqual(after._iptc) ? 0 : MetadataBlocks.Iptc;
        changed |= _icc.AsSpan().SequenceEqual(after._icc) ? 0 : MetadataBlocks.Icc;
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

        ReaderOptions read = new() { Recovery = options.Recovery };
        return FormatPipeline.Run(source, context, read, (format, input) =>
        {
            if (format.Reader is not IMetadataEditor editor)
            {
                throw new UnsupportedFormatException($"Editing {format.Name} metadata without re-encoding is not supported yet.");
            }

            MetadataRewrite rewrite = editor.OpenForEdit(input, read);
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
            (long lengthBefore, long lengthAfter) = rewrite.Write(destination, target, changed, warnings);
            if (context.Diagnostics is Action<EgamiDiagnostic> handler)
            {
                warnings.Bind(handler);
                warnings.Flush();
            }

            // What the edit found, then what reading the file and the edited blocks reported.
            List<EgamiDiagnostic> all = [.. metadata.Warnings];
            all.AddRange(warnings);
            return new MetadataEditResult(changed, lengthBefore, lengthAfter, all);
        }, CancellationToken.None);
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
        try
        {
            MetadataEditResult result;
            using (FileStream source = Raster.OpenRead(full))
            using (FileStream destination = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                result = Edit(source, destination, Apply(edit), options, context);
                destination.Flush(flushToDisk: true);
            }

            if (result.ChangedBlocks != MetadataBlocks.None)
            {
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(temporary, File.GetUnixFileMode(full));
                }

                File.Replace(temporary, full, destinationBackupFileName: null);
            }

            return result;
        }
        finally
        {
            // Gone already when it replaced the file.
            File.Delete(temporary);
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

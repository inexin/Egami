using Egami.Cli.Host;
using Egami.Cli.Steps;
using Egami.Formats;
using Egami.Formats.Ani;
using Egami.Formats.Extended.Dpx;
using Egami.Formats.Extended.Fits;
using Egami.Formats.Extended.Raw;
using Egami.Formats.Extended.Sgi;
using Egami.Formats.Gif;
using Egami.Formats.Jpeg;
using Egami.Formats.Png;
using Egami.Formats.Radiance;
using Egami.Formats.Tga;
using Egami.Formats.Tiff;
using Egami.Formats.Webp;
using Egami.Metadata;
using Egami.Operations;

namespace Egami.Cli.Pipeline;

/// <summary>
/// Runs a plan over one input. A plan of steps that can stream, ending in one save, goes through <c>Raster.Transcode</c> a band
/// of rows at a time (which also shrinks on decode); anything else loads the image, runs the steps in chains and saves.
/// Either way the result is the one the same <c>RasterOps</c> chain gives in C#, at any <c>--jobs</c>.
/// </summary>
internal static class Runner
{
    /// <summary>Runs a plan over one input; <paramref name="defaultOutput"/> is the command's <c>-o</c> for saves without a path.</summary>
    /// <returns>The paths written.</returns>
    public static IReadOnlyList<string> Run(CliSession session, InputSource input, Plan plan, OutputTemplate? defaultOutput)
    {
        IReadOnlyList<PipelineItem> items = plan.WithFinalSave();
        RasterInfo info = input.Probe(session);
        List<(SaveSpec Save, string Path, FormatInfo Format)> targets = [];
        foreach (SaveItem save in items.OfType<SaveItem>())
        {
            targets.Add(Resolve(session, input, save.Save, defaultOutput, info.Format));
        }

        // A leading auto-orient of an upright image changes nothing, and dropping it lets the plan stream.
        List<PipelineItem> work = [.. items];
        while (work.Count > 0 && work[0] is StepItem { Step.Info.Name: "auto-orient" } && info.Orientation is ImageOrientation.Normal or ImageOrientation.Unknown)
        {
            work.RemoveAt(0);
        }

        KeepColorProfileWhenStripping(work, plan, targets);

        ReaderOptions read = session.Reading(new ReaderOptions
        {
            ConvertColorTo = plan.Read.ConvertTo,
            Frames = plan.Read.FirstFrameOnly ? ..1 : ..,
            MinimumSize = DecodeSize(work, info),
        }, input.Named(session))!;

        if (CanStream(work))
        {
            try
            {
                Stream(session, input, work, read, new Size(info.Width, info.Height), targets[0]);
                return [targets[0].Path];
            }
            catch (NotSupportedException error)
            {
                session.Info($"{input.File.Display}: not streaming ({error.Message})");
            }
        }

        InMemory(session, input, work, read, info, targets);
        return targets.Select(t => t.Path).ToList();
    }

    /// <summary>
    /// --strip leaves out metadata but keeps the color profile (review R4), where the writer's own StripMetadata would drop the
    /// profile too. A save that strips gets an edit before it that removes the other blocks, unless the image is converted to
    /// sRGB while reading, which needs no profile; then the writer strips, and the plan can still stream. A DNG holds no profile,
    /// so its writer strips too.
    /// </summary>
    private static void KeepColorProfileWhenStripping(List<PipelineItem> work, Plan plan, List<(SaveSpec Save, string Path, FormatInfo Format)> targets)
    {
        if (ReferenceEquals(plan.Read.ConvertTo, Colors.ColorProfile.Srgb))
        {
            return;
        }

        int saveIndex = -1;
        for (int i = 0; i < work.Count; i++)
        {
            if (work[i] is SaveItem { Save: var save } && ++saveIndex >= 0 && targets[saveIndex].Format != RawFormat.Info
                && ValueParsers.IsOn(save.Common, "strip-metadata"))
            {
                Dictionary<string, string> common = new(save.Common, StringComparer.Ordinal);
                common.Remove("strip-metadata");
                work[i] = new SaveItem(save with { Common = common });

                // The strip is this save's alone: what comes after it gets the metadata back.
                RasterMetadata? whole = null;
                bool more = i + 1 < work.Count;
                work.Insert(i, new EditItem("strip", image =>
                {
                    whole = more ? image.Metadata.Copy() : null;
                    StripAllButProfile(image.Metadata);
                }));
                i++;
                if (more)
                {
                    work.Insert(++i, new EditItem("unstrip", image => Restore(image.Metadata, whole!)));
                }
            }
        }
    }

    // Everything the writers' own StripMetadata leaves out, but for the color profile.
    internal static void StripAllButProfile(RasterMetadata metadata)
    {
        metadata.GeoReference = null;

        // What a format's details keep to be written back as it was.
        switch (metadata.FormatDetails)
        {
            case TiffDetails tiff:
                tiff.OtherTags.Clear();
                break;
            case PngDetails png:
                png.OtherChunks.Clear();
                break;
            case WebpDetails webp:
                webp.OtherChunks.Clear();
                break;
            case GifDetails gif:
                gif.OtherExtensions.Clear();
                break;
            case TgaDetails tga:
                tga.ImageId = default;
                break;
            case RadianceDetails radiance:
                radiance.Software = null;
                break;
            case JpegDetails jpeg:
                jpeg.PhotoshopResources = default;
                break;
            case AniDetails ani:
                (ani.Title, ani.Artist) = (null, null);
                break;
            case DpxDetails dpx:
                metadata.FormatDetails = dpx.Stripped();
                break;
            case CineonDetails cineon:
                metadata.FormatDetails = cineon.Stripped();
                break;
            case FitsDetails fits:
                metadata.FormatDetails = fits.Stripped();
                break;
            case SgiDetails sgi:
                sgi.Name = "";
                break;
        }

        metadata.Exif = null;
        metadata.Xmp = default;
        metadata.XmpData = null;
        metadata.Iptc = null;
        metadata.Text.Clear();
        metadata.Resolution = null;
    }

    private static void Restore(RasterMetadata metadata, RasterMetadata whole)
    {
        metadata.Exif = whole.Exif;
        metadata.Xmp = whole.Xmp;
        metadata.Iptc = whole.Iptc;
        foreach (TextEntry entry in whole.Text)
        {
            metadata.Text.Add(entry);
        }

        metadata.Resolution = whole.Resolution;
        metadata.GeoReference = whole.GeoReference;
        switch (metadata.FormatDetails, whole.FormatDetails)
        {
            case (TiffDetails tiff, TiffDetails kept):
                AddTo(tiff.OtherTags, kept.OtherTags);
                break;
            case (PngDetails png, PngDetails kept):
                AddTo(png.OtherChunks, kept.OtherChunks);
                break;
            case (WebpDetails webp, WebpDetails kept):
                AddTo(webp.OtherChunks, kept.OtherChunks);
                break;
            case (GifDetails gif, GifDetails kept):
                AddTo(gif.OtherExtensions, kept.OtherExtensions);
                break;
            case (TgaDetails tga, TgaDetails kept):
                tga.ImageId = kept.ImageId;
                break;
            case (RadianceDetails radiance, RadianceDetails kept):
                radiance.Software = kept.Software;
                break;
            case (JpegDetails jpeg, JpegDetails kept):
                jpeg.PhotoshopResources = kept.PhotoshopResources;
                break;
            case (AniDetails ani, AniDetails kept):
                (ani.Title, ani.Artist) = (kept.Title, kept.Artist);
                break;
            case (DpxDetails, DpxDetails) or (CineonDetails, CineonDetails) or (FitsDetails, FitsDetails):
                metadata.FormatDetails = whole.FormatDetails;
                break;
            case (SgiDetails sgi, SgiDetails kept):
                sgi.Name = kept.Name;
                break;
        }
    }

    private static void AddTo<T>(IList<T> target, IList<T> items)
    {
        foreach (T item in items)
        {
            target.Add(item);
        }
    }

    /// <summary>Finds a format by its name or one of its extensions, among those the tool can read or write.</summary>
    public static FormatInfo? FindFormat(CliSession session, string nameOrExtension)
    {
        string key = WriterInfo.Normalize(nameOrExtension.TrimStart('.'));
        return session.Formats.FirstOrDefault(f => WriterInfo.Normalize(f.Name) == key)
            ?? session.Formats.FirstOrDefault(f => f.Extensions.Any(e => WriterInfo.Normalize(e) == key));
    }

    /// <summary>The writer options a save asks for, for its format.</summary>
    public static WriterOptions Options(CliSession session, SaveSpec save, FormatInfo format)
    {
        Dictionary<string, string> values = new(StringComparer.Ordinal);
        WriterInfo? writer = WriterCatalog.Find(format);
        foreach ((string key, string value) in save.Common)
        {
            if (key == "lossless" && writer is not null && writer.Settings.All(s => s.Key != key) && writer.Settings.Any(s => s.Key.StartsWith("lossless.", StringComparison.Ordinal)))
            {
                // Lossless JPEG is an options object (JpegWriterOptions.Lossless): --lossless turns it on at its defaults, the
                // predictor picked per image and no point transform; --set jpeg.lossless.* chooses more.
                if ((bool)ValueParsers.Bool(value))
                {
                    values["lossless.point-transform"] = "0";
                }

                continue;
            }

            if (writer?.Settings.Any(s => s.Key == key) == true || (writer is null && key == "strip-metadata"))
            {
                values[key] = value;
            }
            else if (key == "strip-metadata")
            {
                values[key] = value;
            }
            else if (key == "cloud-optimized")
            {
                throw new UsageException($"--cog writes TIFF; the output here is {format.Name}. Give the output a .tif name or --format tiff.");
            }
            else
            {
                session.Warn($"{format.Name} has no '{key}' setting; --{key} is ignored.");
            }
        }

        foreach ((string key, string value) in save.Settings)
        {
            int dot = key.IndexOf('.', StringComparison.Ordinal);
            if (dot > 0 && WriterCatalog.All.FirstOrDefault(w => w.Prefix == WriterInfo.Normalize(key[..dot])) is { } owner)
            {
                if (owner != writer)
                {
                    session.Info($"--set {key} is for {owner.Prefix}, not {format.Name}; ignored.");
                    continue;
                }

                values[key[(dot + 1)..]] = value;
            }
            else if (dot > 0 && FindFormat(session, key[..dot]) is { } other)
            {
                if (other != format)
                {
                    session.Info($"--set {key} is for {other.Name}, not {format.Name}; ignored.");
                    continue;
                }

                values[key[(dot + 1)..]] = value;
            }
            else
            {
                values[key] = value;
            }
        }

        return WriterCatalog.Build(format, values);
    }

    /// <summary>Where a save writes and in which format.</summary>
    public static (SaveSpec Save, string Path, FormatInfo Format) Resolve(
        CliSession session, InputSource input, SaveSpec save, OutputTemplate? defaultOutput, FormatInfo inputFormat, bool needsWriter = true)
    {
        OutputTemplate template = save.Path is not null
            ? OutputTemplate.Parse(save.Path)
            : defaultOutput
                ?? (session.InPlace && input.File.Path is { } own ? OutputTemplate.Parse(own.Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal)) : null)
                ?? throw new UsageException("No output: give -o with a file, a folder, a template or - for standard output.");
        FormatInfo? format = save.Format is not null
            ? FindFormat(session, save.Format) ?? throw new UsageException($"'{save.Format}' is not a format egami knows; 'egami formats' lists them.")
            : null;
        string path = PathFor(session, input.File, template, format, () => inputFormat);
        if (path == "-")
        {
            format ??= inputFormat;
        }
        else
        {
            if (format is null)
            {
                string ext = Path.GetExtension(path);
                format = ext.Length > 1
                    ? FindFormat(session, ext) ?? throw new UsageException($"'{ext}' is not an extension egami knows; give --format or see 'egami formats'.")
                    : throw new UsageException($"The output '{path}' has no extension; give --format.");
            }
        }

        if (!session.InPlace && input.File.Path is { } source && Batch.SamePath(path, source))
        {
            throw new UsageException($"{input.File.Display}: the output would replace the input; give another -o, or --in-place to replace it.");
        }

        // A metadata edit writes its input's format without the format's writer, such as DNG.
        if (format.Writer is null && (needsWriter || format != inputFormat))
        {
            throw new UsageException($"egami can read {format.Name} but not write it; 'egami formats' lists what it writes.");
        }

        return (save, path, format);
    }

    /// <summary>
    /// The files a plan writes for one input, without reading it unless its name has no extension, for
    /// <see cref="Batch.CheckOutputs"/>. Nothing for a save that names no output; the batch says so.
    /// </summary>
    public static IEnumerable<string> Outputs(CliSession session, InputFile file, Plan plan, OutputTemplate? defaultOutput)
    {
        foreach (SaveItem item in plan.WithFinalSave().OfType<SaveItem>())
        {
            OutputTemplate? template = item.Save.Path is not null ? OutputTemplate.Parse(item.Save.Path) : defaultOutput;
            if (template is null)
            {
                // Without -o, --in-place writes each input over itself.
                if (session.InPlace && file.Path is { } own)
                {
                    yield return own;
                }

                continue;
            }

            FormatInfo? format = item.Save.Format is { } name ? FindFormat(session, name) : null;
            yield return PathFor(session, file, template, format, () => new InputSource(file).Probe(session).Format);
        }
    }

    // Where one input's output goes: -, a file in a folder named after the input, or the template filled in.
    private static string PathFor(CliSession session, InputFile file, OutputTemplate template, FormatInfo? format, Func<FormatInfo> inputFormat)
    {
        if (template.IsStdout)
        {
            return "-";
        }

        bool folder = template.IsFolder(session);
        string extension = format is { Extensions.Count: > 0 } ? format.Extensions[0] : file.Extension.Length > 0 ? file.Extension : inputFormat().Extensions[0];
        return folder
            ? Path.Combine(template.FolderFor(session, file, extension), $"{file.Name}.{extension}")
            : session.ResolvePath(template.Resolve(file, extension));
    }

    private static bool CanStream(List<PipelineItem> work)
    {
        if (work.Count == 0 || work[^1] is not SaveItem || work.Take(work.Count - 1).Any(i => i is not StepItem))
        {
            return false;
        }

        bool sizeChanged = false;
        foreach (StepItem item in work.Take(work.Count - 1).Cast<StepItem>())
        {
            StepInfo info = item.Step.Info;
            if (!StepCatalog.Streams(info) || (info.Sized is not null && sizeChanged))
            {
                return false;
            }

            sizeChanged |= !StepCatalog.KeepsSize(info);
        }

        return true;
    }

    private static void Stream(CliSession session, InputSource input, List<PipelineItem> work, ReaderOptions read, Size size, (SaveSpec Save, string Path, FormatInfo Format) target)
    {
        List<BoundStep> steps = work.OfType<StepItem>().Select(s => s.Step).ToList();
        WriterOptions options = Options(session, target.Save, target.Format);
        Action<RasterOps>? operations = steps.Count == 0 ? null : ops =>
        {
            foreach (BoundStep step in steps)
            {
                step.AddTo(ops, size);
            }
        };

        Output.Write(session, target.Path, output =>
        {
            using Stream source = input.Open(session);
            Raster.Transcode(source, output, target.Format, operations, read, options, session.Context);
        });
    }

    /// <summary>
    /// The size to decode at when the plan starts with a resize (after an auto-orient): at least one and a half times the result,
    /// so a JPEG is decoded at 1/2, 1/4 or 1/8 of its size only where that still leaves the resize filter real work. The
    /// result stays within a few levels of a full decode, as ImageMagick and libvips resize it, at a fraction of the work. When
    /// no reduction is that safe, the stored size itself is asked for, which keeps Transcode from reducing to the result.
    /// </summary>
    private static Size? DecodeSize(List<PipelineItem> work, RasterInfo info)
    {
        int at = work.Count > 1 && work[0] is StepItem { Step.Info.Name: "auto-orient" } ? 1 : 0;
        if (work.Count <= at || work[at] is not StepItem { Step: var step })
        {
            return null;
        }

        // An auto-orient first means the box is measured against the upright image, and the decoder shrinks the stored one.
        bool swaps = at == 1 && info.Orientation >= ImageOrientation.Transpose;
        Size upright = swaps ? new Size(info.Height, info.Width) : new Size(info.Width, info.Height);
        Size? target = step switch
        {
            // Enlarging never gains from a reduced decode, and whether to enlarge is judged by the stored size.
            { Info.Name: "resize", Args: [SizeSpec { OnlyEnlarge: false } spec, var fit, ..] } => spec.Target(upright, fit is FitMode mode ? mode : FitMode.Contain),
            { Info.Name: "fit", Args: [int w, int h, ..] } => new SizeSpec(w, false, h, false, false, false, false, false).Target(upright, FitMode.Contain),
            { Info.Name: "cover", Args: [int w, int h, ..] } => new SizeSpec(w, false, h, false, false, true, false, false).Target(upright, FitMode.Contain),
            { Info.Name: "resize", Args: [int w, int h, ..] } => new Size(w > 0 ? w : upright.Width * h / Math.Max(1, upright.Height), h > 0 ? h : upright.Height * w / Math.Max(1, upright.Width)),
            _ => null,
        };
        if (target is not { } result)
        {
            return null;
        }

        Size margin = new((result.Width * 3 + 1) / 2, (result.Height * 3 + 1) / 2);
        Size stored = swaps ? new Size(margin.Height, margin.Width) : margin;
        return stored.Width < info.Width && stored.Height < info.Height ? stored : new Size(info.Width, info.Height);
    }

    private static void InMemory(CliSession session, InputSource input, List<PipelineItem> work, ReaderOptions read, RasterInfo info, List<(SaveSpec Save, string Path, FormatInfo Format)> targets)
    {
        using Raster image = input.Load(session, read);

        // The step the decode was reduced for (see DecodeSize) takes its size from the stored picture: 25% is a quarter of that.
        int reducedFor = read.MinimumSize is null ? -1 : work.Count > 1 && work[0] is StepItem { Step.Info.Name: "auto-orient" } ? 1 : 0;
        bool swaps = reducedFor == 1 && info.Orientation >= ImageOrientation.Transpose;
        Size stored = swaps ? new Size(info.Height, info.Width) : new Size(info.Width, info.Height);
        List<(BoundStep Step, Size Size)> pending = [];
        int saveIndex = 0;
        for (int i = 0; i < work.Count; i++)
        {
            PipelineItem item = work[i];
            switch (item)
            {
                case StepItem { Step: var step }:
                    if (step.Info.Sized is not null && pending.Any(p => !StepCatalog.KeepsSize(p.Step.Info)))
                    {
                        Flush(image, pending);
                    }

                    pending.Add((step, i == reducedFor && step.Info.Sized is not null ? stored : new Size(image.Width, image.Height)));
                    break;
                case EditItem edit:
                    Flush(image, pending);
                    edit.Edit(image);
                    break;
                case SaveItem { Save: var save }:
                    // The path and format were resolved up front; the writer settings are the item's, which an edit may have changed.
                    Flush(image, pending);
                    (_, string path, FormatInfo format) = targets[saveIndex++];
                    WriterOptions options = Options(session, save, format);
                    Output.Write(session, path, output => image.Save(output, format, options));
                    break;
            }
        }
    }

    private static void Flush(Raster image, List<(BoundStep Step, Size Size)> pending)
    {
        if (pending.Count == 0)
        {
            return;
        }

        (BoundStep Step, Size Size)[] chain = [.. pending];
        pending.Clear();
        image.Apply(ops =>
        {
            foreach ((BoundStep step, Size size) in chain)
            {
                step.AddTo(ops, size);
            }
        });
    }
}

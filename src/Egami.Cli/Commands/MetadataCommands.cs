using System.CommandLine;

using Egami.Cli.Host;
using Egami.Cli.Pipeline;
using Egami.Cli.Steps;
using Egami.Colors;
using Egami.Formats;
using Egami.Formats.Extended.Dds;
using Egami.Formats.Extended.Ktx;
using Egami.Formats.Jpeg;
using Egami.Metadata;

namespace Egami.Cli.Commands;

/// <summary><c>egami metadata show|set|strip|copy</c> and <c>egami color</c> (stage C).</summary>
internal static class MetadataCommands
{
    /// <summary>The metadata blocks strip can keep and copy can copy.</summary>
    private static readonly string[] Blocks = ["icc", "exif", "xmp", "iptc", "text", "resolution"];

    public static Command Create(CliSession session)
    {
        Command metadata = new("metadata", "Show, set, strip or copy metadata: color profile, EXIF, XMP, IPTC, text and resolution.");
        metadata.Subcommands.Add(Show(session));
        metadata.Subcommands.Add(MetadataEdits.Set(session));
        metadata.Subcommands.Add(Strip(session));
        metadata.Subcommands.Add(Copy(session));
        return metadata;
    }

    public static Command Color(CliSession session)
    {
        ImageOptions options = new();
        Option<string> to = new("--to") { Description = "The profile to convert to: srgb, display-p3, adobe-rgb, rec2020, rec2100-pq, ... or an ICC file.", HelpName = "profile", Required = true };
        Option<string?> intent = new("--intent") { Description = "perceptual (the default), relative-colorimetric, saturation or absolute-colorimetric.", HelpName = "intent" };
        Option<bool> blackPoint = new("--black-point-compensation") { Description = "Map black to black between profiles with different black points." };
        Option<string?> toneMap = new("--tone-map") { Description = "How HDR is brought into a standard range: bt2390 (the default), reinhard or clip.", HelpName = "method" };
        Option<double?> peak = new("--peak") { Description = "The HDR source's peak brightness in nits, when the file does not say.", HelpName = "nits" };
        Option<double?> white = new("--reference-white") { Description = "The brightness of SDR white in nits (203 by default).", HelpName = "nits" };
        Command command = new("color", "Convert images to another color profile (ICC, 2.1.2), tone mapping HDR to SDR where needed (2.9.1).");
        options.AddTo(command, read: false);
        command.Options.Add(options.AutoOrient);
        command.Options.Add(to);
        command.Options.Add(intent);
        command.Options.Add(blackPoint);
        command.Options.Add(toneMap);
        command.Options.Add(peak);
        command.Options.Add(white);
        command.SetAction(result => ImageCommand.Run(session, result, options, () =>
        {
            ColorProfile target = ValueParsers.ParseProfile(result.GetValue(to)!);
            ColorTransformOptions transform = new()
            {
                Intent = result.GetValue(intent) is { } i ? ValueParsers.Enum<RenderingIntent>(i) : RenderingIntent.Perceptual,
                BlackPointCompensation = result.GetValue(blackPoint),
                ToneMapping = result.GetValue(toneMap) is { } t ? ValueParsers.Enum<ToneMapping>(t) : ToneMapping.Bt2390,
                SourcePeakNits = result.GetValue(peak),
            };
            if (result.GetValue(white) is double nits)
            {
                transform = transform with { ReferenceWhiteNits = nits };   // else the picture's own, or 203
            }

            List<KeyValuePair<string, string>> values = [new("profile", result.GetValue(to)!)];
            if (result.GetValue(intent) is { } shown)
            {
                values.Add(new("intent", shown));
            }

            StepInfo convert = new("convert-color", "ConvertColor", "Converts to a color profile.", [new OverloadInfo([])], (ops, _, _) => ops.ConvertColor(target, transform)) { KeepsSize = true };
            return new Plan(
                [.. ImageCommand.Leading(result, options), new StepItem(new BoundStep(convert, 0, [], values)), new SaveItem(options.Save(result))],
                ReadSpec.Default);
        }));
        return command;
    }

    private static Command Show(CliSession session)
    {
        ImageOptions options = new();
        Option<bool> json = new("--json") { Description = "Write JSON, with every EXIF entry, IPTC dataset, text entry and the XMP packet." };
        Command command = new("show", "Show every piece of metadata an image holds.");
        options.AddTo(command, write: false, read: false);
        command.Options.Add(json);
        command.SetAction(result =>
        {
            BatchOptions batch = options.Batch(session, result);
            List<InputFile> inputs = options.ExpandInputs(session, result);
            bool asJson = result.GetValue(json);
            List<(InputFile File, RasterMetadata? Metadata, RasterInfo? Info)> found = [.. inputs.Select(i => (i, (RasterMetadata?)null, (RasterInfo?)null))];
            int code = Batch.Run(session, inputs, batch, InputSource.Each(input =>
            {
                RasterMetadata metadata = MetadataReport.Load(session, input);
                RasterInfo? info = metadata.GeoReference is null ? null : input.Probe(session);
                lock (found)
                {
                    found[input.File.Index] = (input.File, metadata, info);
                }

                return [];
            }));
            if (asJson)
            {
                JsonOut.Write(session.Console.Text, writer =>
                {
                    writer.WriteStartObject();
                    writer.WriteStartArray("files");
                    foreach ((InputFile file, RasterMetadata? metadata, RasterInfo? info) in found)
                    {
                        if (metadata is not null)
                        {
                            writer.WriteStartObject();
                            writer.WriteString("path", file.Display);
                            MetadataReport.WriteJson(writer, metadata, everything: true);
                            GeoReport.WriteJson(writer, metadata.GeoReference, info?.Width ?? 0, info?.Height ?? 0, everything: true);
                            writer.WriteEndObject();
                        }
                    }

                    writer.WriteEndArray();
                    writer.WriteEndObject();
                });
            }
            else
            {
                foreach ((InputFile file, RasterMetadata? metadata, RasterInfo? info) in found)
                {
                    if (metadata is not null)
                    {
                        session.Console.Text.WriteLine($"{file.Display}:");
                        if (MetadataReport.Blocks(metadata).Count == 0 && metadata.Resolution is null && metadata.Gamma is null)
                        {
                            session.Console.Text.WriteLine("  no metadata");
                        }

                        MetadataReport.WriteText(session.Console.Text, metadata, everything: true);
                        if (metadata.GeoReference is { } geo && info is not null)
                        {
                            GeoReport.WriteText(session.Console.Text, geo, info.Width, info.Height, everything: true);
                        }
                    }
                }
            }

            return code;
        });
        return command;
    }

    private static Command Strip(CliSession session)
    {
        ImageOptions options = new();
        Option<string?> keep = new("--keep") { Description = $"Blocks to keep, comma-separated: {string.Join(", ", Blocks)}.", HelpName = "blocks" };
        Option<bool> reencode = new("--reencode") { Description = "Decode and write the image again instead of editing the file, also into a lossy format, which costs a generation." };
        Option<bool> removeCredentials = MetadataEdits.RemoveCredentials();
        Command command = new(
            "strip",
            "Remove metadata. JPEG, PNG, WebP, GIF, TIFF, DNG, PSD, AVIF, HEIC and JPEG XL files are edited without re-encoding; other formats, "
            + "or an output in another format, are written again, which a lossy format allows only with --reencode. Without --keep, an "
            + "edited JPEG also loses its images after the first (gain maps, depth maps, motion video) and segments that are not metadata.");
        options.AddTo(command, read: false);
        command.Options.Add(keep);
        command.Options.Add(removeCredentials);
        command.Options.Add(reencode);
        MetadataSigningOptions sign = SigningCommands.AddMetadataSigning(command);
        command.SetAction(result =>
        {
            HashSet<string> kept = ParseBlocks(result.GetValue(keep), "--keep");
            (MetadataEditSigning? signing, HttpClient? http) = SigningCommands.ForEdit(session, result, sign, result.GetValue(reencode));
            using HttpClient? client = http;
            RefuseSignAndRemove(signing, result.GetValue(removeCredentials));
            // A strip that keeps nothing also drops what is not metadata: images after the first and a camera's own segments.
            MetadataEditOptions edit = new() { KeepOtherData = kept.Count != 0, ContentCredentials = MetadataEdits.Credentials(result.GetValue(removeCredentials)), Sign = signing };
            return Edit(session, result, options, reencode, "metadata-strip", () => metadata => Strip(metadata, kept), edit);
        });
        return command;
    }

    private static Command Copy(CliSession session)
    {
        ImageOptions options = new();
        Option<string> from = new("--from") { Description = "The image to copy metadata from.", HelpName = "image", Required = true };
        Option<string?> only = new("--only") { Description = $"Blocks to copy, comma-separated: {string.Join(", ", Blocks)}; all by default.", HelpName = "blocks" };
        Option<bool> reencode = new("--reencode") { Description = "Decode and write the image again instead of editing the file, also into a lossy format, which costs a generation." };
        Option<bool> removeCredentials = MetadataEdits.RemoveCredentials();
        Command command = new(
            "copy",
            "Copy metadata from one image to others. A file whose format can be edited keeps its pixels as they are; other formats, "
            + "or an output in another format, are written again, which a lossy format allows only with --reencode.");
        options.AddTo(command, read: false);
        command.Options.Add(from);
        command.Options.Add(only);
        command.Options.Add(removeCredentials);
        command.Options.Add(reencode);
        MetadataSigningOptions sign = SigningCommands.AddMetadataSigning(command);
        command.SetAction(result =>
        {
            (MetadataEditSigning? signing, HttpClient? http) = SigningCommands.ForEdit(session, result, sign, result.GetValue(reencode));
            using HttpClient? client = http;
            RefuseSignAndRemove(signing, result.GetValue(removeCredentials));
            HashSet<string> blocks = ParseBlocks(result.GetValue(only), "--only");
            if (blocks.Count == 0)
            {
                blocks = [.. Blocks];
            }

            return Edit(session, result, options, reencode, "metadata-copy", () =>
            {
                InputFile source = Globber.Expand(session, [result.GetValue(from)!], recursive: false)[0];
                RasterMetadata donor = MetadataReport.Load(session, new InputSource(source));
                return metadata => CopyInto(donor, metadata, blocks);
            }, new() { ContentCredentials = MetadataEdits.Credentials(result.GetValue(removeCredentials)), Sign = signing });
        });
        return command;
    }

    private static void RefuseSignAndRemove(MetadataEditSigning? signing, bool remove)
    {
        if (signing is not null && remove)
        {
            throw new UsageException("--sign and --remove-credentials contradict: the credentials the file has become the parent of the new ones.");
        }
    }

    /// <summary>
    /// Applies a change of metadata to every input: without re-encoding where the file's format and the output allow it, else by
    /// writing the image again. Then says which of the two each file got.
    /// </summary>
    private static int Edit(
        CliSession session, System.CommandLine.ParseResult result, ImageOptions options, Option<bool> reencode, string name, Func<Action<RasterMetadata>> change,
        MetadataEditOptions? editing = null)
    {
        BatchOptions batch = options.Batch(session, result);
        List<InputFile> inputs = options.ExpandInputs(session, result);
        GlobalOptions.Configure(session, result, inputs.Count > 1 && batch.Jobs != 1 ? 1 : 0);
        OutputTemplate? output = options.OutputTemplate(session, result, inputs);
        SaveSpec save = options.Save(result);
        Action<RasterMetadata> edit = change();
        Plan plan = new([new EditItem(name, image => edit(image.Metadata)), new SaveItem(save)], ReadSpec.Default);
        MetadataEdits.Done?[] done = new MetadataEdits.Done?[inputs.Count];
        Batch.CheckOutputs(session, inputs, file => [MetadataEdits.Target(session, new InputSource(file), save, output).Path]);
        try
        {
            return Batch.Run(session, inputs, batch, InputSource.Each(input =>
            {
                FormatInfo format = input.Probe(session).Format;
                bool own = input.File.Path is { } file && output is null && batch.InPlace;
                if (!result.GetValue(reencode) && !save.HasSettings && MetadataEdits.Editable(format))
                {
                    (string path, FormatInfo written) = MetadataEdits.Target(session, input, save, output);
                    if (written == format)
                    {
                        try
                        {
                            MetadataEditResult edited = MetadataEdits.Write(session, input, path, edit, editing);
                            done[input.File.Index] = new(input.File.Display, path, format.Name, own || (input.File.Path is { } p && Batch.SamePath(p, path)), edited);
                            return [path];
                        }
                        catch (UnsupportedFormatException error)
                        {
                            throw new UnsupportedFormatException(editing?.Sign is not null ? error.Message : $"{error.Message} --reencode writes the image again instead, where egami can write it.");
                        }
                    }
                }

                if (editing?.Sign is not null)
                {
                    // An image written again would be left unsigned without a word: say so instead.
                    throw new UsageException(
                        $"{input.File.Display}: --sign signs a file edited without re-encoding, and this one cannot be: "
                        + (save.HasSettings ? "a writer option was given" : !MetadataEdits.Editable(format) ? $"egami does not edit {format.Name} metadata in place" : "the output is another format")
                        + ". Edit it without --sign, then sign the result with credentials sign.");
                }

                RefuseLossy(session, result, options, reencode, input, output);
                IReadOnlyList<string> paths = Runner.Run(session, input, plan, output);
                done[input.File.Index] = new(input.File.Display, paths[0], Runner.Resolve(session, input, save, output, format).Format.Name, own, null);
                return paths;
            }));
        }
        finally
        {
            // Files written before a failure are still reported.
            MetadataEdits.Report(session, done);
        }
    }

    private static void Strip(RasterMetadata metadata, HashSet<string> keep)
    {
        if (!keep.Contains("icc"))
        {
            metadata.IccProfile = default;
        }

        if (!keep.Contains("exif"))
        {
            metadata.Exif = null;
        }

        if (!keep.Contains("xmp"))
        {
            metadata.Xmp = default;
            metadata.XmpData = null;
        }

        if (!keep.Contains("iptc"))
        {
            metadata.Iptc = null;
        }

        if (!keep.Contains("text"))
        {
            metadata.Text.Clear();
        }

        if (!keep.Contains("resolution"))
        {
            metadata.Resolution = null;
        }
    }

    private static void CopyInto(RasterMetadata from, RasterMetadata to, HashSet<string> blocks)
    {
        RasterMetadata source = from.Copy();
        if (blocks.Contains("icc"))
        {
            to.IccProfile = source.IccProfile;
        }

        if (blocks.Contains("exif"))
        {
            to.Exif = source.Exif;
        }

        if (blocks.Contains("xmp"))
        {
            // The packet alone: its parsed view is null for one that is not well-formed, and assigning null would empty it.
            to.Xmp = source.Xmp;
        }

        if (blocks.Contains("iptc"))
        {
            to.Iptc = source.Iptc;
        }

        if (blocks.Contains("text"))
        {
            to.Text.Clear();
            foreach (TextEntry entry in source.Text)
            {
                to.Text.Add(entry);
            }
        }

        if (blocks.Contains("resolution"))
        {
            to.Resolution = source.Resolution;
        }
    }

    private static HashSet<string> ParseBlocks(string? text, string option)
    {
        HashSet<string> blocks = new(StringComparer.Ordinal);
        foreach (string part in (text ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            string name = part.ToLowerInvariant();
            if (!Blocks.Contains(name))
            {
                throw new UsageException($"{option}: '{part}' is not one of {string.Join(", ", Blocks)}.");
            }

            blocks.Add(name);
        }

        return blocks;
    }

    // The block compression a DDS or KTX 2 file would be written with: the one --set names, else the source's own, which
    // the writers keep. Null for other formats and for plain pixels.
    private static string? BlockFormat(CliSession session, SaveSpec save, FormatInfo format, InputSource input)
    {
        if (format != DdsFormat.Info && format != Ktx2Format.Info)
        {
            return null;
        }

        if (!save.Settings.TryGetValue(WriterInfo.Normalize(format.Name) + ".format", out string? name))
        {
            using Raster image = input.Load(session, new ReaderOptions { Frames = ..1 });
            name = image.Metadata.FormatDetails switch
            {
                DdsDetails dds => dds.FormatName,
                KtxDetails ktx when format == Ktx2Format.Info => ktx.FormatName,
                _ => null,
            };
        }

        string[] blocks = ["BC", "ETC", "EAC", "ASTC", "UASTC"];
        return name is not null && blocks.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) ? name : null;
    }

    /// <summary>
    /// Refuses to write a lossy format again for a metadata edit, which would lose quality the user did not ask to lose, unless
    /// --reencode allows it (review R5).
    /// </summary>
    private static void RefuseLossy(CliSession session, System.CommandLine.ParseResult result, ImageOptions options, Option<bool> reencode, InputSource input, OutputTemplate? output)
    {
        if (result.GetValue(reencode))
        {
            return;
        }

        SaveSpec save = options.Save(result);
        (_, _, FormatInfo format) = Runner.Resolve(session, input, save, output, input.Probe(session).Format);
        bool lossless = ValueParsers.IsOn(save.Common, "lossless");
        if (format == JpegFormat.Info || (!lossless && WriterInfo.Normalize(format.Name) is "webp" or "avif" or "jpegxl"))
        {
            throw new UsageException($"{input.File.Display}: writing {format.Name} again loses quality; add --reencode to allow it, or write a lossless format.");
        }

        if (BlockFormat(session, save, format, input) is { } block)
        {
            throw new UsageException($"{input.File.Display}: compressing {block} blocks again loses quality; add --reencode to allow it, or write a lossless format.");
        }
    }
}

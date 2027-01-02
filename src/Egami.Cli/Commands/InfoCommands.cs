using System.CommandLine;
using System.Globalization;
using System.Text.Json;

using Egami.Cli.Host;
using Egami.Cli.Pipeline;
using Egami.Cli.Steps;
using Egami.Formats;
using Egami.Formats.Bmp;
using Egami.Formats.Gif;
using Egami.Formats.Ico;
using Egami.Formats.Png;
using Egami.Formats.Psd;
using Egami.Formats.Tga;
using Egami.Formats.Tiff;
using Egami.Metadata;
using Egami.VectorFormats;

namespace Egami.Cli.Commands;

/// <summary><c>egami info</c> and <c>egami formats</c>.</summary>
internal static class InfoCommands
{
    /// <summary>The version of the <c>info --json</c> schema.</summary>
    public const int InfoSchema = 1;

    public static Command Info(CliSession session)
    {
        ImageOptions options = new();
        Option<bool> all = new("--all", "-a") { Description = "Also read the metadata: color profile, EXIF, XMP, IPTC, text, resolution." };
        Option<bool> json = new("--json") { Description = $"Write JSON (schema {InfoSchema}, see the command reference) instead of text." };
        Option<bool> checkCog = new("--check-cog")
        {
            Description = "Check that each file is a Cloud Optimized GeoTIFF, as GDAL's validator does, and list every error and warning; exits with 1 when one is not.",
        };
        Command command = new(
            "info",
            "Show what images are: format, size, frames, pixel layout, orientation, where a map image lies, whether a TIFF is cloud optimized and its overviews; with --all, their metadata. Pixels are not decoded.");
        options.AddTo(command, write: false, read: false);
        command.Options.Add(all);
        command.Options.Add(json);
        command.Options.Add(checkCog);
        command.SetAction(result =>
        {
            BatchOptions batch = options.Batch(session, result);
            List<InputFile> inputs = options.ExpandInputs(session, result);
            bool everything = result.GetValue(all), asJson = result.GetValue(json), check = result.GetValue(checkCog);
            int?[] paletteColors = new int?[inputs.Count];
            LottieAnimation?[] animations = new LottieAnimation?[inputs.Count];
            List<(InputFile File, RasterInfo? Info, RasterMetadata? Metadata, CloudOptimizedCheck? Cog)> found = [.. inputs.Select(i => (i, (RasterInfo?)null, (RasterMetadata?)null, (CloudOptimizedCheck?)null))];
            int code = Batch.Run(session, inputs, batch with { FailFast = batch.FailFast }, InputSource.Each(input =>
            {
                RasterInfo info = input.Probe(session);
                RasterMetadata? metadata = everything ? MetadataReport.Load(session, input) : null;
                CloudOptimizedCheck? cog = null;
                if (info.Format == TiffFormat.Info)
                {
                    // Reads the IFDs and 8 bytes around each tile; a TIFF the check cannot read is reported as not cloud optimized.
                    using Stream stream = input.Open(session);
                    try
                    {
                        cog = TiffImage.CheckCloudOptimized(stream);
                    }
                    catch (CorruptDataException e) when (!check)
                    {
                        session.Info($"{input.File.Display}: the cloud-optimized check could not read the file: {e.Message}");
                    }
                }

                // An indexed file's palette size comes from its header, as its index depth does; no pixel is decoded.
                int? colors = info.BitsPerIndex is null ? null : PaletteColors(metadata ?? TryReadMetadata(session, input));
                LottieAnimation? animation = info.Format == VectorFormat.Lottie ? LoadLottie(session, input) : null;
                lock (found)
                {
                    found[input.File.Index] = (input.File, info, metadata, cog);
                    paletteColors[input.File.Index] = colors;
                    animations[input.File.Index] = animation;
                }

                return [];
            }));

            if (check && code == ExitCodes.Success && found.Any(f => f.Info is not null && f.Cog?.IsCloudOptimized != true))
            {
                // A check that finds a file is not a COG fails, as compare does when it finds a difference.
                code = ExitCodes.Failed;
            }

            if (asJson)
            {
                JsonOut.Write(session.Console.Text, writer =>
                {
                    writer.WriteStartObject();
                    writer.WriteNumber("schema", InfoSchema);
                    writer.WriteStartArray("files");
                    foreach ((InputFile file, RasterInfo? info, RasterMetadata? metadata, CloudOptimizedCheck? cog) in found)
                    {
                        if (info is not null)
                        {
                            WriteJson(writer, file, info, metadata, cog, check, paletteColors[file.Index], animations[file.Index]);
                        }
                    }

                    writer.WriteEndArray();
                    writer.WriteEndObject();
                });
            }
            else
            {
                foreach ((InputFile file, RasterInfo? info, RasterMetadata? metadata, CloudOptimizedCheck? cog) in found)
                {
                    if (info is not null)
                    {
                        WriteText(session.Console.Text, file, info, metadata, cog, check, paletteColors[file.Index]);
                        if (animations[file.Index] is { } animation)
                        {
                            WriteText(session.Console.Text, animation);
                        }
                    }
                }
            }

            return code;
        });
        return command;
    }

    public static Command Formats(CliSession session)
    {
        Argument<string?> format = new("format") { Description = "A format name or extension, to list its writer settings.", Arity = ArgumentArity.ZeroOrOne };
        Option<bool> json = new("--json") { Description = "Write JSON instead of text." };
        Command command = new("formats", "List the formats egami reads and writes, or one format's writer settings for --set.");
        command.Arguments.Add(format);
        command.Options.Add(json);
        command.SetAction(result =>
        {
            GlobalOptions.Configure(session, result);
            string? name = result.GetValue(format);
            if (name is null)
            {
                ListFormats(session, result.GetValue(json));
                return ExitCodes.Success;
            }

            FormatInfo info = Runner.FindFormat(session, name) ?? throw new UsageException($"'{name}' is not a format egami knows; 'egami formats' lists them.");
            ShowFormat(session, info, result.GetValue(json));
            return ExitCodes.Success;
        });
        return command;
    }

    /// <summary>Reads a file's metadata for its palette; <see langword="null"/> when the format cannot give it without pixels.</summary>
    private static RasterMetadata? TryReadMetadata(CliSession session, InputSource input)
    {
        try
        {
            return input.ReadMetadata(session);
        }
        catch (Exception e) when (e is UnsupportedFormatException or NotSupportedException or EgamiException)
        {
            return null;
        }
    }

    /// <summary>Returns the number of colors in the palette a file's details hold, or <see langword="null"/>.</summary>
    private static int? PaletteColors(RasterMetadata? metadata)
    {
        int count = metadata?.FormatDetails switch
        {
            PngDetails png => png.Palette.Length,
            GifDetails gif => gif.GlobalPalette.Length,
            BmpDetails bmp => bmp.Palette.Length,
            TgaDetails tga => tga.Palette.Length,
            TiffDetails tiff => tiff.Palette.Length,
            IcoDetails ico => ico.Palette.Length,
            PsdDetails psd => psd.Palette.Length,
            Egami.Formats.Extended.Pcx.PcxDetails pcx => pcx.Palette.Length,
            _ => 0,
        };
        return count > 0 ? count : null;
    }

    private static void WriteText(TextWriter output, InputFile file, RasterInfo info, RasterMetadata? metadata, CloudOptimizedCheck? cog, bool check, int? colors)
    {
        string frames = info.FrameCount is > 1 ? $", {info.FrameCount} frames" : string.Empty;
        string images = info.ImageCount is > 1 ? $", {info.ImageCount} images" : string.Empty;
        string orientation = info.Orientation is ImageOrientation.Normal or ImageOrientation.Unknown ? string.Empty : $", {MetadataReport.Orientation(info.Orientation)}";
        string layers = info.LayerCount is int layerCount ? $", {layerCount} layer{(layerCount == 1 ? string.Empty : "s")}" : string.Empty;
        string meta = info.HasMetadata ? ", metadata" : string.Empty;
        string indices = info.BitsPerIndex is int bits ? $", {bits}-bit palette indices{(colors is int count ? $", {count} colors" : string.Empty)}" : string.Empty;
        output.WriteLine($"{file.Display}: {info.Format.Name} {info.Width}x{info.Height}{frames}{images}{layers}, {MetadataReport.Pixels(info.Layout)}{indices}{orientation}{meta}");
        if (info.GeoReference is { } geo)
        {
            GeoReport.WriteText(output, geo, info.Width, info.Height, everything: false);
        }

        if (cog is not null && (check || cog.IsCloudOptimized || cog.Overviews.Count > 0))
        {
            string overviews = cog.Overviews.Count == 0 ? "no overviews"
                : $"{cog.Overviews.Count} overview{(cog.Overviews.Count == 1 ? string.Empty : "s")}: {string.Join(", ", cog.Overviews.Select(o => $"{o.Width}x{o.Height}"))}";
            output.WriteLine($"  cog            {(cog.IsCloudOptimized ? "yes" : "no")}, {overviews}");
            if (check)
            {
                foreach (string error in cog.Errors)
                {
                    output.WriteLine($"  cog error      {error}");
                }

                foreach (string warning in cog.Warnings)
                {
                    output.WriteLine($"  cog warning    {warning}");
                }
            }
        }
        else if (check && cog is null)
        {
            output.WriteLine($"  cog            no, {info.Format.Name} is not TIFF");
        }

        if (metadata is not null)
        {
            if (info.LoopCount is { } loops && info.FrameCount is > 1)
            {
                output.WriteLine($"  loop count     {(loops == 0 ? "forever" : loops.ToString(CultureInfo.InvariantCulture))}");
            }

            MetadataReport.WriteText(output, metadata, everything: false);
        }
    }

    private static void WriteJson(Utf8JsonWriter json, InputFile file, RasterInfo info, RasterMetadata? metadata, CloudOptimizedCheck? cog, bool check, int? colors, LottieAnimation? animation)
    {
        json.WriteStartObject();
        json.WriteString("path", file.Display);
        json.WriteString("format", info.Format.Name);
        json.Text("mimeType", info.Format.MimeTypes.Count > 0 ? info.Format.MimeTypes[0] : null);
        json.WriteNumber("width", info.Width);
        json.WriteNumber("height", info.Height);
        json.Number("frames", info.FrameCount);
        json.Number("images", info.ImageCount);
        if (info.LayerCount is int layers)
        {
            json.WriteNumber("layers", layers);
        }
        json.Number("loopCount", info.LoopCount);
        json.WriteString("orientation", MetadataReport.Orientation(info.Orientation));
        json.WriteStartObject("pixels");
        json.WriteString("channels", ValueParsers.Kebab(info.Layout.ChannelOrder.ToString()));
        json.WriteNumber("channelCount", info.Layout.ChannelCount);
        json.WriteNumber("bitsPerChannel", info.Layout.BitsPerChannel);
        json.WriteString("channelType", ValueParsers.Kebab(info.Layout.ChannelType.ToString()));
        json.WriteString("alpha", info.Layout.HasAlpha ? ValueParsers.Kebab(info.Layout.Alpha.ToString()) : "none");
        json.WriteEndObject();
        if (info.BitsPerIndex is int bitsPerIndex)
        {
            json.WriteNumber("bitsPerIndex", bitsPerIndex);
            json.Number("paletteColors", colors);
        }

        json.WriteBoolean("hasMetadata", info.HasMetadata);
        json.WriteNumber("estimatedBytes", info.EstimatedBytes);
        json.WriteBoolean("streams", info.Access == RasterAccess.Streamed);
        GeoReport.WriteJson(json, info.GeoReference, info.Width, info.Height, everything: false);
        if (cog is not null || check)
        {
            json.WriteBoolean("cloudOptimized", cog?.IsCloudOptimized == true);
        }

        if (cog is not null)
        {
            json.WriteStartArray("overviews");
            foreach (Size overview in cog.Overviews)
            {
                json.WriteStartObject();
                json.WriteNumber("width", overview.Width);
                json.WriteNumber("height", overview.Height);
                json.WriteEndObject();
            }

            json.WriteEndArray();
        }

        if (check)
        {
            json.WriteStartArray("cogErrors");
            foreach (string error in cog?.Errors ?? [$"{info.Format.Name} is not TIFF."])
            {
                json.WriteStringValue(error);
            }

            json.WriteEndArray();
            json.WriteStartArray("cogWarnings");
            foreach (string warning in cog?.Warnings ?? [])
            {
                json.WriteStringValue(warning);
            }

            json.WriteEndArray();
        }

        if (metadata is not null)
        {
            MetadataReport.WriteJson(json, metadata, everything: false);
        }

        if (animation is not null)
        {
            WriteJson(json, animation);
        }

        json.WriteEndObject();
    }

    // What a Lottie animation holds that an image's information does not say.
    private static LottieAnimation LoadLottie(CliSession session, InputSource input)
    {
        LottieDecodeOptions? chosen = session.Lottie;
        return LottieAnimation.Load(input.Bytes(session), new LottieLoadOptions
        {
            Context = session.Context with { Diagnostics = null },
            AnimationId = chosen?.AnimationId,
            ThemeId = chosen?.ThemeId,
            Slots = chosen?.Slots,
        });
    }

    private static void WriteText(TextWriter output, LottieAnimation animation)
    {
        output.WriteLine($"  lottie         {Number(animation.FrameRate)} fps, {Number(animation.Duration.TotalSeconds)} s");
        if (animation.AnimationId is { } id)
        {
            output.WriteLine($"  animations     {Names(animation.AnimationIds)} (loaded: {CredentialsCommands.Safe(id)})");
        }

        if (animation.ThemeIds.Count > 0)
        {
            output.WriteLine($"  themes         {Names(animation.ThemeIds)} (applied: {(animation.ThemeId is { } theme ? CredentialsCommands.Safe(theme) : "none")})");
        }

        if (animation.SlotIds.Count > 0)
        {
            output.WriteLine($"  slots          {Names(animation.SlotIds)}");
        }

        foreach (LottieMarker marker in animation.Markers)
        {
            output.WriteLine($"  marker         {CredentialsCommands.Safe(marker.Name)} at {Number(marker.Time.TotalSeconds)} s for {Number(marker.Duration.TotalSeconds)} s");
        }

        foreach (EgamiDiagnostic warning in animation.Warnings)
        {
            output.WriteLine($"  warning        {warning.Id}: {CredentialsCommands.Safe(warning.Message)}");
        }

        static string Names(IReadOnlyList<string> names) => string.Join(", ", names.Select(CredentialsCommands.Safe));
        static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
    }

    private static void WriteJson(Utf8JsonWriter json, LottieAnimation animation)
    {
        json.WriteStartObject("lottie");
        json.WriteNumber("frameRate", animation.FrameRate);
        json.WriteNumber("seconds", animation.Duration.TotalSeconds);
        json.Text("name", animation.Name.Length > 0 ? animation.Name : null);
        json.Text("animation", animation.AnimationId);
        json.Text("theme", animation.ThemeId);
        Strings("animations", animation.AnimationIds);
        Strings("themes", animation.ThemeIds);
        Strings("slots", animation.SlotIds);
        json.WriteStartArray("markers");
        foreach (LottieMarker marker in animation.Markers)
        {
            json.WriteStartObject();
            json.WriteString("name", marker.Name);
            json.WriteNumber("start", marker.Time.TotalSeconds);
            json.WriteNumber("seconds", marker.Duration.TotalSeconds);
            json.WriteEndObject();
        }

        json.WriteEndArray();
        json.WriteStartArray("warnings");
        foreach (EgamiDiagnostic warning in animation.Warnings)
        {
            json.WriteStringValue($"{warning.Id}: {warning.Message}");
        }

        json.WriteEndArray();
        json.WriteEndObject();

        void Strings(string name, IReadOnlyList<string> values)
        {
            json.WriteStartArray(name);
            foreach (string value in values)
            {
                json.WriteStringValue(value);
            }

            json.WriteEndArray();
        }
    }

    private static void ListFormats(CliSession session, bool asJson)
    {
        List<FormatInfo> formats = [.. session.Formats.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)];
        if (asJson)
        {
            JsonOut.Write(session.Console.Text, json =>
            {
                json.WriteStartObject();
                json.WriteStartArray("formats");
                foreach (FormatInfo format in formats)
                {
                    json.WriteStartObject();
                    json.WriteString("name", format.Name);
                    json.WriteStartArray("extensions");
                    foreach (string extension in format.Extensions)
                    {
                        json.WriteStringValue(extension);
                    }

                    json.WriteEndArray();
                    json.WriteStartArray("mimeTypes");
                    foreach (string mime in format.MimeTypes)
                    {
                        json.WriteStringValue(mime);
                    }

                    json.WriteEndArray();
                    json.WriteBoolean("read", format.Reader is not null && !NeedsHeic(format));
                    json.WriteBoolean("write", format.Writer is not null);
                    if (NeedsHeic(format))
                    {
                        json.WriteString("needs", "egami-heic");
                    }

                    json.WriteEndObject();
                }

                json.WriteEndArray();
                json.WriteEndObject();
            });
            return;
        }

        TextWriter output = session.Console.Text;
        output.WriteLine($"{"Format",-14} {"Read",-5} {"Write",-6} Extensions");
        foreach (FormatInfo format in formats)
        {
            output.WriteLine($"{format.Name,-14} {Reads(format),-5} {(format.Writer is null ? "-" : "yes"),-6} {string.Join(' ', format.Extensions)}{(NeedsHeic(format) ? "  (needs egami-heic)" : string.Empty)}");
        }

        output.WriteLine();
        output.WriteLine("'egami formats <format>' lists a format's writer settings for --set.");
    }

    private static void ShowFormat(CliSession session, FormatInfo format, bool asJson)
    {
        WriterInfo? writer = format.Writer is null ? null : WriterCatalog.Find(format);
        WriterOptions defaults = writer?.Defaults() ?? WriterOptions.Default;
        List<SettingInfo> settings = writer?.Settings.ToList() ?? [];
        // Cursors take the icon writer's settings, under their own name.
        string prefix = (format.Name == "CUR" ? null : writer?.Prefix) ?? WriterInfo.Normalize(format.Extensions.Count > 0 ? format.Extensions[0] : format.Name);
        if (asJson)
        {
            JsonOut.Write(session.Console.Text, json =>
            {
                json.WriteStartObject();
                json.WriteString("name", format.Name);
                json.WriteBoolean("read", format.Reader is not null && !NeedsHeic(format));
                json.WriteBoolean("write", format.Writer is not null);
                if (NeedsHeic(format))
                {
                    json.WriteString("needs", "egami-heic");
                }

                json.WriteString("prefix", prefix);
                json.WriteStartArray("settings");
                foreach (SettingInfo setting in settings)
                {
                    json.WriteStartObject();
                    json.WriteString("key", $"{prefix}.{setting.Key}");
                    json.WriteString("type", setting.Type);
                    json.Text("default", Display(setting.Read(defaults)));
                    if (setting.Choices is { } choices)
                    {
                        json.WriteStartArray("choices");
                        foreach (string choice in choices)
                        {
                            json.WriteStringValue(choice);
                        }

                        json.WriteEndArray();
                    }

                    json.WriteString("help", setting.Help);
                    json.WriteEndObject();
                }

                json.WriteEndArray();
                json.WriteEndObject();
            });
            return;
        }

        TextWriter output = session.Console.Text;
        output.WriteLine($"{format.Name}: {string.Join(' ', format.Extensions)} ({string.Join(", ", format.MimeTypes)})");
        output.WriteLine($"  reads: {(NeedsHeic(format) ? "no, the egami-heic tool would (HEVC is covered by patents)" : format.Reader is null ? "no" : "yes")}, writes: {(format.Writer is null ? "no" : "yes")}");
        if (format.Writer is null)
        {
            return;
        }

        output.WriteLine();
        output.WriteLine("Writer settings (--set key=value):");
        foreach (SettingInfo setting in settings)
        {
            string type = setting.Choices is { } choices ? string.Join('|', choices) : setting.Type;
            output.WriteLine($"  {prefix}.{setting.Key} <{type}>  default {Display(setting.Read(defaults)) ?? "none"}");
            if (setting.Help.Length > 0)
            {
                output.WriteLine($"      {setting.Help}");
            }
        }
    }

    /// <summary>
    /// Whether the format is HEIC, which core Egami lists with a reader that asks for Egami.Heic; the tool leaves HEVC out for
    /// its patents (CLI design Q2) and names the egami-heic tool that would read it (review R9).
    /// </summary>
    private static bool NeedsHeic(FormatInfo format) => format.Name == "HEIC";

    private static string Reads(FormatInfo format) => NeedsHeic(format) ? "-" : format.Reader is null ? "-" : "yes";

    private static string? Display(object? value)
    {
        return value switch
        {
            null => null,
            bool b => b ? "true" : "false",
            Enum e => ValueParsers.Kebab(e.ToString()),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            IEnumerable<int> list => string.Join(',', list),
            _ => value.ToString(),
        };
    }
}

using System.CommandLine;
using System.Globalization;

using Egami.Cli.Host;
using Egami.Cli.Pipeline;
using Egami.Formats;
using Egami.Metadata;

namespace Egami.Cli.Commands;

/// <summary>
/// The part of <c>egami metadata</c> that goes through <c>Raster.EditMetadata</c>: a file's metadata changed and its pixels
/// copied byte for byte, and the lines that say what each file got.
/// </summary>
internal static class MetadataEdits
{
    /// <summary>The <c>--remove-credentials</c> option of the commands that edit metadata.</summary>
    public static Option<bool> RemoveCredentials() => new("--remove-credentials")
    {
        Description = "Remove Content Credentials (C2PA). An edit otherwise keeps them, though they no longer verify.",
    };

    /// <summary>What a metadata edit does with Content Credentials.</summary>
    public static ContentCredentialsEdit Credentials(bool remove) => remove ? ContentCredentialsEdit.Remove : ContentCredentialsEdit.Keep;

    /// <summary>
    /// Whether <c>Raster.EditMetadata</c> rewrites the format; a test holds this to the readers that can. Of camera RAW files
    /// only DNG is edited, and the others are refused as they are read.
    /// </summary>
    public static bool Editable(FormatInfo format) => format.Name is "JPEG" or "PNG" or "WebP" or "GIF" or "TIFF" or "RAW" or "PSD" or "AVIF" or "HEIC" or "JPEG XL";

    /// <summary>
    /// Where an edit of <paramref name="input"/> writes and in which format: <c>-o</c>, or the input itself with
    /// <c>--in-place</c>, which keeps the format its content has whatever its name says.
    /// </summary>
    public static (string Path, FormatInfo Format) Target(CliSession session, InputSource input, SaveSpec save, OutputTemplate? output)
    {
        FormatInfo format = input.Probe(session).Format;
        if (output is null && save.Format is null && session.InPlace && input.File.Path is { } own)
        {
            return (own, format);
        }

        (_, string path, FormatInfo written) = Runner.Resolve(session, input, save, output, format, needsWriter: false);
        return (path, written);
    }

    /// <summary>
    /// Edits one input into <paramref name="path"/>. A file edited over itself is left untouched when nothing changes; every
    /// output is written beside its target and then put in its place, so a failure leaves what was there.
    /// </summary>
    public static MetadataEditResult Write(CliSession session, InputSource input, string path, Action<RasterMetadata> edit, MetadataEditOptions? options = null)
    {
        // The result carries every warning, and the report prints them, so they are not also written as they happen.
        EgamiContext context = session.Context with { Diagnostics = null };
        if (input.File.Path is { } source && Batch.SamePath(path, source))
        {
            session.Paths?.Check(Path.GetFullPath(path, session.WorkingDirectory));
            MetadataEditResult changed = Raster.EditMetadata(source, edit, options, context);
            if (changed.ChangedBlocks != MetadataBlocks.None || changed.DroppedOtherData || changed.RemovedContentCredentials || changed.Signing is not null)
            {
                session.Written.Enqueue(path);
            }

            return changed;
        }

        MetadataEditResult? result = null;
        Output.Write(session, path, destination =>
        {
            using Stream stream = input.Open(session);
            result = Raster.EditMetadata(stream, destination, edit, options, context);
        });
        return result!;
    }

    /// <summary>What one input got: an edit's result, or <see langword="null"/> for an image written again.</summary>
    public sealed record Done(string Display, string Path, string Format, bool InPlace, MetadataEditResult? Result);

    /// <summary>
    /// Writes a line per file, in the order of the inputs, and its warnings. The lines go to standard error when an image goes to
    /// standard output.
    /// </summary>
    public static void Report(CliSession session, IEnumerable<Done?> files)
    {
        foreach (Done? done in files)
        {
            if (done is null || session.Verbosity == Verbosity.Quiet)
            {
                continue;
            }

            TextWriter text = done.Path == "-" ? session.Console.Error : session.Console.Text;
            string to = done.Path == "-" ? "standard output" : done.Path;
            if (done.Result is not { } result)
            {
                text.WriteLine($"{done.Display}: re-encoded (decoded and written again as {done.Format}); wrote {to}");
                continue;
            }

            string sizes = string.Create(CultureInfo.InvariantCulture, $"{result.BytesBefore} -> {result.BytesAfter} bytes");
            // A signed file is written whatever the edit did; the old credentials it replaced became the new ones' parent.
            bool removedCredentials = result.RemovedContentCredentials && result.Signing is null;
            if (result.ChangedBlocks == MetadataBlocks.None && !result.DroppedOtherData && !removedCredentials && result.Signing is null)
            {
                text.WriteLine(done.InPlace
                    ? $"{done.Display}: nothing to change; the file is left as it is"
                    : $"{done.Display}: nothing to change; wrote a copy to {to}");
            }
            else
            {
                string removed = string.Join(" and ", new[]
                {
                    result.DroppedOtherData ? "other data" : null,
                    removedCredentials ? "Content Credentials" : null,
                }.OfType<string>());
                string what = result.ChangedBlocks == MetadataBlocks.None
                    ? (removed.Length > 0 ? $"removed {removed}" : "changed no metadata")
                    : $"changed {Names(result.ChangedBlocks)}{(removed.Length > 0 ? $" and removed {removed}" : string.Empty)}";
                string signed = result.Signing is { } signing ? $"; signed with Content Credentials (manifest {CredentialsCommands.Safe(signing.ManifestLabel)})" : string.Empty;
                text.WriteLine($"{done.Display}: edited without re-encoding; {what}{signed}; {sizes}; wrote {to}");
            }

            foreach (EgamiDiagnostic warning in result.Warnings)
            {
                session.Warn($"{done.Display}: {warning.Id}: {warning.Message}");
            }
        }
    }

    private static string Names(MetadataBlocks blocks) => string.Join(", ", new[]
    {
        MetadataBlocks.Icc, MetadataBlocks.Exif, MetadataBlocks.Xmp, MetadataBlocks.Iptc, MetadataBlocks.Text, MetadataBlocks.Resolution,
    }.Where(b => (blocks & b) != 0).Select(b => b.ToString().ToLowerInvariant()));

    /// <summary><c>egami metadata set</c>.</summary>
    public static Command Set(CliSession session)
    {
        ImageOptions options = new();
        Option<string?> copyright = new("--copyright") { Description = "The copyright notice; an empty value removes it.", HelpName = "text" };
        Option<string[]> artist = new("--artist") { Description = "Who made the image; give it again for more names. An empty value removes them.", HelpName = "name" };
        Option<string?> description = new("--description") { Description = "The description or caption; an empty value removes it.", HelpName = "text" };
        Option<string?> taken = new("--date-taken") { Description = "When the picture was taken, such as 2026-05-17T14:30:00 or 2026-05-17T14:30:00+02:00; an empty value removes it.", HelpName = "time" };
        Option<string[]> keywords = new("--keywords") { Description = "The keywords, comma-separated, replacing those the file has; an empty value removes them.", HelpName = "words" };
        Option<string?> rating = new("--rating") { Description = "-1 (rejected), 0 (unrated) or 1 to 5 stars; an empty value removes it.", HelpName = "-1-5" };
        Option<string?> orientation = new("--orientation") { Description = "How the stored pixels are turned for display: 1 to 8, or normal, rotate90, rotate180, ... This changes the tag, not the pixels.", HelpName = "value" };
        Option<bool> removeGps = new("--remove-gps") { Description = "Remove the position from EXIF and XMP." };
        Option<bool> removeCredentials = RemoveCredentials();
        Command command = new("set", "Set metadata values in image files without re-encoding them, in EXIF, XMP and IPTC alike.");
        options.AddTo(command, write: false, read: false);
        command.Options.Add(options.Output);
        command.Options.Add(options.InPlace);
        command.Options.Add(copyright);
        command.Options.Add(artist);
        command.Options.Add(description);
        command.Options.Add(taken);
        command.Options.Add(keywords);
        command.Options.Add(rating);
        command.Options.Add(orientation);
        command.Options.Add(removeGps);
        command.Options.Add(removeCredentials);
        MetadataSigningOptions sign = SigningCommands.AddMetadataSigning(command);
        command.SetAction(result =>
        {
            List<Action<RasterMetadata>> edits = [];
            if (result.GetValue(removeGps))
            {
                edits.Add(m => m.RemoveGps());
            }

            if (result.GetValue(copyright) is { } notice)
            {
                edits.Add(m => m.SetCopyright(notice));
            }

            if (result.GetResult(artist) is not null)
            {
                string[] names = result.GetValue(artist) ?? [];
                edits.Add(m => m.SetArtist(names));
            }

            if (result.GetValue(description) is { } caption)
            {
                edits.Add(m => m.SetDescription(caption));
            }

            if (result.GetValue(taken) is { } when)
            {
                (DateTime? date, TimeSpan? offset) = ParseDate(when);
                edits.Add(m => m.SetDateTaken(date, offset));
            }

            if (result.GetResult(keywords) is not null)
            {
                string[] words = [.. (result.GetValue(keywords) ?? []).SelectMany(k => k.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))];
                edits.Add(m => m.SetKeywords(words));
            }

            if (result.GetValue(rating) is { } stars)
            {
                int? value = ParseRating(stars);
                edits.Add(m => m.SetRating(value));
            }

            if (result.GetValue(orientation) is { } turn)
            {
                ImageOrientation value = ParseOrientation(turn);
                edits.Add(m => m.SetOrientation(value));
            }

            bool remove = result.GetValue(removeCredentials);
            if (edits.Count == 0 && !remove)
            {
                throw new UsageException("Nothing to set: give --copyright, --artist, --description, --date-taken, --keywords, --rating, --orientation, --remove-gps or --remove-credentials.");
            }

            (MetadataEditSigning? signing, HttpClient? http) = SigningCommands.ForEdit(session, result, sign, reencode: false);
            if (signing is not null && remove)
            {
                throw new UsageException("--sign and --remove-credentials contradict: the credentials the file has become the parent of the new ones.");
            }

            using HttpClient? client = http;
            MetadataEditOptions editing = new() { ContentCredentials = Credentials(remove), Sign = signing };

            BatchOptions batch = options.Batch(session, result);
            List<InputFile> inputs = options.ExpandInputs(session, result);
            GlobalOptions.Configure(session, result, inputs.Count > 1 && batch.Jobs != 1 ? 1 : 0);
            OutputTemplate? output = options.OutputTemplate(session, result, inputs);
            Done?[] done = new Done?[inputs.Count];
            SaveSpec save = SaveSpec.Default;
            Batch.CheckOutputs(session, inputs, file => [Target(session, new InputSource(file), save, output).Path]);
            try
            {
                return Batch.Run(session, inputs, batch, InputSource.Each(input =>
                {
                    FormatInfo format = input.Probe(session).Format;
                    if (!Editable(format))
                    {
                        throw new UnsupportedFormatException($"Editing {format.Name} metadata without re-encoding is not supported.");
                    }

                    (string path, FormatInfo written) = Target(session, input, save, output);
                    if (written != format)
                    {
                        throw new UsageException($"{input.File.Display}: set does not convert; give an output named for {format.Name}.");
                    }

                    MetadataEditResult edited = Write(session, input, path, m => edits.ForEach(e => e(m)), editing);
                    done[input.File.Index] = new Done(input.File.Display, path, format.Name, input.File.Path is { } own && Batch.SamePath(path, own), edited);
                    return [path];
                }));
            }
            finally
            {
                // Files written before a failure are still reported.
                Report(session, done);
            }
        });
        return command;
    }

    private static (DateTime? Date, TimeSpan? Offset) ParseDate(string text)
    {
        if (text.Length == 0)
        {
            return (null, null);
        }

        string local = text;
        TimeSpan? offset = null;
        if (text.Length > 10 && text[^1] is 'Z' or 'z')
        {
            (local, offset) = (text[..^1], TimeSpan.Zero);
        }
        else if (text.Length > 16 && text[^6] is '+' or '-' && text[^3] == ':'
            && TimeSpan.TryParseExact(text[^5..], @"hh\:mm", CultureInfo.InvariantCulture, out TimeSpan zone) && zone <= TimeSpan.FromHours(14))
        {
            (local, offset) = (text[..^6], text[^6] == '-' ? -zone : zone);
        }

        string[] formats = ["yyyy-MM-dd", "yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss"];
        return DateTime.TryParseExact(local, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime date) && (offset is null || local.Length > 10)
            ? (date, offset)
            : throw new UsageException($"--date-taken: '{text}' is not a time such as 2026-05-17T14:30:00 or 2026-05-17T14:30:00+02:00.");
    }

    private static int? ParseRating(string text) => text.Length == 0 ? null
        : int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int value) && value is >= -1 and <= 5 ? value
        : throw new UsageException($"--rating: '{text}' is not -1 to 5.");

    private static ImageOrientation ParseOrientation(string text)
    {
        if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value))
        {
            return value is >= 1 and <= 8 ? (ImageOrientation)value : throw new UsageException($"--orientation: '{text}' is not 1 to 8.");
        }

        ImageOrientation named = Steps.ValueParsers.Enum<ImageOrientation>(text);
        return named is >= ImageOrientation.Normal and <= (ImageOrientation)8 ? named : throw new UsageException($"--orientation: '{text}' is not an orientation.");
    }
}

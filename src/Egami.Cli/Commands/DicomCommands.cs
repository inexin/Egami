using System.CommandLine;
using System.Globalization;
using System.Security.Cryptography;

using Egami.Cli.Host;
using Egami.Cli.Pipeline;
using Egami.Formats.Extended.Dicom;

namespace Egami.Cli.Commands;

/// <summary>
/// <c>egami dicom anonymize</c>: DICOM files de-identified under the PS3.15 basic profile and its options, with
/// <see cref="DicomAnonymizer"/> (the anonymization design, Q5). The anonymizer is in preview (EGAMIX001), like DICOM.
/// </summary>
#pragma warning disable EGAMIX001 // DICOM is in preview; the command says so in its help.
internal static class DicomCommands
{
    /// <summary>The profile options --retain takes.</summary>
    private static readonly string[] Retained = ["safe-private", "uids", "device-identity", "institution-identity", "patient-characteristics"];

    public static Command Create(CliSession session)
    {
        Command dicom = new("dicom", "Work on DICOM files (in preview: the command and its options may change in any minor release).");
        dicom.Subcommands.Add(Anonymize(session));
        return dicom;
    }

    private static Command Anonymize(CliSession session)
    {
        Argument<string[]> inputs = new("inputs")
        {
            Description = "DICOM files, globs (*, ?, **), folders with --recursive (every .dcm, .dicom or .dic file, and every file that starts as DICOM does), or - for standard input.",
            Arity = ArgumentArity.OneOrMore,
        };
        Option<string?> output = new("--output", "-o")
        {
            Description = "Where to write: a file, a folder, a template with {name}, {ext}, {dir} and {index} (out/{dir}/{name}.dcm keeps a tree's folders), or - for standard output.",
            HelpName = "path",
        };
        Option<string?> key = new("--key")
        {
            Description = "A file whose bytes (at least 16) are the key: the same key maps every UID and shifts every date the same way in every run, so a study anonymized in parts stays linked. Keep it secret.",
            HelpName = "file",
        };
        Option<string?> saveKey = new("--save-key")
        {
            Description = "Without --key, write the random key this run used to this file, to anonymize more of the same study later.",
            HelpName = "file",
        };
        Option<string?> retain = new("--retain")
        {
            Description = $"Profile options that keep more, comma-separated: {string.Join(", ", Retained)}.",
            HelpName = "options",
        };
        Option<string?> dates = new("--dates")
        {
            Description = "remove (the default: dates and times go, as the basic profile says), full (keep them), or modified (shift them all by the same whole days, from the key and the patient).",
            HelpName = "how",
        };
        Option<string[]> region = new("--region")
        {
            Description = "A rectangle of burned-in text to black out, as x,y,width,height, on every frame or on one frame as x,y,width,height@frame (from 0); the pixels are written again losslessly and Burned In Annotation becomes NO. Repeat for more.",
            HelpName = "x,y,w,h[@frame]",
            AllowMultipleArgumentsPerToken = false,
        };
        Option<string[]> set = new("--set")
        {
            Description = "Give an attribute a value after the profile, by its PS3.6 keyword, such as PatientID=TRIAL-007. Repeat for more.",
            HelpName = "Keyword=value",
            AllowMultipleArgumentsPerToken = false,
        };
        Option<string[]> keep = new("--keep")
        {
            Description = "Keep attributes as they are, by PS3.6 keyword, comma-separated or repeated, such as --keep StudyDescription,BodyPartExamined.",
            HelpName = "keywords",
            AllowMultipleArgumentsPerToken = false,
        };
        Option<bool> recursive = new("--recursive", "-r") { Description = "Take every DICOM file in folders given as inputs, at any depth." };
        Option<int> jobs = new("--jobs", "-j") { Description = "How many files to work on at once; 0 (the default) for one per processor.", HelpName = "count" };
        Option<bool> inPlace = new("--in-place") { Description = "Allow outputs to replace their inputs." };
        Option<bool> failFast = new("--fail-fast") { Description = "Stop at the first file that fails." };

        Command command = new(
            "anonymize",
            "De-identify DICOM files under the PS3.15 Basic Application Level Confidentiality Profile and the options asked for: identifying attributes go or get dummy values, UIDs map to new ones from the key, and the file records what was done. Text in descriptions and burned into pixels is not read: give --region for burned-in text.");
        command.Arguments.Add(inputs);
        command.Options.Add(output);
        command.Options.Add(key);
        command.Options.Add(saveKey);
        command.Options.Add(retain);
        command.Options.Add(dates);
        command.Options.Add(region);
        command.Options.Add(set);
        command.Options.Add(keep);
        command.Options.Add(recursive);
        command.Options.Add(jobs);
        command.Options.Add(inPlace);
        command.Options.Add(failFast);
        command.SetAction(result =>
        {
            session.InPlace = result.GetValue(inPlace);
            int jobCount = result.GetValue(jobs);
            if (jobCount < 0)
            {
                throw new UsageException("--jobs cannot be negative.");
            }

            // Options first, so a mistake stops the command before any file is read or written.
            DicomAnonymizerOptions options = Options(session, result, key, saveKey, retain, dates, region, set, keep, out byte[]? newKey);
            DicomAnonymizer anonymizer;
            try
            {
                anonymizer = new DicomAnonymizer(options);
            }
            catch (ArgumentException error)
            {
                throw new UsageException(error.Message.Replace($" (Parameter '{error.ParamName}')", string.Empty, StringComparison.Ordinal));
            }

            session.DicomInputs = true;
            List<InputFile> files = Globber.Expand(session, result.GetValue(inputs) ?? [], result.GetValue(recursive));
            GlobalOptions.Configure(session, result, files.Count > 1 && jobCount != 1 ? 1 : 0);
            Dictionary<InputFile, string> paths = Outputs(session, result.GetValue(output), files);
            Batch.CheckOutputs(session, files, file => [paths[file]]);
            if (newKey is not null)
            {
                string keyPath = session.ResolvePath(result.GetValue(saveKey)!);
                Output.Write(session, keyPath, s => s.Write(newKey));
            }

            return Batch.Run(session, files, new BatchOptions(jobCount, result.GetValue(failFast), session.InPlace), InputSource.Each(input =>
            {
                DicomFile file;
                using (Stream stream = input.Open(session))
                {
                    file = DicomFile.Load(stream, session.Context);
                }

                DicomFile anonymized = anonymizer.Anonymize(file, session.Context);
                string path = paths[input.File];
                // The file's own transfer syntax copies compressed pixel data as it is; retired big-endian goes little-endian.
                DicomWriterOptions save = new()
                {
                    TransferSyntax = anonymized.TransferSyntax.IsBigEndian ? DicomTransferSyntax.ExplicitVRLittleEndian : anonymized.TransferSyntax,
                };
                Output.Write(session, path, s => anonymized.Save(s, save, session.Context));
                foreach (EgamiDiagnostic warning in anonymized.Warnings)
                {
                    session.Warn($"{input.File.Display}: {warning.Message}");
                }

                return [path];
            }));
        });
        return command;
    }

    /// <summary>The anonymizer's options from the command line; <paramref name="newKey"/> is the random key to save for --save-key.</summary>
    private static DicomAnonymizerOptions Options(
        CliSession session,
        ParseResult result,
        Option<string?> key,
        Option<string?> saveKey,
        Option<string?> retain,
        Option<string?> dates,
        Option<string[]> region,
        Option<string[]> set,
        Option<string[]> keep,
        out byte[]? newKey)
    {
        newKey = null;
        ReadOnlyMemory<byte> keyBytes = default;
        if (result.GetValue(key) is { } keyFile)
        {
            if (result.GetValue(saveKey) is not null)
            {
                throw new UsageException("--save-key writes a new key; with --key the key is already in a file.");
            }

            string path = session.ResolvePath(keyFile);
            if (!File.Exists(path))
            {
                throw new UsageException($"--key: '{keyFile}' does not exist; make one with --save-key, or any file of 16 or more random bytes.");
            }

            keyBytes = File.ReadAllBytes(path);
            if (keyBytes.Length < 16)
            {
                throw new UsageException($"--key: '{keyFile}' holds {keyBytes.Length} bytes; a key needs at least 16.");
            }
        }
        else if (result.GetValue(saveKey) is not null)
        {
            newKey = RandomNumberGenerator.GetBytes(32);
            keyBytes = newKey;
        }

        HashSet<string> retained = new(StringComparer.Ordinal);
        foreach (string part in Split(result.GetValue(retain)))
        {
            string name = part.ToLowerInvariant();
            if (!Retained.Contains(name))
            {
                throw new UsageException($"--retain: '{part}' is not one of {string.Join(", ", Retained)}.");
            }

            retained.Add(name);
        }

        DicomDateRetention dateRetention = result.GetValue(dates)?.ToLowerInvariant() switch
        {
            null or "remove" => DicomDateRetention.Remove,
            "full" => DicomDateRetention.Full,
            "modified" => DicomDateRetention.Modified,
            { } other => throw new UsageException($"--dates: '{other}' is not remove, full or modified."),
        };

        Dictionary<string, string> attributes = new(StringComparer.Ordinal);
        foreach (string text in result.GetValue(set) ?? [])
        {
            int equals = text.IndexOf('=', StringComparison.Ordinal);
            if (equals <= 0)
            {
                throw new UsageException($"--set '{text}' is not Keyword=value, such as PatientID=TRIAL-007.");
            }

            attributes[text[..equals].Trim()] = text[(equals + 1)..];
        }

        return new DicomAnonymizerOptions
        {
            Key = keyBytes,
            RetainSafePrivate = retained.Contains("safe-private"),
            RetainUids = retained.Contains("uids"),
            RetainDeviceIdentity = retained.Contains("device-identity"),
            RetainInstitutionIdentity = retained.Contains("institution-identity"),
            RetainPatientCharacteristics = retained.Contains("patient-characteristics"),
            Dates = dateRetention,
            PixelRegions = [.. (result.GetValue(region) ?? []).Select(ParseRegion)],
            Attributes = attributes,
            Keep = [.. (result.GetValue(keep) ?? []).SelectMany(Split)],
        };
    }

    /// <summary>Parses x,y,width,height with an optional @frame.</summary>
    private static DicomPixelRegion ParseRegion(string text)
    {
        string box = text;
        int? frame = null;
        int at = text.IndexOf('@', StringComparison.Ordinal);
        if (at >= 0)
        {
            frame = int.TryParse(text[(at + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int f)
                ? f
                : throw new UsageException($"--region '{text}': the frame after @ is not a number from 0.");
            box = text[..at];
        }

        string[] parts = box.Split(',', StringSplitOptions.TrimEntries);
        int[] numbers = new int[4];
        if (parts.Length != 4 || parts.Select((p, i) => int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i])).Any(ok => !ok))
        {
            throw new UsageException($"--region '{text}' is not x,y,width,height in whole pixels, such as 0,0,512,40, with @frame to pick one frame.");
        }

        return new DicomPixelRegion(numbers[0], numbers[1], numbers[2], numbers[3], frame);
    }

    /// <summary>Where each input goes, checked so no two inputs write one file and no output replaces its input without --in-place.</summary>
    private static Dictionary<InputFile, string> Outputs(CliSession session, string? text, List<InputFile> files)
    {
        OutputTemplate? template = text is null ? null : OutputTemplate.Parse(text);
        if (template is null && !session.InPlace)
        {
            throw new UsageException("No output: give -o with a file, a folder, a template such as out/{dir}/{name}.dcm, or - for standard output.");
        }

        bool folder = template is not null && template.IsFolder(session);
        if (files.Count > 1 && template is not null && !folder && (template.IsStdout || !template.IsPerInput))
        {
            throw new UsageException($"{files.Count} inputs would all write '{template.Text}'; give a folder or a template with {{name}}, {{dir}} or {{index}}.");
        }

        Dictionary<InputFile, string> paths = [];
        Dictionary<string, InputFile> taken = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (InputFile file in files)
        {
            string extension = file.Extension;
            string path = template is null
                ? file.Path ?? throw new UsageException("Standard input has no file to replace; give -o.")
                : template.IsStdout
                    ? "-"
                    : folder
                        ? Path.Combine(template.FolderFor(session, file, "dcm"), extension.Length > 0 ? $"{file.Name}.{extension}" : file.Name)
                        : session.ResolvePath(template.Resolve(file, "dcm"));
            if (path != "-")
            {
                if (!session.InPlace && file.Path is { } source && Batch.SamePath(path, source))
                {
                    throw new UsageException($"{file.Display}: the output would replace the input; give another -o, or --in-place to replace it.");
                }

                string full = Path.GetFullPath(path);
                if (taken.TryGetValue(full, out InputFile? other))
                {
                    throw new UsageException($"{other.Display} and {file.Display} would both write {path}; use a template such as out/{{dir}}/{{name}}.dcm.");
                }

                taken[full] = file;
            }

            paths[file] = path;
        }

        return paths;
    }

    private static IEnumerable<string> Split(string? text)
        => (text ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
}
#pragma warning restore EGAMIX001

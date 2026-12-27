using System.CommandLine;
using System.Globalization;

using Egami.Cli.Host;
using Egami.Cli.Pipeline;
using Egami.ContentCredentials;
using Egami.Formats;
using Egami.Metadata;

namespace Egami.Cli.Commands;

/// <summary><c>egami credentials sign</c> and <c>update</c>, and the signing the metadata commands share with them.</summary>
internal static class SigningCommands
{
    private static readonly Dictionary<string, string> SourceTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["empty"] = C2paDigitalSourceType.Empty,
        ["trainedAlgorithmicData"] = C2paDigitalSourceType.TrainedAlgorithmicData,
        ["digitalCapture"] = C2paDigitalSourceType.DigitalCapture,
        ["computationalCapture"] = C2paDigitalSourceType.ComputationalCapture,
        ["negativeFilm"] = C2paDigitalSourceType.NegativeFilm,
        ["positiveFilm"] = C2paDigitalSourceType.PositiveFilm,
        ["print"] = C2paDigitalSourceType.Print,
        ["humanEdits"] = C2paDigitalSourceType.HumanEdits,
        ["compositeCapture"] = C2paDigitalSourceType.CompositeCapture,
        ["algorithmicallyEnhanced"] = C2paDigitalSourceType.AlgorithmicallyEnhanced,
        ["dataDrivenMedia"] = C2paDigitalSourceType.DataDrivenMedia,
        ["digitalCreation"] = C2paDigitalSourceType.DigitalCreation,
        ["virtualRecording"] = C2paDigitalSourceType.VirtualRecording,
        ["composite"] = C2paDigitalSourceType.Composite,
        ["compositeSynthetic"] = C2paDigitalSourceType.CompositeSynthetic,
        ["compositeWithTrainedAlgorithmicMedia"] = C2paDigitalSourceType.CompositeWithTrainedAlgorithmicMedia,
        ["trainedAlgorithmicMedia"] = C2paDigitalSourceType.TrainedAlgorithmicMedia,
        ["algorithmicMedia"] = C2paDigitalSourceType.AlgorithmicMedia,
        ["screenCapture"] = C2paDigitalSourceType.ScreenCapture,
    };

    /// <summary>What one input got.</summary>
    private sealed record Signed(string Display, string Path, bool InPlace, C2paSigningResult Result);

    /// <summary><c>egami credentials sign</c>.</summary>
    public static Command Sign(CliSession session)
    {
        ImageOptions image = new();
        SigningOptions signing = new();
        Option<string[]> actions = new("--action")
        {
            Description = "An action the manifest records, such as c2pa.edited, c2pa.cropped or c2pa.color_adjustments; give it again for more. 'c2pa.opened' is written for you.",
            HelpName = "name",
            AllowMultipleArgumentsPerToken = false,
        };
        Option<string?> title = new("--title") { Description = "The title of the signed asset, which the manifest records.", HelpName = "text" };
        Option<string?> parentTitle = new("--parent-title") { Description = "The title the file's earlier self gets as the parent ingredient; its file name by default.", HelpName = "text" };
        Option<string?> sourceType = new("--digital-source-type")
        {
            Description = "How the content came to be, declaring a new creation: digitalCapture, trainedAlgorithmicMedia (made by AI), compositeSynthetic, screenCapture, "
                + "digitalCreation and the others C2PA lists, or the address of one. Only for a file without Content Credentials.",
            HelpName = "type",
        };
        Option<bool> thumbnails = new("--thumbnails") { Description = "Add thumbnails of the signed file and of its parent to the manifest (each decodes the file once)." };
        Option<int?> updateRoom = new("--update-room")
        {
            Description = "Leave this many bytes in the store, so that credentials update can later add an update manifest without moving a byte the signature covers. "
                + $"About {SigningOptions.UpdateRoomBytes} fit one action signed with an ES256 key and a short chain; a longer chain needs its size more, and credentials update says how much it needs when the room is too small.",
            HelpName = "bytes",
        };
        Option<bool> requireValidParent = new("--require-valid-parent") { Description = "Refuse a file whose Content Credentials do not verify, instead of signing it and recording what failed in the parent ingredient." };
        Option<bool> sidecar = new("--sidecar") { Description = "Leave the image as it is and write the manifest to a .c2pa file (named by -o, or the file's name with .c2pa added). Any format can be signed this way." };
        Command command = new(
            "sign",
            "Sign image files with Content Credentials (C2PA): a manifest that says how they were made and changed, signed with your key. The pixels are not changed, "
            + "and the credentials of a file that has them become its parent. Signing does not make them trusted: a viewer trusts a signer whose certificate chains to its trust list.");
        image.AddTo(command, write: false, read: false);
        command.Options.Add(image.Output);
        command.Options.Add(image.InPlace);
        signing.AddKey(command);
        signing.AddHow(command);
        command.Options.Add(actions);
        command.Options.Add(title);
        command.Options.Add(parentTitle);
        command.Options.Add(sourceType);
        command.Options.Add(thumbnails);
        command.Options.Add(updateRoom);
        command.Options.Add(requireValidParent);
        command.Options.Add(sidecar);
        command.SetAction(result =>
        {
            bool toSidecar = result.GetValue(sidecar);
            BatchOptions batch = image.Batch(session, result);
            if (toSidecar && batch.InPlace)
            {
                throw new UsageException("--sidecar leaves the image as it is: --in-place has nothing to replace.");
            }

            ServerSigning server = signing.Identity(session, result);
            C2paManifestBuilder? manifest = Manifest(signing, result, actions, title, parentTitle, sourceType);
            List<InputFile> inputs = image.ExpandInputs(session, result);
            GlobalOptions.Configure(session, result, inputs.Count > 1 && batch.Jobs != 1 ? 1 : 0);
            OutputTemplate? output = image.OutputTemplate(session, result, inputs, required: !toSidecar);
            using HttpClient? http = server.TimeStampUrl is not null || result.GetValue(signing.Ocsp) ? SigningOptions.NewClient() : null;
            C2paSigningOptions options = signing.Options(
                result, server, http, result.GetValue(thumbnails), SigningOptions.Room(result.GetValue(updateRoom)), toSidecar, result.GetValue(requireValidParent));
            Signed?[] done = new Signed?[inputs.Count];
            EgamiContext context = session.Context with { Diagnostics = null };
            Batch.CheckOutputs(session, inputs, file => [toSidecar ? SidecarPath(session, new InputSource(file), output) : Target(session, new InputSource(file), output)]);
            try
            {
                return Batch.Run(session, inputs, batch, InputSource.Each(input =>
                {
                    string path = toSidecar ? SidecarPath(session, input, output) : Target(session, input, output);
                    C2paManifestBuilder? own = WithParentTitle(manifest, input);
                    bool inPlace = !toSidecar && input.File.Path is { } source && Batch.SamePath(path, source);
                    C2paSigningResult signed;
                    if (inPlace)
                    {
                        // Signed beside the file and put in its place once complete.
                        session.Paths?.Check(Path.GetFullPath(path, session.WorkingDirectory));
                        signed = Raster.SignContentCredentials(path, server.Signer, own, options, context);
                        session.Written.Enqueue(path);
                    }
                    else
                    {
                        C2paSigningResult? written = null;
                        Output.Write(session, path, destination =>
                        {
                            using Stream stream = input.Open(session);
                            written = Raster.SignContentCredentials(stream, destination, server.Signer, own, options, context);
                        });
                        signed = written!;
                    }

                    done[input.File.Index] = new Signed(input.File.Display, path, inPlace, signed);
                    return [path];
                }));
            }
            finally
            {
                Report(session, done, "signed");
            }
        });
        return command;
    }

    /// <summary><c>egami credentials update</c>.</summary>
    public static Command Update(CliSession session)
    {
        ImageOptions image = new();
        SigningOptions signing = new();
        Option<string[]> actions = new("--action")
        {
            Description = $"What the update records; give it again for more: {C2paActionName.EditedMetadata}, {C2paActionName.Published} or {C2paActionName.Redacted}.",
            HelpName = "name",
            Required = true,
            AllowMultipleArgumentsPerToken = false,
        };
        Command command = new(
            "update",
            "Add an update manifest to files that have Content Credentials, for a change that leaves the content as it is, such as new metadata or publishing. "
            + "It needs room in the credentials: sign the file with credentials sign --update-room first.");
        image.AddTo(command, write: false, read: false);
        command.Options.Add(image.Output);
        command.Options.Add(image.InPlace);
        signing.AddKey(command);
        signing.AddHow(command);
        command.Options.Add(actions);
        command.SetAction(result =>
        {
            BatchOptions batch = image.Batch(session, result);
            ServerSigning server = signing.Identity(session, result);
            C2paManifestBuilder manifest = new() { Generator = signing.Generator(result) };
            foreach (string action in result.GetValue(actions) ?? [])
            {
                manifest.Actions.Add(new C2paActionEntry(action));
            }

            List<InputFile> inputs = image.ExpandInputs(session, result);
            GlobalOptions.Configure(session, result, inputs.Count > 1 && batch.Jobs != 1 ? 1 : 0);
            OutputTemplate? output = image.OutputTemplate(session, result, inputs);
            using HttpClient? http = server.TimeStampUrl is not null || result.GetValue(signing.Ocsp) ? SigningOptions.NewClient() : null;
            C2paSigningOptions options = signing.Options(result, server, http);
            Signed?[] done = new Signed?[inputs.Count];
            EgamiContext context = session.Context with { Diagnostics = null };
            Batch.CheckOutputs(session, inputs, file => [Target(session, new InputSource(file), output)]);
            try
            {
                return Batch.Run(session, inputs, batch, InputSource.Each(input =>
                {
                    string path = Target(session, input, output);
                    bool inPlace = input.File.Path is { } source && Batch.SamePath(path, source);
                    try
                    {
                        C2paSigningResult updated;
                        if (inPlace)
                        {
                            session.Paths?.Check(Path.GetFullPath(path, session.WorkingDirectory));
                            updated = Raster.UpdateContentCredentials(path, server.Signer, manifest, options, context);
                            session.Written.Enqueue(path);
                        }
                        else
                        {
                            C2paSigningResult? written = null;
                            Output.Write(session, path, destination =>
                            {
                                using Stream stream = input.Open(session);
                                written = Raster.UpdateContentCredentials(stream, destination, server.Signer, manifest, options, context);
                            });
                            updated = written!;
                        }

                        done[input.File.Index] = new Signed(input.File.Display, path, inPlace, updated);
                    }
                    catch (InvalidOperationException error) when (error.Message.Contains("UpdateRoom", StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException(NoRoom(error.Message));
                    }

                    return [path];
                }));
            }
            finally
            {
                Report(session, done, "updated");
            }
        });
        return command;
    }

    /// <summary>Adds <c>--sign</c> and the options that go with it to a command that edits metadata.</summary>
    public static MetadataSigningOptions AddMetadataSigning(Command command)
    {
        MetadataSigningOptions options = new();
        command.Options.Add(options.Sign);
        options.Signing.AddKey(command);
        options.Signing.AddHow(command);
        command.Options.Add(options.UpdateRoom);
        return options;
    }

    /// <summary>The signing a metadata edit's <c>--sign</c> asks for, or <see langword="null"/> without it.</summary>
    public static (MetadataEditSigning? Signing, HttpClient? Http) ForEdit(CliSession session, ParseResult result, MetadataSigningOptions options, bool reencode)
    {
        bool given = result.GetValue(options.Sign);
        if (!given)
        {
            string? stray = new (Option Option, string Name)[]
            {
                (options.Signing.Cert, "--cert"), (options.Signing.Key, "--key"), (options.Signing.PasswordEnv, "--password-env"), (options.Signing.Tsa, "--tsa"),
                (options.Signing.RequireTsa, "--require-tsa"), (options.Signing.Ocsp, "--ocsp"), (options.Signing.ClaimGenerator, "--claim-generator"), (options.UpdateRoom, "--update-room"),
            }.FirstOrDefault(o => result.GetResult(o.Option) is { Implicit: false }).Name;
            return stray is null ? (null, null) : throw new UsageException($"{stray} only goes with --sign.");
        }

        if (reencode)
        {
            throw new UsageException("--sign signs the file as the edit leaves it: it does not go with --reencode, which writes the image again. Run credentials sign on the result.");
        }

        ServerSigning server = options.Signing.Identity(session, result);
        HttpClient? http = server.TimeStampUrl is not null || result.GetValue(options.Signing.Ocsp) ? SigningOptions.NewClient() : null;
        C2paSigningOptions signing = options.Signing.Options(result, server, http, updateRoom: SigningOptions.Room(result.GetValue(options.UpdateRoom)));
        MetadataEditSigning edit = new(server.Signer)
        {
            Manifest = options.Signing.Generator(result) is { } generator ? new C2paManifestBuilder { Generator = generator } : null,
            Options = signing,
        };
        return (edit, http);
    }

    private static string NoRoom(string library)
    {
        System.Text.RegularExpressions.Match numbers = System.Text.RegularExpressions.Regex.Match(library, @"in the (\d+) bytes of the credentials it adds to \((\d+) are needed\)");
        return "the file has no room for an update manifest, which would move the bytes its signature covers"
            + (numbers.Success ? $" (the credentials take {numbers.Groups[1].Value} bytes and the update needs {numbers.Groups[2].Value})" : string.Empty)
            + ". Sign the file again with 'credentials sign --update-room <bytes>' to leave room, or sign a new manifest with 'credentials sign'.";
    }

    private static C2paManifestBuilder? Manifest(
        SigningOptions signing, ParseResult result, Option<string[]> actions, Option<string?> title, Option<string?> parentTitle, Option<string?> sourceType)
    {
        C2paManifestBuilder builder = new()
        {
            Title = result.GetValue(title),
            ParentTitle = result.GetValue(parentTitle),
            Generator = signing.Generator(result),
            DigitalSourceType = result.GetValue(sourceType) is { } type ? SourceType(type) : null,
        };
        foreach (string action in result.GetValue(actions) ?? [])
        {
            builder.Actions.Add(new C2paActionEntry(action));
        }

        return builder.Title is null && builder.ParentTitle is null && builder.Generator is null && builder.DigitalSourceType is null && builder.Actions.Count == 0
            ? new C2paManifestBuilder()
            : builder;
    }

    // A parent that came from a file is named for the file, as signing the path would; a stream has no name to take.
    private static C2paManifestBuilder? WithParentTitle(C2paManifestBuilder? manifest, InputSource input)
    {
        if (manifest is null || manifest.ParentTitle is not null || input.File.Path is not { } path)
        {
            return manifest;
        }

        C2paManifestBuilder copy = new()
        {
            Title = manifest.Title,
            ParentTitle = Path.GetFileName(path),
            Generator = manifest.Generator,
            DigitalSourceType = manifest.DigitalSourceType,
            AllActionsIncluded = manifest.AllActionsIncluded,
        };
        foreach (C2paActionEntry action in manifest.Actions)
        {
            copy.Actions.Add(action);
        }

        return copy;
    }

    private static string SourceType(string text)
    {
        if (text.Contains("://", StringComparison.Ordinal))
        {
            return text;
        }

        return SourceTypes.TryGetValue(text, out string? known)
            ? known
            : throw new UsageException($"--digital-source-type '{text}' is not one C2PA lists: {string.Join(", ", SourceTypes.Keys)}; or give its address.");
    }

    /// <summary>Where a signed copy of the input goes: <c>-o</c>, or the input itself with <c>--in-place</c>. Signing keeps the format.</summary>
    private static string Target(CliSession session, InputSource input, OutputTemplate? output)
    {
        (string path, FormatInfo written) = MetadataEdits.Target(session, input, SaveSpec.Default, output);
        FormatInfo format = input.Probe(session).Format;
        return written == format
            ? path
            : throw new UsageException($"{input.File.Display}: signing does not convert; give an output named for {format.Name}.");
    }

    /// <summary>Where the sidecar of an input goes: <c>-o</c>, or the input's path with <c>.c2pa</c> added.</summary>
    private static string SidecarPath(CliSession session, InputSource input, OutputTemplate? output)
    {
        if (output is null)
        {
            return input.File.Path is { } own
                ? session.ResolvePath(own) + ".c2pa"
                : throw new UsageException($"{input.File.Display}: a sidecar needs a name: give -o.");
        }

        if (output.IsStdout)
        {
            return "-";
        }

        string file = input.File.Path is { } path ? Path.GetFileName(path) : input.File.Name;
        string sidecar = output.IsFolder(session) ? Path.Combine(output.FolderFor(session, input.File, "c2pa"), file + ".c2pa") : session.ResolvePath(output.Resolve(input.File, "c2pa"));
        return input.File.Path is { } image && Batch.SamePath(sidecar, image)
            ? throw new UsageException($"{input.File.Display}: the sidecar would replace the image; give another path.")
            : sidecar;
    }

    private static void Report(CliSession session, IEnumerable<Signed?> files, string verb)
    {
        foreach (Signed? done in files)
        {
            if (done is null)
            {
                continue;
            }

            if (session.Verbosity != Verbosity.Quiet)
            {
                string to = done.Path == "-" ? "standard output" : done.Path;
                string what = done.Result.SidecarPath is not null || done.Path.EndsWith(".c2pa", StringComparison.OrdinalIgnoreCase) ? "sidecar" : "file";
                TextWriter text = done.Path == "-" ? session.Console.Error : session.Console.Text;
                string label = string.Create(CultureInfo.InvariantCulture, $"{done.Display}: {verb}; manifest {CredentialsCommands.Safe(done.Result.ManifestLabel)}, {done.Result.StoreLength} bytes of credentials");
                text.WriteLine(done.InPlace ? label + "; replaced the file" : $"{label}; wrote the {what} {to}");
            }

            foreach (EgamiDiagnostic warning in done.Result.Warnings)
            {
                session.Warn($"{done.Display}: {warning.Id}: {warning.Message}");
            }
        }
    }
}

/// <summary>The options <c>--sign</c> adds to a metadata command.</summary>
internal sealed class MetadataSigningOptions
{
    public Option<bool> Sign { get; } = new("--sign")
    {
        Description = "Sign the result with Content Credentials (C2PA), recording the edit: the file's credentials become the parent, and the new ones verify. "
            + "Needs --cert (and --key); without --sign an edit leaves old credentials in place, no longer valid.",
    };

    public Option<int?> UpdateRoom { get; } = new("--update-room")
    {
        Description = "With --sign: leave this many bytes in the store, so that credentials update can later add an update manifest to it.",
        HelpName = "bytes",
    };

    public SigningOptions Signing { get; } = new();
}

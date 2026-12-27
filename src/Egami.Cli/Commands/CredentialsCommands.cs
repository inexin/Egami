using System.CommandLine;
using System.Globalization;
using System.Text;
using System.Text.Json;

using Egami.Cli.Host;
using Egami.Cli.Pipeline;
using Egami.ContentCredentials;

namespace Egami.Cli.Commands;

/// <summary><c>egami credentials show|verify|sign|update</c>: a file's Content Credentials (C2PA), as claimed, as checked, and made.</summary>
internal static class CredentialsCommands
{
    /// <summary>The credentials are sound and the content matches, but the signer is not trusted.</summary>
    internal const int Untrusted = 4;

    /// <summary>The file has no Content Credentials.</summary>
    internal const int NoCredentials = 5;

    /// <summary>The extended key usages older signing certificates have instead of claim signing (C2PA, 13.4.1).</summary>
    private static readonly string[] OtherPurposes = ["1.3.6.1.5.5.7.3.4", "1.3.6.1.5.5.7.3.36"];

    public static Command Create(CliSession session)
    {
        Command credentials = new("credentials", "Show, verify or sign Content Credentials (C2PA): who says a file was made and changed how.");
        credentials.Subcommands.Add(Show(session));
        credentials.Subcommands.Add(Verify(session));
        credentials.Subcommands.Add(SigningCommands.Sign(session));
        credentials.Subcommands.Add(SigningCommands.Update(session));
        return credentials;
    }

    private static Command Show(CliSession session)
    {
        Argument<string> input = new("input") { Description = "The image or .c2pa file, or - for standard input." };
        Option<bool> json = new("--json") { Description = "Write JSON." };
        Command command = new(
            "show",
            "Show what a file's Content Credentials claim. Nothing is checked, and anyone can write a claim: run credentials verify before relying on one.");
        command.Arguments.Add(input);
        command.Options.Add(json);
        command.SetAction(result =>
        {
            InputFile file = Globber.Expand(session, [result.GetValue(input)!], recursive: false)[0];
            C2paManifestStore? store;
            if (file.Path is { } path)
            {
                store = Raster.ReadContentCredentials(path, session.Context);
            }
            else
            {
                using Stream stream = new InputSource(file).Open(session);
                store = Raster.ReadContentCredentials(stream, session.Context);
            }

            if (result.GetValue(json))
            {
                JsonOut.Write(session.Console.Text, writer => WriteJson(writer, file.Display, store));
            }
            else
            {
                WriteText(session.Console.Text, file.Display, store);
            }

            return ExitCodes.Success;
        });
        return command;
    }

    private static Command Verify(CliSession session)
    {
        Argument<string> input = new("input") { Description = "The image or .c2pa file, or - for standard input." };
        Option<string[]> trust = new("--trust") { Description = "Trust anchors for claim signing certificates, such as the C2PA trust list: a PEM file, or the list in JSON. May be repeated. Without any, no signer is trusted.", HelpName = "file" };
        Option<string[]> otherTrust = new("--trust-other") { Description = "Trust anchors, in the same forms, for signers whose certificate is for e-mail protection or document signing instead, as older ones are. May be repeated.", HelpName = "file" };
        Option<string[]> timeStampTrust = new("--tsa-trust") { Description = "Time stamping authority trust anchors, in the same forms. May be repeated.", HelpName = "file" };
        Option<bool> online = new("--online") { Description = "Ask the certificate authority whether a trusted certificate was revoked (OCSP), which tells it what is being checked." };
        Option<bool> json = new("--json") { Description = "Write the result as crJSON." };
        Command command = new(
            "verify",
            "Check a file's Content Credentials: signatures, trust, and that the file is the one they describe. Exit code 0: trusted and the content matches; "
            + "4: the content matches but the signer is not trusted; 5: the file has none; 1: they are not valid.");
        command.Arguments.Add(input);
        command.Options.Add(trust);
        command.Options.Add(otherTrust);
        command.Options.Add(timeStampTrust);
        command.Options.Add(online);
        command.Options.Add(json);
        command.SetAction(result =>
        {
            InputFile file = Globber.Expand(session, [result.GetValue(input)!], recursive: false)[0];
            ContentCredentialsOptions options = new();
            AddAnchors(session, options.TrustAnchors, result.GetValue(trust), "--trust");
            List<C2paTrustAnchor> others = [];
            AddAnchors(session, others, result.GetValue(otherTrust), "--trust-other");
            foreach (string purpose in OtherPurposes)
            {
                options.PurposeTrustAnchors[purpose] = [.. others];
            }

            AddAnchors(session, options.TimeStampTrustAnchors, result.GetValue(timeStampTrust), "--tsa-trust");

            // A redirect would take the query to a host the certificate does not name.
            using HttpClient? http = result.GetValue(online)
                ? new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(15) }
                : null;
            options.Http = http;

            C2paVerification? verification;
            if (file.Path is { } path)
            {
                verification = Raster.VerifyContentCredentials(path, options, session.Context);
            }
            else
            {
                using Stream stream = new InputSource(file).Open(session);
                verification = Raster.VerifyContentCredentials(stream, options, session.Context);
            }

            if (verification is null)
            {
                session.Warn($"{file.Display}: no Content Credentials.");
                return NoCredentials;
            }

            if (result.GetValue(json))
            {
                session.Console.Text.Write(verification.ToJson().ReplaceLineEndings("\n"));
                session.Console.Text.Write('\n');
            }
            else
            {
                WriteText(session.Console.Text, file.Display, verification, options);
            }

            return !verification.IsContentValid ? ExitCodes.Failed : verification.State switch
            {
                C2paValidationState.Trusted => ExitCodes.Success,
                C2paValidationState.Valid => Untrusted,
                _ => ExitCodes.Failed,
            };
        });
        return command;
    }

    /// <summary>Reads trust anchors from PEM files or C2PA trust lists in JSON.</summary>
    private static void AddAnchors(CliSession session, IList<C2paTrustAnchor> anchors, string[]? files, string option)
    {
        foreach (string name in files ?? [])
        {
            string text = File.ReadAllText(session.ResolvePath(name));
            IReadOnlyList<C2paTrustAnchor> read;
            try
            {
                read = text.AsSpan().TrimStart().TrimStart('\uFEFF').StartsWith('{') ? C2paTrustAnchor.ReadJson(text) : C2paTrustAnchor.ReadPem(text);
            }
            catch (Exception error) when (error is ArgumentException or FormatException)
            {
                throw new UsageException($"{option} {name}: {error.Message}");
            }

            if (read.Count == 0)
            {
                throw new UsageException($"{option} {name}: the file holds no trusted certificate.");
            }

            foreach (C2paTrustAnchor anchor in read)
            {
                anchors.Add(anchor);
            }
        }
    }

    private static void WriteText(TextWriter text, string name, C2paManifestStore? store)
    {
        if (store is null)
        {
            text.WriteLine($"{name}: no Content Credentials");
            return;
        }

        text.WriteLine($"{name}:");
        text.WriteLine("  Not verified: this is what the file claims, which anyone can write. Do not attribute it to a signer before egami credentials verify passes.");
        text.WriteLine(store.Location == C2paStoreLocation.Remote
            ? $"  Store: not in the file, but at {Safe(store.RemoteUri)} (not fetched)"
            : $"  Store: {(store.Location == C2paStoreLocation.Sidecar ? "a sidecar file" : "in the file")}, {Count(store.Manifests.Count, "manifest")}");
        if (store.ActiveManifest is { } manifest)
        {
            WriteClaims(text, manifest);
        }

        WriteStatus(text, "Problems", store.Status.Concat(store.ActiveManifest?.Status ?? []).Where(s => s.Kind == C2paStatusKind.Failure));
    }

    private static void WriteText(TextWriter text, string name, C2paVerification result, ContentCredentialsOptions options)
    {
        bool failedContent = result.Status.Any(s => s.Kind == C2paStatusKind.Failure && IsContent(s.Code));
        string state = result.State switch
        {
            C2paValidationState.Trusted => "trusted",
            C2paValidationState.Valid => "valid, signer not trusted",
            C2paValidationState.WellFormed => "well-formed, not valid",
            _ => "invalid",
        };
        string content = result.IsContentValid ? "content matches" : failedContent ? "content does not match" : "content not checked";
        text.WriteLine($"{name}: {state}; {content}");

        // What a display of credentials that do not pass has to say with them (C2PA, 14.3).
        if (result.State < C2paValidationState.Valid || !result.IsContentValid)
        {
            text.WriteLine("  Warning: these credentials are not valid for this file. Do not attribute what they say to the signer or to anyone else.");
        }
        else if (result.State == C2paValidationState.Valid)
        {
            text.WriteLine(options.TrustAnchors.Count == 0 && options.PurposeTrustAnchors.Values.All(a => a.Count == 0)
                ? "  Warning: no trust list was given (--trust), and anyone can make a certificate with any name in it."
                : "  Warning: the signer is not in the trust list, and anyone can make a certificate with any name in it.");
        }

        C2paManifest? manifest = result.Store.ActiveManifest;
        if (result.Signatures.FirstOrDefault(s => ReferenceEquals(s.Manifest, manifest)) is { } signature)
        {
            if (signature.SignerSubject is { } subject)
            {
                text.WriteLine($"  Signer: {Safe(subject)}");
                text.WriteLine($"  Issuer: {Safe(signature.SignerIssuer)}");
            }

            text.WriteLine(signature.TimeStamp is { } time
                ? $"  Signed: {Time(time)} (time stamp{(signature.TimeStampAuthority is { } authority ? " by " + Safe(authority) : string.Empty)})"
                : "  Signed: no trusted time stamp");
        }

        if (manifest is not null)
        {
            WriteClaims(text, manifest);
        }

        WriteStatus(text, "Failures", result.Status.Where(s => s.Kind == C2paStatusKind.Failure));
        WriteStatus(text, "Ingredient changes", result.IngredientDeltas.SelectMany(d => d.Status).Where(s => s.Kind == C2paStatusKind.Failure));
    }

    private static bool IsContent(string code) =>
        code.StartsWith("assertion.dataHash.", StringComparison.Ordinal) || code.StartsWith("assertion.boxesHash.", StringComparison.Ordinal)
        || code.StartsWith("assertion.bmffHash.", StringComparison.Ordinal) || code.StartsWith("assertion.collectionHash.", StringComparison.Ordinal)
        || code.StartsWith("assertion.multiAssetHash.", StringComparison.Ordinal);

    private static void WriteClaims(TextWriter text, C2paManifest manifest)
    {
        if (manifest.Claim is { } claim)
        {
            if (claim.Title is { } title)
            {
                text.WriteLine($"  Title: {Safe(title)}");
            }

            if (Generator(claim) is { Length: > 0 } generator)
            {
                text.WriteLine($"  Made with: {generator}");
            }
        }

        foreach (C2paAction action in manifest.Assertions.OfType<C2paActionsAssertion>().SelectMany(a => a.Actions))
        {
            text.WriteLine($"  Action: {Safe(action.Action)}"
                + (action.When is { } when ? $", {Time(when)}" : string.Empty)
                + (action.SoftwareAgent?.Name is { } agent ? $", by {Safe(agent)}" : string.Empty)
                + (action.DigitalSourceType is { } source ? $", source {Safe(source[(source.LastIndexOf('/') + 1)..])}" : string.Empty));
        }

        foreach (C2paIngredientAssertion ingredient in manifest.Assertions.OfType<C2paIngredientAssertion>())
        {
            text.WriteLine($"  Ingredient: {Safe(ingredient.Title ?? "(no title)")}"
                + (ingredient.Relationship is { } relationship ? $" ({Safe(relationship)})" : string.Empty)
                + (ingredient.ActiveManifest is null ? ", without credentials" : ", with credentials"));
        }

        text.WriteLine($"  Assertions: {string.Join(", ", manifest.Assertions.Select(a => Safe(a.Label)))}");
        if (manifest.Assertions.Any(a => a.Type.StartsWith("cawg.identity", StringComparison.Ordinal)))
        {
            text.WriteLine("  Identity assertion (CAWG): present, not verified. Do not rely on the identity it names.");
        }
    }

    private static void WriteStatus(TextWriter text, string heading, IEnumerable<C2paStatus> status)
    {
        List<C2paStatus> all = [.. status];
        if (all.Count == 0)
        {
            return;
        }

        text.WriteLine($"  {heading}:");
        foreach (C2paStatus entry in all)
        {
            text.WriteLine($"    {Safe(entry.Code)}: {Safe(entry.Explanation)}");
        }
    }

    private static void WriteJson(Utf8JsonWriter writer, string name, C2paManifestStore? store)
    {
        writer.WriteStartObject();
        writer.WriteString("path", name);
        writer.WriteBoolean("contentCredentials", store is not null);
        writer.WriteBoolean("verified", false);
        if (store is not null)
        {
            writer.WriteString("location", store.Location.ToString().ToLowerInvariant());
            writer.Text("remoteUri", store.RemoteUri);
            writer.WriteStartArray("manifests");
            foreach (C2paManifest manifest in store.Manifests)
            {
                writer.WriteStartObject();
                writer.WriteString("label", manifest.Label);
                writer.WriteBoolean("active", ReferenceEquals(manifest, store.ActiveManifest));
                writer.Text("title", manifest.Claim?.Title);
                writer.Text("format", manifest.Claim?.Format);
                writer.Text("generator", manifest.Claim is { } claim && Generator(claim) is { Length: > 0 } generator ? generator : null);
                writer.WriteStartArray("actions");
                foreach (C2paAction action in manifest.Assertions.OfType<C2paActionsAssertion>().SelectMany(a => a.Actions))
                {
                    writer.WriteStartObject();
                    writer.Text("action", action.Action);
                    writer.Text("when", action.When is { } when ? Time(when) : null);
                    writer.Text("softwareAgent", action.SoftwareAgent?.Name);
                    writer.Text("digitalSourceType", action.DigitalSourceType);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                writer.WriteStartArray("ingredients");
                foreach (C2paIngredientAssertion ingredient in manifest.Assertions.OfType<C2paIngredientAssertion>())
                {
                    writer.WriteStartObject();
                    writer.Text("title", ingredient.Title);
                    writer.Text("relationship", ingredient.Relationship);
                    writer.Text("manifest", ingredient.Manifest?.Label);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                writer.WriteStartArray("assertions");
                foreach (C2paAssertion assertion in manifest.Assertions)
                {
                    writer.WriteStringValue(assertion.Label);
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteStartArray("problems");
            foreach (C2paStatus status in store.Status.Concat(store.Manifests.SelectMany(m => m.Status)).Where(s => s.Kind == C2paStatusKind.Failure))
            {
                writer.WriteStartObject();
                writer.WriteString("code", status.Code);
                writer.Text("url", status.Uri);
                writer.WriteString("explanation", status.Explanation);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        writer.WriteEndObject();
    }

    // Version 2 claims name their generator in an object, version 1 claims in a string as well or instead.
    private static string Generator(C2paClaim claim) => claim.GeneratorInfo.Count > 0 && claim.GeneratorInfo[0].Name is { } name
        ? Safe(claim.GeneratorInfo[0].Version is { } version ? $"{name} {version}" : name)
        : Safe(claim.ClaimGenerator);

    private static string Count(int count, string what) => count == 1 ? $"1 {what}" : $"{count} {what}s";

    private static string Time(DateTimeOffset time) => time.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    // Text from the file goes to a terminal: controls, which could move the cursor or hide lines, and the characters that
    // reorder or hide text (C2PA, B.3.2) or take no space become U+FFFD. Marks and isolates stay, as right-to-left text
    // uses them, and so do the joiners that scripts and emoji need.
    internal static string Safe(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        StringBuilder safe = new(value.Length);
        foreach (Rune rune in value.EnumerateRunes())
        {
            bool bad = Rune.IsControl(rune)
                || rune.Value is (>= 0x202A and <= 0x202E) or 0x2028 or 0x2029 or (>= 0xFFF9 and <= 0xFFFB) or (>= 0xE0000 and <= 0xE007F)
                || rune.Value is 0x200B or (>= 0x2060 and <= 0x2064) or (>= 0x206A and <= 0x206F) or 0xFEFF;
            safe.Append(bad ? "\uFFFD" : rune.ToString());
        }

        return safe.ToString();
    }
}

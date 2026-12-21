using System.CommandLine;

using Egami.Cli.Commands;
using Egami.Cli.Host;
using Egami.Cli.Hosting.Mcp;

namespace Egami.Cli.Mcp;

/// <summary><c>egami mcp</c>: the commands as tools for an AI assistant, over the Model Context Protocol (MCP design).</summary>
internal static class McpCommand
{
    /// <summary>The most inputs one call takes unless <c>--max-inputs</c> says otherwise (MCP design Q6).</summary>
    public const int DefaultMaxInputs = 1000;

    public static Command Create(CliSession session)
    {
        Option<string[]> allow = new("--allow")
        {
            Description = "A folder the tools may read and write, besides the folders the assistant opened; give it once per folder. With neither, the working folder.",
            HelpName = "folder",
            AllowMultipleArgumentsPerToken = false,
        };
        Option<int> maxInputs = new("--max-inputs")
        {
            Description = $"The most files one tool call may take; {DefaultMaxInputs} by default.",
            HelpName = "count",
            DefaultValueFactory = _ => DefaultMaxInputs,
        };
        SigningOptions signing = new();
        Option<string?> signCert = new("--sign-cert")
        {
            Description = "Let the tools sign with Content Credentials (C2PA), with this certificate: a .pfx file, or a PEM file with the chain, signer first. "
                + "Without it the signing tools (credentials_sign, credentials_update) are not offered and the --sign of the metadata tools refuses. "
                + "A call can never give a key, a password or a time stamp address: the server holds them.",
            HelpName = "file",
        };
        Option<string?> signKey = new("--sign-key") { Description = "The private key as PEM, when --sign-cert is a PEM file without it.", HelpName = "file" };
        Option<string?> signPasswordEnv = new("--sign-password-env")
        {
            Description = "The name of an environment variable that holds the password of the signing key or .pfx file. A server has no terminal to ask at.",
            HelpName = "name",
        };
        Option<string?> signTsa = new("--sign-tsa") { Description = "The address of an RFC 3161 time stamping authority every signature asks for a time stamp.", HelpName = "url" };
        Command command = new(
            "mcp",
            "Serve egami's commands as tools to an AI assistant over the Model Context Protocol, on standard input and output. "
            + "Tools read and write only inside the folders the assistant opened and those given with --allow, and never replace an input unless asked. "
            + "Signing is off unless --sign-cert gives the server a key.");
        command.Options.Add(allow);
        command.Options.Add(maxInputs);
        command.Options.Add(signCert);
        command.Options.Add(signKey);
        command.Options.Add(signPasswordEnv);
        command.Options.Add(signTsa);
        command.SetAction(result =>
        {
            GlobalOptions.Configure(session, result);
            string? limit = session.Globals is { } globals ? result.GetValue(globals.Limit) : null;
            ServerSigning? server = null;
            if (result.GetValue(signCert) is { } cert)
            {
                // Loaded here, where the person who starts the server can be asked for a password, and never by a call.
                SigningIdentity identity = SigningOptions.Load(session, cert, result.GetValue(signKey), result.GetValue(signPasswordEnv), "--sign-password-env");
                Uri? tsa = null;
                if (result.GetValue(signTsa) is { } address)
                {
                    tsa = Uri.TryCreate(address, UriKind.Absolute, out Uri? parsed) && parsed.Scheme is "http" or "https"
                        ? parsed
                        : throw new UsageException($"--sign-tsa {address}: not an http or https address.");
                }

                server = new ServerSigning(identity.Signer, tsa);
            }
            else if (result.GetValue(signKey) is not null || result.GetValue(signPasswordEnv) is not null || result.GetValue(signTsa) is not null)
            {
                throw new UsageException("--sign-key, --sign-password-env and --sign-tsa need --sign-cert.");
            }

            return McpServerHost.Run(session, EgamiTools.CatalogFor(server), result.GetValue(allow) ?? [], result.GetValue(maxInputs), limit);
        });
        return command;
    }
}

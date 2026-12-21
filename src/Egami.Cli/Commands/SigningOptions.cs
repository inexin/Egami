using System.CommandLine;

using Egami.Cli.Host;
using Egami.ContentCredentials;

namespace Egami.Cli.Commands;

/// <summary>The signing identity <c>egami mcp</c> was started with, which its signing tools use and no call can change.</summary>
/// <param name="Identity">The key and certificates.</param>
/// <param name="TimeStampUrl">The time stamping authority to ask, or <see langword="null"/> for none.</param>
internal sealed record ServerSigning(SigningIdentity Identity, Uri? TimeStampUrl);

/// <summary>
/// The options that choose how a command signs: the certificate and key (read from files, never given on the command line), a
/// time stamp, revocation answers, thumbnails and what the manifest says. Shared by <c>credentials sign</c>,
/// <c>credentials update</c> and the <c>--sign</c> of <c>metadata set</c>, <c>strip</c> and <c>copy</c>.
/// </summary>
internal sealed class SigningOptions
{
    /// <summary>About the room an update manifest needs, with an ES256 key and a short chain (C2paSigningOptions.UpdateRoom).</summary>
    public const int UpdateRoomBytes = 10000;

    /// <summary>The most room that can be asked for.</summary>
    private const int MostRoom = 1 << 20;

    /// <summary>The bytes of room <c>--update-room</c> asks for, checked.</summary>
    public static int Room(int? bytes) => bytes switch
    {
        null => 0,
        > 0 and <= MostRoom => bytes.Value,
        _ => throw new UsageException($"--update-room {bytes}: give a number of bytes from 1 to {MostRoom}, such as {UpdateRoomBytes}."),
    };

    public Option<string?> Cert { get; } = new("--cert")
    {
        Description = "The signer's certificate and the certificate authorities above it: a .pfx or .p12 file holding the key as well, or a PEM file "
            + "(signer first, the key in it unless --key names a file). A self-signed root is left out of what is written, as C2PA asks.",
        HelpName = "file",
    };

    public Option<string?> Key { get; } = new("--key")
    {
        Description = "The signer's private key as PEM (PKCS #8, PKCS #1 or SEC1; encrypted PKCS #8 too), when --cert is a PEM file without it.",
        HelpName = "file",
    };

    public Option<string?> PasswordEnv { get; } = new("--password-env")
    {
        Description = "The name of an environment variable that holds the password of the key or .pfx file. Without it a password that is needed is asked for at the "
            + "terminal. A password is never taken from the command line, where other programs can read it.",
        HelpName = "name",
    };

    public Option<string?> Tsa { get; } = new("--tsa")
    {
        Description = "The address of an RFC 3161 time stamping authority, which lets the credentials keep verifying after the certificate expires. "
            + "It is sent a hash of the signature and nothing of the file. Redirects are not followed.",
        HelpName = "url",
    };

    public Option<bool> RequireTsa { get; } = new("--require-tsa") { Description = "Refuse to sign when --tsa gives no valid time stamp, instead of signing without one and warning." };

    public Option<bool> Ocsp { get; } = new("--ocsp") { Description = "Ask the certificate authority's OCSP responder whether the certificates are good and keep its answer in the signature, so a viewer can check revocation offline. This tells the responder which certificate signs." };

    public Option<string?> ClaimGenerator { get; } = new("--claim-generator")
    {
        Description = "The name, and after a slash the version, of the software the manifest names as its maker, such as MyApp/2.1.",
        HelpName = "name[/version]",
    };

    /// <summary>Adds <c>--cert</c>, <c>--key</c> and <c>--password-env</c>.</summary>
    public void AddKey(Command command)
    {
        command.Options.Add(Cert);
        command.Options.Add(Key);
        command.Options.Add(PasswordEnv);
    }

    /// <summary>Adds the time stamp, revocation and generator options.</summary>
    public void AddHow(Command command)
    {
        command.Options.Add(Tsa);
        command.Options.Add(RequireTsa);
        command.Options.Add(Ocsp);
        command.Options.Add(ClaimGenerator);
    }

    /// <summary>
    /// The identity to sign with: the file the options name, or for a server (<c>egami mcp</c>) the one it was started with, which a call
    /// cannot replace.
    /// </summary>
    /// <exception cref="UsageException">There is none, or the files cannot be used.</exception>
    public ServerSigning Identity(CliSession session, ParseResult result)
    {
        if (session.Paths is not null)
        {
            return session.ServerSigning ?? throw new UsageException(
                "This server was started without a signing key, so it cannot sign. Start it with egami mcp --sign-cert <file> (and --sign-key <file>, --sign-password-env <name> when the key needs them).");
        }

        string cert = result.GetValue(Cert) ?? throw new UsageException(
            "Signing needs a certificate and its key: give --cert with a .pfx file, or with a PEM file that holds the chain (signer first), and --key when the key is in another file.");
        SigningIdentity identity = Load(session, cert, result.GetValue(Key), result.GetValue(PasswordEnv), "--password-env");
        Uri? tsa = null;
        if (result.GetValue(Tsa) is { } address)
        {
            tsa = Uri.TryCreate(address, UriKind.Absolute, out Uri? parsed) && parsed.Scheme is "http" or "https"
                ? parsed
                : throw new UsageException($"--tsa {address}: not an http or https address.");
        }

        return new ServerSigning(identity, tsa);
    }

    /// <summary>Loads an identity from files, reading the password from an environment variable or asking for it.</summary>
    public static SigningIdentity Load(CliSession session, string cert, string? key, string? passwordEnv, string optionName)
    {
        string? password = null;
        if (passwordEnv is not null)
        {
            password = session.Environment(passwordEnv) ?? throw new UsageException($"{optionName} {passwordEnv}: the environment variable is not set.");
        }

        SigningIdentity identity = SigningIdentity.Load(session.ResolvePath(cert), key is null ? null : session.ResolvePath(key), password, prompt => Ask(session, prompt), optionName);
        if (identity.NotAfter < DateTimeOffset.UtcNow)
        {
            session.Warn($"the signing certificate ({identity.Subject}) expired on {SigningIdentity.Day(identity.NotAfter)}; the credentials will not verify as signed in time without a time stamp (--tsa).");
        }
        else if (identity.NotBefore > DateTimeOffset.UtcNow)
        {
            session.Warn($"the signing certificate ({identity.Subject}) is not valid until {SigningIdentity.Day(identity.NotBefore)}.");
        }

        session.Info($"signing as {identity.Subject}, issued by {identity.Issuer}; {identity.ChainLength} certificate{(identity.ChainLength == 1 ? string.Empty : "s")} in the signature{(identity.DroppedRoot ? ", the root left out" : string.Empty)}");
        return identity;
    }

    /// <summary>The options of a signing: what the command's options and the identity say.</summary>
    public C2paSigningOptions Options(ParseResult result, ServerSigning server, HttpClient? http, bool thumbnails = false, int updateRoom = 0, bool sidecar = false, bool requireValidParent = false)
    {
        return new C2paSigningOptions
        {
            Http = http,
            TimeStampUrl = server.TimeStampUrl,
            RequireTimeStamp = result.GetValue(RequireTsa),
            StapleOcsp = result.GetValue(Ocsp),
            Thumbnails = thumbnails,
            UpdateRoom = updateRoom,
            Sidecar = sidecar,
            RequireValidParent = requireValidParent,
        };
    }

    /// <summary>Whether the signing asks anything over the network, so that it needs a client.</summary>
    public static bool NeedsNetwork(C2paSigningOptions options) => options.TimeStampUrl is not null || options.StapleOcsp;

    /// <summary>The client signing fetches with: it follows no redirect, which would take a request to a host that was not named.</summary>
    public static HttpClient NewClient() => new(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };

    /// <summary>The generator <c>--claim-generator</c> names, or <see langword="null"/>.</summary>
    public C2paGenerator? Generator(ParseResult result)
    {
        if (result.GetValue(ClaimGenerator) is not { } text)
        {
            return null;
        }

        int slash = text.LastIndexOf('/');
        string name = (slash > 0 ? text[..slash] : text).Trim();
        if (name.Length == 0)
        {
            throw new UsageException("--claim-generator: give a name, such as MyApp/2.1.");
        }

        return new C2paGenerator { Name = name, Version = slash > 0 && slash < text.Length - 1 ? text[(slash + 1)..].Trim() : null };
    }

    /// <summary>
    /// Asks for a password at the terminal without showing it, or returns <see langword="null"/> when there is no terminal to ask at,
    /// and always for a server, which has none.
    /// </summary>
    private static string? Ask(CliSession session, string prompt)
    {
        if (session.Paths is not null || session.Console.Terminal is not { CanRead: true } terminal)
        {
            return null;
        }

        session.Console.Error.Write(prompt + ": ");
        session.Console.Error.Flush();
        System.Text.StringBuilder typed = new();
        while (true)
        {
            session.Cancellation.ThrowIfCancellationRequested();

            if (!terminal.TryReadKey(out char key))
            {
                Thread.Sleep(10);
                continue;
            }

            switch (key)
            {
                case '\r' or '\n':
                    session.Console.Error.WriteLine();
                    return typed.ToString();
                case '\u0003':
                    session.Console.Error.WriteLine();
                    throw new UsageException("Canceled: no password was given.");
                case '\b' or '\u007f':
                    if (typed.Length > 0)
                    {
                        typed.Length--;
                    }

                    break;
                default:
                    if (!char.IsControl(key))
                    {
                        typed.Append(key);
                    }

                    break;
            }
        }
    }
}

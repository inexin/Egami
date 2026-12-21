using Egami.ContentCredentials;

namespace Egami.Cli.Host;

/// <summary>The signing identity <c>egami mcp</c> was started with, which its signing tools use and no call can change.</summary>
/// <param name="Signer">The key and certificates.</param>
/// <param name="TimeStampUrl">The time stamping authority to ask, or <see langword="null"/> for none.</param>
internal sealed record ServerSigning(C2paSigner Signer, Uri? TimeStampUrl);

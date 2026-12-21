using System.IO.Pipes;
using System.Text.Json;

using Egami.Cli.Host;

using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Egami.Cli.Tests;

/// <summary>
/// egami mcp and signing: the tools that sign exist only when the server was started with a key, and no call can give a key, a
/// password or a time stamp address.
/// </summary>
public sealed class SigningMcpTests : IAsyncDisposable
{
    private const string Png = "pngsuite/basn6a08.png";
    private const string Jpeg = "jpeg/duck-420.jpg";

    private static readonly string[] SignedPng = ["out.png"];

    private static readonly string[] Published = ["c2pa.published"];

    private static readonly string[] Edited = ["c2pa.edited"];

    private static readonly string[] KeyOptions = ["--sign-cert", SigningFiles.Chain, "--sign-key", SigningFiles.Key];

    private readonly Tool _tool = new();
    private readonly SigningFiles _files;
    private readonly List<(McpClient Client, Task<int> Run, Stream[] Streams)> _servers = [];

    public SigningMcpTests() => _files = new SigningFiles(_tool);

    public async ValueTask DisposeAsync()
    {
        foreach ((McpClient client, Task<int> run, Stream[] streams) in _servers)
        {
            await client.DisposeAsync();
            streams[0].Dispose();
            Assert.Equal(0, await run.WaitAsync(TimeSpan.FromSeconds(10)));
            foreach (Stream stream in streams)
            {
                stream.Dispose();
            }
        }

        _tool.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Text(CallToolResult result) => string.Concat(result.Content.OfType<TextContentBlock>().Select(t => t.Text));

    private async Task<McpClient> Connect(Func<string, string?>? environment, params string[] options)
    {
        AnonymousPipeServerStream toServer = new(PipeDirection.Out);
        AnonymousPipeClientStream serverIn = new(PipeDirection.In, toServer.ClientSafePipeHandle);
        AnonymousPipeServerStream fromServer = new(PipeDirection.In);
        AnonymousPipeClientStream serverOut = new(PipeDirection.Out, fromServer.ClientSafePipeHandle);
        StringWriter error = new();
        CliConsole console = new(() => serverIn, () => serverOut, TextWriter.Null, TextWriter.Synchronized(error));
        Task<int> server = Task.Run(() => Cli.Run(["mcp", .. options], console, _tool.Folder, environment ?? (_ => null)));
        McpClient client = await McpClient.CreateAsync(new StreamClientTransport(toServer, fromServer), cancellationToken: Token);
        _servers.Add((client, server, [toServer, fromServer, serverIn, serverOut]));
        return client;
    }

    private ToolRun Verify(string image) => _tool.Run("credentials", "verify", image, "--trust", SigningFiles.Root);

    private void AssertTrusted(string image)
    {
        ToolRun verify = Verify(image);
        Assert.True(verify.Code == 0, verify.Text + verify.Error);
    }

    [Fact]
    public async Task WithoutAKeyNoToolSignsAndAskingForOneIsRefused()
    {
        string png = _tool.Copy(Png);
        McpClient client = await Connect(null);
        IList<McpClientTool> tools = await client.ListToolsAsync(cancellationToken: Token);
        Assert.DoesNotContain(tools, t => t.Name is "credentials_sign" or "credentials_update");
        Assert.Contains(tools, t => t.Name == "credentials_verify");

        await Assert.ThrowsAsync<McpProtocolException>(async () => await client.CallToolAsync(
            "credentials_sign", new Dictionary<string, object?> { ["inputs"] = new[] { png }, ["output"] = "out.png" }, cancellationToken: Token));

        // The metadata tools take sign, and say the server has no key rather than leaving the file unsigned.
        string jpeg = _tool.Copy(Jpeg);
        CallToolResult result = await client.CallToolAsync(
            "metadata_set", new Dictionary<string, object?> { ["inputs"] = new[] { jpeg }, ["output"] = "out.jpg", ["copyright"] = "Ada", ["sign"] = true }, cancellationToken: Token);
        Assert.True(result.IsError, Text(result));
        Assert.Contains("started without a signing key", Text(result), StringComparison.Ordinal);
        Assert.False(File.Exists(_tool.PathOf("out.jpg")));
    }

    [Fact]
    public async Task WithAKeyTheToolsSignAndTakeNoKeyFromACall()
    {
        string png = _tool.Copy(Png);
        McpClient client = await Connect(null, KeyOptions);
        IList<McpClientTool> tools = await client.ListToolsAsync(cancellationToken: Token);
        string[] secret = ["cert", "key", "password_env", "password", "tsa", "sign_cert", "sign_key"];
        foreach (McpClientTool tool in tools)
        {
            JsonElement properties = tool.ProtocolTool.InputSchema.GetProperty("properties");
            foreach (string name in secret)
            {
                // dicom anonymize's key file is its own option, which a call may choose.
                bool theirs = name == "key" && tool.Name == "dicom_anonymize";
                Assert.True(properties.TryGetProperty(name, out _) == theirs, $"{tool.Name} {(theirs ? "lacks" : "takes")} {name}");
            }
        }

        Assert.Contains(tools, t => t.Name == "credentials_sign");
        Assert.Contains(tools, t => t.Name == "credentials_update");

        CallToolResult signed = await client.CallToolAsync(
            "credentials_sign", new Dictionary<string, object?> { ["inputs"] = new[] { png }, ["output"] = "out.png", ["update_room"] = 12000, ["action"] = Edited }, cancellationToken: Token);
        Assert.False(signed.IsError, Text(signed));
        Assert.Equal(0, signed.StructuredContent!.Value.GetProperty("exitCode").GetInt32());
        Assert.Contains("out.png", signed.StructuredContent!.Value.GetProperty("written").EnumerateArray().Select(e => e.GetString()!).Single(), StringComparison.Ordinal);
        AssertTrusted("out.png");

        CallToolResult updated = await client.CallToolAsync(
            "credentials_update", new Dictionary<string, object?> { ["inputs"] = SignedPng, ["output"] = "updated.png", ["action"] = Published }, cancellationToken: Token);
        Assert.False(updated.IsError, Text(updated));
        AssertTrusted("updated.png");

        // The tool never replaces an input unless asked.
        CallToolResult same = await client.CallToolAsync(
            "credentials_sign", new Dictionary<string, object?> { ["inputs"] = new[] { png }, ["output"] = png }, cancellationToken: Token);
        Assert.True(same.IsError);
        CallToolResult none = await client.CallToolAsync(
            "credentials_sign", new Dictionary<string, object?> { ["inputs"] = new[] { png } }, cancellationToken: Token);
        Assert.True(none.IsError);
    }

    [Theory]
    [InlineData("cert")]
    [InlineData("key")]
    [InlineData("password_env")]
    [InlineData("tsa")]
    public async Task ACallCannotGiveAKeyAPasswordOrATimeStampAddress(string argument)
    {
        string png = _tool.Copy(Png);
        McpClient client = await Connect(null, KeyOptions);
        CallToolResult result = await client.CallToolAsync(
            "credentials_sign",
            new Dictionary<string, object?> { ["inputs"] = new[] { png }, ["output"] = "out.png", [argument] = argument == "tsa" ? "http://127.0.0.1:9/tsa" : SigningFiles.OtherKey },
            cancellationToken: Token);
        Assert.True(result.IsError, Text(result));
        Assert.Contains($"no argument '{argument}'", Text(result), StringComparison.Ordinal);
        Assert.False(File.Exists(_tool.PathOf("out.png")));
    }

    [Fact]
    public async Task MetadataToolsSignWithTheServersKey()
    {
        string jpeg = _tool.Copy(Jpeg);
        McpClient client = await Connect(null, KeyOptions);
        CallToolResult result = await client.CallToolAsync(
            "metadata_set", new Dictionary<string, object?> { ["inputs"] = new[] { jpeg }, ["output"] = "out.jpg", ["copyright"] = "Ada", ["sign"] = true }, cancellationToken: Token);
        Assert.False(result.IsError, Text(result));
        AssertTrusted("out.jpg");

        // A call that cannot be signed is refused, not written without a signature.
        CallToolResult convert = await client.CallToolAsync(
            "metadata_strip", new Dictionary<string, object?> { ["inputs"] = new[] { jpeg }, ["output"] = "out.png", ["sign"] = true }, cancellationToken: Token);
        Assert.True(convert.IsError, Text(convert));
        Assert.False(File.Exists(_tool.PathOf("out.png")));
    }

    [Fact]
    public async Task APasswordComesFromTheEnvironmentTheServerStartedIn()
    {
        string png = _tool.Copy(Png);
        Dictionary<string, string> environment = new() { ["EGAMI_SIGN_PW"] = SigningFiles.Password };
        McpClient client = await Connect(
            name => environment.GetValueOrDefault(name), "--sign-cert", SigningFiles.Pfx, "--sign-password-env", "EGAMI_SIGN_PW");
        CallToolResult result = await client.CallToolAsync(
            "credentials_sign", new Dictionary<string, object?> { ["inputs"] = new[] { png }, ["output"] = "out.png" }, cancellationToken: Token);
        Assert.False(result.IsError, Text(result));
        AssertTrusted("out.png");
    }

    [Fact]
    public async Task SigningStaysInsideTheAllowedFolders()
    {
        string png = _tool.Copy(Png);
        using Tool outside = new();
        McpClient client = await Connect(null, KeyOptions);
        CallToolResult result = await client.CallToolAsync(
            "credentials_sign", new Dictionary<string, object?> { ["inputs"] = new[] { png }, ["output"] = outside.PathOf("x.png") }, cancellationToken: Token);
        Assert.True(result.IsError);
        Assert.False(File.Exists(outside.PathOf("x.png")));
        CallToolResult sidecar = await client.CallToolAsync(
            "credentials_sign", new Dictionary<string, object?> { ["inputs"] = new[] { png }, ["sidecar"] = true, ["output"] = "../x.c2pa" }, cancellationToken: Token);
        Assert.True(sidecar.IsError);
    }

    [Fact]
    public void StartOptionsAreCheckedBeforeServing()
    {
        ToolRun noCert = _tool.Run("mcp", "--sign-key", SigningFiles.Key);
        Assert.Equal(2, noCert.Code);
        Assert.Contains("--sign-cert", noCert.Error, StringComparison.Ordinal);

        ToolRun wrong = _tool.Run("mcp", "--sign-cert", SigningFiles.Chain, "--sign-key", SigningFiles.OtherKey);
        Assert.Equal(2, wrong.Code);

        // A server has no terminal to ask at, so a password it needs comes from the environment.
        ToolRun password = _tool.Run("mcp", "--sign-cert", SigningFiles.Pfx);
        Assert.Equal(2, password.Code);
        Assert.Contains("--sign-password-env", password.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void TheGuideAndInstructionsSayHowSigningIsSwitchedOn()
    {
        using Stream stream = typeof(Mcp.EgamiTools).Assembly.GetManifestResourceStream("egami-guide.md")!;
        string guide = new StreamReader(stream).ReadToEnd();
        Assert.Contains("--sign-cert", guide, StringComparison.Ordinal);
        Assert.Contains("credentials_sign", guide, StringComparison.Ordinal);
        Assert.Contains("--sign-cert", Mcp.EgamiTools.Set.Instructions, StringComparison.Ordinal);
    }
}

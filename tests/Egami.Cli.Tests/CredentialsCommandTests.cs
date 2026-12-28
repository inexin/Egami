using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

using Egami.Cli.Commands;
using Egami.ContentCredentials;

namespace Egami.Cli.Tests;

/// <summary><c>egami credentials show</c> and <c>verify</c>.</summary>
public sealed class CredentialsCommandTests : IDisposable
{
    private const string Signed = "c2pa/signed.png";

    private readonly Tool _tool = new();

    public void Dispose() => _tool.Dispose();

    // The sample's signer is a test certificate: its chain's last certificate stands for a trust list.
    private string TrustList(string image)
    {
        byte[] root = Raster.ReadContentCredentials(_tool.PathOf(image))!.VerifySignatures()[0].Certificates[^1].ToArray();
        File.WriteAllText(_tool.PathOf("trust.pem"), PemEncoding.WriteString("CERTIFICATE", root));
        return "trust.pem";
    }

    [Fact]
    public void VerifyExitsByVerdict()
    {
        string name = _tool.Copy(Signed);
        ToolRun untrusted = _tool.Run("credentials", "verify", name);
        Assert.Equal(CredentialsCommands.Untrusted, untrusted.Code);
        Assert.Contains("valid, signer not trusted; content matches", untrusted.Text, StringComparison.Ordinal);
        Assert.Contains("no trust list was given", untrusted.Text, StringComparison.Ordinal);
        Assert.Contains("Signer: CN=C2PA Signer", untrusted.Text, StringComparison.Ordinal);

        ToolRun trusted = _tool.Run("credentials", "verify", name, "--trust-other", TrustList(name));
        Assert.True(trusted.Code == 0, trusted.Text + trusted.Error);
        Assert.Contains(": trusted; content matches", trusted.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Warning:", trusted.Text, StringComparison.Ordinal);

        // One changed byte of the image.
        byte[] data = File.ReadAllBytes(_tool.PathOf(name));
        data[^17] ^= 1;
        File.WriteAllBytes(_tool.PathOf("changed.png"), data);
        ToolRun changed = _tool.Run("credentials", "verify", "changed.png", "--trust-other", "trust.pem");
        Assert.Equal(1, changed.Code);
        Assert.Contains("content does not match", changed.Text, StringComparison.Ordinal);
        Assert.Contains("Do not attribute", changed.Text, StringComparison.Ordinal);

        ToolRun none = _tool.Run("credentials", "verify", _tool.Copy("pngsuite/basn6a08.png"));
        Assert.Equal(CredentialsCommands.NoCredentials, none.Code);
        Assert.Contains("no Content Credentials", none.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("c2pa/signed.png")]
    [InlineData("c2pa/signed.jpg")]
    [InlineData("c2pa/update.jpg")]
    public void VerifyJsonIsTheLibrarysResult(string image)
    {
        string name = _tool.Copy(image);
        string list = TrustList(_tool.Copy(Signed));
        ToolRun run = _tool.Run("credentials", "verify", name, "--json", "--trust-other", list);
        ContentCredentialsOptions options = new();
        foreach (C2paTrustAnchor anchor in C2paTrustAnchor.ReadPem(File.ReadAllText(_tool.PathOf(list))))
        {
            options.PurposeTrustAnchors.TryAdd("1.3.6.1.5.5.7.3.4", []);
            options.PurposeTrustAnchors["1.3.6.1.5.5.7.3.4"].Add(anchor);
        }

        string expected = Raster.VerifyContentCredentials(_tool.PathOf(name), options)!.ToJson();
        Assert.True(JsonNode.DeepEquals(Timeless(expected), Timeless(run.Text)), run.Text);
    }

    // The time of validation is the one difference between two runs.
    private static JsonNode Timeless(string json)
    {
        JsonNode root = JsonNode.Parse(json)!;
        Remove(root);
        return root;

        static void Remove(JsonNode? node)
        {
            if (node is JsonObject map)
            {
                map.Remove("validationTime");
                foreach ((string _, JsonNode? child) in map.ToList())
                {
                    Remove(child);
                }
            }
            else if (node is JsonArray list)
            {
                foreach (JsonNode? child in list)
                {
                    Remove(child);
                }
            }
        }
    }

    [Fact]
    public void VerifyReadsStandardInput()
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Tool.Images, Signed));
        ToolRun run = _tool.Run(["credentials", "verify", "-"], data);
        Assert.Equal(CredentialsCommands.Untrusted, run.Code);
    }

    [Theory]
    [InlineData("--trust")]
    [InlineData("--trust-other")]
    [InlineData("--tsa-trust")]
    public void AListWithoutCertificatesIsAUsageError(string option)
    {
        string name = _tool.Copy(Signed);
        File.WriteAllText(_tool.PathOf("empty.pem"), "nothing here");
        ToolRun run = _tool.Run("credentials", "verify", name, option, "empty.pem");
        Assert.Equal(2, run.Code);
        Assert.Contains("holds no trusted certificate", run.Error, StringComparison.Ordinal);

        File.WriteAllText(_tool.PathOf("bad.json"), "{\"LoTE\":1}");
        Assert.Equal(2, _tool.Run("credentials", "verify", name, option, "bad.json").Code);
    }

    [Fact]
    public void ShowSaysThatNothingWasChecked()
    {
        string name = _tool.Copy(Signed);
        ToolRun run = _tool.Run("credentials", "show", name);
        Assert.Equal(0, run.Code);
        Assert.Contains("Not verified", run.Text, StringComparison.Ordinal);
        Assert.Contains("Title: Tiny test", run.Text, StringComparison.Ordinal);
        Assert.Contains("Action: c2pa.created", run.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Signer:", run.Text, StringComparison.Ordinal);

        using JsonDocument json = JsonDocument.Parse(_tool.Run("credentials", "show", name, "--json").Text);
        Assert.False(json.RootElement.GetProperty("verified").GetBoolean());
        Assert.Equal("Tiny test", json.RootElement.GetProperty("manifests")[0].GetProperty("title").GetString());

        ToolRun none = _tool.Run("credentials", "show", _tool.Copy("pngsuite/basn6a08.png"));
        Assert.Equal(0, none.Code);
        Assert.Contains("no Content Credentials", none.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("c2pa/signed.png", "strip")]
    [InlineData("c2pa/signed.jpg", "strip")]
    [InlineData("c2pa/signed.jpg", "strip", "--keep", "icc,exif,xmp,iptc,text,resolution")]
    [InlineData("c2pa/signed.png", "set")]
    [InlineData("c2pa/signed.jpg", "set", "--artist", "Ada")]
    [InlineData("c2pa/signed.png", "copy", "--from", "donor.jpg")]
    public void MetadataEditsCanRemoveTheStore(string image, params string[] command)
    {
        string name = _tool.Copy(image);
        _tool.Copy("c2pa/signed.jpg", "donor.jpg");
        ToolRun run = _tool.Run(["metadata", .. command, name, "--remove-credentials", "--in-place"]);
        Assert.True(run.Code == 0, run.Error);
        Assert.Contains("Content Credentials; ", run.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("ContentCredentialsInvalid", run.Error, StringComparison.Ordinal);
        Assert.Equal(CredentialsCommands.NoCredentials, _tool.Run("credentials", "verify", name).Code);

        // A second time there are none left to remove.
        ToolRun again = _tool.Run(["metadata", .. command, name, "--remove-credentials", "--in-place"]);
        Assert.Equal(0, again.Code);
        Assert.DoesNotContain("Content Credentials", again.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void MetadataEditsKeepTheStoreUnlessAsked()
    {
        string name = _tool.Copy(Signed);
        ToolRun run = _tool.Run("metadata", "set", name, "--artist", "Ada", "--in-place");
        Assert.Equal(0, run.Code);
        Assert.Contains("Metadata.ContentCredentialsInvalid", run.Error, StringComparison.Ordinal);
        Assert.Equal(1, _tool.Run("credentials", "verify", name).Code);
    }

    [Fact]
    public void TextFromAFileCannotSteerTheTerminal()
    {
        string hostile = "a\u001b[2J\r\nb\u202Ec\U000E0041d \u00e6\u2067";
        Assert.Equal("a\uFFFD[2J\uFFFD\uFFFDb\uFFFDc\uFFFDd \u00e6\u2067", CredentialsCommands.Safe(hostile));
    }

    [Theory]
    [InlineData("a\u200Bb", "a\uFFFDb")]
    [InlineData("a\u2060b\u2064c", "a\uFFFDb\uFFFDc")]
    [InlineData("a\u206Ab\u206Fc", "a\uFFFDb\uFFFDc")]
    [InlineData("\uFEFFa", "\uFFFDa")]
    [InlineData("a\u200Cb\u200Dc\u200Fd\u2067e\u2069", "a\u200Cb\u200Dc\u200Fd\u2067e\u2069")]
    public void TextThatTakesNoSpaceIsShown(string text, string shown) => Assert.Equal(shown, CredentialsCommands.Safe(text));
}

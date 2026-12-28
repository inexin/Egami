using System.Buffers.Binary;
using System.Diagnostics;
using System.Text.Json;

using Egami.Fonts.TeX;

namespace Egami.Cli.Tests;

/// <summary>The font and frame commands: the format written, the containers read and the pairs counted.</summary>
public sealed class FontInputTests : IDisposable
{
    private readonly Tool _tool = new();

    public void Dispose() => _tool.Dispose();

    [Fact]
    public void TheExtensionPlaceholderChoosesTheFormat()
    {
        _tool.Copy("../fonts/NotoSans-Regular.ttf", "x.ttf");

        Succeeded("font", "convert", "x.ttf", "-o", "out/{name}.{ext}");

        Assert.Equal(0x00010000u, Magic("out/x.ttf"));
    }

    [Theory]
    [InlineData("convert", "out.fnt")]
    [InlineData("convert", "out")]
    [InlineData("convert", "{name}.{ext}.bak")]
    [InlineData("subset", "out.fnt")]
    [InlineData("subset", "out")]
    public void AFileNameThatIsNoFontFormatNeedsFormat(string command, string output)
    {
        _tool.Copy("../fonts/NotoSans-Regular.ttf", "x.ttf");
        string[] args = command == "subset" ? ["font", command, "x.ttf", "--text", "abc", "-o", output] : ["font", command, "x.ttf", "-o", output];

        ToolRun refused = _tool.Run(args);

        Assert.Equal(ExitCodes.Usage, refused.Code);
        Assert.Contains("--format", refused.Error, StringComparison.Ordinal);
        Assert.Single(Directory.GetFiles(_tool.Folder));

        Succeeded([.. args, "--format", "woff2"]);
    }

    [Fact]
    public void AnInputsExtensionThatIsNoFontFormatNeedsFormat()
    {
        _tool.Copy("fuzz/eot-seeds/noto-mtx.eot", "a.eot");

        Assert.Equal(ExitCodes.Usage, _tool.Run("font", "convert", "a.eot", "-o", "out/{name}.{ext}").Code);

        Succeeded("font", "convert", "a.eot", "-o", "out/");
        Succeeded("font", "convert", "a.eot", "--in-place");
    }

    [Fact]
    public void AnEmbeddedOpenTypeFontIsUnwrapped()
    {
        _tool.Copy("fuzz/eot-seeds/noto-mtx.eot", "a.eot");

        Succeeded("font", "convert", "a.eot", "-o", "a.ttf");

        Assert.Equal(0x00010000u, Magic("a.ttf"));
    }

    [Fact]
    public void FramesJoinReadsWhatTheOtherCommandsRead()
    {
        const string Svg = """<svg xmlns="http://www.w3.org/2000/svg" width="4" height="4"><rect width="4" height="4" fill="red"/></svg>""";
        File.WriteAllText(_tool.PathOf("a.svg"), Svg);
        File.WriteAllText(_tool.PathOf("b.svg"), Svg);

        Succeeded("frames", "join", "a.svg", "b.svg", "-o", "x.gif");
    }

    [Theory]
    [InlineData("text")]
    [InlineData("math")]
    [InlineData("kinds")]
    [InlineData("bounds")]
    public void TexPairCountsAgreeWithShaping(string name)
    {
        _tool.Copy($"fuzz/tfm-seeds/{name}.tfm", "f.tfm");
        TexFontMetrics metrics = TexFontMetrics.Load(File.ReadAllBytes(_tool.PathOf("f.tfm")));
        byte[] codes = [.. Enumerable.Range(0, 256).Where(c => metrics.HasCharacter((byte)c)).Select(c => (byte)c)];
        int ligatures = 0, kerns = 0;
        foreach (byte left in codes)
        {
            foreach (byte right in codes)
            {
                TexShapedRun run = metrics.Shape([left, right], TexBoundaries.None);
                if (run.Characters.Length != 2 || run.Characters[0].Code != left || run.Characters[1].Code != right)
                {
                    ligatures++;
                }
                else if (run.Characters[0].Kern.Raw != 0)
                {
                    kerns++;
                }
            }
        }

        Assert.Equal((ligatures, kerns), Pairs("f.tfm"));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void TexPairsAreCountedWithoutShapingEveryPair()
    {
        File.WriteAllBytes(_tool.PathOf("long.tfm"), LongProgram(30000));
        Stopwatch clock = Stopwatch.StartNew();

        (int Ligatures, int Kerns) pairs = Pairs("long.tfm");

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"Took {clock.Elapsed}.");
        Assert.Equal((256 * 15, 256), pairs);
    }

    // 256 characters that share one program: many kerns with the last character, then a ligature for each of the first 15
    // that puts in the next code.
    private static byte[] LongProgram(int padding)
    {
        const int Characters = 256, Chain = 15;
        int steps = padding + Chain;
        int[] lengths = [0, 2, 0, Characters - 1, 2, 1, 1, 1, steps, 1, 0, 0];
        int words = 6 + 2 + Characters + 2 + 1 + 1 + 1 + steps + 1;
        lengths[0] = words;
        byte[] tfm = new byte[4 * words];
        for (int i = 0; i < 12; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(tfm.AsSpan(2 * i), (ushort)lengths[i]);
        }

        int at = 24;
        BinaryPrimitives.WriteInt32BigEndian(tfm.AsSpan(at + 4), 10 << 20); // design size
        at += 8;
        for (int c = 0; c < Characters; c++, at += 4)
        {
            (tfm[at], tfm[at + 2]) = (1, 1); // width 1, with a program starting at step 0
        }

        BinaryPrimitives.WriteInt32BigEndian(tfm.AsSpan(at + 4), 1 << 19); // widths: 0, 0.5
        at += 8 + 4 + 4 + 4; // height, depth, italic
        for (int i = 0; i < padding; i++, at += 4)
        {
            (tfm[at + 1], tfm[at + 2]) = (255, 128);
        }

        for (int k = 0; k < Chain; k++, at += 4)
        {
            (tfm[at], tfm[at + 1], tfm[at + 2], tfm[at + 3]) = ((byte)(k == Chain - 1 ? 128 : 0), (byte)k, 2, (byte)(k + 1));
        }

        BinaryPrimitives.WriteInt32BigEndian(tfm.AsSpan(at), 1 << 17); // the kern
        return tfm;
    }

    private (int Ligatures, int Kerns) Pairs(string name)
    {
        ToolRun run = _tool.Run("font", "info", name, "--json");
        Assert.True(run.Code == 0, run.Error);
        using JsonDocument json = JsonDocument.Parse(run.Text);
        JsonElement file = json.RootElement.GetProperty("files")[0].GetProperty("tex");
        return (file.GetProperty("ligaturePairs").GetInt32(), file.GetProperty("kernPairs").GetInt32());
    }

    private uint Magic(string name) => BinaryPrimitives.ReadUInt32BigEndian(File.ReadAllBytes(_tool.PathOf(name)));

    private void Succeeded(params string[] args)
    {
        ToolRun run = _tool.Run(args);
        Assert.True(run.Code == 0, run.Error);
    }
}

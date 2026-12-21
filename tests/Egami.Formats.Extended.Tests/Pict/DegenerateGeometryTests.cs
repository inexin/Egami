using Egami.Formats.Extended.MacGraphics;
using Egami.Formats.Extended.Pict;
using Egami.Formats.Extended.QuickDraw;

using Xunit;

namespace Egami.Formats.Extended.Tests.Pict;

// Sizes in a picture are 16-bit: a rect from -32768 to 32767 is 65535 wide, which QuickDraw's 16-bit arithmetic reads as
// -1. Stepping loops that wait for a destination column or an ellipse edge to advance by that width never did, and
// the picture hung. Each loop ends now, and these pictures (also fuzz seeds in tests/images/pict/limits) finish in a
// few seconds at most; a regression fails the test where it once hung.
public class DegenerateGeometryTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    internal static readonly string[] AllNames =
    [
        "stretch-1bit-wrapped-width", "paint-oval-wrapped-height", "frame-oval-wrapped-height",
        "round-rect-wrapped-height", "arc-wrapped-height",
    ];

    public static TheoryData<string> Names() => [.. AllNames];

    internal static byte[] Picture(string name)
    {
        var b = PictBuilder.V2(0, 0, 4, 10);
        switch (name)
        {
            case "stretch-1bit-wrapped-width":
                // An 8 × 1 bitmap whose source rect is 65535 wide, stretched to 10 columns: (short)65535 is -1.
                b.Align().U16(0x0090).U16(1).Rect(0, 0, 1, 8).Rect(0, -32768, 1, 32767).Rect(0, 0, 4, 10).U16(0).U8(0xAA);
                break;
            case "paint-oval-wrapped-height":
                b.U16(0x0051).Rect(-32767, -32768, 1, 32767);
                break;
            case "frame-oval-wrapped-height":
                b.U16(0x0050).Rect(-32767, -32768, 1, 32767);
                break;
            case "round-rect-wrapped-height":
                b.U16(0x000B).Point(20, 20).U16(0x0041).Rect(-32767, -32768, 1, 32767);
                break;
            case "arc-wrapped-height":
                b.U16(0x0061).Rect(-32767, -32768, 1, 32767).U16(10).U16(300);
                break;
            default:
                throw new ArgumentException(name);
        }

        return b.Align().U16(0x00FF).ToArray();
    }

    private static async Task Completes(Action decode)
    {
        Task task = Task.Run(decode);
        Task first = await Task.WhenAny(task, Task.Delay(Patience));
        Assert.Same(task, first);
        await task;
    }

    [Theory]
    [MemberData(nameof(Names))]
    public async Task ThePictureIsDrawnOrRefusedInTime(string name)
    {
        byte[] picture = Picture(name);

        foreach (QuickDrawVersion version in (QuickDrawVersion[])[QuickDrawVersion.MacOS9, QuickDrawVersion.MacRom])
        {
            await Completes(() =>
            {
                Exception? e = Record.Exception(() => PictReader.Decode(picture, new PictDecodeOptions { QuickDraw = version }));
                Assert.True(e is null or InvalidDataException or EndOfStreamException or NotSupportedException, e?.ToString());
            });
        }
    }

    [Fact]
    public async Task AStretchWhoseSourceWrapsNegativeStillEndsAtItsSourceWidth()
    {
        await Completes(() =>
        {
            var groups = Egami.Formats.Extended.QuickDraw.Bits.ColumnGroups(65535, 10);

            Assert.Equal(10, groups.Length);
            Assert.All(groups, g => Assert.InRange(g.end, g.first, 65535));
        });
    }

    [Fact]
    public async Task AValidShrinkIsUnchanged()
    {
        await Completes(() =>
        {
            // 100 columns into 30: every destination column gets some source columns, in order, none twice.
            var groups = Egami.Formats.Extended.QuickDraw.Bits.ColumnGroups(100, 30);
            int next = 0;
            foreach (var (first, end) in groups.Take(29))
            {
                Assert.Equal(next, first);
                Assert.True(end > first);
                next = end;
            }
        });
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void TheSeedFilesAreThesePictures(string name)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "images", "pict", "limits", name + ".pict");

        Assert.Equal(Picture(name), File.ReadAllBytes(path));
    }

    [Fact]
    public async Task EveryFileInTheLimitsFolderFinishesInTime()
    {
        string[] files = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "images", "pict", "limits"), "*.pict");
        Assert.NotEmpty(files);

        foreach (string file in files)
        {
            byte[] data = File.ReadAllBytes(file);
            await Completes(() =>
            {
                Exception? e = Record.Exception(() => PictReader.Decode(data));
                Assert.True(e is null or InvalidDataException or EndOfStreamException or NotSupportedException or LimitExceededException, $"{file}: {e}");
            });
        }
    }
}

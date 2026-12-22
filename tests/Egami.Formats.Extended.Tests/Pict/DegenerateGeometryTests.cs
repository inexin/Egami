using Egami.Formats.Extended.MacGraphics;
using Egami.Formats.Extended.Pict;
using Egami.Formats.Extended.QuickDraw;
using Egami.Pixels;

using Xunit;

namespace Egami.Formats.Extended.Tests.Pict;

// Sizes in a picture are 16-bit: a rect from -32768 to 32767 is 65535 wide, which QuickDraw's 16-bit arithmetic reads as
// -1. Stepping loops that wait for a destination column or an ellipse edge to advance by that width never did, and
// the picture hung. Each loop ends now, and these pictures (also fuzz seeds in tests/images/pict/limits) finish in a
// few seconds at most. Tests that wait on a clock say so with the Timing trait (CI on pull requests leaves those out;
// run them with tools/test.py formats-extended --timing); the others check results and exception types only.
public class DegenerateGeometryTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    internal static readonly string[] AllNames =
    [
        "stretch-1bit-wrapped-width", "paint-oval-wrapped-height", "frame-oval-wrapped-height",
        "round-rect-wrapped-height", "arc-wrapped-height", "matte-aligns-past-the-end",
        "source-rect-far-past-bitmap",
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
            case "matte-aligns-past-the-end":
                {
                    // An uncompressed QuickTime block of 51 bytes: version, matrix, a matte of 1 byte at offset 50. The
                    // word-aligned end of the matte, 52, is past the block.
                    byte[] block = new PictBuilder().U16(0).Zeros(36).U16(0).U16(1).Rect(0, 0, 0, 0).U8(0).ToArray();
                    b.U16(0x8201).U16(0).U16(block.Length).Bytes(block).Align();
                    break;
                }

            case "source-rect-far-past-bitmap":
                // An 8 × 1 bitmap whose source rect starts 32768 rows above it and as far to its left.
                b.U16(0x0090).U16(1).Rect(0, 0, 1, 8).Rect(-32768, -32768, 1, -28161).Rect(0, 0, 4, 10).U16(0).U8(0x91);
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

    [Trait("Category", "Timing")]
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

    // The source rows and columns with nothing to read were walked again for every destination pixel: seconds for a
    // hundred bytes of picture. The bound is far above what drawing it takes and well below what that walk took.
    [Trait("Category", "Timing")]
    [Fact]
    public async Task ASourceRectFarPastItsBitmapIsDrawnInTime()
    {
        var b = PictBuilder.V2(0, 0, 500, 500);
        b.U16(0x0090).U16(1).Rect(0, 0, 1, 8).Rect(-32768, -32768, 1, 32767).Rect(0, 0, 500, 500).U16(0).U8(0x91);
        byte[] picture = b.Align().U16(0x00FF).ToArray();

        var watch = System.Diagnostics.Stopwatch.StartNew();
        await Completes(() => PictReader.Decode(picture));

        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(1));
    }

    [Trait("Category", "Timing")]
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
    public void AValidShrinkIsUnchanged()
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
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void TheSeedFilesAreThesePictures(string name)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "images", "pict", "limits", name + ".pict");

        Assert.Equal(Picture(name), File.ReadAllBytes(path));
    }

    [Trait("Category", "Timing")]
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

    // The general shrink of ColumnGroups as ClassicMac wrote it: no bound but the destination width, so the last group
    // ends at the column that reaches it (the ROM's fraction is rounded down, which can put that past the source width).
    private static (int first, int end)[] ReferenceShrink(int srcWidth, int dstWidth)
    {
        int fraction = FixedMath.FixRatio((short)dstWidth, (short)srcWidth) & 0xFFFF;
        var result = new (int first, int end)[dstWidth];
        int current = 0, start = 0;
        for (int i = 0; current < dstWidth; i++)
        {
            int d = (int)(((fraction >> 1) + (long)i * fraction) >> 16);
            if (d == current)
            {
                continue;
            }

            result[current] = (start, i);
            current = d;
            start = i;
        }

        return result;
    }

    [Fact]
    public void TheLastDestinationColumnOfAShrinkKeepsItsSourceColumns()
    {
        Assert.Equal(new[] { (0, 2), (2, 3) }, Egami.Formats.Extended.QuickDraw.Bits.ColumnGroups(3, 2));
        Assert.Equal(3, Egami.Formats.Extended.QuickDraw.Bits.ColumnGroups(5, 3).Count(g => g.end > g.first));
    }

    [Fact]
    public void EveryValidShrinkGivesTheGroupsClassicMacGave()
    {
        int checkedPairs = 0;
        for (int src = 2; src <= 300; src++)
        {
            for (int dst = 1; dst < src; dst++)
            {
                int fraction = FixedMath.FixRatio((short)dst, (short)src) & 0xFFFF;
                if (fraction is 0x8000 or 0x4000 or 0xC000)
                {
                    continue;                                  // the three fast paths
                }

                Assert.Equal(ReferenceShrink(src, dst), Egami.Formats.Extended.QuickDraw.Bits.ColumnGroups(src, dst));
                checkedPairs++;
            }
        }

        foreach (int src in new[] { 1000, 4096, 30000, 32767 })
        {
            foreach (int dst in new[] { 1, 2, 7, 333, 999 })
            {
                Assert.Equal(ReferenceShrink(src, dst), Egami.Formats.Extended.QuickDraw.Bits.ColumnGroups(src, dst));
                checkedPairs++;
            }
        }

        Assert.True(checkedPairs > 40000);
    }

    [Trait("Category", "Timing")]
    [Fact]
    public async Task AShrinkWhoseFractionWrapsToZeroEndsAndKeepsWhatItCan()
    {
        await Completes(() =>
        {
            // (short)65535 is -1: FixRatio(10, -1) is 0xFFF60000, whose low 16 bits are 0.
            var groups = Egami.Formats.Extended.QuickDraw.Bits.ColumnGroups(65535, 10);

            Assert.Equal(10, groups.Length);
        });
    }

    [Fact]
    public void AMatteThatAlignsPastTheBlockIsSkippedNotAnOutOfRangePosition()
    {
        var bitmap = PictReader.Decode(Picture("matte-aligns-past-the-end"));

        Assert.Equal((10, 4), (bitmap.Width, bitmap.Height));
    }

    [Fact]
    public void AReaderPositionPastTheEndIsTruncatedInput()
    {
        var reader = new BigEndianReader(new byte[4]);

        reader.Position = 4;
        Assert.Throws<EndOfStreamException>(() => reader.Position = 5);
        Assert.Throws<EndOfStreamException>(() => reader.Position = -1);
    }

    [Fact]
    public void AnImageDescriptionSizeThatWrapsTheDataStartIsRefused()
    {
        // idSize 0x7FFFFFF0 puts the data start at p + idSize, which wraps a 32-bit int negative.
        byte[] opcode = QuickTimeTests.QuickTimeOpcode("raw ", 1, 1, 32, new byte[4]);
        byte[] picture = PictBuilder.V2(0, 0, 4, 10).Bytes(opcode).Align().U16(0x00FF).ToArray();
        int id = picture.AsSpan().IndexOf("raw "u8) - 4;
        picture[id] = 0x7F;
        picture[id + 1] = 0xFF;
        picture[id + 2] = 0xFF;
        picture[id + 3] = 0xF0;

        Exception? e = Record.Exception(() => PictReader.Decode(picture));

        Assert.True(e is null or InvalidDataException or EndOfStreamException, e?.ToString());
    }

    [Fact]
    public void MutatedPicturesLoadOrFailWithADocumentedError()
    {
        var seeds = new List<byte[]>();
        string folder = Path.Combine(AppContext.BaseDirectory, "images", "pict");
        seeds.AddRange(Directory.GetFiles(folder, "*.pict", SearchOption.AllDirectories)
            .Where(f => !f.Contains("golden", StringComparison.Ordinal)).Select(f => File.ReadAllBytes(f)));
        seeds.AddRange(HeaderSizedAllocationTests.AllNames.Select(HeaderSizedAllocationTests.Picture));
        seeds.AddRange(AllNames.Select(Picture));
        Assert.True(seeds.Count > 20);

        var context = EgamiContext.Default.WithPict() with
        {
            Limits = SafetyLimits.Default with { MaxPixels = 1 << 22, MaxTotalBytes = 64 << 20 },
        };
        var random = new Random(664);
        var failures = new List<string>();

        foreach (byte[] seed in seeds)
        {
            for (int round = 0; round < 150; round++)
            {
                byte[] data = (byte[])seed.Clone();
                int edits = 1 + random.Next(4);
                for (int k = 0; k < edits && data.Length > 0; k++)
                {
                    int at = random.Next(data.Length);
                    data[at] = random.Next(3) switch { 0 => 0, 1 => 0xFF, _ => (byte)random.Next(256) };
                }

                if (random.Next(5) == 0)
                {
                    data = data[..random.Next(data.Length + 1)];
                }

                Exception? e = Record.Exception(() => Raster.Load<Egami.Pixels.Rgba8>(data, context));
                // Success, corrupt data, a limit, or the documented "not this format / not a depth QuickDraw has": anything else
                // (an out-of-range position, an overflow, an index) is a bug.
                if (e is not (null or CorruptDataException or LimitExceededException or UnsupportedFormatException or NotSupportedException))
                {
                    failures.Add($"{e.GetType().Name}: {e.Message} ({Convert.ToHexString(data.AsSpan(0, Math.Min(data.Length, 64)))})");
                }
            }
        }


        Assert.True(failures.Count == 0, string.Join('\n', failures.Distinct().Take(10)));
    }
}

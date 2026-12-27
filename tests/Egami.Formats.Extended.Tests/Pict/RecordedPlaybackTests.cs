using Egami.Formats.Extended.Pict;
using Egami.Formats.Extended.QuickDraw;
using Egami.Pixels;

using static Egami.Formats.Extended.Tests.Pict.TestFont;

namespace Egami.Formats.Extended.Tests.Pict;

/// <summary>A picture drawn into a port that is recording one is recorded with it.</summary>
public class RecordedPlaybackTests
{
    private static readonly Rect Frame = new(0, 0, 80, 60);

    private static FontLibrary Library()
    {
        var library = new FontLibrary();
        library.AddFont((400 * 128) + 9, Build(3, 2, 0, 1, [new Glyph('A', 3, 0, "##", "##", "##")],
            missing: new Glyph('\0', 2, 0, "#", "#", "#")));
        return library;
    }

    private static QuickDrawPort Port(QuickDrawVersion version) =>
        new(80, 60, new QuickDrawOptions { Version = version, Fonts = Library() });

    private static byte[] Record(QuickDrawVersion version, Action<QuickDrawPort> draw)
    {
        QuickDrawPort port = Port(version);
        using var recorder = PictureRecorder.Open(port, Frame);
        port.Clip = QuickDrawRegion.FromRect(Frame);
        draw(port);
        return recorder.Close();
    }

    private static void Draw(string what, QuickDrawPort port)
    {
        port.ForeColor = new Rgba8(200, 30, 30, 255);
        switch (what)
        {
            case "rect":
                port.DrawRect(QuickDrawVerb.Paint, new Rect(3, 4, 30, 20));
                break;
            case "round rect":
                port.DrawRoundRect(QuickDrawVerb.Frame, new Rect(3, 4, 40, 30), 12, 8);
                break;
            case "oval":
                port.DrawOval(QuickDrawVerb.Paint, new Rect(3, 4, 40, 30));
                break;
            case "arc":
                port.DrawArc(QuickDrawVerb.Paint, new Rect(3, 4, 40, 30), 45, 200);
                break;
            case "polygon":
                port.DrawPolygon(QuickDrawVerb.Paint, [new Point(3, 3), new Point(50, 10), new Point(20, 50)]);
                break;
            case "region":
                port.DrawRegion(QuickDrawVerb.Paint,
                    QuickDrawRegion.FromRect(new Rect(3, 3, 20, 20)).Union(QuickDrawRegion.FromOval(new Rect(15, 15, 30, 30))));
                break;
            case "line":
                port.MoveTo(2, 2);
                port.LineTo(60, 50);
                break;
            case "bits":
                port.CopyBitMap([0xF0, 0x0F, 0xAA, 0x55], 2, new Rect(0, 0, 16, 2), new Rect(0, 0, 16, 2), new Rect(5, 5, 48, 20),
                    TransferMode.SrcCopy);
                break;
            case "text":
                port.TextFont = 400;
                port.TextSize = 9;
                port.MoveTo(5, 20);
                port.DrawString("AAA");
                break;
        }
    }

    [Theory]
    [InlineData("rect")]
    [InlineData("round rect")]
    [InlineData("oval")]
    [InlineData("arc")]
    [InlineData("polygon")]
    [InlineData("region")]
    [InlineData("line")]
    [InlineData("bits")]
    [InlineData("text")]
    public void ADrawnPictureIsRecorded(string what)
    {
        foreach (QuickDrawVersion version in (QuickDrawVersion[])[QuickDrawVersion.MacOS9, QuickDrawVersion.MacRom])
        {
            byte[] source = Record(version, port => Draw(what, port));
            QuickDrawPort direct = Port(version);
            direct.DrawPicture(source);
            using Raster<Rgba8> expected = direct.ToRaster<Rgba8>();

            byte[] copy = Record(version, port => port.DrawPicture(source));

            QuickDrawPort replay = Port(version);
            replay.DrawPicture(copy);
            using Raster<Rgba8> actual = replay.ToRaster<Rgba8>();
            bool drew = false;
            for (int y = 0; y < expected.Height; y++)
            {
                Assert.True(expected.Row(y).SequenceEqual(actual.Row(y)), $"{version}, row {y}.");
                drew |= expected.Row(y).ContainsAnyExcept(default(Rgba8));
            }

            Assert.True(drew);
        }
    }
}

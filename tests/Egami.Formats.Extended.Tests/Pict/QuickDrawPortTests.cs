using Egami.Formats.Extended.MacGraphics;
using Egami.Formats.Extended.Pict;
using Egami.Formats.Extended.QuickDraw;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.Pict;

/// <summary>The public port: it draws what the engine draws, records what it draws, and refuses what QuickDraw cannot hold.</summary>
public class QuickDrawPortTests
{
    private static readonly Rgba8 Red = new(220, 20, 20, 255), Blue = new(10, 20, 230, 255), Black = new(0, 0, 0, 255);

    [Theory]
    [InlineData(32000, 0, 32000, 0, 767, 100)]
    [InlineData(0, 32767, 0, 32767, 1000, 0)]
    public void PortRectEndsAtTheLast16BitCoordinate(int originX, int originY, int x, int y, int width, int height)
    {
        var port = new QuickDrawPort(1000, 100);
        port.SetOrigin(originX, originY);

        Assert.Equal(new Rect(x, y, width, height), port.PortRect);
        var picture = PictBuilder.V2(0, 0, 4, 4).U16(0x00FF).ToArray();
        port.DrawPicture(picture);
    }

    private static void Draw(QuickDrawPort p)
    {
        p.DrawRect(QuickDrawVerb.Erase, p.PortRect);
        p.ForeColor = Red;
        p.DrawRoundRect(QuickDrawVerb.Paint, new Rect(5, 5, 50, 30), 12, 8);
        p.ForeColor = Blue;
        p.PenSize = new Size(2, 3);
        p.DrawOval(QuickDrawVerb.Frame, new Rect(20, 15, 60, 40));
        p.PenPattern = QuickDrawPattern.Gray;
        p.DrawArc(QuickDrawVerb.Paint, new Rect(40, 40, 50, 50), 45, 120);
        p.DrawArc(QuickDrawVerb.Invert, new Rect(10, 50, 30, 30), 0, 180);
        p.DrawPolygon(QuickDrawVerb.Fill, [new Point(60, 10), new Point(95, 30), new Point(80, 55)], QuickDrawPattern.DarkGray);
        p.DrawPolygon(QuickDrawVerb.Frame, [new Point(2, 90), new Point(40, 70), new Point(70, 92)]);
        p.DrawRegion(QuickDrawVerb.Paint, QuickDrawRegion.FromRect(new Rect(70, 70, 20, 20)).Union(QuickDrawRegion.FromOval(new Rect(80, 60, 15, 30))));
        p.PenNormal();
        p.MoveTo(0, 99);
        p.LineTo(99, 0);
        p.Move(3, 3);
        p.Line(10, 0);
    }

    private static void AssertSame(Raster<Rgba8> expected, Raster<Rgba8> actual)
    {
        Assert.Equal((expected.Width, expected.Height), (actual.Width, actual.Height));
        for (int y = 0; y < expected.Height; y++)
        {
            Assert.True(expected.Row(y).SequenceEqual(actual.Row(y)), $"row {y} differs");
        }
    }

    [Theory]
    [InlineData(QuickDrawVersion.MacOS9)]
    [InlineData(QuickDrawVersion.MacRom)]
    public void Recording_what_the_port_draws_plays_back_as_what_it_drew(QuickDrawVersion version)
    {
        var options = new QuickDrawOptions { Version = version };
        var direct = new QuickDrawPort(100, 100, options);
        Draw(direct);

        var recording = new QuickDrawPort(100, 100, options);
        using var recorder = PictureRecorder.Open(recording, recording.PortRect);
        Draw(recording);
        byte[] picture = recorder.Close();

        using Raster<Rgba8> played = Raster.Load<Rgba8>(picture, PictFormat.Info);
        using Raster<Rgba8> expected = direct.ToRaster();
        AssertSame(expected, played);
        using Raster<Rgba8> blank = recording.ToRaster();
        Assert.All(Enumerable.Range(0, 100), y => Assert.All(blank.Row(y).ToArray(), p => Assert.Equal(default, p)));
    }

    [Fact]
    public void Drawing_a_recorded_picture_into_another_port_draws_it()
    {
        var source = new QuickDrawPort(100, 100);
        using var recorder = PictureRecorder.OpenWithResolution(source, source.PortRect);
        Draw(source);
        byte[] picture = recorder.Close(fileHeader: true);

        var target = new QuickDrawPort(100, 100);
        target.DrawPicture(picture);
        var scaled = new QuickDrawPort(200, 200);
        scaled.DrawPicture(picture, new Rect(0, 0, 200, 200));

        using Raster<Rgba8> expected = Raster.Load<Rgba8>(picture, PictFormat.Info);
        using Raster<Rgba8> drawn = target.ToRaster();
        AssertSame(expected, drawn);
        Assert.Equal(Red, scaled.ToRaster().Row(30)[30]);
    }

    [Fact]
    public void A_damaged_picture_is_corrupt_data()
    {
        var port = new QuickDrawPort(10, 10);
        byte[] picture = new QuickDrawPort(10, 10).Record(p => p.DrawRect(QuickDrawVerb.Paint, new Rect(1, 1, 5, 5)));

        Assert.Throws<CorruptDataException>(() => port.DrawPicture(picture.AsMemory(0, picture.Length - 3)));
        Assert.Throws<CorruptDataException>(() => port.DrawPicture(new byte[40]));
    }

    [Fact]
    public void Colors_round_trip_and_ignore_alpha()
    {
        var port = new QuickDrawPort(4, 4);
        port.ForeColor = new Rgba8(1, 2, 3, 7);
        port.BackColor = new Rgba8(250, 251, 252, 0);
        port.OpColor = new Rgba8(9, 9, 9, 9);
        port.HiliteColor = new Rgba8(100, 110, 120, 1);

        Assert.Equal(new Rgba8(1, 2, 3, 255), port.ForeColor);
        Assert.Equal(new Rgba8(250, 251, 252, 255), port.BackColor);
        Assert.Equal(new Rgba8(9, 9, 9, 255), port.OpColor);
        Assert.Equal(new Rgba8(100, 110, 120, 255), port.HiliteColor);
    }

    [Fact]
    public void A_port_starts_from_a_raster_and_gives_any_pixel_type_back()
    {
        using Raster<Rgba8> start = Raster.Create<Rgba8>(6, 4);
        start.Row(1)[2] = Red;

        var port = QuickDrawPort.FromRaster(start);
        port.ForeColor = Blue;
        port.DrawRect(QuickDrawVerb.Paint, new Rect(0, 3, 6, 1));

        using Raster<Rgba8> rgba = port.ToRaster();
        using Raster<Rgb8> rgb = port.ToRaster<Rgb8>();
        Assert.Equal(Red, rgba.Row(1)[2]);
        Assert.Equal(Blue, rgba.Row(3)[0]);
        Assert.Equal(new Rgb8(10, 20, 230), rgb.Row(3)[5]);
        Assert.Equal(default, start.Row(3)[0]);                                    // the source is not changed
    }

    [Fact]
    public void CopyBits_scales_an_image_and_CopyBitMap_colors_a_bitmap()
    {
        using Raster<Rgba8> image = Raster.Create<Rgba8>(2, 2);
        image.Row(0).Fill(Red);
        image.Row(1).Fill(Blue);
        var port = new QuickDrawPort(8, 8);
        port.CopyBits(image, new Rect(0, 0, 2, 2), new Rect(0, 0, 4, 4), TransferMode.SrcCopy);
        port.ForeColor = Black;
        port.BackColor = new Rgba8(255, 255, 0, 255);
        port.CopyBitMap(new byte[] { 0b1010_0000, 0, 0b0101_0000, 0 }, 2, new Rect(0, 0, 4, 2), new Rect(0, 0, 4, 2), new Rect(4, 4, 4, 2), TransferMode.SrcCopy);

        using Raster<Rgba8> result = port.ToRaster();
        Assert.Equal(Red, result.Row(0)[3]);
        Assert.Equal(Blue, result.Row(3)[0]);
        Assert.Equal(Black, result.Row(4)[4]);
        Assert.Equal(new Rgba8(255, 255, 0, 255), result.Row(4)[5]);
    }

    [Fact]
    public void Text_without_fonts_draws_nothing_and_has_no_metrics()
    {
        var port = new QuickDrawPort(30, 20);
        port.TextFont = 3;
        port.TextSize = 12;
        port.TextFace = QuickDrawStyle.Bold | QuickDrawStyle.Italic;
        port.TextMode = TransferMode.SrcOr;
        port.MoveTo(2, 12);
        port.DrawString("Hi");
        port.DrawText("é"u8);

        Assert.Equal(default, port.GetFontInfo());
        Assert.Equal(0, port.StringWidth("Hi"));
        using Raster<Rgba8> result = port.ToRaster();
        Assert.All(Enumerable.Range(0, 20), y => Assert.All(result.Row(y).ToArray(), p => Assert.Equal(default, p)));
    }

    [Fact]
    public void Regions_combine_like_sets()
    {
        var a = QuickDrawRegion.FromRect(new Rect(0, 0, 10, 10));
        var b = QuickDrawRegion.FromRect(new Rect(5, 5, 10, 10));

        Assert.Equal(new Rect(0, 0, 15, 15), a.Union(b).Bounds);
        Assert.Equal(new Rect(5, 5, 5, 5), a.Intersect(b).Bounds);
        Assert.True(a.Difference(b).Contains(new Point(1, 1)));
        Assert.False(a.Difference(b).Contains(new Point(7, 7)));
        Assert.False(a.Xor(b).Contains(new Point(7, 7)));
        Assert.True(a.Xor(b).Contains(new Point(12, 12)));
        Assert.Equal(new Rect(3, 4, 10, 10), a.Offset(3, 4).Bounds);
        Assert.Equal(new Rect(2, 2, 6, 6), a.Inset(2, 2).Bounds);
        Assert.True(QuickDrawRegion.Empty.IsEmpty);
        Assert.True(QuickDrawRegion.FromPolygon([new Point(0, 0), new Point(10, 0), new Point(5, 9)]).Contains(new Point(5, 3)));
        Assert.False(QuickDrawRegion.FromOval(new Rect(0, 0, 20, 20)).Contains(new Point(0, 0)));
    }

    [Fact]
    public void The_clip_confines_drawing()
    {
        var port = new QuickDrawPort(20, 20);
        port.Clip = QuickDrawRegion.FromRect(new Rect(5, 5, 5, 5));
        port.ForeColor = Red;
        port.DrawRect(QuickDrawVerb.Paint, port.PortRect);

        using Raster<Rgba8> result = port.ToRaster();
        Assert.Equal(default, result.Row(4)[5]);
        Assert.Equal(Red, result.Row(5)[5]);
        Assert.Equal(new Rect(5, 5, 5, 5), port.Clip!.Bounds);
        port.Clip = null;
        Assert.Null(port.Clip);
    }

    [Fact]
    public void Origin_moves_the_local_coordinates()
    {
        var port = new QuickDrawPort(20, 20);
        port.SetOrigin(-10, -10);
        port.ForeColor = Red;
        port.DrawRect(QuickDrawVerb.Paint, new Rect(-10, -10, 2, 2));

        Assert.Equal(new Rect(-10, -10, 20, 20), port.PortRect);
        Assert.Equal(Red, port.ToRaster().Row(0)[0]);
    }

    [Fact]
    public void Arguments_outside_QuickDraws_ranges_are_refused()
    {
        var port = new QuickDrawPort(10, 10);

        Assert.Throws<ArgumentOutOfRangeException>(() => new QuickDrawPort(0, 5));
        Assert.Throws<ArgumentOutOfRangeException>(() => new QuickDrawPort(5, 32768));
        Assert.Throws<LimitExceededException>(() => new QuickDrawPort(32767, 32767));
        Assert.Throws<ArgumentOutOfRangeException>(() => port.DrawRect(QuickDrawVerb.Paint, new Rect(0, 0, 40000, 1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => port.DrawRect(QuickDrawVerb.Paint, new Rect(-40000, 0, 1, 1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => port.DrawRect(QuickDrawVerb.Paint, new Rect(0, 0, -1, 1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => port.DrawRect(QuickDrawVerb.Paint, new Rect(int.MaxValue, 0, 5, 5)));
        Assert.Throws<ArgumentOutOfRangeException>(() => port.DrawRect((QuickDrawVerb)9, new Rect(0, 0, 1, 1)));
        Assert.Throws<ArgumentNullException>(() => port.DrawOval(QuickDrawVerb.Fill, new Rect(0, 0, 1, 1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => port.DrawRoundRect(QuickDrawVerb.Frame, new Rect(0, 0, 5, 5), -1, 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => port.DrawArc(QuickDrawVerb.Frame, new Rect(0, 0, 5, 5), 40000, 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => port.DrawPolygon(QuickDrawVerb.Paint, [new Point(0, 0), new Point(70000, 0), new Point(1, 1)]));
        Assert.Throws<ArgumentOutOfRangeException>(() => port.DrawPolygon(QuickDrawVerb.Paint, [.. Enumerable.Repeat(new Point(1, 1), 16001)]));
        Assert.Throws<ArgumentNullException>(() => port.DrawPolygon(QuickDrawVerb.Paint, null!));
        Assert.Throws<ArgumentNullException>(() => port.DrawRegion(QuickDrawVerb.Paint, null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => port.MoveTo(40000, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => port.LineTo(0, -40000));
        Assert.Throws<ArgumentOutOfRangeException>(() => port.SetOrigin(70000, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => port.PenSize = new Size(-1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => port.TextSize = 40000);
        Assert.Throws<ArgumentOutOfRangeException>(() => port.TextFont = -1);
        Assert.Throws<ArgumentNullException>(() => port.PenPattern = null!);
        Assert.Throws<ArgumentNullException>(() => port.DrawString(null!));
        Assert.Throws<ArgumentNullException>(() => port.CopyBits(null!, default, default, TransferMode.SrcCopy));
        Assert.Throws<ArgumentOutOfRangeException>(() => port.PicComment(70000, []));
        Assert.Throws<ArgumentOutOfRangeException>(() => port.PicComment(1, new byte[32001]));
        Assert.Throws<ArgumentOutOfRangeException>(() => QuickDrawRegion.FromRect(new Rect(0, 0, 70000, 1)));
        port.MoveTo(32767, 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => port.Move(1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => port.Line(int.MaxValue, 0));
    }

    [Fact]
    public void A_recorder_opens_once_closes_once_and_disposing_abandons_it()
    {
        var port = new QuickDrawPort(10, 10);
        var recorder = PictureRecorder.Open(port, port.PortRect);

        Assert.True(recorder.IsOpen);
        Assert.Throws<InvalidOperationException>(() => PictureRecorder.Open(port, port.PortRect));
        recorder.Dispose();
        Assert.False(recorder.IsOpen);
        Assert.Throws<InvalidOperationException>(() => recorder.Close());
        port.ForeColor = Red;
        port.DrawRect(QuickDrawVerb.Paint, port.PortRect);                          // the pen shows again
        Assert.Equal(Red, port.ToRaster().Row(0)[0]);

        using var second = PictureRecorder.Open(port, port.PortRect);
        Assert.NotEmpty(second.Close());
        Assert.Throws<InvalidOperationException>(() => second.Close());
        Assert.Throws<ArgumentNullException>(() => PictureRecorder.Open(null!, default));
        Assert.Throws<ArgumentOutOfRangeException>(() => PictureRecorder.OpenWithResolution(port, port.PortRect, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => PictureRecorder.OpenWithResolution(port, port.PortRect, 72, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => PictureRecorder.OpenWithResolution(port, port.PortRect, 1e9));
    }

    [Fact]
    public void Close_to_a_stream_writes_a_file_with_its_header()
    {
        var port = new QuickDrawPort(10, 10);
        using var recorder = PictureRecorder.Open(port, port.PortRect);
        port.ShowPen();
        port.ForeColor = Red;
        port.DrawRect(QuickDrawVerb.Paint, new Rect(0, 0, 5, 5));
        using var ms = new MemoryStream();
        recorder.Close(ms);

        Assert.Equal(PictHeader.FileHeaderSize, ms.ToArray().AsSpan(0, 512).Length);
        using Raster<Rgba8> back = Raster.Load<Rgba8>(ms.ToArray(), PictFormat.Info);
        Assert.Equal((10, 10), (back.Width, back.Height));
    }

    [Fact]
    public void Recording_refuses_what_a_picture_cannot_hold()
    {
        var port = new QuickDrawPort(8000, 4);
        using Raster<Rgba8> wide = Raster.Create<Rgba8>(5000, 2);
        using var recorder = PictureRecorder.Open(port, port.PortRect);

        // 5,000 32-bit pixels are 20,000 bytes: a pixel row of a picture is at most 16,382.
        Assert.Throws<NotSupportedException>(() => port.CopyBits(wide, new Rect(0, 0, 5000, 2), new Rect(0, 0, 5000, 2), TransferMode.SrcCopy));
        port.CopyBits(wide, new Rect(0, 0, 4000, 2), new Rect(0, 0, 4000, 2), TransferMode.SrcCopy);
        port.PicComment(5, new byte[32000]);
        Assert.NotEmpty(recorder.Close());
    }

    [Fact]
    public void A_region_too_complex_to_store_is_refused_when_recorded()
    {
        var port = new QuickDrawPort(300, 300);
        QuickDrawRegion comb = QuickDrawRegion.Empty;
        for (int y = 0; y < 290; y += 2)
        {
            for (int x = 0; x < 290; x += 4)
            {
                comb = comb.Union(QuickDrawRegion.FromRect(new Rect(x + (y % 4), y, 1, 1)));
            }
        }

        using var recorder = PictureRecorder.Open(port, port.PortRect);
        Assert.Throws<NotSupportedException>(() => port.DrawRegion(QuickDrawVerb.Paint, comb));
    }

    [Fact]
    public void The_public_port_does_not_use_the_PICT_reader()
    {
        string source = Path.Combine(FindRoot(), "src", "Egami.Formats.Extended", "QuickDraw");
        foreach (string name in new[] { "QuickDrawPort.cs", "QuickDrawRegion.cs", "QuickDrawOptions.cs", "QuickDrawPattern.cs", "TransferMode.cs" })
        {
            string text = File.ReadAllText(Path.Combine(source, name));
            Assert.DoesNotMatch(@"\bPictReader\b|\bPictDecodeOptions\b|Egami\.Formats\.Extended\.Pict\b|\bPictFormat\b", System.Text.RegularExpressions.Regex.Replace(text, @"///.*", ""));
        }
    }

    private static string FindRoot()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Egami.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new DirectoryNotFoundException("Egami.slnx not found above the test output.");
    }
}

internal static class PortTestExtensions
{
    /// <summary>Records what <paramref name="draw"/> does on a port as a picture.</summary>
    public static byte[] Record(this QuickDrawPort port, Action<QuickDrawPort> draw)
    {
        using var recorder = PictureRecorder.Open(port, port.PortRect);
        draw(port);
        return recorder.Close();
    }
}

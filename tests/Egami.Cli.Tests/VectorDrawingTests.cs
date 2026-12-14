using Egami.Cli.Host;
using Egami.Pixels;

namespace Egami.Cli.Tests;

/// <summary>OpenDocument and CorelDRAW drawings as inputs: <c>--page N</c> picks the page and <c>--dpi</c> the resolution.</summary>
public sealed class VectorDrawingTests : IDisposable
{
    // Two 100 mm x 50 mm pages: the first red, the second blue.
    private const string Drawing =
        "<?xml version='1.0' encoding='UTF-8'?>"
        + "<office:document xmlns:office='urn:oasis:names:tc:opendocument:xmlns:office:1.0' xmlns:style='urn:oasis:names:tc:opendocument:xmlns:style:1.0' "
        + "xmlns:draw='urn:oasis:names:tc:opendocument:xmlns:drawing:1.0' xmlns:fo='urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0' "
        + "xmlns:svg='urn:oasis:names:tc:opendocument:xmlns:svg-compatible:1.0' office:version='1.3' office:mimetype='application/vnd.oasis.opendocument.graphics'>"
        + "<office:automatic-styles><style:page-layout style:name='PM1'><style:page-layout-properties fo:page-width='100mm' fo:page-height='50mm'/></style:page-layout>"
        + "<style:style style:name='red' style:family='graphic'><style:graphic-properties draw:fill='solid' draw:fill-color='#ff0000' draw:stroke='none'/></style:style>"
        + "<style:style style:name='blue' style:family='graphic'><style:graphic-properties draw:fill='solid' draw:fill-color='#0000ff' draw:stroke='none'/></style:style>"
        + "</office:automatic-styles>"
        + "<office:master-styles><style:master-page style:name='Default' style:page-layout-name='PM1'/></office:master-styles>"
        + "<office:body><office:drawing>"
        + "<draw:page draw:name='one' draw:master-page-name='Default'><draw:rect draw:style-name='red' svg:width='100mm' svg:height='50mm'/></draw:page>"
        + "<draw:page draw:name='two' draw:master-page-name='Default'><draw:rect draw:style-name='blue' svg:width='100mm' svg:height='50mm'/></draw:page>"
        + "</office:drawing></office:body></office:document>";

    // A CorelDRAW X3 drawing of one 1 x 0.5 inch page, all red.
    private const string CorelDrawing =
        "UklGRrIBAABDRFJEdnJzbgIAAAAUBUxJU1SQAAAAZG9jIG1jZmdUAAAAAAAAAAAAAAAAAAAAMOADABjwAQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAZmlsZCcAAAABAAAAAAAAAAAAAAABAAAAAAAAAAAAAAAAAAAFAAAAAAAAAAAA/wAATElTVBAAAABwYWdlZmxncwQAAAAAAAEATElTVOwAAABwYWdlZmxncwQAAAAAAAAATElTVNQAAABsYXlyZmxncwQAAAAAAAAATElTVLwAAABsZ29iTElTVLAAAABvYmogbG9kYUAAAABAAAAAAgAAADAAAAA4AAAAAQAAADDgAwDoD/7/AAAAAAAAAAAAAAAAAAAAAAEAAAAUAAAALAAAABQAAAAeAAAATElTVFwAAAB0cmZsdHJmZFAAAABQAAAAAQAAAEwAAAAAAAAAAAAAAAgAAAAAAAAAAAAAAAAA8D8AAAAAAAAAAAAAAACAAf/AAAAAAAAAAAAAAAAAAADwPwAAAACAAe9ADAAAAA==";

    private readonly Tool _tool = new();

    public VectorDrawingTests() => File.WriteAllText(_tool.PathOf("two.fodg"), Drawing);

    public void Dispose() => _tool.Dispose();

    [Fact]
    public void ACorelDrawDrawingConverts()
    {
        File.WriteAllBytes(_tool.PathOf("red.cdr"), Convert.FromBase64String(CorelDrawing));
        Expect(0, _tool.Run("convert", "red.cdr", "--dpi", "100", "-o", "out.png"));
        using Raster<Rgba8> png = Raster.Load<Rgba8>(_tool.PathOf("out.png"));
        Assert.Equal((100, 50), (png.Width, png.Height));
        Assert.Equal(255, png.GetPixel(50, 25).R);
        Assert.Equal(0, png.GetPixel(50, 25).G);
    }

    [Fact]
    public void ACgmConverts()
    {
        // 200 units are 200 pixels at 96 DPI; the fill covers the left half.
        File.WriteAllText(
            _tool.PathOf("half.cgm"),
            "BEGMF 'x'; mfversion 1; BEGPIC 'p'; colrmode direct; vdcext (0,0) (200,200); BEGPICBODY; intstyle solid; "
            + "fillcolr 255 0 0; rect (0,0) (100,200); ENDPIC; ENDMF;");
        Expect(0, _tool.Run("convert", "half.cgm", "-o", "out.png"));
        using Raster<Rgba8> png = Raster.Load<Rgba8>(_tool.PathOf("out.png"));
        Assert.Equal((200, 200), (png.Width, png.Height));
        Assert.Equal(new Rgba8(255, 0, 0, 255), png.GetPixel(50, 100));
        Assert.Equal(0, png.GetPixel(150, 100).A);
    }

    private static void Expect(int code, ToolRun run) => Assert.True(run.Code == code, $"exit {run.Code}: {run.Error}");

    [Theory]
    [InlineData("convert", "two.fodg", "-o", "out.png")]
    [InlineData("run", "two.fodg", "save", "out.png")]
    public void ADrawingConvertsAtNinetySixDpi(params string[] args)
    {
        Expect(0, _tool.Run(args));
        using Raster<Rgba8> png = Raster.Load<Rgba8>(_tool.PathOf("out.png"));
        Assert.Equal(378, png.Width);
        Assert.Equal(189, png.Height);
        Assert.Equal(new Rgba8(255, 0, 0, 255), png.GetPixel(100, 100));
    }

    [Theory]
    [InlineData("convert", "two.fodg", "--page", "2", "--dpi", "25.4", "-o", "out.png")]
    [InlineData("convert", "--dpi=25.4", "two.fodg", "--page=2", "-o", "out.png")]
    [InlineData("run", "two.fodg", "--page", "2", "--dpi", "25.4", "save", "out.png")]
    public void PageAndDpiPickThePageAndItsSize(params string[] args)
    {
        Expect(0, _tool.Run(args));
        using Raster<Rgba8> png = Raster.Load<Rgba8>(_tool.PathOf("out.png"));
        Assert.Equal(100, png.Width);
        Assert.Equal(50, png.Height);
        Assert.Equal(new Rgba8(0, 0, 255, 255), png.GetPixel(50, 25));
    }

    [Fact]
    public void InfoNamesTheFormat()
    {
        ToolRun run = _tool.Run("info", "two.fodg");
        Expect(0, run);
        Assert.Contains("ODG", run.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--page", "0")]
    [InlineData("--page", "x")]
    [InlineData("--dpi", "0")]
    [InlineData("--dpi", "lots")]
    public void BadValuesAreUsageErrors(params string[] options)
    {
        Expect(ExitCodes.Usage, _tool.Run(["convert", "two.fodg", .. options, "-o", "x.png"]));
        Expect(ExitCodes.Usage, _tool.Run(["run", "two.fodg", .. options, "save", "x.png"]));
    }

    [Fact]
    public void APagePastTheEndFails()
    {
        ToolRun run = _tool.Run("convert", "two.fodg", "--page", "3", "-o", "x.png");
        Assert.NotEqual(0, run.Code);
        Assert.False(File.Exists(_tool.PathOf("x.png")));
    }

    [Fact]
    public void OtherInputsIgnoreTheOptions()
    {
        using (Raster<Rgba8> png = Raster.Create(4, 4, Rgba8.White))
        {
            png.Save(_tool.PathOf("white.png"));
        }

        Expect(0, _tool.Run("convert", "white.png", "--page", "2", "--dpi", "300", "-o", "white.bmp"));
        using Raster bmp = Raster.Load(_tool.PathOf("white.bmp"));
        Assert.Equal(4, bmp.Width);
    }

    [Fact]
    public void PageLeavesOtherInputsOfARunWhole()
    {
        // --page picks the drawing's page; an animation run beside it keeps every frame.
        string gif = _tool.Copy("gif/loop-3.gif", "anim.gif");
        using Raster source = Raster.Load(_tool.PathOf(gif));
        Expect(0, _tool.Run("run", "anim.gif", "two.fodg", "--page", "2", "save", "out/{name}.gif"));
        using Raster animation = Raster.Load(_tool.PathOf("out/anim.gif"));
        Assert.Equal(source.FrameCount, animation.FrameCount);
        using Raster<Rgba8> page = Raster.Load<Rgba8>(_tool.PathOf("out/two.gif"));
        Assert.Equal(1, page.FrameCount);
        Rgba8 middle = page.Row(25)[50];
        Assert.True(middle.B > 200 && middle.R < 50, $"page 2 is blue: {middle}");
    }

    [Fact]
    public void BuiltOptions()
    {
        Assert.Null(VectorOptions.Build(null, null));
        Assert.Equal(1..2, VectorOptions.Build("2", null)!.Frames);
        Assert.Equal(150f, VectorOptions.Build(null, "150")!.Dpi);
    }
}

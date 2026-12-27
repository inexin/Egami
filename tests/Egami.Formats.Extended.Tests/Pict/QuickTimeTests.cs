using System.Text;

using Egami;
using Egami.Formats;
using Egami.Formats.Extended.MacGraphics;
using Egami.Formats.Extended.Pict;
using Egami.Formats.Extended.QuickDraw;
using Egami.Formats.Extended.QuickTime;
using Egami.Formats.Png;
using Egami.Pixels;

using Xunit;

namespace Egami.Formats.Extended.Tests.Pict;

// The CompressedQuickTime opcode: image description, matrix placement, fallback skipping, the codec hook, and the
// built-in decompressors on hand-assembled data (the samples in the corpora are checked against ffmpeg separately).
public class QuickTimeTests
{
    private static readonly RgbaColor Red = new(255, 0, 0), Green = new(0, 255, 0), Blue = new(0, 0, 255);

    // 0x8200 block: version, matrix (scale sx/sy, translate tx/ty), no matte, mode, srcRect, no mask, image description.
    internal static byte[] QuickTimeOpcode(string codec, int width, int height, int depth, byte[] data,
        int sx = 1, int sy = 1, int tx = 0, int ty = 0, int clutId = -1, int mode = 64)
    {
        var b = new PictBuilder();
        void L(int v) => b.U16(v >> 16).U16(v & 0xFFFF);
        b.U16(0);
        L(sx << 16);
        L(0);
        L(0);
        L(0);
        L(sy << 16);
        L(0);
        L(tx << 16);
        L(ty << 16);
        L(1 << 30);
        L(0);
        b.Rect(0, 0, 0, 0);                                        // matte size, matte rect
        b.U16(mode).Rect(0, 0, height, width);                          // mode, srcRect
        L(0);
        L(0);                                                     // accuracy, mask size
        L(86);
        b.Bytes(Encoding.ASCII.GetBytes(codec)).Zeros(8).U16(0).U16(0).Zeros(4).Zeros(8);
        b.U16(width).U16(height);
        L(72 << 16);
        L(72 << 16);
        L(data.Length);
        b.U16(1).Zeros(32).U16(depth).U16(clutId);
        b.Bytes(data);
        var block = b.ToArray();
        return new PictBuilder().U16(0x8200).U16(block.Length >> 16).U16(block.Length & 0xFFFF).Bytes(block).ToArray();
    }

    private static RgbaBitmap Draw(int width, int height, Action<PictBuilder> ops, PictDecodeOptions? options = null)
    {
        var b = PictBuilder.V2(0, 0, height, width);
        ops(b);
        b.Align().U16(0x00FF);
        return PictReader.Decode(b.ToArray(), options);
    }

    private static byte[] Raw32(params RgbaColor[] pixels) =>
        pixels.SelectMany(c => new byte[] { 0, c.R, c.G, c.B }).ToArray();

    // An UncompressedQuickTime block: version, matrix (a, d as given; w = 1.0 in 2.30), no matte, then a 16 x 1
    // BitsRect (rowBytes 2, unpacked) with pixels ####........####.
    private static byte[] Uncompressed(int a, int d) => new PictBuilder().U16(0)
        .U16(a).U16(0).Zeros(4).Zeros(4)                         // a, b, u
        .Zeros(4).U16(d).U16(0).Zeros(4)                         // c, d, v
        .Zeros(4).Zeros(4).U16(0x4000).U16(0)                    // h, v, w
        .Zeros(4).Rect(0, 0, 0, 0)                               // matte size, rect
        .U16(0x0098).U16(2).Rect(0, 0, 1, 16).Rect(0, 0, 1, 16).Rect(0, 0, 1, 16).U16(0).U8(0xF0).U8(0x0F)
        .ToArray();

    [Fact]
    public void UncompressedQuickTime_DrawsItsBitmapOpcodeAndSkipsTheFallback()
    {
        var block = Uncompressed(1, 1);
        var pict = PictBuilder.V2(0, 0, 1, 16).U16(0x8201).U16(0).U16(block.Length).Bytes(block).Align()
            .U16(0x0007).U16(0x00AE).U16(10).U16(0x0031).Rect(0, 0, 1, 16)    // fallback: PaintRect, skipped
            .U16(0x00FF).ToArray();
        var bmp = PictReader.Decode(pict);
        Assert.Equal("####wwwwwwww####", string.Concat(Enumerable.Range(0, 16).Select(x =>
            bmp[x, 0] == new RgbaColor(0, 0, 0) ? '#' : bmp[x, 0] == new RgbaColor(255, 255, 255) ? 'w' : '?')));
    }

    [Fact]
    public void UncompressedQuickTime_WithAScalingMatrix_PlacesTheImageWhereTheMatrixPutsIt()
    {
        var block = Uncompressed(2, 1);
        var pict = PictBuilder.V2(0, 0, 1, 32).U16(0x8201).U16(0).U16(block.Length).Bytes(block).Align()
            .U16(0x00FF).ToArray();
        var bmp = PictReader.Decode(pict);
        Assert.Equal(new RgbaColor(0, 0, 0), bmp[7, 0]);
        Assert.Equal(new RgbaColor(255, 255, 255), bmp[8, 0]);
        Assert.Equal(new RgbaColor(0, 0, 0), bmp[24, 0]);
    }

    [Fact]
    public void CompressedQuickTime_Raw32_IsDrawnWhereTheMatrixPutsIt()
    {
        var bmp = Draw(6, 3, b => b.Bytes(QuickTimeOpcode("raw ", 2, 1, 32, Raw32(Red, Blue), sx: 2, sy: 2, tx: 1, ty: 1)));
        Assert.Equal(new[] { Red, Red, Blue, Blue }, new[] { bmp[1, 1], bmp[2, 2], bmp[3, 1], bmp[4, 2] });
        Assert.Equal(0, bmp[0, 0].A);
        Assert.Equal(0, bmp[5, 1].A);
    }

    [Fact]
    public void CompressedQuickTime_SkipsTheFallbackAfterThePnSizeMarker()
    {
        // PnSize (v 0x00AE, h 10) then 10 bytes of "fallback" drawing: a paint rect over everything, then padding.
        var bmp = Draw(2, 1, b => b.Bytes(QuickTimeOpcode("raw ", 2, 1, 32, Raw32(Red, Blue))).Align()
            .U16(0x0007).U16(0x00AE).U16(10).U16(0x0031).Rect(0, 0, 1, 2));
        Assert.Equal(new[] { Red, Blue }, new[] { bmp[0, 0], bmp[1, 0] });
    }

    [Fact]
    public void CompressedQuickTime_SuppressesABitmapThatFollowsIntoTheSameRect()
    {
        var bmp = Draw(8, 1, b => b.Bytes(QuickTimeOpcode("raw ", 8, 1, 32, Raw32(Enumerable.Repeat(Green, 8).ToArray()))).Align()
            .U16(0x0090).U16(2).Rect(0, 0, 1, 8).Rect(0, 0, 1, 8).Rect(0, 0, 1, 8).U16(0).U8(0xFF).U8(0));
        Assert.Equal(Green, bmp[3, 0]);
    }

    [Fact]
    public void CompressedQuickTime_UnknownCodec_AsksTheImageCodecThenFallsBack()
    {
        var codec = new RecordingCodec();
        var bmp = Draw(2, 1, b => b.Bytes(QuickTimeOpcode("zzzz", 2, 1, 24, new byte[] { 1, 2, 3 })).Align()
            .U16(0x0031).Rect(0, 0, 1, 2), new PictDecodeOptions { ImageCodec = codec });
        Assert.Equal("zzzz", codec.Seen?.CodecType);
        Assert.Equal(new byte[] { 1, 2, 3 }, codec.Data);
        Assert.Equal(new RgbaColor(0, 0, 0), bmp[0, 0]);                     // the picture's own drawing
    }

    private sealed class RecordingCodec : IPictImageCodec
    {
        public PictImageDescription? Seen;
        public byte[]? Data;
        public RgbaBitmap? Decode(PictImageDescription description, byte[] data, DecodeBudget budget) { Seen = description; Data = data; return null; }
    }

    [Fact]
    public void EgamiImageCodec_DecodesPng()
    {
        using var png = Raster.Create<Rgba8>(2, 1);
        png.Row(0)[0] = new Rgba8(255, 0, 0, 255);
        png.Row(0)[1] = new Rgba8(0, 0, 255, 255);
        using var ms = new MemoryStream();
        png.Save(ms, PngFormat.Info);
        var bmp = Draw(2, 1, b => b.Bytes(QuickTimeOpcode("png ", 2, 1, 32, ms.ToArray())),
            new PictDecodeOptions { ImageCodec = EgamiImageCodec.Instance });
        Assert.Equal(new[] { Red, Blue }, new[] { bmp[0, 0], bmp[1, 0] });
    }

    private static byte[] Encoded(FormatInfo format, params Rgba8[] row)
    {
        using var raster = Raster.Create<Rgba8>(row.Length, 1);
        row.CopyTo(raster.Row(0));
        using var ms = new MemoryStream();
        raster.Save(ms, format, format == Egami.Formats.Webp.WebpFormat.Info ? new Egami.Formats.Webp.WebpWriterOptions { Lossless = true } : null);
        return ms.ToArray();
    }

    [Theory]
    [InlineData("png ")]
    [InlineData("gif ")]
    [InlineData("tiff")]
    [InlineData("webp")]
    public void Without_a_codec_Egami_decodes_the_file_formats(string type)
    {
        var format = type switch
        {
            "png " => PngFormat.Info,
            "gif " => Egami.Formats.Gif.GifFormat.Info,
            "tiff" => Egami.Formats.Tiff.TiffFormat.Info,
            _ => Egami.Formats.Webp.WebpFormat.Info,
        };
        var bmp = Draw(2, 1, b => b.Bytes(QuickTimeOpcode(type, 2, 1, 32, Encoded(format, new(255, 0, 0, 255), new(0, 0, 255, 255)))));
        Assert.Equal(new[] { Red, Blue }, new[] { bmp[0, 0], bmp[1, 0] });
    }

    [Fact]
    public void Without_a_codec_Egami_decodes_jpeg()
    {
        using var raster = Raster.Create(16, 16, new Rgba8(0, 0, 255, 255));
        using var ms = new MemoryStream();
        raster.Save(ms, Egami.Formats.Jpeg.JpegFormat.Info);
        var bmp = Draw(16, 16, b => b.Bytes(QuickTimeOpcode("jpeg", 16, 16, 24, ms.ToArray())));
        Assert.InRange(bmp[8, 8].B, 250, 255);
        Assert.InRange(bmp[8, 8].R, 0, 5);
    }

    // WRLE: a BMP without its file header; the codec rebuilds a BITMAPFILEHEADER and BITMAPCOREHEADER from the
    // description. 24-bit rows, bottom up, padded to 4 bytes, BGR.
    [Fact]
    public void EgamiImageCodec_decodes_WRLE_as_a_headerless_BMP()
    {
        byte[] rows = [0, 0, 255, 255, 0, 0, 0, 0, /* bottom: red, blue */ 0, 255, 0, 0, 255, 0, 0, 0 /* top: green, green */];
        var bmp = EgamiImageCodec.Instance.Decode(new PictImageDescription("WRLE", 2, 2, 24, -1, 72, 72, ""), rows, DecodeBudget.Default)!;
        Assert.Equal(new[] { Green, Green, Red, Blue }, new[] { bmp[0, 0], bmp[1, 0], bmp[0, 1], bmp[1, 1] });
    }

    // An indexed WRLE has no palette in its pixel data: the description's color table is the palette.
    [Theory]
    [InlineData(1, 0b0100_0000, 0b1000_0000)]
    [InlineData(4, 0x01, 0x10)]
    [InlineData(8, 0, 1)]
    public void EgamiImageCodec_colors_indexed_WRLE_from_the_description(int depth, int bottom, int top)
    {
        // Two 2-pixel rows, bottom up, each padded to 4 bytes: indices 0 1 below, 1 0 above.
        byte[] rows = depth == 8 ? [0, 1, 0, 0, 1, 0, 0, 0] : [(byte)bottom, 0, 0, 0, (byte)top, 0, 0, 0];
        var table = new RgbaColor[1 << depth];
        (table[0], table[1]) = (Red, Green);
        var description = new PictImageDescription("WRLE", 2, 2, depth, 0, 72, 72, "") { ColorTable = table };

        var bmp = EgamiImageCodec.Instance.Decode(description, rows, DecodeBudget.Default)!;

        Assert.Equal(new[] { Green, Red, Red, Green }, new[] { bmp[0, 0], bmp[1, 0], bmp[0, 1], bmp[1, 1] });
    }

    [Fact]
    public void EgamiImageCodec_reads_gray_WRLE_depths()
    {
        byte[] rows = [0, 255, 0, 0];
        var bmp = EgamiImageCodec.Instance.Decode(new PictImageDescription("WRLE", 2, 1, 40, -1, 72, 72, ""), rows, DecodeBudget.Default)!;

        // Gray tables run from white at index 0 to black.
        Assert.Equal(new[] { new RgbaColor(255, 255, 255), new RgbaColor(0, 0, 0) }, new[] { bmp[0, 0], bmp[1, 0] });
    }

    [Fact]
    public void EgamiImageCodec_returns_null_for_other_codecs_and_damaged_data()
    {
        var codec = EgamiImageCodec.Instance;
        Assert.Null(codec.Decode(new PictImageDescription("zzzz", 2, 1, 32, -1, 72, 72, ""), [1, 2, 3], DecodeBudget.Default));
        Assert.Null(codec.Decode(new PictImageDescription("png ", 2, 1, 32, -1, 72, 72, ""), [1, 2, 3], DecodeBudget.Default));
        Assert.Null(codec.Decode(new PictImageDescription("jpeg", 2, 1, 32, -1, 72, 72, ""), [0xFF, 0xD8, 0xFF, 0xDB, 0, 4], DecodeBudget.Default));
        Assert.Null(codec.Decode(new PictImageDescription("tiff", 2, 1, 32, -1, 72, 72, ""), [.. "MM\0*"u8, 0, 0, 0, 8], DecodeBudget.Default));
    }

    // ---- built-in codecs ----

    private static RgbaBitmap Decode(string codec, int w, int h, int depth, byte[] data, int clutId = -1)
    {
        var d = new PictImageDescription(codec, w, h, depth, clutId, 72, 72, "")
        { ColorTable = StandardColorTables.ForId(clutId) ?? StandardColorTables.ForDepth(depth) };
        return QuickTimeCodecs.Decode(d, data, DecodeBudget.Default) ?? throw new Xunit.Sdk.XunitException("undecodable");
    }

    [Fact]
    public void StandardColorTables_EightBitIsTheCubeThenRampsThenBlack()
    {
        var t = StandardColorTables.ForId(8)!;
        Assert.Equal(new RgbaColor(255, 255, 255), t[0]);
        Assert.Equal(new RgbaColor(255, 255, 204), t[1]);
        Assert.Equal(new RgbaColor(0, 0, 51), t[214]);
        Assert.Equal(new RgbaColor(0xEE, 0, 0), t[215]);
        Assert.Equal(new RgbaColor(0x11, 0x11, 0x11), t[254]);
        Assert.Equal(new RgbaColor(0, 0, 0), t[255]);
    }

    [Fact]
    public void Raw8_UsesTheStandardColorTable()
    {
        var img = Decode("raw ", 2, 1, 8, new byte[] { 0, 255 });
        Assert.Equal(new[] { new RgbaColor(255, 255, 255), new RgbaColor(0, 0, 0) }, new[] { img[0, 0], img[1, 0] });
    }

    [Fact]
    public void RoadPizza_SingleColorAndFourColorBlocks()
    {
        // 8x4: block 0 one color (red 0x7C00), block 1 four-color from A = blue, B = red, indices row 0: 3 0 1 2.
        var data = new byte[] { 0xE1, 0, 0, 16, 0xA0, 0x7C, 0x00, 0xC0, 0x00, 0x1F, 0x7C, 0x00, 0xC6, 0, 0, 0 };
        var img = Decode("rpza", 8, 4, 16, data);
        Assert.Equal(Red, img[0, 0]);
        Assert.Equal(new RgbaColor(0, 0, 255), img[4, 0]);                  // index 3 = A
        Assert.Equal(Red, img[5, 0]);                                       // index 0 = B
        Assert.Equal(new RgbaColor(165, 0, 82), img[6, 0]);                 // (11A + 21B) >> 5: r 20, b 10 (5-bit)
        Assert.Equal(Red, img[4, 1]);
    }

    [Fact]
    public void Graphics_TwoColorBlockAndRepeat()
    {
        // 8x4 smc: block 0 two colors (0 white, 255 black) with flags 0x8000 (first pixel black), block 1 repeats it.
        var data = new byte[] { 0x80, 0, 0, 12, 0x80, 0, 255, 0x80, 0x00, 0x20 };
        var img = Decode("smc ", 8, 4, 8, data, clutId: 8);
        Assert.Equal(new RgbaColor(0, 0, 0), img[0, 0]);
        Assert.Equal(new RgbaColor(255, 255, 255), img[1, 0]);
        Assert.Equal(new RgbaColor(0, 0, 0), img[4, 0]);
    }

    [Fact]
    public void Animation24_SkipLiteralAndRepeatCodes()
    {
        // 4x1 rle, 24-bit: header 0, line: skip 2 (1 pixel), literal 1 red, repeat 2 green, end of line, then end.
        var data = new byte[] { 0, 0, 0, 20, 0, 0, 2, 1, 255, 0, 0, 0xFE, 0, 255, 0, 0xFF, 0 };
        var img = Decode("rle ", 4, 1, 24, data);
        Assert.Equal(0, img[0, 0].A);
        Assert.Equal(new[] { Red, Green, Green }, new[] { img[1, 0], img[2, 0], img[3, 0] });
    }

    [Fact]
    public void Planar24_DecodesPackBitsPlanes()
    {
        // 2x1: row counts for R, G, B planes (2 bytes each: repeat), then the planes.
        var data = new byte[] { 0, 2, 0, 2, 0, 2, 0xFF, 200, 0xFF, 100, 0xFF, 50 };
        var img = Decode("8BPS", 2, 1, 24, data);
        Assert.Equal(new RgbaColor(200, 100, 50), img[1, 0]);
    }

    [Fact]
    public void Targa_BottomUpTrueColor()
    {
        var header = new byte[18];
        header[2] = 2;
        header[12] = 1;
        header[14] = 2;
        header[16] = 24;   // uncompressed true-color 1x2, bottom-up
        var data = header.Concat(new byte[] { 255, 0, 0, 0, 0, 255 }).ToArray();   // BGR: bottom blue, top red
        var img = Decode("tga ", 1, 2, 24, data);
        Assert.Equal(Red, img[0, 0]);
        Assert.Equal(new RgbaColor(0, 0, 255), img[0, 1]);
    }
}

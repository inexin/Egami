using System.Buffers.Binary;

using Egami.Formats.Extended.Raw;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.Raw;

/// <summary>
/// In-camera lens corrections: the distortion tables and words of Fujifilm, Panasonic, Sony and Nikon become DNG opcodes. The Fujifilm values are an
/// X-T4's, the Sony tables an ILCE-7RM6's and the Nikon words a Z 6II's (craft-raw's test data, see THIRD-PARTY-NOTICES.md).
/// </summary>
public class RawInCameraLensTests
{
    private static readonly double[] Knots = [0.3535211268, 0.5, 0.6126760563, 0.7070422535, 0.7908450704, 0.8661971831, 0.9352112676, 1.0, 1.06056338];
    private static readonly double[] Distortion =
        [-1.172515869, -2.354660034, -3.458114624, -4.434677124, -5.274719238, -5.918792725, -6.328369141, -6.426345825, -6.426345825];
    private static readonly double[] Vignetting =
        [98.46142578, 96.87792969, 94.90234375, 90.98144531, 84.73291016, 78.43701172, 72.96044922, 67.45703125, 67.45703125];

    private static readonly EgamiContext Context = new EgamiContext().WithExtendedFormats();

    [Fact]
    public void FujifilmTablesBecomeAVignetteGainAndAWarp()
    {
        RawFrame frame = Fujifilm("X-T4", 6240, 4160, (0xF00B, 3749.0 / 9, Distortion), (0xF010, 3749.0 / 9, Vignetting));
        Assert.Equal("Fujifilm in-camera: distortion, vignetting", frame.InCameraLens);
        Assert.Null(frame.InCameraLensSkipped);
        List<(int Id, double[] Values)> opcodes = Opcodes(frame.Opcodes3!);

        // The gain first: the table is the illumination at the source radius, before the warp moves it.
        Assert.Equal([DngOpcodes.FixVignetteRadial, DngOpcodes.WarpRectilinear], opcodes.Select(o => o.Id));
        double[] gain = opcodes[0].Values, warp = opcodes[1].Values;
        Assert.Equal([0.5, 0.5], gain[5..]);
        Assert.Equal([0.0, 0.0, 0.5, 0.5], warp[4..]);
        double Gain(double r) => 1 + Enumerable.Range(0, 5).Sum(i => gain[i] * Math.Pow(r, (2 * i) + 2));
        Assert.Equal(100 / 67.45703125, Gain(1), 0.01);
        Assert.Equal(100 / 96.87792969, Gain(0.5), 0.01);

        // Barrel distortion, zoomed to fill the frame: the corner samples inside the raw.
        Assert.InRange(warp[0], 1.02, 1.04);
        Assert.Equal(0.9641, warp[0] + warp[1] + warp[2] + warp[3], 0.002);
    }

    [Theory]
    [InlineData("X-T9", 6240, 3749.0 / 9, false)] // a body the tables were not checked on
    [InlineData("X-T4", 6240, 4643.0 / 9, true)] // another normalisation
    [InlineData("X-T4", 6240, 0.0, true)]
    public void FujifilmTablesOfOtherBodiesOrScalesAreNotApplied(string model, int width, double scale, bool warned)
    {
        RawFrame frame = Fujifilm(model, width, 4160, (0xF00B, scale, Distortion));
        Assert.Null(frame.Opcodes3);
        Assert.Null(frame.InCameraLens);
        Assert.Equal(warned, frame.InCameraLensSkipped is not null);
    }

    [Fact]
    public void FujifilmFlatTablesCorrectNothing()
    {
        RawFrame frame = Fujifilm("X-T4", 6240, 4160, (0xF00B, 3749.0 / 9, new double[9]), (0xF010, 3749.0 / 9, [.. Enumerable.Repeat(100.0, 9)]));
        Assert.Null(frame.Opcodes3);
        Assert.Null(frame.InCameraLensSkipped);
    }

    private static readonly int[] SonyWide = [16, 0, 2, 7, 16, 28, 43, 61, 83, 109, 139, 175, 217, 267, 325, 395, 479];

    [Fact]
    public void SonyTableOfAnIlce7Rm6BecomesAWarp()
    {
        // The warp craft-raw fits to this table of a 16-35 mm lens, on the 10016 x 6672 image with its 9984 x 6656 crop.
        RawFrame frame = Sony("ILCE-7RM6", 10016, 6672, (12, 8, 9984, 6656), 1, SonyWide);
        Assert.Equal("Sony in-camera: distortion", frame.InCameraLens);
        (int id, double[] warp) = Assert.Single(Opcodes(frame.Opcodes3!));
        Assert.Equal(DngOpcodes.WarpRectilinear, id);
        double[] expected = [0.9714495823, 0.022508032, 0.0006090085237, 0.005683284548];
        foreach (double u in (double[])[0.25, 0.5, 0.75, 1])
        {
            Assert.Equal(Radial(expected, u), Radial(warp, u), 2e-4);
        }

        Assert.Equal([5004.0 / 10016, 0.5], warp[6..]);
    }

    [Theory]
    [InlineData("ILCE-7RM4A")]
    [InlineData("ILCE-7M3")]
    [InlineData("ILCE-7CR")]
    [InlineData("ILCE-6700")]
    [InlineData("ZV-E10")]
    public void SonyPincushionIsZoomedToStayInsideTheSource(string model)
    {
        RawFrame frame = Sony(model, 9568, 6376, (32, 20, 9504, 6336), 17, SonyWide);
        double[] warp = Assert.Single(Opcodes(frame.Opcodes3!)).Values;
        Assert.InRange(warp[0], 0.9, 1);
        Assert.InRange(Radial(warp, 9504.0 / 9568), 0.9, 1.001);
    }

    [Theory]
    [InlineData("ILCE-1", 1, 6336)] // a body the tables were not checked on
    [InlineData("ILCE-7RM6", 0, 6336)] // the camera has it off
    [InlineData("ILCE-7RM6", 1, 5344)] // a 16:9 crop
    public void SonyTablesOutsideWhatWasCheckedAreNotApplied(string model, int setting, int cropHeight)
    {
        RawFrame frame = Sony(model, 9568, 6376, (32, 20, 9504, cropHeight), setting, SonyWide);
        Assert.Null(frame.Opcodes3);
        Assert.Null(frame.InCameraLensSkipped);
    }

    [Fact]
    public void SonyImplausibleTableIsNotApplied()
    {
        RawFrame frame = Sony("ILCE-7RM6", 9568, 6376, (32, 20, 9504, 6336), 1, [16, .. Enumerable.Repeat(30000, 16)]);
        Assert.Null(frame.Opcodes3);
        Assert.NotNull(frame.InCameraLensSkipped);
    }

    [Fact]
    public void NikonWarpIsTheStoredPolynomialOverTheZoom()
    {
        // A Z 24-70 f/4 S at 24 mm, on the Z 6II's image with its sensor moved by the stabiliser.
        double[] k = [0.039895, 0.019211, -0.127218];
        const double Zoom = -0.025043;
        RawFrame frame = Nikon("NIKON Z 6_2", (8, 8, 6048, 4024), k, Zoom, 3, (-90.1, 18.59));
        Assert.Equal("Nikon in-camera: distortion", frame.InCameraLens);
        double[] warp = Assert.Single(Opcodes(frame.Opcodes3!)).Values;
        double cx = 8 + 3024 - 90.1, cy = 8 + 2012 + 18.59;
        Assert.Equal(cx / 6064, warp[6], 1e-6);
        Assert.Equal(cy / 4040, warp[7], 1e-6);
        double far = Math.Sqrt(Math.Pow(Math.Max(cx, 6064 - cx), 2) + Math.Pow(Math.Max(cy, 4040 - cy), 2));
        double half = Math.Sqrt((6048.0 * 6048) + (4024.0 * 4024)) / 2;
        foreach (double rho in (double[])[0.25, 0.5, 1])
        {
            double source = rho * (1 + (rho * rho * (k[2] + (rho * (k[1] + (rho * k[0])))))) / (1 + Zoom);
            Assert.Equal(source * half / far, Radial(warp, rho * half / far), 2e-4);
        }
    }

    [Theory]
    [InlineData("NIKON Z 9", 6048, 3, 0.04, false)] // a body not checked
    [InlineData("NIKON Z 6_2", 4032, 3, 0.04, false)] // DX
    [InlineData("NIKON Z 6_2", 6048, 2, 0.04, false)] // the camera has it off
    [InlineData("NIKON Z 6_2", 6048, 3, -0.9, true)] // folds over
    public void NikonWordsThatCorrectNothing(string model, int cropWidth, int mode, double k1, bool warned)
    {
        RawFrame frame = Nikon(model, (8, 8, cropWidth, cropWidth * 4024 / 6048), [k1, 0, 0], 0, mode, (0, 0));
        Assert.Null(frame.Opcodes3);
        Assert.Equal(warned, frame.InCameraLensSkipped is not null);
    }

    private static double Radial(double[] k, double u) => u * (k[0] + (k[1] * u * u) + (k[2] * Math.Pow(u, 4)) + (k[3] * Math.Pow(u, 6)));

    private static RawFrame Sony(string model, int width, int height, (int X, int Y, int Width, int Height) crop, int setting, int[] table)
    {
        TiffBuilder.Ifd ifd = new();
        ifd.Tags.AddRange([TiffTag.Short(0x7036, setting), TiffTag.SShort(0x7037, table), TiffTag.Long(0x74C7, crop.X, crop.Y),
            TiffTag.Long(0x74C8, crop.Width, crop.Height)]);
        return Parsed(ifd, model, width, height, RawInCameraLens.Sony);
    }

    [Fact]
    public void NikonMeasuresOnTheImageAreaTheCameraRecords()
    {
        // The frame is shown whole; the camera's CropArea says which part its values are about.
        double[] k = [0.019, -0.012, 0.042];
        RawFrame whole = Nikon("NIKON Z 6", (0, 0, 6064, 4040), k, 0.065, 3, (0, 0), [8, 8, 6048, 4024]);
        RawFrame cropped = Nikon("NIKON Z 6", (8, 8, 6048, 4024), k, 0.065, 3, (0, 0));
        Assert.Equal(cropped.Opcodes3, whole.Opcodes3);
    }

    private static RawFrame Nikon(string model, (int X, int Y, int Width, int Height) crop, double[] k, double zoom, int mode, (double X, double Y) offset,
        int[]? area = null)
    {
        static void Rational(byte[] block, int at, double value, int scale)
        {
            BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(at), (int)Math.Round(value * scale));
            BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(at + 4), scale);
        }

        byte[] distortion = new byte[84], centre = new byte[24];
        "0100"u8.CopyTo(distortion);
        distortion[4] = (byte)mode;
        Rational(distortion, 8, 21.6, 4096);
        distortion[16] = 4;
        for (int i = 0; i < 3; i++)
        {
            Rational(distortion, 20 + (8 * i), k[i], 1 << 20);
        }

        Rational(distortion, 64, zoom, 1 << 20);
        "0100"u8.CopyTo(centre);
        Rational(centre, 4, offset.X, 256);
        Rational(centre, 12, offset.Y, 256);

        TiffBuilder.Ifd info = new();
        info.Tags.AddRange([TiffTag.Undefined(0x0005, distortion), TiffTag.Undefined(0x0008, centre)]);
        TiffBuilder.Ifd ifd = new();
        ifd.Tags.Add(TiffTag.Undefined(0xC7D5, [.. "Nikon\0\u0001\u0003\0\0"u8, .. TiffBuilder.Write(info)]));
        if (area is not null)
        {
            ifd.Tags.Add(TiffTag.Short(0x0045, area));
        }

        return Parsed(ifd, model, 6064, 4040, (frame, raw) =>
        {
            frame.Crop = (crop.X, crop.Y, crop.Width, crop.Height);
            RawInCameraLens.Nikon(frame, raw, raw);
        });
    }

    private static RawFrame Parsed(TiffBuilder.Ifd ifd, string model, int width, int height, Action<RawFrame, RawIfd> correct)
    {
        byte[] file = TiffBuilder.Write(ifd);
        using RawSource source = new(file, file.Length);
        RawIfd raw = new RawTiff(source, false).ReadIfd(8)!;
        RawFrame frame = new() { Sensor = MakerParser.Sensor(raw, RawCodec.Unpacked16, width, height, 14, null, 0, 0), Model = model };
        frame.Active = new Rect(0, 0, width, height);
        frame.Cfa = MakerParser.Bayer("RGGB");
        correct(frame, raw);
        return frame;
    }

    [Fact]
    public void PanasonicDistortionIsTheInverseOfItsPolynomial()
    {
        // k2 = 1/8, zoom 1 - 1024/32768, radius 51 on an 86 x 58 image: a sensor point at r appears at r + r^3 / 8.
        byte[] file = Rw2(86, 58, Words((7, 1), (8, 4096), (5, -1024), (12, 51)));
        using Raster<Rgb8> developed = Raster.Load<Rgb8>(file, Context);
        RawDetails details = (RawDetails)developed.Metadata.FormatDetails!;
        Assert.Equal("Panasonic in-camera: distortion", details.LensProfile);
        Assert.Equal([(3, DngOpcodes.WarpRectilinear)], details.Opcodes);

        using MemoryStream dng = new();
        RawFormat.ConvertToDng(new MemoryStream(file), dng, null, Context);
        using Raster<Rgb8> again = Raster.Load<Rgb8>(dng.ToArray(), Context);
        Assert.Equal([(3, DngOpcodes.WarpRectilinear)], ((RawDetails)again.Metadata.FormatDetails!).Opcodes);

        double half = Math.Sqrt((86.0 * 86) + (58 * 58)) / 2;
        double[] k = Opcodes(List(dng.ToArray()))[0].Values;
        foreach (double u in (double[])[0.1, 0.5, 1])
        {
            // The root of r^3 + 8r - 8t = 0 (Cardano).
            double t = u * half * (1 - (1024.0 / 32768)) / 51, d = Math.Sqrt((16 * t * t) + (512.0 / 27));
            double r = Math.Cbrt((4 * t) + d) + Math.Cbrt((4 * t) - d);
            double got = u * (k[0] + (k[1] * u * u) + (k[2] * Math.Pow(u, 4)) + (k[3] * Math.Pow(u, 6)));
            Assert.Equal(r * 51 / half, got, 5e-5);
        }
    }

    [Fact]
    public void LensCorrectionsOffLeaveTheImageAsItIs()
    {
        byte[] file = Rw2(86, 58, Words((7, 1), (8, 4096), (12, 51)));
        using Raster<Rgb8> developed = Raster.Load<Rgb8>(file, Context, new RawReaderOptions { LensCorrections = false });
        Assert.Null(((RawDetails)developed.Metadata.FormatDetails!).LensProfile);
    }

    [Theory]
    [InlineData(0, 4096, 0, 51, false)] // the camera has it off
    [InlineData(1, 0, 0, 51, false)] // nothing to correct
    [InlineData(1, 4096, 0, 0, true)] // no radius
    [InlineData(1, 4096, -32768, 51, true)] // zoom 0
    [InlineData(1, -32768, 0, 51, true)] // folds over
    public void PanasonicWordsThatCorrectNothing(int on, int k2, int zoom, int radius, bool warned)
    {
        byte[] file = Rw2(86, 58, Words((7, (short)on), (8, (short)k2), (5, (short)zoom), (12, (short)radius)));
        using Raster<Rgb8> developed = Raster.Load<Rgb8>(file, Context);
        Assert.Empty(((RawDetails)developed.Metadata.FormatDetails!).Opcodes);
        Assert.Equal(warned, developed.Metadata.Warnings.Any(w => w.Id == "Raw.LensCorrectionSkipped"));
    }

    private static byte[] Words(params (int Index, short Value)[] words)
    {
        byte[] block = new byte[32];
        foreach ((int index, short value) in words)
        {
            BinaryPrimitives.WriteInt16LittleEndian(block.AsSpan(2 * index), value);
        }

        return block;
    }

    /// <summary>A Panasonic file of the oldest layout with sensor borders around the whole image and the lens words.</summary>
    private static byte[] Rw2(int width, int height, byte[] words)
    {
        byte[] data = new byte[width * height * 2];
        for (int i = 0; i < width * height; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2 * i), (ushort)(200 + (i % 61 * 40)));
        }

        TiffBuilder.Ifd ifd0 = new();
        ifd0.Tags.AddRange([TiffTag.Ascii(271, "Panasonic"), TiffTag.Ascii(272, "DMC-TEST"), TiffTag.Short(0x0002, width), TiffTag.Short(0x0003, height),
            TiffTag.Short(0x0004, 0), TiffTag.Short(0x0005, 0), TiffTag.Short(0x0006, height), TiffTag.Short(0x0007, width),
            TiffTag.Short(0x000A, 12), TiffTag.Undefined(0x0119, words)]);
        ifd0.Units.Add(data);
        byte[] file = TiffBuilder.Write(ifd0);
        file[2] = 0x55;
        return file;
    }

    private static RawFrame Fujifilm(string model, int width, int height, params (int Tag, double Scale, double[] Values)[] tables)
    {
        TiffBuilder.Ifd ifd = new();
        foreach ((int tag, double scale, double[] values) in tables)
        {
            ifd.Tags.Add(TiffTag.SRational(tag, [scale, .. Knots, .. values]));
        }

        byte[] file = TiffBuilder.Write(ifd);
        using RawSource source = new(file, file.Length);
        RawIfd raw = new RawTiff(source, false).ReadIfd(8)!;
        RawFrame frame = new() { Sensor = MakerParser.Sensor(raw, RawCodec.Unpacked16, width, height, 14, null, 0, 0), Model = model };
        frame.Active = new Rect(0, 0, width, height);
        RawInCameraLens.Fujifilm(frame, raw, frame.Active);
        return frame;
    }

    /// <summary>OpcodeList3 of a little-endian DNG Egami wrote.</summary>
    private static byte[] List(byte[] dng)
    {
        using RawSource source = new(dng, dng.Length);
        RawTiff tiff = new(source, dng[0] == 'M');
        RawIfd ifd0 = tiff.ReadIfd(BinaryPrimitives.ReadUInt32LittleEndian(dng.AsSpan(4)))!;
        List<RawIfd> all = [];
        MakerParser.Collect(ifd0, all, 0);
        return all.Select(i => i.Bytes(51022).ToArray()).First(b => b.Length > 0);
    }

    private static List<(int Id, double[] Values)> Opcodes(byte[] list)
    {
        List<(int, double[])> opcodes = [];
        int at = 4;
        for (int i = 0; i < BinaryPrimitives.ReadInt32BigEndian(list); i++)
        {
            int id = BinaryPrimitives.ReadInt32BigEndian(list.AsSpan(at)), size = BinaryPrimitives.ReadInt32BigEndian(list.AsSpan(at + 12));
            int first = at + 16 + (id == DngOpcodes.WarpRectilinear ? 4 : 0);
            opcodes.Add((id, [.. Enumerable.Range(0, (at + 16 + size - first) / 8).Select(n => BinaryPrimitives.ReadDoubleBigEndian(list.AsSpan(first + (8 * n))))]));
            at += 16 + size;
        }

        return opcodes;
    }
}

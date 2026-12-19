using System.Buffers.Binary;

using Egami.Formats.Extended.Raw;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.Raw;

/// <summary>
/// In-camera lens corrections: Fujifilm's tables and Panasonic's distortion words become DNG opcodes. The Fujifilm values are an
/// X-T4's (craft-raw's test data, see THIRD-PARTY-NOTICES.md).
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

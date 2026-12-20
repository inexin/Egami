using System.Buffers.Binary;
using System.IO.Compression;

using Egami.Compression.Lzma;
using Egami.Formats.Extended.Layers;
using Egami.Formats.Extended.Xcf;
using Egami.Metadata;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.Xcf;

public class XcfTests
{
    private static readonly EgamiContext Context = EgamiContext.Default.WithExtendedFormats();
    private static readonly ReaderOptions Strict = new() { Recovery = RecoveryMode.Strict };

    // Version, precision, base type, layer type, compression, bytes a channel, floating point.
    public static TheoryData<int, int, int, int, int> Kinds()
    {
        TheoryData<int, int, int, int, int> data = [];
        foreach (int compression in new[] { 0, 1, 2 })
        {
            data.Add(0, 0, 0, 1, compression);
            data.Add(3, 0, 0, 0, compression);
            data.Add(3, 0, 1, 3, compression);
            data.Add(3, 0, 1, 2, compression);
            data.Add(3, 0, 2, 5, compression);
            data.Add(3, 0, 2, 4, compression);
            data.Add(4, 1, 0, 1, compression);
            data.Add(4, 2, 0, 1, compression);
            data.Add(4, 3, 0, 0, compression);
            data.Add(4, 4, 1, 3, compression);
            data.Add(5, 500, 0, 1, compression);
            data.Add(6, 400, 0, 1, compression);
            data.Add(11, 150, 0, 1, compression);
            data.Add(11, 100, 1, 3, compression);
            data.Add(11, 250, 0, 0, compression);
            data.Add(11, 250, 1, 3, compression);
            data.Add(11, 200, 1, 2, compression);
            data.Add(12, 350, 0, 1, compression);
            data.Add(12, 550, 0, 1, compression);
            data.Add(19, 650, 0, 1, compression);
            data.Add(19, 650, 0, 0, compression);
            data.Add(19, 600, 1, 3, compression);
            data.Add(19, 600, 1, 2, compression);
            data.Add(26, 750, 0, 1, compression);
            data.Add(26, 175, 0, 1, compression); // GIMP 3's perceptual encoding.
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void EveryPrecisionColorModeAndCompressionReadsItsPixels(int version, int precision, int baseType, int type, int compression)
    {
        // Two tiles each way, with flat stretches for long runs and busy ones for literals.
        const int W = 130, H = 66;
        XcfFile file = new(W, H) { Version = version, Precision = precision, BaseType = baseType, Compression = (byte)compression };
        if (baseType == 2)
        {
            file.ColorMap = [.. Enumerable.Range(0, 7 * 3).Select(i => (byte)((i * 37) + 11))];
        }

        bool isFloat = version >= 7 ? precision >= 500 : version >= 5 ? precision >= 400 : version == 4 && precision >= 3;
        int size = type >= 4 ? 1 : file.ValueBytes;
        int channels = type switch { 0 => 3, 1 => 4, 2 => 1, 3 => 2, 4 => 1, _ => 2 };
        byte[] pixels = new byte[W * H * channels * size];
        float[] expected = new float[W * H * 4];
        for (int y = 0; y < H; y++)
        {
            for (int x = 0; x < W; x++)
            {
                Span<float> pixel = expected.AsSpan(((y * W) + x) * 4, 4);
                pixel[3] = 1;
                for (int c = 0; c < channels; c++)
                {
                    int seed = y > 40 ? c * 40 : (x * 31) + (y * 7) + (c * 90);
                    Span<byte> at = pixels.AsSpan(((((y * W) + x) * channels) + c) * size, size);
                    float value = Write(at, seed & 255, isFloat);
                    if (type >= 4)
                    {
                        if (c == 0)
                        {
                            at[0] = (byte)(seed % 7);
                            (pixel[0], pixel[1], pixel[2]) = (file.ColorMap[at[0] * 3] / 255f, file.ColorMap[(at[0] * 3) + 1] / 255f, file.ColorMap[(at[0] * 3) + 2] / 255f);
                        }
                        else
                        {
                            pixel[3] = at[0] >= 128 ? 1 : 0;
                        }
                    }
                    else if (channels <= 2)
                    {
                        if (c == 0)
                        {
                            (pixel[0], pixel[1], pixel[2]) = (value, value, value);
                        }
                        else
                        {
                            pixel[3] = value;
                        }
                    }
                    else
                    {
                        pixel[c] = value;
                    }
                }
            }
        }

        file.Layers.Add(new XcfEntry { Width = W, Height = H, Type = type, Pixels = pixels, Mode = version >= 10 ? 28 : 0 });

        using LayeredDocument document = LayeredImage.ReadLayers(new MemoryStream(file.Build()), context: Context);

        Raster layer = document.Layers[0].Pixels!;
        Assert.Empty(document.Metadata.Warnings);
        Assert.Equal(type is 1 or 3 or 5, layer.Layout.HasAlpha);
        using Raster<RgbaF32> read = layer.As<RgbaF32>();
        for (int y = 0; y < H; y++)
        {
            for (int x = 0; x < W; x++)
            {
                RgbaF32 p = read.Row(y)[x];
                int i = ((y * W) + x) * 4;
                Assert.True(
                    MathF.Abs(p.R - expected[i]) < 1e-4f && MathF.Abs(p.G - expected[i + 1]) < 1e-4f
                    && MathF.Abs(p.B - expected[i + 2]) < 1e-4f && MathF.Abs(p.A - expected[i + 3]) < 1e-4f,
                    $"Pixel {x},{y} is {p.R},{p.G},{p.B},{p.A}, not {expected[i]},{expected[i + 1]},{expected[i + 2]},{expected[i + 3]}.");
            }
        }

        // The flattening keeps the depth and color model, with alpha.
        using Raster flat = Raster.Load(new MemoryStream(file.Build()), Context);
        int depth = type >= 4 ? 8 : isFloat || file.ValueBytes > 2 ? 32 : file.ValueBytes * 8;
        Assert.Equal(depth / 8, flat.Layout.BytesPerPixel / flat.Layout.ChannelCount);
        Assert.Equal(baseType == 1 && depth < 32 ? 2 : 4, flat.Layout.ChannelCount);
        RasterInfo info = Raster.Probe(new MemoryStream(file.Build()), Context);
        Assert.Equal("XCF", info.Format.Name);
        Assert.Equal((W, H), (info.Width, info.Height));
        Assert.Equal(flat.Layout, info.Layout);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(10)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(18)]
    [InlineData(19)]
    [InlineData(20)]
    [InlineData(21)]
    [InlineData(23)]
    [InlineData(30)]
    [InlineData(31)]
    [InlineData(32)]
    [InlineData(33)]
    [InlineData(34)]
    [InlineData(35)]
    [InlineData(36)]
    [InlineData(41)]
    [InlineData(42)]
    [InlineData(43)]
    [InlineData(44)]
    [InlineData(45)]
    [InlineData(46)]
    [InlineData(47)]
    [InlineData(48)]
    [InlineData(49)]
    [InlineData(50)]
    [InlineData(51)]
    [InlineData(52)]
    [InlineData(53)]
    public void SeparableModesFollowTheirFormulas(int mode)
    {
        const int N = 64;
        byte[] bottom = new byte[N * 4], top = new byte[N * 4];
        for (int i = 0; i < N * 4; i++)
        {
            bottom[i] = (byte)((i * 73) + 17);
            top[i] = (byte)((i * 151) + 5);
        }

        XcfFile file = new(N, 1);
        file.Layers.Add(new XcfEntry { Name = "top", Width = N, Height = 1, Pixels = top, Mode = mode });
        file.Layers.Add(new XcfEntry { Name = "bottom", Width = N, Height = 1, Pixels = bottom });

        using Raster flat = Raster.Load(new MemoryStream(file.Build()), Context);

        Assert.Empty(flat.Metadata.Warnings);
        Raster<Rgba8> result = Assert.IsType<Raster<Rgba8>>(flat);
        for (int i = 0; i < N; i++)
        {
            double ab = bottom[(4 * i) + 3] / 255.0, s = top[(4 * i) + 3] / 255.0;
            bool legacy = mode <= 22;
            double alpha = ab;
            Rgba8 p = result.Row(0)[i];
            byte[] got = [p.R, p.G, p.B, p.A];
            Assert.InRange(got[3], (alpha * 255) - 1, (alpha * 255) + 1);
            if (alpha < 0.05)
            {
                continue;
            }

            for (int c = 0; c < 3; c++)
            {
                double cb = bottom[(4 * i) + c] / 255.0, cs = top[(4 * i) + c] / 255.0;

                // GIMP's current additive modes, dodges and burns keep what they reach past 0 and 1 until it is composited.
                bool unclamped = mode is 33 or 34 or 41 or 42 or 43 or 46 or 47 or 50 or 53;
                double f = Formula(mode, cb, cs, unclamped);
                f = unclamped ? f : Math.Clamp(f, 0, 1);
                double expected;
                if (legacy)
                {
                    double k = Math.Min(ab, s);
                    double t = k > 0 ? k / (1 - ((1 - ab) * (1 - k))) : 0;
                    expected = cb + (t * (f - cb));
                }
                else
                {
                    expected = Encode(Math.Clamp(Decode(cb) + (s * (Decode(f) - Decode(cb))), 0, 1));
                }

                Assert.True(Math.Abs(got[c] - (expected * 255)) <= 1.01, $"Mode {mode}, pixel {i}, channel {c}: {got[c]} for {expected * 255:F2}.");
            }
        }
    }

    [Theory]
    [InlineData(11, 100, 100, 200)] // HSV hue: blue's hue, the backdrop's saturation 1/2 and value 200.
    [InlineData(12, 200, 0, 0)] // HSV saturation: the backdrop's hue and value, saturation 1.
    [InlineData(13, 45, 45, 255)] // HSL color: blue's hue and saturation at the backdrop's lightness 150.
    [InlineData(14, 255, 128, 128)] // HSV value: the backdrop's hue and saturation, value 255.
    public void LegacyHsvAndHslModes(int mode, int r, int g, int b)
    {
        Rgba8 result = Two(mode, new Rgba8(200, 100, 100, 255), new Rgba8(0, 0, 255, 255));

        Assert.InRange(result.R, r - 1, r + 1);
        Assert.InRange(result.G, g - 1, g + 1);
        Assert.InRange(result.B, b - 1, b + 1);
    }

    [Fact]
    public void LchModesSwapTheirPartOfLab()
    {
        Rgba8 back = new(180, 90, 60, 255), over = new(40, 120, 200, 255), gray = new(128, 128, 128, 255);

        // Lightness from the layer: a gray layer leaves the backdrop's color at gray's lightness, and Color of a gray layer
        // is the backdrop's lightness without color.
        Rgba8 color = Two(26, back, gray);
        Assert.InRange(color.R - color.G, -1, 1);
        Assert.InRange(color.G - color.B, -1, 1);
        Assert.Equal(back, Two(24, back, gray));
        Assert.Equal(back, Two(27, back, back), Close);
        Assert.Equal(back, Two(24, back, back), Close);
        Assert.Equal(back, Two(25, back, back), Close);
        Assert.Equal(over, Two(26, over, over), Close);
        Rgba8 chroma = Two(25, back, gray);
        Assert.InRange(chroma.R - chroma.B, -2, 2);
    }

    [Fact]
    public void CoverageModes()
    {
        Rgba8 white = new(255, 255, 255, 255), black = new(0, 0, 0, 255), half = new(255, 0, 0, 128);

        Assert.Equal(0, Two(58, black, white).A); // Erase.
        Assert.InRange(Two(58, black, half).A, 126, 128);
        Assert.InRange(Two(60, black, new Rgba8(9, 9, 9, 64)).A, 190, 192); // Split.
        Assert.Equal(255, Two(59, new Rgba8(0, 0, 255, 128), half).A); // Merge.
        Assert.Equal(0, Two(57, white, white).A); // Color erase takes the layer's color out of the backdrop.
        Assert.Equal(black, Two(57, black, white));
        Assert.Equal(black, Two(29, black, white)); // Behind.
        Assert.Equal(white, Two(29, new Rgba8(0, 0, 0, 0), white));
        Assert.Equal(new Rgba8(255, 255, 255, 255), Two(54, black, white).R == 0 ? new Rgba8(255, 255, 255, 255) : black); // Luma darken keeps black.
        Assert.Equal(white, Two(55, black, white)); // Luma lighten.
        Rgba8 luminance = Two(56, new Rgba8(100, 100, 100, 255), white);
        Assert.Equal(white, luminance, Close);
    }

    /// <summary>Pixels GIMP 3.2 gave: the mode, the spaces its file says, the two layers and the export.</summary>
    [Theory]
    [InlineData(34, -1, new byte[] { 33, 118, 214, 255 }, new byte[] { 201, 97, 254, 179 }, new byte[] { 0, 88, 0, 255 })] // Subtract goes below 0.
    [InlineData(51, -4, new byte[] { 201, 125, 54, 125 }, new byte[] { 32, 223, 201, 255 }, new byte[] { 0, 255, 255, 125 })] // Hard mix at exactly 1.
    [InlineData(54, -1, new byte[] { 94, 140, 53, 255 }, new byte[] { 214, 2, 253, 255 }, new byte[] { 214, 2, 253, 255 })] // Luma darken, D50 weights.
    [InlineData(57, -1, new byte[] { 40, 49, 215, 255 }, new byte[] { 16, 37, 217, 179 }, new byte[] { 67, 68, 211, 80 })] // Color erase.
    public void ModesGiveWhatGimpGives(int mode, int blend, byte[] bottom, byte[] top, byte[] expected)
    {
        XcfFile file = new(1, 1);
        file.Layers.Add(new XcfEntry { Name = "top", Width = 1, Height = 1, Pixels = top, Mode = mode, BlendSpace = blend, CompositeSpace = -1 });
        file.Layers.Add(new XcfEntry { Name = "bottom", Width = 1, Height = 1, Pixels = bottom });

        using Raster flat = Raster.Load(new MemoryStream(file.Build()), Context);

        Rgba8 p = Assert.IsType<Raster<Rgba8>>(flat).Row(0)[0];
        Assert.Equal(new Rgba8(expected[0], expected[1], expected[2], expected[3]), p, Close);
    }

    [Fact]
    public void APassThroughGroupsOpacityMixesInLinearLight()
    {
        XcfFile file = new(1, 1);
        XcfEntry group = Solid(default, 61);
        (group.Group, group.Path, group.Opacity) = (true, [0], 0.5f);
        XcfEntry child = Solid(new Rgba8(0, 0, 0, 255), 28);
        child.Path = [0, 0];
        file.Layers.AddRange([group, child, Solid(new Rgba8(255, 255, 255, 255), 0)]);
        file.Layers[2].Path = [1];

        using Raster flat = Raster.Load(new MemoryStream(file.Build()), Context);

        // Half of white's light is 188, not 128.
        Assert.Equal(new Rgba8(188, 188, 188, 255), Assert.IsType<Raster<Rgba8>>(flat).Row(0)[0], Close);
    }

    [Theory]
    [InlineData(1, 0.5)] // Linear light.
    [InlineData(2, 0.2140)] // "Non-linear": sRGB's encoding, also on a linear image.
    public void CompositeSpacesOfALinearImage(int space, double expected)
    {
        static byte[] Gray(float v) => [.. new[] { v, v, v, 1f }.SelectMany(f => BitConverter.GetBytes(f).Reverse())];
        XcfFile file = new(1, 1) { Version = 12, Precision = 600 };
        file.Layers.Add(new XcfEntry { Name = "top", Width = 1, Height = 1, Pixels = Gray(1), Opacity = 0.5f, CompositeSpace = space });
        file.Layers.Add(new XcfEntry { Name = "bottom", Width = 1, Height = 1, Pixels = Gray(0) });

        using Raster flat = Raster.Load(new MemoryStream(file.Build()), Context);

        Assert.Equal(expected, Assert.IsType<Raster<RgbaF32>>(flat).Row(0)[0].R, 3e-3);
    }

    [Theory]
    [InlineData(1, 1.0, 1.0)] // Union: both.
    [InlineData(2, 1.0, 0.0)] // Clip to backdrop: only where the lower layer is.
    [InlineData(3, 1.0, 1.0)] // Clip to layer: only where the upper layer is.
    [InlineData(4, 1.0, 0.0)] // Intersection.
    public void CompositeModesDecideCoverage(int composite, double overBoth, double overNothing)
    {
        XcfFile file = new(2, 1);
        file.Layers.Add(new XcfEntry { Width = 2, Height = 1, Pixels = [10, 20, 30, 255, 10, 20, 30, 255], Mode = 30, CompositeMode = composite });
        file.Layers.Add(new XcfEntry { Width = 1, Height = 1, Pixels = [200, 200, 200, 255] });

        using Raster flat = Raster.Load(new MemoryStream(file.Build()), Context);
        Raster<Rgba8> result = Assert.IsType<Raster<Rgba8>>(flat);

        Assert.Equal((byte)(overBoth * 255), result.Row(0)[0].A);
        Assert.Equal((byte)(overNothing * 255), result.Row(0)[1].A);
    }

    [Fact]
    public void TheLowestLayerDrawsAsNormalWhateverItsMode()
    {
        Rgba8 color = new(10, 200, 30, 128);
        foreach (int mode in new[] { 3, 30, 47, 58 })
        {
            XcfFile file = new(1, 1);
            file.Layers.Add(Solid(color, mode));
            using Raster flat = Raster.Load(new MemoryStream(file.Build()), Context);
            Assert.Equal(color, Assert.IsType<Raster<Rgba8>>(flat).Row(0)[0], Close);
        }
    }

    [Theory]
    [InlineData(61)]
    [InlineData(28)]
    public void GroupsIsolateUnlessTheyPassThrough(int groupMode)
    {
        XcfFile file = new(1, 1);
        XcfEntry group = Solid(default, groupMode);
        (group.Group, group.Path) = (true, [0]);
        XcfEntry child = Solid(new Rgba8(128, 128, 128, 255), 3);
        child.Path = [0, 0];
        file.Layers.AddRange([group, child, Solid(new Rgba8(100, 200, 250, 255), 0)]);
        file.Layers[2].Path = [1];

        using Raster flat = Raster.Load(new MemoryStream(file.Build()), Context);
        Rgba8 result = Assert.IsType<Raster<Rgba8>>(flat).Row(0)[0];

        // Passing through, the legacy multiply reaches the layer under the group; isolated, it has nothing to multiply.
        Assert.Equal(groupMode == 61 ? new Rgba8(50, 100, 125, 255) : new Rgba8(128, 128, 128, 255), result, Close);

        using LayeredDocument document = LayeredImage.ReadLayers(new MemoryStream(file.Build()), context: Context);
        Assert.Equal(3, document.Layers.Count);
        LayeredLayer read = document.Layers.Single(l => l.Info.Kind == LayeredLayerKind.Group);
        Assert.Equal(groupMode == 61, read.Info.IsPassThrough);
        Assert.Equal(read.Index, document.Layers.Single(l => l.Info.BlendModeName == "multiply-legacy").ParentIndex);
        using Raster again = document.Flatten();
        Assert.Equal(result, Assert.IsType<Raster<Rgba8>>(again).Row(0)[0]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MasksHideUnlessTurnedOff(bool apply)
    {
        XcfFile file = new(3, 1);
        file.Layers.Add(new XcfEntry { Width = 3, Height = 1, Pixels = [.. Enumerable.Repeat((byte)255, 12)], Mask = [0, 128, 255], ApplyMask = apply });
        byte[] data = file.Build();

        using Raster flat = Raster.Load(new MemoryStream(data), Context);
        Raster<Rgba8> result = Assert.IsType<Raster<Rgba8>>(flat);
        Assert.Equal(apply ? [0, 128, 255] : [255, 255, 255], new int[] { result.Row(0)[0].A, result.Row(0)[1].A, result.Row(0)[2].A });

        using LayeredDocument document = LayeredImage.ReadLayers(new MemoryStream(data), context: Context);
        Assert.Equal(!apply, document.Layers[0].Mask!.IsDisabled);
        using Raster again = document.Flatten();
        Assert.Equal(result.Row(0)[1], Assert.IsType<Raster<Rgba8>>(again).Row(0)[1]);
    }

    [Fact]
    public void OffsetsOpacityAndVisibility()
    {
        XcfFile file = new(3, 1);
        XcfEntry hidden = Solid(new Rgba8(0, 255, 0, 255), 28);
        hidden.Visible = false;
        XcfEntry moved = Solid(new Rgba8(255, 0, 0, 255), 0);
        (moved.X, moved.Opacity) = (2, 0.5f);
        XcfEntry outside = Solid(new Rgba8(255, 0, 0, 255), 0);
        outside.X = -5;
        file.Layers.AddRange([hidden, moved, outside]);

        using Raster flat = Raster.Load(new MemoryStream(file.Build()), Context);
        Raster<Rgba8> result = Assert.IsType<Raster<Rgba8>>(flat);

        Assert.Equal(0, result.Row(0)[0].A);
        Assert.InRange(result.Row(0)[2].A, 127, 128);
        Assert.Equal(255, result.Row(0)[2].R);
    }

    [Fact]
    public void DissolveDrawsSomePixelsWhole()
    {
        XcfFile file = new(64, 64);
        XcfEntry top = new() { Width = 64, Height = 64, Mode = 1, Opacity = 0.25f, Pixels = Fill(64 * 64, new Rgba8(255, 0, 0, 255)) };
        file.Layers.AddRange([top, new XcfEntry { Width = 64, Height = 64, Mode = 0, Pixels = Fill(64 * 64, new Rgba8(0, 0, 255, 255)) }]);

        using Raster flat = Raster.Load(new MemoryStream(file.Build()), Context);
        Raster<Rgba8> result = Assert.IsType<Raster<Rgba8>>(flat);

        int red = 0;
        for (int y = 0; y < 64; y++)
        {
            foreach (Rgba8 p in result.Frames[0].Row(y))
            {
                Assert.True(p == new Rgba8(255, 0, 0, 255) || p == new Rgba8(0, 0, 255, 255));
                red += p.R == 255 ? 1 : 0;
            }
        }

        Assert.InRange(red, 870, 1180);
    }

    [Fact]
    public void ResolutionProfileAndLinearLightAreKept()
    {
        XcfFile file = new(1, 1) { Version = 12, Precision = 600 };
        file.Properties.Add((19, [.. XcfFile.Be(300f), .. XcfFile.Be(150f)]));
        file.Properties.Add((21, XcfFile.Parasite("icc-profile", [1, 2, 3, 4])));
        file.Layers.Add(new XcfEntry { Width = 1, Height = 1, Pixels = [.. XcfFile.Be(2f), .. XcfFile.Be(0.25f), .. XcfFile.Be(-0.5f), .. XcfFile.Be(1f)] });

        using Raster flat = Raster.Load(new MemoryStream(file.Build()), Context);

        RgbaF32 p = Assert.IsType<Raster<RgbaF32>>(flat).Row(0)[0];
        Assert.Equal((2f, 0.25f, -0.5f, 1f), (p.R, p.G, p.B, p.A));
        Assert.Equal(ColorSpaceHint.Linear, flat.Metadata.ColorSpace);
        Assert.Equal([1, 2, 3, 4], flat.Metadata.IccProfile.ToArray());
        Assert.Equal((300.0, 150.0, ResolutionUnit.PerInch), (flat.Metadata.Resolution!.Value.X, flat.Metadata.Resolution.Value.Y, flat.Metadata.Resolution.Value.Unit));
        Assert.Equal("XCF", flat.Metadata.FormatName);
    }

    [Fact]
    public void WhatIsNotDrawnIsKeptOrNamed()
    {
        XcfFile file = new(1, 1) { Version = 22, Channel = true };
        XcfEntry floating = Solid(new Rgba8(1, 2, 3, 255), 28);
        (floating.Floating, floating.Name) = (true, "pasted");
        XcfEntry vector = Solid(new Rgba8(255, 0, 0, 255), 28);
        vector.Name = "shape";
        vector.Properties.Add((47, new byte[4]));
        XcfEntry link = Solid(new Rgba8(255, 0, 0, 255), 28);
        link.Name = "linked";
        link.Properties.Add((48, [.. XcfFile.Be(0u), .. XcfFile.Text("a.svg"), .. XcfFile.Be(1u), .. XcfFile.Be(1u)]));
        XcfEntry filtered = Solid(new Rgba8(9, 9, 9, 255), 28);
        filtered.Name = "photo";
        filtered.Effects.Add(new XcfEffect("Blocks", "gegl:pixelize", true,
            ("std-dev-x", 3, XcfFile.Be(1.5f)), ("abyss", 1, XcfFile.Be(2u)), ("clip", 2, XcfFile.Be(1u)), ("label", 4, XcfFile.Text("soft")), ("color", 8, [7, 7])));
        filtered.Effects.Add(new XcfEffect("Off", "gegl:invert-gamma", false));
        file.Layers.AddRange([floating, vector, link, filtered]);
        byte[] data = file.Build();

        using Raster flat = Raster.Load(new MemoryStream(data), Context);
        using LayeredDocument document = LayeredImage.ReadLayers(new MemoryStream(data), context: Context);

        Assert.Equal(new Rgba8(9, 9, 9, 255), Assert.IsType<Raster<Rgba8>>(flat).Row(0)[0], Close);
        foreach (IReadOnlyList<EgamiDiagnostic> warnings in new[] { flat.Metadata.Warnings, document.Metadata.Warnings })
        {
            Assert.Equal(
                ["Xcf.ChannelsIgnored", "Xcf.FiltersNotApplied", "Xcf.FloatingSelectionSkipped", "Xcf.LayerNotDrawn"],
                warnings.Select(w => w.Id).Order());
            Assert.Contains("gegl:pixelize on 'photo'", warnings.Single(w => w.Id == "Xcf.FiltersNotApplied").Message);
            Assert.DoesNotContain("invert", warnings.Single(w => w.Id == "Xcf.FiltersNotApplied").Message);
        }

        Assert.Equal(3, document.Layers.Count);
        Assert.Null(document.Layers.Single(l => l.Info.Name == "shape").Pixels);
        Assert.Equal(LayeredLayerKind.Vector, document.Layers.Single(l => l.Info.Name == "shape").Info.Kind);
        Assert.Null(document.Layers.Single(l => l.Info.Name == "linked").Pixels);
        IReadOnlyList<LayeredFilter> filters = document.Layers.Single(l => l.Info.Name == "photo").Filters;
        // In the order GIMP applies them, the reverse of the file's.
        Assert.Equal(["gegl:invert-gamma", "gegl:pixelize"], filters.Select(f => f.Operation));
        Assert.Equal(("Blocks", "1.0", true, 0.5f), (filters[1].Name, filters[1].OperationVersion, filters[1].IsVisible, filters[1].Opacity));
        Assert.False(filters[0].IsVisible);
        Assert.Equal(1.5f, filters[1].Settings["std-dev-x"]);
        Assert.Equal(2, filters[1].Settings["abyss"]);
        Assert.Equal(true, filters[1].Settings["clip"]);
        Assert.Equal("soft", filters[1].Settings["label"]);
        Assert.Equal(new byte[] { 7, 7 }, filters[1].Settings["color"]);
    }

    [Fact]
    public void ChangedSettingsChangeTheFlattening()
    {
        XcfFile file = new(1, 1);
        file.Layers.AddRange([Solid(new Rgba8(128, 128, 128, 255), 47), Solid(new Rgba8(200, 100, 50, 255), 28)]);
        using LayeredDocument document = LayeredImage.ReadLayers(new MemoryStream(file.Build()), context: Context);
        LayeredLayer top = document.Layers[1];
        Assert.Equal(("grain-merge", (BlendMode?)null), (top.Info.BlendModeName, top.Info.BlendMode));

        top.Info = top.Info with { BlendMode = BlendMode.Multiply };
        using Raster flat = document.Flatten();

        Assert.Equal(new Rgba8(100, 50, 25, 255), Assert.IsType<Raster<Rgba8>>(flat).Row(0)[0], Close);
    }

    [Fact]
    public void AModeThisVersionDoesNotKnowDrawsAsNormal()
    {
        XcfFile file = new(1, 1);
        file.Layers.Add(Solid(new Rgba8(1, 2, 3, 255), 200));

        using Raster flat = Raster.Load(new MemoryStream(file.Build()), Context);

        Assert.Equal(new Rgba8(1, 2, 3, 255), Assert.IsType<Raster<Rgba8>>(flat).Row(0)[0]);
        Assert.Contains("mode 200", Assert.Single(flat.Metadata.Warnings).Message);
    }

    [Theory]
    [InlineData("two.xcf")]
    [InlineData("two.xcf.gz")]
    [InlineData("two.xcf.xz")]
    [InlineData("old.xcf")]
    [InlineData("zlib16.xcf")]
    [InlineData("float-gray.xcf")]
    [InlineData("indexed.xcf")]
    [InlineData("modes.xcf")]
    [InlineData("groups.xcf")]
    public void TheFuzzSeedsLoadStrictly(string name)
    {
        // tools/make-xcf-seeds.py writes them, a second writer of the format.
        string path = Path.Combine(AppContext.BaseDirectory, "images", "xcf", name);

        using Raster flat = Raster.Load(path, Context, Strict);
        using LayeredDocument document = LayeredImage.ReadLayers(path, Strict, Context);
        using Raster again = document.Flatten();

        Assert.Equal((flat.Width, flat.Height, flat.Layout), (again.Width, again.Height, again.Layout));
        Assert.DoesNotContain(flat.Metadata.Warnings, w => w.Id.EndsWith("Skipped", StringComparison.Ordinal) && name != "groups.xcf");
    }

    [Theory]
    [InlineData("gz")]
    [InlineData("xz")]
    public void CompressedFilesRead(string kind)
    {
        XcfFile file = new(200, 100);
        file.Layers.Add(new XcfEntry { Width = 200, Height = 100, Pixels = Fill(200 * 100, new Rgba8(1, 2, 3, 255)) });
        byte[] plain = file.Build(), packed;
        if (kind == "gz")
        {
            MemoryStream output = new();
            using (GZipStream gzip = new(output, CompressionLevel.Optimal, leaveOpen: true))
            {
                gzip.Write(plain);
            }

            packed = output.ToArray();
        }
        else
        {
            byte[] output = new byte[XzEncoder.MaxEncodedLength(plain.Length)];
            packed = output[..XzEncoder.Encode(plain, output, 6)];
        }

        Assert.Equal("XCF", Raster.Probe(new MemoryStream(packed), Context).Format.Name);
        using Raster flat = Raster.Load(new MemoryStream(packed), Context);
        Assert.Equal(new Rgba8(1, 2, 3, 255), Assert.IsType<Raster<Rgba8>>(flat).Row(99)[199]);
        using LayeredDocument document = LayeredImage.ReadLayers(new MemoryStream(packed), context: Context);
        Assert.Single(document.Layers);

        EgamiContext tight = Context with { Limits = Context.Limits with { MaxTotalBytes = 100_000 } };
        Assert.Throws<LimitExceededException>(() => Raster.Load(new MemoryStream(packed), tight));
        Assert.Throws<CorruptDataException>(() => Raster.Load(new MemoryStream(packed[..(packed.Length / 2)]), Context, Strict));
    }

    [Fact]
    public void Bzip2IsNamedAsNotRead()
    {
        UnsupportedFormatException error = Assert.Throws<UnsupportedFormatException>(
            () => LayeredImage.ReadLayers(new MemoryStream("BZh91AY&SYabcdefgh"u8.ToArray())));
        Assert.NotNull(error.Message);
    }

    [Fact]
    public void ANewerVersionNeedsALenientLoad()
    {
        XcfFile file = new(1, 1) { Version = 27 };
        file.Layers.Add(Solid(new Rgba8(1, 2, 3, 255), 28));
        byte[] data = file.Build();

        Assert.Throws<UnsupportedFormatException>(() => Raster.Load(new MemoryStream(data), Context, Strict));
        using Raster flat = Raster.Load(new MemoryStream(data), Context);
        Assert.Contains(flat.Metadata.Warnings, w => w.Id == "Xcf.NewerVersion");
    }

    [Fact]
    public void ADamagedLayerIsSkippedByALenientLoad()
    {
        XcfFile file = new(1, 1);
        XcfEntry broken = Solid(new Rgba8(9, 9, 9, 255), 28);
        broken.Pixels = null;
        broken.Width = 2;
        broken.Name = "broken";
        file.Layers.AddRange([broken, Solid(new Rgba8(1, 2, 3, 255), 28)]);
        byte[] data = file.Build();

        // Point the first layer's first tile past the end: the last pointer of its tile table comes before its data.
        int first = (int)BinaryPrimitives.ReadInt64BigEndian(data.AsSpan(FirstLayerPointer(data)));
        int hierarchy = -1;
        for (int i = first; hierarchy < 0; i++)
        {
            long candidate = BinaryPrimitives.ReadInt64BigEndian(data.AsSpan(i));
            if (candidate > i && candidate < data.Length - 12 && BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan((int)candidate)) == 2)
            {
                hierarchy = (int)candidate;
            }
        }

        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(hierarchy), 7);

        Assert.Throws<CorruptDataException>(() => Raster.Load(new MemoryStream(data), Context, Strict));
        ReaderOptions lenient = new() { Recovery = RecoveryMode.Lenient };
        using Raster flat = Raster.Load(new MemoryStream(data), Context, lenient);
        Assert.Equal(new Rgba8(1, 2, 3, 255), Assert.IsType<Raster<Rgba8>>(flat).Row(0)[0]);
        Assert.Contains(flat.Metadata.Warnings, w => w.Id == "Xcf.LayerSkipped");
        using LayeredDocument document = LayeredImage.ReadLayers(new MemoryStream(data), lenient, Context);
        Assert.Null(document.Layers.Single(l => l.Info.Name == "broken").Pixels);
    }

    [Fact]
    public void DeepGroupsAndHugeSizesAreRefused()
    {
        XcfFile deep = new(1, 1);
        for (int i = 0; i < 70; i++)
        {
            XcfEntry group = Solid(default, 61);
            (group.Group, group.Path) = (true, new int[i + 1]);
            deep.Layers.Add(group);
        }

        Assert.Throws<CorruptDataException>(() => Raster.Load(new MemoryStream(deep.Build()), Context, Strict));

        XcfFile wide = new(1_000_000, 1_000_000);
        Assert.Throws<LimitExceededException>(() => Raster.Load(new MemoryStream(wide.Build()), Context));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void TruncatedAndMutatedFilesFailCleanly(int compression)
    {
        XcfFile file = new(70, 3) { Version = 22, Compression = (byte)compression };
        XcfEntry group = Solid(default, 61);
        (group.Group, group.Path) = (true, [0]);
        XcfEntry child = new() { Width = 70, Height = 3, Path = [0, 0], Pixels = Fill(210, new Rgba8(5, 6, 7, 200)), Mask = new byte[210] };
        child.Effects.Add(new XcfEffect("Blur", "gegl:gaussian-blur", true, ("std-dev-x", 3, XcfFile.Be(1.5f))));
        file.Layers.AddRange([group, child]);
        byte[] data = file.Build();
        ReaderOptions lenient = new() { Recovery = RecoveryMode.Lenient };

        for (int length = 14; length < data.Length; length += 1)
        {
            Survive(data[..length], Strict);
            Survive(data[..length], lenient);
        }

        Random random = new(compression + 1);
        for (int i = 0; i < 4000; i++)
        {
            byte[] mutated = [.. data];
            for (int j = random.Next(1, 5); j > 0; j--)
            {
                int at = random.Next(9, mutated.Length);
                mutated[at] = random.Next(3) == 0 ? (byte)255 : (byte)random.Next(256);
            }

            Survive(mutated, i % 2 == 0 ? Strict : lenient);
        }

        static void Survive(byte[] bytes, ReaderOptions options)
        {
            EgamiContext small = Context with { Limits = Context.Limits with { MaxPixels = 1 << 20, MaxTotalBytes = 64 << 20 } };
            try
            {
                using Raster flat = Raster.Load(new MemoryStream(bytes), small, options);
                using LayeredDocument document = LayeredImage.ReadLayers(new MemoryStream(bytes), options, small);
                document.Flatten().Dispose();
            }
            catch (EgamiException)
            {
                // Damage is reported with Egami's own exceptions.
            }
        }
    }

    private static readonly IEqualityComparer<Rgba8> Close = EqualityComparer<Rgba8>.Create(
        (a, b) => Math.Abs(a.R - b.R) <= 1 && Math.Abs(a.G - b.G) <= 1 && Math.Abs(a.B - b.B) <= 1 && Math.Abs(a.A - b.A) <= 1,
        _ => 0);

    private static XcfEntry Solid(Rgba8 color, int mode) => new() { Width = 1, Height = 1, Mode = mode, Pixels = [color.R, color.G, color.B, color.A] };

    private static byte[] Fill(int count, Rgba8 color) => [.. Enumerable.Range(0, count).SelectMany(_ => new[] { color.R, color.G, color.B, color.A })];

    /// <summary>Flattens a layer of <paramref name="mode"/> over a legacy Normal one.</summary>
    private static Rgba8 Two(int mode, Rgba8 bottom, Rgba8 top)
    {
        XcfFile file = new(1, 1);
        file.Layers.AddRange([Solid(top, mode), Solid(bottom, 0)]);
        using Raster flat = Raster.Load(new MemoryStream(file.Build()), Context);
        return Assert.IsType<Raster<Rgba8>>(flat).Row(0)[0];
    }

    /// <summary>Returns where the first layer pointer of an XCF 11 file with only the compression property is.</summary>
    private static int FirstLayerPointer(byte[] data)
    {
        // Header (30 bytes), PROP_COMPRESSION (9) and PROP_END (8).
        Assert.Equal(17u, BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(30)));
        return 30 + 9 + 8;
    }

    /// <summary>Writes a test value of 0 to 255 at a channel's size and returns it as 0 to 1.</summary>
    private static float Write(Span<byte> at, int value, bool isFloat)
    {
        float unit = value / 255f;
        switch (at.Length, isFloat)
        {
            case (1, _):
                at[0] = (byte)value;
                break;
            case (2, false):
                BinaryPrimitives.WriteUInt16BigEndian(at, (ushort)(value * 257));
                break;
            case (2, true):
                BinaryPrimitives.WriteHalfBigEndian(at, (Half)unit);
                return (float)(Half)unit;
            case (4, false):
                BinaryPrimitives.WriteUInt32BigEndian(at, (uint)value * 16843009u);
                break;
            case (4, true):
                BinaryPrimitives.WriteSingleBigEndian(at, unit);
                break;
            default:
                BinaryPrimitives.WriteDoubleBigEndian(at, unit);
                break;
        }

        return unit;
    }

    private static double Formula(int mode, double cb, double cs, bool unclamped)
    {
        double screen = 1 - ((1 - cb) * (1 - cs));
        static double Over(double cb, double cs) => cb < 0.5 ? 2 * cb * cs : 1 - (2 * (1 - cb) * (1 - cs));
        double Divide(double a, double b) => b > 1e-6 ? (unclamped ? a / b : Math.Min(a / b, 1)) : a > 1e-6 ? (unclamped ? 1e6 : 1) : 0;
        return mode switch
        {
            3 or 30 => cb * cs,
            4 or 31 => screen,
            6 or 32 => Math.Abs(cb - cs),
            7 or 33 => cb + cs,
            8 or 34 => cb - cs,
            9 or 35 => Math.Min(cb, cs),
            10 or 36 => Math.Max(cb, cs),
            15 or 41 => Divide(cb, cs),
            16 or 42 => Divide(cb, 1 - cs),
            17 or 43 => 1 - Divide(1 - cb, cs),
            18 or 44 => Over(cs, cb),
            19 or 45 => ((1 - cb) * cb * cs) + (cb * screen),
            20 or 46 => cb - cs + 0.5,
            21 or 47 => cb + cs - 0.5,
            23 => Over(cb, cs),
            48 => cs <= 0.5 ? 1 - Divide(1 - cb, 2 * cs) : Divide(cb, 2 * (1 - cs)),
            49 => cs > 0.5 ? Math.Max(cb, 2 * (cs - 0.5)) : Math.Min(cb, 2 * cs),
            50 => cb + (2 * cs) - 1,
            51 => cb + cs >= 1 ? 1 : 0,
            52 => cb + cs - (2 * cb * cs),
            53 => cb + cs - 1,
            _ => throw new ArgumentOutOfRangeException(nameof(mode)),
        };
    }

    private static double Decode(double v) => v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);

    private static double Encode(double v) => v <= 0.0031308 ? v * 12.92 : (1.055 * Math.Pow(v, 1 / 2.4)) - 0.055;
}

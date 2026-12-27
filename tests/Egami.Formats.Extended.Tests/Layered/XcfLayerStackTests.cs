using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

using Egami.Compression.Lzma;
using Egami.Formats.Extended.Layers;
using Egami.Formats.Extended.Tests.Xcf;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.Layered;

/// <summary>XCF files whose layers are flattened: filters, groups, old versions, memory and compressed files.</summary>
public class XcfLayerStackTests
{
    private static readonly EgamiContext Context = EgamiContext.Default.WithExtendedFormats();
    private static readonly ReaderOptions Strict = new() { Recovery = RecoveryMode.Strict };

    [Theory]
    [InlineData("gimp:curves", "(channel alpha)(curve (samples 2 1 0))", 255, 0)]
    [InlineData("gimp:levels", "(channel alpha)(low-output 0.5)", 128, 255)]
    public void AnAlphaCurveAlsoMapsTransparentPixels(string operation, string settings, int transparent, int opaque)
    {
        XcfFile file = new(2, 1) { Version = 22 };
        file.Layers.Add(Filtered(new XcfEntry { Width = 2, Height = 1, Pixels = [200, 100, 50, 0, 200, 100, 50, 255] }, Effect(operation, ("config", 8, Text(settings)))));

        using Raster<Rgba8> flat = Raster.Load<Rgba8>(new MemoryStream(file.Build()), Context, Strict);

        Assert.Equal((transparent, opaque), (flat.Row(0)[0].A, flat.Row(0)[1].A));
    }

    [Fact]
    public void ACurveThatChangesNothingKeepsValuesAboveOne()
    {
        string identity = $"(samples 256 {string.Join(' ', Enumerable.Range(0, 256).Select(i => (i / 255.0).ToString("R", System.Globalization.CultureInfo.InvariantCulture)))})";
        string settings = $"(trc linear)(channel value)(curve {identity})(channel red)(curve {identity})(channel blue)(curve (samples 3 0 0.25 1))";
        XcfFile file = new(1, 1) { Version = 22, Precision = 600 };
        file.Layers.Add(Filtered(
            new XcfEntry { Width = 1, Height = 1, Pixels = [.. XcfFile.Be(4f), .. XcfFile.Be(0.25f), .. XcfFile.Be(0.5f), .. XcfFile.Be(1f)] },
            Effect("gimp:curves", ("config", 8, Text(settings)))));

        using Raster flat = Raster.Load(new MemoryStream(file.Build()), Context, Strict);

        RgbaF32 p = Assert.IsType<Raster<RgbaF32>>(flat).Row(0)[0];
        Assert.Equal(4f, p.R, 1e-4f);
        Assert.Equal(0.25f, p.B, 1e-4f);
    }

    [Fact]
    public void FilterBuffersCountTogetherAgainstTheMemoryLimit()
    {
        XcfFile file = new(1, 1) { Version = 22 };
        file.Layers.Add(Filtered(
            new XcfEntry { Width = 200, Height = 200, Pixels = new byte[200 * 200 * 4] },
            Effect("gegl:dropshadow", ("x", 3, XcfFile.Be(0f)), ("y", 3, XcfFile.Be(0f)), ("radius", 3, XcfFile.Be(0f)), ("grow-radius", 3, XcfFile.Be(1f))) with { Opacity = 0.5f }));
        byte[] data = file.Build();

        // The layer is 160 KB and each of its filter buffers 640 KB: each fits the limit, all of them do not.
        EgamiContext tight = Context with { Limits = Context.Limits with { MaxTotalBytes = 1_500_000 } };
        Assert.Throws<LimitExceededException>(() => Raster.Load(new MemoryStream(data), tight));
        using LayeredDocument document = LayeredImage.ReadLayers(new MemoryStream(data), context: tight);
        Assert.Throws<LimitExceededException>(() => document.Flatten());

        using Raster flat = Raster.Load(new MemoryStream(data), Context with { Limits = Context.Limits with { MaxTotalBytes = 8_000_000 } });
        Assert.Equal(1, flat.Width);
    }

    [Fact]
    public void WhatAnEarlierFilterSpreadPastTheCanvasIsKeptForALaterOne()
    {
        // The shadow moves the blur's soft left edge, which lies left of the first canvas, onto it.
        byte[] cut = Build(200, -30), whole = Build(260, 30);

        using Raster<Rgba8> flat = Raster.Load<Rgba8>(new MemoryStream(cut), Context, Strict);
        using Raster<Rgba8> wide = Raster.Load<Rgba8>(new MemoryStream(whole), Context, Strict);

        for (int x = 0; x < 100; x++)
        {
            Assert.InRange(flat.Row(80)[x].A, wide.Row(80)[x + 60].A - 1, wide.Row(80)[x + 60].A + 1);
        }

        static byte[] Build(int width, int left)
        {
            XcfFile file = new(width, 200) { Version = 22 };
            XcfEntry layer = new() { Width = 60, Height = 60, X = left, Y = 50, Pixels = [.. Enumerable.Range(0, 60 * 60).SelectMany(_ => new byte[] { 200, 0, 0, 255 })] };

            // The file lists the last applied first.
            file.Layers.Add(Filtered(
                layer,
                Effect("gegl:dropshadow", ("x", 3, XcfFile.Be(60f)), ("y", 3, XcfFile.Be(0f)), ("radius", 3, XcfFile.Be(0f)), ("opacity", 3, XcfFile.Be(1f))),
                Effect("gegl:gaussian-blur", ("std-dev-x", 3, XcfFile.Be(5f)), ("std-dev-y", 3, XcfFile.Be(5f)), ("clip-extent", 2, XcfFile.Be(0u)), ("abyss-policy", 1, XcfFile.Be(0u)))));
            return file.Build();
        }
    }

    [Fact]
    public void IndexedPixelsOfTheFirstVersionReadAsGray()
    {
        XcfFile file = new(2, 1) { Version = 0, BaseType = 2, ColorMap = [1, 2, 3, 4, 5, 6] };
        file.Layers.Add(new XcfEntry { Width = 2, Height = 1, Type = 4, Mode = 0, Pixels = [10, 200] });

        using Raster flat = Raster.Load(new MemoryStream(file.Build()), Context, Strict);

        Assert.Equal([new GrayAlpha8(10, 255), new GrayAlpha8(200, 255)], Assert.IsType<Raster<GrayAlpha8>>(flat).Row(0).ToArray());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ALayerAboveAGroupThatIsNotDrawnStillHasItsPlace(bool floating)
    {
        // A floating selection, or a layer of a type the format does not have.
        XcfEntry above = new() { Name = "above", Width = 1, Height = 1, Floating = floating, Type = floating ? 1 : 9 };
        XcfFile file = new(1, 1) { Version = 22 };
        file.Layers.AddRange(
        [
            above,
            new XcfEntry { Name = "group", Width = 1, Height = 1, Group = true, Opacity = 0.5f },
            new XcfEntry { Name = "inside", Width = 1, Height = 1, Pixels = [200, 100, 50, 255], Path = [1, 0] },
        ]);
        byte[] data = file.Build();

        using Raster<Rgba8> flat = Raster.Load<Rgba8>(new MemoryStream(data), Context, floating ? Strict : ReaderOptions.Default);

        Assert.Equal(128, flat.Row(0)[0].A);
    }

    [Fact]
    public void CancellingStopsBetweenRowsOfTiles()
    {
        XcfFile file = new(1, 130) { Version = 22, Compression = 0 };
        file.Layers.Add(new XcfEntry { Width = 1, Height = 130, Pixels = new byte[130 * 4] });
        byte[] data = file.Build();
        using CancellationTokenSource cancel = new();
        EgamiContext context = Context with { Memory = new WatchedMemory { Allocating = cancel.Cancel } };

        // The file ends inside the last row of tiles, which a cancelled load does not reach.
        Assert.Throws<CorruptDataException>(() => Raster.Load(new MemoryStream(data[..^8]), Context, Strict));
        Assert.ThrowsAny<OperationCanceledException>(
            () => Raster.LoadAsync(new MemoryStream(data[..^8]), context, Strict, cancel.Token).GetAwaiter().GetResult());
    }

    [Theory]
    [InlineData("gz")]
    [InlineData("xz")]
    public void ProbingACompressedFileInflatesOnlyWhatItReads(string kind)
    {
        byte[] data = Padded(kind, 4_000_000);
        EgamiContext tight = Context with { Limits = Context.Limits with { MaxTotalBytes = 1_000_000 } };

        RasterInfo info = Raster.Probe(new MemoryStream(data), tight);

        Assert.Equal((100, 100, 1), (info.Width, info.Height, info.LayerCount));
    }

    [Theory]
    [InlineData("gz")]
    [InlineData("xz")]
    public void TheInflatedFileCountsWithTheCanvases(string kind)
    {
        byte[] data = Padded(kind, 600_000);
        EgamiContext tight = Context with { Limits = Context.Limits with { MaxTotalBytes = 800_000 } };

        Assert.Throws<LimitExceededException>(() => Raster.Load(new MemoryStream(data), tight));
        using Raster flat = Raster.Load(new MemoryStream(data), Context);
        Assert.Equal(new Rgba8(1, 2, 3, 255), Assert.IsType<Raster<Rgba8>>(flat).Row(99)[99]);
    }

    /// <summary>A 100×100 file of one layer with <paramref name="zeros"/> more bytes after it, compressed.</summary>
    private static byte[] Padded(string kind, int zeros)
    {
        XcfFile file = new(100, 100);
        file.Layers.Add(new XcfEntry { Width = 100, Height = 100, Pixels = [.. Enumerable.Range(0, 100 * 100).SelectMany(_ => new byte[] { 1, 2, 3, 255 })] });
        byte[] plain = [.. file.Build(), .. new byte[zeros]];
        if (kind == "xz")
        {
            byte[] encoded = new byte[XzEncoder.MaxEncodedLength(plain.Length)];
            return encoded[..XzEncoder.Encode(plain, encoded, 1)];
        }

        MemoryStream output = new();
        using (GZipStream gzip = new(output, CompressionLevel.Fastest, leaveOpen: true))
        {
            gzip.Write(plain);
        }

        return output.ToArray();
    }

    private static XcfEntry Filtered(XcfEntry layer, params XcfEffect[] effects)
    {
        layer.Effects.AddRange(effects);
        return layer;
    }

    private static XcfEffect Effect(string operation, params (string Key, uint Type, byte[] Value)[] settings) =>
        new(operation, operation, true, settings) { Opacity = 1 };

    private static byte[] Text(string text)
    {
        byte[] data = new byte[4 + Encoding.UTF8.GetByteCount(text)];
        BinaryPrimitives.WriteInt32BigEndian(data, data.Length - 4);
        Encoding.UTF8.GetBytes(text, data.AsSpan(4));
        return data;
    }
}

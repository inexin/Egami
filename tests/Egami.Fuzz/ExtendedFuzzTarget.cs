using Egami.Formats;
using Egami.Formats.Extended;
using Egami.Formats.Extended.Dds;
using Egami.Formats.Extended.DjVu;
using Egami.Formats.Extended.Dpx;
using Egami.Formats.Extended.Fits;
using Egami.Formats.Extended.JpegLs;
using Egami.Formats.Extended.Krita;
using Egami.Formats.Extended.Ktx;
using Egami.Formats.Extended.Layers;
using Egami.Formats.Extended.OpenRaster;
using Egami.Formats.Extended.PaintNet;
using Egami.Formats.Extended.Pict;
using Egami.Formats.Extended.QuickDraw;
using Egami.Formats.Extended.Raw;
using Egami.Formats.Extended.Sixel;
using Egami.Formats.Extended.Xcf;
using Egami.Pixels;
using Egami.Quantization;

namespace Egami.Fuzz;

/// <summary>
/// The Egami.Formats.Extended fuzz targets (pcx, sgi, sun, xbm, xpm, wbmp, farbfeld, dds, ktx, ktx2, jpegls, dpx, cineon, fits, raw, djvu, sixel, openraster, xcf, krita, paintnet and pict): each loads its format every way, Probe,
/// Load leniently and strictly, as Rgba8 from a stream that cannot seek and row by row through RasterDecoder, which must agree
/// with Load; a file that loads is saved back in its format and must load again at its size. Only EgamiExceptions may escape.
/// </summary>
internal static class ExtendedFuzzTarget
{
    /// <summary>
    /// Checks the rows a decoder streamed against the rows Load gave. A method of its own: this loop in the giant Load method made
    /// the JIT compile an on-stack replacement of all of it, seconds long, on a tall picture, which AFL counted as a hang.
    /// </summary>
    private static void CompareRows(string name, Raster<Rgba8> band, Raster<Rgba8> converted, int y, int rows)
    {
        for (int i = 0; i < rows; i++)
        {
            if (!band.Row(i).SequenceEqual(converted.Row(y + i)))
            {
                throw new InvalidOperationException($"{name}: row {y + i} streams differently from Load.");
            }
        }
    }

    public static void Load(byte[] data, EgamiContext context, string name)
    {
        context = context.WithExtendedFormats();
        // The target name is the format's name without spaces, dashes and dots ("jpegls" for JPEG-LS, "paintnet" for Paint.NET) or its first word ("sun").
        FormatInfo format = context.Formats.First(f =>
            string.Equals(f.Name.Replace("-", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal).Replace(".", "", StringComparison.Ordinal), name, StringComparison.OrdinalIgnoreCase)
            || string.Equals(f.Name.Split(' ')[0], name, StringComparison.OrdinalIgnoreCase));
        context = context with { Formats = [format] };
        foreach (RecoveryMode recovery in (RecoveryMode[])[RecoveryMode.Lenient, RecoveryMode.Strict])
        {
            ReaderOptions options = new() { Recovery = recovery };
            try
            {
                RasterInfo info = Raster.Probe(data, format, context, options);
                using Raster raster = Raster.Load(data, format, context, options);
                // A damaged stored picture of an OpenRaster or Krita file leaves Load with the flattened layers, which its header cannot tell.
                if ((raster.Layout != info.Layout || raster.Width != info.Width || raster.Height != info.Height)
                    && !raster.Metadata.Warnings.Any(w => w.Id is "OpenRaster.MergedImageSkipped" or "Krita.MergedImageSkipped"))
                {
                    throw new InvalidOperationException($"{name}: Probe says {info.Width}×{info.Height} {info.Layout.ChannelOrder}, Load gives {raster.Width}×{raster.Height} {raster.Layout.ChannelOrder}.");
                }

                using Raster<Rgba8> converted = Raster.Load<Rgba8>(new ForwardOnlyStream(data), context, options);
                using RasterDecoder decoder = RasterDecoder.Open(new ForwardOnlyStream(data), context, options);
                using Raster<Rgba8> band = Raster.Create<Rgba8>(converted.Width, Math.Min(converted.Height, 16), context);
                int y = 0;
                while (decoder.ReadRows(band) is int rows and > 0)
                {
                    CompareRows(name, band, converted, y, rows);
                    y += rows;
                }

                if (format == DdsFormat.Info)
                {
                    using RasterList all = Raster.LoadAll(data, format, context, new DdsReaderOptions { Recovery = recovery, IncludeMipLevels = true, ReconstructNormalZ = true });
                    using Raster small = Raster.Load(data, format, context, options with { MinimumSize = new Size(1, 1) });
                }

                if (format == KtxFormat.Info || format == Ktx2Format.Info)
                {
                    using RasterList all = Raster.LoadAll(data, format, context, new KtxReaderOptions { Recovery = recovery, IncludeMipLevels = true, ReconstructNormalZ = true });
                    using RasterList stored = Raster.LoadAll(data, format, context, new KtxReaderOptions { Recovery = recovery, KeepStoredLayout = true });
                    using Raster small = Raster.Load(data, format, context, options with { MinimumSize = new Size(1, 1) });
                }

                if (format == DpxFormat.Info || format == CineonFormat.Info)
                {
                    // Every element, linearized, and written at each depth and byte order.
                    using RasterList all = Raster.LoadAll(data, format, context, new DpxReaderOptions { Recovery = recovery, Linearize = true });
                    foreach (int bits in (int[])[8, 10, 12, 16])
                    {
                        using MemoryStream coded = new();
                        raster.Save(coded, DpxFormat.Info, new DpxWriterOptions { BitsPerSample = bits, BigEndian = bits != 12 });
                        using Raster again = Raster.Load(coded.ToArray(), DpxFormat.Info, context.WithDpx(), new ReaderOptions { Recovery = RecoveryMode.Strict });
                        if (again.Width != raster.Width || again.Height != raster.Height)
                        {
                            throw new InvalidOperationException($"{name}: a {bits}-bit DPX file loads at another size.");
                        }
                    }
                }

                if (format == FitsFormat.Info)
                {
                    // Every stretch, every image and plane, a colour cube, and the file's own view of its HDUs.
                    foreach (FitsStretch stretch in Enum.GetValues<FitsStretch>())
                    {
                        using Raster stretched = Raster.Load(data, format, context, new FitsReaderOptions { Recovery = recovery, Stretch = stretch });
                    }

                    using RasterList all = Raster.LoadAll(data, format, context, options);
                    using Raster rgb = Raster.Load(data, format, context, new FitsReaderOptions { Recovery = recovery, Rgb = true });
                    FitsFile file = FitsFile.Load(new MemoryStream(data), context);
                    foreach (FitsHdu hdu in file.Hdus.Where(h => h.IsImage))
                    {
                        _ = file.ReadValues(hdu);
                    }
                }

                if (format == OpenRasterFormat.Info || format == KritaFormat.Info)
                {
                    using LayeredDocument document = LayeredImage.ReadLayers(new MemoryStream(data), options, context);
                    using Raster flat = document.Flatten();
                    _ = document.Merged;
                }

                if (format == XcfFormat.Info || format == PdnFormat.Info)
                {
                    using LayeredDocument document = LayeredImage.ReadLayers(new MemoryStream(data), options, context);
                    using Raster flat = document.Flatten();
                    if (flat.Width != raster.Width || flat.Height != raster.Height || flat.Layout != raster.Layout)
                    {
                        throw new InvalidOperationException($"{name}: the layers flatten to another size or layout than Load gives.");
                    }
                }

                if (format == DjVuFormat.Info)
                {
                    // Every page, alone and all at once.
                    using RasterList all = Raster.LoadAll(data, format, context, options);
                    for (int page = 0; page < Math.Min(info.ImageCount ?? 1, 8); page++)
                    {
                        using Raster one = Raster.Load(data, format, context, new DjVuReaderOptions { Recovery = recovery, Page = page });
                    }

                    // Each layer alone, and the hidden text of every page.
                    foreach (DjVuLayer layer in (DjVuLayer[])[DjVuLayer.Mask, DjVuLayer.Foreground, DjVuLayer.Background])
                    {
                        using Raster alone = Raster.Load(data, format, context, new DjVuReaderOptions { Recovery = recovery, Layer = layer });
                    }

                    _ = DjVuFormat.ReadText(data, context, options);
                    DjVuParts(data, context, options);
                }

                if (format == RawFormat.Info)
                {
                    // Every output and the develop's other paths: they must load at the size Probe gives.
                    foreach (RawReaderOptions raw in RawOptions(recovery))
                    {
                        RasterInfo rawInfo = Raster.Probe(data, format, context, raw);
                        using Raster other = Raster.Load(data, format, context, raw);
                        if (other.Width != rawInfo.Width || other.Height != rawInfo.Height)
                        {
                            throw new InvalidOperationException($"{name}: Probe says {rawInfo.Width}×{rawInfo.Height} for {raw.Output}, Load gives {other.Width}×{other.Height}.");
                        }
                    }

                    using RasterList all = Raster.LoadAll(data, format, context, options);
                    using Raster small = Raster.Load(data, format, context, options with { MinimumSize = new Size(1, 1) });
                }

                if (format == PictFormat.Info)
                {
                    // Both QuickDraws, at the picture frame and at its own resolution, on every screen depth: each must load at the size Probe gives.
                    foreach (QuickDrawVersion version in (QuickDrawVersion[])[QuickDrawVersion.MacOS9, QuickDrawVersion.MacRom])
                    {
                        foreach (PictResolution resolution in (PictResolution[])[PictResolution.PictureFrame, PictResolution.Native])
                        {
                            PictReaderOptions pict = new() { Recovery = recovery, QuickDraw = version, Resolution = resolution, ScreenDepth = version == QuickDrawVersion.MacRom ? 8 : 32 };
                            RasterInfo pictInfo = Raster.Probe(data, format, context, pict);
                            using Raster other = Raster.Load(data, format, context, pict);
                            if (other.Width != pictInfo.Width || other.Height != pictInfo.Height)
                            {
                                throw new InvalidOperationException($"{name}: Probe says {pictInfo.Width}×{pictInfo.Height} for {version} {resolution}, Load gives {other.Width}×{other.Height}.");
                            }
                        }
                    }
                }

                if (format == PictFormat.Info && recovery == RecoveryMode.Lenient)
                {
                    PictRoundTrips(data, context, format, raster, name);
                }

                if (format == SixelFormat.Info)
                {
                    // Every string as a frame, and the register numbers.
                    using RasterList all = Raster.LoadAll(data, format, context, options);
                    try
                    {
                        using IndexedImage indexed = IndexedImage.Load(data, context, options);
                        using MemoryStream coded = new();
                        indexed.Save(coded, format);
                        using Raster again = Raster.Load(coded.ToArray(), format, context);
                        if (again.Width != indexed.Width || again.Height != indexed.Height)
                        {
                            throw new InvalidOperationException($"{name}: a saved indexed image loads at another size.");
                        }
                    }
                    catch (NotSupportedException)
                    {
                        // More than 256 registers, or a register redefined after it was drawn with.
                    }
                }

                if (recovery == RecoveryMode.Lenient && format.Writer is not null)
                {
                    using MemoryStream output = new();
                    raster.Save(output, format);
                    using Raster back = Raster.Load(output.ToArray(), format, context);
                    if (back.Width != raster.Width || back.Height != raster.Height)
                    {
                        throw new InvalidOperationException($"{name}: a saved file loads at another size.");
                    }

                    if (format == JpegLsFormat.Info)
                    {
                        // Near-lossless, sample-interleaved, transformed and restarted coding of what loaded.
                        using MemoryStream coded = new();
                        raster.Save(coded, format, new JpegLsWriterOptions { Near = 2, BitsPerSample = 8, Interleave = JpegLsInterleave.Sample, ColorTransform = JpegLsColorTransform.Hp3, RestartInterval = 3 });
                        using Raster again = Raster.Load(coded.ToArray(), format, context, new ReaderOptions { Recovery = RecoveryMode.Strict });
                        if (again.Width != raster.Width || again.Height != raster.Height)
                        {
                            throw new InvalidOperationException($"{name}: a near-lossless file loads at another size.");
                        }
                    }
                }
            }
            catch (EgamiException)
            {
            }
            catch (NotSupportedException) when (recovery == RecoveryMode.Lenient || format == RawFormat.Info || format == PictFormat.Info)
            {
                // A writer refuses sizes its format cannot hold, such as PCX over 65,534 pixels wide; RAW, as core TIFF does,
                // refuses sample layouts and compressions it does not read, and PICT pixel formats and QuickTime codecs it does not draw.
            }
        }
    }

    // What loaded is written as every pixel format PICT stores without a palette and must load again at its size, the lossless ones to
    // the same pixels; and the picture is played into a recording port, whose picture must load at the port's size.
    private static void PictRoundTrips(byte[] data, EgamiContext context, FormatInfo format, Raster raster, string name)
    {
        using Raster<Rgba8> source = raster.As<Rgba8>();
        PictReaderOptions keep = new() { PreserveAlpha = true };
        foreach (PictPixelFormat pixelFormat in (PictPixelFormat[])[PictPixelFormat.Auto, PictPixelFormat.Rgb555, PictPixelFormat.Rgb888, PictPixelFormat.Argb8888])
        {
            using MemoryStream written = new();
            source.Save(written, format, new PictWriterOptions { PixelFormat = pixelFormat, FlattenOnto = pixelFormat == PictPixelFormat.Rgb888 ? new Rgba8(255, 255, 255, 255) : null });
            using Raster<Rgba8> back = Raster.Load<Rgba8>(written.ToArray(), format, context, keep);
            if (back.Width != source.Width || back.Height != source.Height)
            {
                throw new InvalidOperationException($"{name}: a {pixelFormat} picture loads at {back.Width}×{back.Height}, not {source.Width}×{source.Height}.");
            }

            if (pixelFormat is PictPixelFormat.Auto or PictPixelFormat.Argb8888)
            {
                for (int y = 0; y < source.Height; y++)
                {
                    if (!source.Row(y).SequenceEqual(back.Row(y)) && !AllTransparentColorsDiffer(source.Row(y), back.Row(y)))
                    {
                        throw new InvalidOperationException($"{name}: a {pixelFormat} picture loads other pixels in row {y}.");
                    }
                }
            }
        }

        QuickDrawPort port = new(48, 32);
        using PictureRecorder recorder = PictureRecorder.Open(port, port.PortRect);
        port.DrawPicture(data);
        using Raster<Rgba8> replay = Raster.Load<Rgba8>(recorder.Close(), format, context);
        if (replay.Width != 48 || replay.Height != 32)
        {
            throw new InvalidOperationException($"{name}: a recorded picture loads at {replay.Width}×{replay.Height}, not 48×32.");
        }
    }

    // A pixel with no alpha has whatever color its row held; Auto keeps colors of an image whose alpha is all opaque or stores the plane.
    private static bool AllTransparentColorsDiffer(ReadOnlySpan<Rgba8> a, ReadOnlySpan<Rgba8> b)
    {
        for (int x = 0; x < a.Length; x++)
        {
            if (a[x] != b[x] && !(a[x].A == 0 && b[x].A == 0))
            {
                return false;
            }
        }

        return true;
    }

    private static IEnumerable<RawReaderOptions> RawOptions(RecoveryMode recovery)
    {
        yield return new RawReaderOptions { Recovery = recovery, Output = RawOutput.Mosaic };
        yield return new RawReaderOptions { Recovery = recovery, Output = RawOutput.HalfSize, WhiteBalance = RawWhiteBalance.Auto };
        yield return new RawReaderOptions { Recovery = recovery, Output = RawOutput.Preview };
        yield return new RawReaderOptions
        {
            Recovery = recovery,
            Demosaic = RawDemosaicMethod.Malvar,
            Highlights = RawHighlightMode.Rebuild,
            LuminanceNoiseReduction = 50,
            WhiteBalance = RawWhiteBalance.Custom,
            Temperature = 3200,
            ConvertColorTo = Colors.ColorProfile.DisplayP3,
        };
        yield return new RawReaderOptions { Recovery = recovery, Demosaic = RawDemosaicMethod.Bilinear, Highlights = RawHighlightMode.Blend, ColorNoiseReduction = 0, LensCorrections = false, ApplyProfile = false };
    }

    /// <summary>
    /// Reads the first pages as their parts with <see cref="DjVuBook"/>, and codes each small page's JB2 shapes and blits as
    /// JBIG2 symbols (the shared shapes as globals), which Egami's JBIG2 decoder must read back strictly to the page's mask.
    /// </summary>
    private static void DjVuParts(byte[] data, EgamiContext context, ReaderOptions options)
    {
        using DjVuBook book = DjVuBook.Open(data, context, options);
        foreach (DjVuBookmark bookmark in book.Bookmarks)
        {
            _ = bookmark.Children.Count;
        }

        for (int i = 0; i < Math.Min(book.PageCount, 8); i++)
        {
            using DjVuPage page = book.ReadPage(i);
            if (page.MaskCoding is null || (long)page.Width * page.Height > 1 << 22 || page.Blits.Count == 0)
            {
                continue;
            }

            List<Egami.Formats.Jbig2.Jbig2Symbol>? shared = page.SharedShapes?.Shapes.Select(Symbol).ToList();
            Egami.Formats.Jbig2.Jbig2Page symbols = new(page.Width, page.Height);
            foreach (DjVuShape shape in page.Shapes)
            {
                symbols.Symbols.Add(Symbol(shape));
            }

            int stride = (page.Width + 7) / 8;
            byte[] mask = new byte[stride * page.Height];
            foreach (DjVuBlit blit in page.Blits)
            {
                symbols.Placements.Add(new Egami.Formats.Jbig2.Jbig2Placement(blit.Shape, blit.X, blit.Y));
                DjVuShape shape = page.ShapeOf(blit);
                int shapeStride = (shape.Width + 7) / 8;
                for (int sy = 0; sy < shape.Height; sy++)
                {
                    for (int sx = 0; sx < shape.Width; sx++)
                    {
                        int x = blit.X + sx, y = blit.Y + sy;
                        if ((uint)x < (uint)page.Width && (uint)y < (uint)page.Height && ((shape.Rows.Span[(sy * shapeStride) + (sx >> 3)] >> (7 - (sx & 7))) & 1) != 0)
                        {
                            mask[(y * stride) + (x >> 3)] |= (byte)(0x80 >> (x & 7));
                        }
                    }
                }
            }

            byte[] file = Egami.Formats.Jbig2.Jbig2Encoder.EncodeFile([symbols], shared);
            using Raster<Gray8> decoded = Raster.Load<Gray8>(file, context, new ReaderOptions { Recovery = RecoveryMode.Strict });
            for (int y = 0; y < page.Height; y++)
            {
                Span<Gray8> row = decoded.Row(y);
                for (int x = 0; x < page.Width; x++)
                {
                    if ((row[x].L == 0) != (((mask[(y * stride) + (x >> 3)] >> (7 - (x & 7))) & 1) != 0))
                    {
                        throw new InvalidOperationException($"djvu: page {i}'s shapes coded as JBIG2 decode differently at {x}, {y}.");
                    }
                }
            }
        }
    }

    private static Egami.Formats.Jbig2.Jbig2Symbol Symbol(DjVuShape shape)
    {
        return shape.Width == 0 ? new Egami.Formats.Jbig2.Jbig2Symbol(1, 1, new byte[1]) : new Egami.Formats.Jbig2.Jbig2Symbol(shape.Width, shape.Height, shape.Rows);
    }
}

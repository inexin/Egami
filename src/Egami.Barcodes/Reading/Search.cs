using System.Numerics;

namespace Egami.Barcodes.Reading;

/// <summary>Runs the readers over an image for one call of ReadBarcodes or ReadBarcode.</summary>
internal static class Search
{
    public static IReadOnlyList<BarcodeResult> Run(LuminanceImage image, BarcodeReaderOptions options, bool firstOnly)
    {
        bool tryInverted = options.TryInverted ?? options.Effort >= 5;
        if (options.PureBarcode)
        {
            BitImage bits = Binarizer.Global(image);
            if (PureReader.Read(image, bits, options.Formats, inverted: false, options.Code39FullAscii) is Found pure)
            {
                return [ToResult(pure, false)];
            }

            return tryInverted && PureReader.Read(image, bits.Complement(), options.Formats, inverted: true, options.Code39FullAscii) is Found inverted ? [ToResult(inverted, true)] : [];
        }

        return Scan(image, options, tryInverted, firstOnly);
    }

    /// <summary>
    /// The full search: every detector over the image, then duplicates merged; then, when asked, the same over the image with
    /// light and dark swapped. The inverted pass reuses the first pass's thresholds with the bits swapped, and the linear scan
    /// reads both ways from the same lines. On large images the binarization runs in stripes and the detectors side by side,
    /// up to the context's parallelism; each detector's results are kept in a fixed order, so the results do not depend on
    /// the number of threads.
    /// </summary>
    private static List<BarcodeResult> Scan(LuminanceImage image, BarcodeReaderOptions options, bool tryInverted, bool firstOnly)
    {
        BarcodeFormat formats = options.Formats;
        int effort = options.Effort;
        int threads = (long)image.Width * image.Height < 256 * 1024 ? 1 : Math.Max(1, (options.Context ?? EgamiContext.Default).MaxParallelism);
        // The local threshold serves the 2D detectors and, from effort 6, the linear scan; the global one the pure reader.
        bool matrix = IsMatrix(formats);
        BitImage? local = matrix || effort >= 5 ? Binarizer.Local(image, threads) : null;
        BitImage global = local is not null && (image.Width < 40 || image.Height < 40) ? local : Binarizer.Global(image);
        List<Found> linearInverted = [];
        bool fullAscii = options.Code39FullAscii;
        var jobs = Jobs(image, false, local, global, formats, effort, fullAscii);
        if ((formats & BarcodeFormat.Linear) != 0)
        {
            jobs.Add(() =>
            {
                (List<Found> normal, List<Found> inverted) = LinearScanner.Scan(image, effort >= 5 ? local : null, formats, effort, tryInverted, fullAscii);
                linearInverted = inverted;
                return normal;
            });
        }

        List<Found> first = Merge(image, inverted: false, RunJobs(jobs, threads));
        var results = first.Select(f => ToResult(f, false)).ToList();
        if (tryInverted && !(firstOnly && results.Count > 0))
        {
            // The local bits serve the inverted pass's 2D detectors only: the linear scan has read both ways already.
            BitImage? swapped = matrix ? local?.Complement() : null;
            jobs = Jobs(image, true, swapped, ReferenceEquals(global, local) ? swapped ?? local.Complement() : global.Complement(), formats, effort, fullAscii, first);
            jobs.Add(() => linearInverted);
            results.AddRange(Merge(image, inverted: true, RunJobs(jobs, threads)).Select(f => ToResult(f, true)));
        }

        return results;
    }

    /// <summary>
    /// The detectors for the formats asked for, over one pass's bits; in the inverted pass the gray levels that PDF417 samples
    /// are the inverted image's, made when first needed, and the Data Matrix and Aztec detectors skip what lies inside the
    /// first pass's 2D symbols (<paramref name="found"/>).
    /// </summary>
    private static List<Func<List<Found>>> Jobs(LuminanceImage image, bool inverted, BitImage? local, BitImage global, BarcodeFormat formats, int effort, bool code39FullAscii, List<Found>? found = null)
    {
        var offset = new Vector2(image.Left, image.Top);
        var jobs = new List<Func<List<Found>>>
        {
            () => PureReader.Read(image, global, formats, inverted, code39FullAscii, searching: true) is Found pure ? [pure] : [],
        };
        if (local is null)
        {
            return jobs;
        }

        // QR Code and Micro QR share the finder patterns, found once; Micro QR alone scans every third row (QR Code keeps
        // every row on small images, where a finder missed on one pass sends its detector to weaker candidates).
        var finders = new Lazy<List<QrDetector.Finder>>(() => QrDetector.FindFinders(local, effort, sparse: (formats & BarcodeFormat.Qr) == 0));
        if ((formats & BarcodeFormat.Qr) != 0)
        {
            jobs.Add(() => QrDetector.Detect(local, effort, offset, finders.Value));
        }

        if ((formats & BarcodeFormat.MicroQr) != 0)
        {
            jobs.Add(() => MicroQrDetector.Detect(local, finders.Value, offset));
        }

        if ((formats & BarcodeFormat.Rmqr) != 0)
        {
            jobs.Add(() => RmqrDetector.Detect(local, finders.Value, offset));
        }

        if ((formats & BarcodeFormat.DataMatrix) != 0)
        {
            jobs.Add(() => DataMatrixDetector.Detect(local, Shapes.Components(local, 10), offset, found?.Where(f => IsMatrix(f.Data.Format)).Select(f => f.Corners)));
        }

        if ((formats & BarcodeFormat.Aztec) != 0)
        {
            jobs.Add(() => AztecDetector.Detect(local, effort, offset, found?.Where(f => IsMatrix(f.Data.Format)).Select(f => f.Corners)));
        }

        if ((formats & BarcodeFormat.MaxiCode) != 0)
        {
            jobs.Add(() => MaxiCodeDetector.Detect(local, effort, offset));
        }

        if ((formats & BarcodeFormat.Pdf417) != 0)
        {
            jobs.Add(() => Pdf417Detector.Detect(local, inverted ? image.Inverted() : image, effort, offset));
        }

        if ((formats & BarcodeFormat.MicroPdf417) != 0)
        {
            jobs.Add(() => MicroPdf417Detector.Detect(local, inverted ? image.Inverted() : image, effort, offset));
        }

        return jobs;
    }

    private static List<Found> RunJobs(List<Func<List<Found>>> jobs, int threads)
    {
        var found = new List<Found>[jobs.Count];
        if (threads > 1 && jobs.Count > 1)
        {
            Parallel.For(0, jobs.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(threads, jobs.Count) }, i => found[i] = jobs[i]());
        }
        else
        {
            for (int i = 0; i < jobs.Count; i++)
            {
                found[i] = jobs[i]();
            }
        }

        return [.. found.SelectMany(f => f)];
    }

    /// <summary>Keeps one result per symbol: the same format and text found again near the same place is a duplicate.</summary>
    private static List<Found> Merge(LuminanceImage image, bool inverted, List<Found> results)
    {
        var kept = new List<Found>();
        Found[] matrices = [.. results.Where(f => IsMatrix(f.Data.Format))];
        foreach (Found found in results)
        {
            // A linear read inside a 2D symbol is part of that symbol.
            Vector2 center = Center(found.Corners);
            if (!IsMatrix(found.Data.Format) && matrices.Any(m => Inside(m.Corners, center)))
            {
                continue;
            }

            bool duplicate = kept.Any(k => k.Data.Format == found.Data.Format && k.Data.Text == found.Data.Text
                && SamePlace(k.Corners, found.Corners, found.Data.Format) && !TwoLabels(image, inverted, k, found));
            if (!duplicate)
            {
                kept.Add(found);
            }
        }

        // Reading order: top to bottom, then left to right.
        return [.. kept.OrderBy(f => MathF.Round(Center(f.Corners).Y / 32)).ThenBy(f => Center(f.Corners).X)];
    }

    /// <summary>
    /// Whether two reads of one content are of one symbol: a 2D symbol's reads overlap, a linear symbol's line up along it.
    /// A stacked DataBar is read from pieces, anywhere near.
    /// </summary>
    private static bool SamePlace(Vector2[] a, Vector2[] b, BarcodeFormat format)
    {
        Vector2 first = Center(a), second = Center(b);
        if (IsMatrix(format))
        {
            return Inside(a, second) || Inside(b, first) || Vector2.Distance(first, second) < MathF.Min(Size(a), Size(b)) / 2;
        }

        Vector2 along = a[1] - a[0];
        return Vector2.Distance(first, second) < Size(a) + Size(b)
            && ((format & DataBarCollector.Formats) != 0 || MathF.Abs(Vector2.Dot(second - first, along)) <= along.LengthSquared() / 2);
    }

    /// <summary>Whether two linear reads lined up along each other are two symbols all the same, with light picture between them.</summary>
    private static bool TwoLabels(LuminanceImage image, bool inverted, Found a, Found b)
    {
        BarcodeFormat format = a.Data.Format;
        if (IsMatrix(format) || (format & DataBarCollector.Formats) != 0)
        {
            return false;
        }

        // A result's corners are its first line's ends and its last line's, the latter the other way round; a read of one line
        // has two corners. All are in the source image's coordinates.
        var offset = new Vector2(image.Left, image.Top);
        ((Vector2 From, Vector2 To) Top, (Vector2 From, Vector2 To) Bottom) Lines(Vector2[] c) =>
            c.Length == 4 ? ((c[0] - offset, c[1] - offset), (c[3] - offset, c[2] - offset)) : ((c[0] - offset, c[1] - offset), (c[0] - offset, c[1] - offset));
        var first = Lines(a.Corners);
        var second = Lines(b.Corners);
        int light = -1;
        return LinearScanner.Apart(image, inverted, first.Top, first.Bottom, ((second.Top.From + second.Bottom.From) / 2, (second.Top.To + second.Bottom.To) / 2), ref light);
    }

    private static bool IsMatrix(BarcodeFormat format) => (format & (BarcodeFormat.Matrix | BarcodeFormat.MaxiCode | BarcodeFormat.MicroPdf417)) != 0;

    /// <summary>Whether a point is inside a convex quadrilateral.</summary>
    internal static bool Inside(Vector2[] quad, Vector2 point)
    {
        int sign = 0;
        for (int i = 0; i < quad.Length; i++)
        {
            Vector2 a = quad[i], b = quad[(i + 1) % quad.Length];
            float cross = ((b.X - a.X) * (point.Y - a.Y)) - ((b.Y - a.Y) * (point.X - a.X));
            int s = Math.Sign(cross);
            if (s != 0)
            {
                if (sign != 0 && s != sign)
                {
                    return false;
                }

                sign = s;
            }
        }

        return true;
    }

    private static float Size(Vector2[] corners)
    {
        float size = 0;
        for (int i = 0; i < corners.Length; i++)
        {
            size = MathF.Max(size, Vector2.Distance(corners[i], corners[(i + 1) % corners.Length]));
        }

        return size;
    }

    private static BarcodeResult ToResult(Found found, bool inverted)
    {
        DecodedData data = found.Data;
        return new BarcodeResult(data.Format, data.Text, data.Bytes, found.Corners)
        {
            Eci = data.Eci,
            Gs1 = data.Gs1,
            ErrorsCorrected = data.ErrorsCorrected,
            Inverted = inverted,
            Mirrored = data.Mirrored,
            AddOn = data.AddOn,
            Version = data.Version,
            ErrorLevel = data.ErrorLevel,
            SymbolSize = data.SymbolSize,
            StructuredAppend = data.StructuredAppend,
        };
    }

    internal static Vector2 Center(Vector2[] corners)
    {
        Vector2 sum = Vector2.Zero;
        foreach (Vector2 c in corners)
        {
            sum += c;
        }

        return sum / corners.Length;
    }
}

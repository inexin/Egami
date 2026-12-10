using Egami.Drawing;
using Egami.Formats;
using Egami.Formats.Bmp;
using Egami.Formats.Jpeg;
using Egami.Formats.Png;
using Egami.Formats.Tiff;
using Egami.Metadata;
using Egami.Metafiles;
using Egami.Pixels;

namespace Egami.SystemDrawing.Printing;

/// <summary>The file format an <see cref="ImagePageWriter"/> writes. Egami's own type.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="image-printer"/>
/// </example>
public enum ImagePrintFormat
{
    /// <summary>A PNG per page.</summary>
    Png,

    /// <summary>A JPEG per page.</summary>
    Jpeg,

    /// <summary>A BMP per page.</summary>
    Bmp,

    /// <summary>One TIFF of all the pages: Deflate, or CCITT Group 4 in black and white.</summary>
    Tiff,

    /// <summary>An EMF per page, drawn as vectors (EMF+ with a GDI copy).</summary>
    Emf,
}

/// <summary>The colors an <see cref="ImagePageWriter"/> writes pages in. Egami's own type.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="image-printer"/>
/// </example>
public enum ImageColorMode
{
    /// <summary>24-bit color.</summary>
    Color,

    /// <summary>8-bit gray.</summary>
    Grayscale,

    /// <summary>One bit per pixel: black where the gray is below half, else white, as a fax or a laser printer's text mode.</summary>
    BlackAndWhite,
}

/// <summary>How an <see cref="ImagePageWriter"/> writes pages. Egami's own type.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="image-printer"/>
/// </example>
public sealed record class ImagePrinterOptions
{
    private readonly int? _resolution;
    private readonly int _jpegQuality = 90;

    /// <summary>
    /// Gets the format, or <see langword="null"/> (the default) for the one the file's extension names (.png, .jpg or .jpeg, .bmp,
    /// .tif or .tiff, .emf), and PNG for any other.
    /// </summary>
    public ImagePrintFormat? Format { get; init; }

    /// <summary>
    /// Gets the resolution of the images in dots per inch, or <see langword="null"/> (the default) for 300 from
    /// <see cref="PrinterRegistry.AddImagePrinter"/>, and the page's own (the printer's, or the page settings'
    /// <see cref="PageSettings.PrinterResolution"/>) for an <see cref="ImagePageWriter"/> made directly. An EMF takes it as its
    /// reference device's resolution.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 to 2400.</exception>
    public int? Resolution
    {
        get => _resolution;
        init => _resolution = value is null or (>= 1 and <= 2400) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The resolution is 1 to 2400 dots per inch.");
    }

    /// <summary>
    /// Gets the colors pages are written in; <see cref="ImageColorMode.Color"/> by default, and gray when the document's default
    /// page settings turn <see cref="PageSettings.Color"/> off. An EMF keeps the page's colors.
    /// </summary>
    public ImageColorMode ColorMode { get; init; }

    /// <summary>Gets the JPEG quality, 1 to 100; 90 by default.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 to 100.</exception>
    public int JpegQuality
    {
        get => _jpegQuality;
        init => _jpegQuality = value is >= 1 and <= 100 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The quality is 1 to 100.");
    }

    /// <summary>
    /// Gets the folder an image printer writes to when a job prints to the printer rather than to a file, named after the
    /// document; <see langword="null"/> (the default) for the current directory.
    /// </summary>
    public string? Directory { get; init; }
}

/// <summary>
/// A page writer that writes each page as an image: a PNG, JPEG, BMP or EMF per page, or one multi-page TIFF. Pages are drawn on
/// a white raster at the chosen resolution and written in the chosen colors. Written to a file, a one-page job is that file;
/// with more pages, each per-page file gets its page number (<c>report-1.png</c>, <c>report-2.png</c>). Aborting deletes what
/// was written. Egami's own type; register it as a printer with <see cref="PrinterRegistry.AddImagePrinter"/>.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="image-printer"/>
/// </example>
public sealed class ImagePageWriter : PageWriter
{
    private readonly string? _path;
    private readonly Func<int, Stream>? _open;
    private readonly ImagePrinterOptions _options;
    private readonly ImageColorMode _mode;
    private readonly List<string> _files = [];
    private readonly List<Raster> _tiffPages = [];
    private Raster<Rgba8>? _raster;
    private EmfCanvas? _emf;
    private Stream? _emfStream;
    private float _dpi;

    /// <summary>Initializes a new instance of the <see cref="ImagePageWriter"/> class that writes to a file.</summary>
    /// <param name="path">The file; per-page formats number it when the job has more than one page.</param>
    /// <param name="options">How to write, or <see langword="null"/> for the defaults.</param>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="path"/> is empty.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="image-printer"/>
    /// </example>
    public ImagePageWriter(string path, ImagePrinterOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        _path = path;
        _options = options ?? new ImagePrinterOptions();
        Format = _options.Format ?? FormatFor(path) ?? ImagePrintFormat.Png;
        _mode = _options.ColorMode;
    }

    /// <summary>Initializes a new instance of the <see cref="ImagePageWriter"/> class that writes to streams.</summary>
    /// <param name="open">
    /// Gives the stream for a page, by its number from 1, for per-page formats; a TIFF asks once, for page 1, when the document
    /// closes. The writer writes from the stream's position and leaves it open.
    /// </param>
    /// <param name="format">The format.</param>
    /// <param name="options">How to write, or <see langword="null"/> for the defaults; its format is ignored.</param>
    /// <exception cref="ArgumentNullException"><paramref name="open"/> is <see langword="null"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="image-printer"/>
    /// </example>
    public ImagePageWriter(Func<int, Stream> open, ImagePrintFormat format, ImagePrinterOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(open);
        _open = open;
        _options = options ?? new ImagePrinterOptions();
        Format = format;
        _mode = _options.ColorMode;
    }

    private ImagePageWriter(string path, ImagePrinterOptions options, ImageColorMode mode)
        : this(path, options)
    {
        _mode = mode;
    }

    /// <summary>Gets the format the writer writes.</summary>
    public ImagePrintFormat Format { get; }

    /// <summary>Gets the files written so far, in page order; empty when writing to streams.</summary>
    public IReadOnlyList<string> Files => _files;

    /// <summary>The format a file's extension names, or null.</summary>
    internal static ImagePrintFormat? FormatFor(string path) => System.IO.Path.GetExtension(path).ToUpperInvariant() switch
    {
        ".PNG" => ImagePrintFormat.Png,
        ".JPG" or ".JPEG" => ImagePrintFormat.Jpeg,
        ".BMP" => ImagePrintFormat.Bmp,
        ".TIF" or ".TIFF" => ImagePrintFormat.Tiff,
        ".EMF" => ImagePrintFormat.Emf,
        _ => null,
    };

    /// <summary>The writer an image printer opens for a job: to its file, or to a file named after the document.</summary>
    internal static ImagePageWriter ForJob(PrintJob job, ImagePrinterOptions options)
    {
        string path = job.FileName ?? System.IO.Path.Combine(options.Directory ?? Environment.CurrentDirectory, FileName(job.DocumentName) + Extension(options.Format ?? ImagePrintFormat.Png));
        ImageColorMode mode = options.ColorMode == ImageColorMode.Color && !job.PageSettings.Color ? ImageColorMode.Grayscale : options.ColorMode;
        return new ImagePageWriter(path, options.Resolution is null ? options with { Resolution = 300 } : options, mode);
    }

    /// <inheritdoc/>
    protected override Canvas OnBeginPage(float width, float height, float resolution)
    {
        _dpi = _options.Resolution ?? resolution;
        int w = Math.Max(1, (int)MathF.Round(width * _dpi / 72)), h = Math.Max(1, (int)MathF.Round(height * _dpi / 72));
        float scale = _dpi / resolution;
        if (Format == ImagePrintFormat.Emf)
        {
            _emfStream = PageStream(PageCount + 1);
            _emf = new EmfCanvas(_emfStream, w, h, new EmfWriteOptions { Dpi = _dpi, Text = EmfText.Glyphs });
            _emf.Scale(scale, scale);
            return _emf;
        }

        _raster = Raster.Create(w, h, Rgba8.White);
        Canvas canvas = _raster.CreateCanvas();
        canvas.Scale(scale, scale);
        return canvas;
    }

    /// <inheritdoc/>
    protected override void OnEndPage(Canvas page)
    {
        page.Dispose();
        if (Format == ImagePrintFormat.Emf)
        {
            _emf = null;
            FinishStream(ref _emfStream);
            return;
        }

        using Raster<Rgba8> raster = _raster!;
        _raster = null;
        Raster image = Converted(raster);
        image.Metadata.Resolution = new Resolution(_dpi, _dpi, ResolutionUnit.PerInch);
        if (Format == ImagePrintFormat.Tiff)
        {
            _tiffPages.Add(image);
            return;
        }

        using (image)
        {
            Stream? stream = PageStream(PageCount);
            try
            {
                image.Save(stream, Info(), Options(image));
            }
            finally
            {
                FinishStream(ref stream);
            }
        }
    }

    /// <inheritdoc/>
    protected override void OnClose()
    {
        if (Format != ImagePrintFormat.Tiff || _tiffPages.Count == 0)
        {
            return;
        }

        Stream? stream = _path is not null ? Created(_path) : _open!(1);
        if (_path is not null)
        {
            _files.Add(_path);
        }

        try
        {
            Raster.SaveAll(_tiffPages, stream, TiffFormat.Info, Options(_tiffPages[0]));
        }
        finally
        {
            FinishStream(ref stream);
            DisposePages();
        }
    }

    /// <inheritdoc/>
    protected override void OnAbort()
    {
        _emf?.Dispose();
        _emf = null;
        _emfStream?.Dispose();
        _emfStream = null;
        _raster?.Dispose();
        _raster = null;
        DisposePages();
        foreach (string file in _files)
        {
            File.Delete(file);
        }

        _files.Clear();
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _raster?.Dispose();
            _emfStream?.Dispose();
            DisposePages();
        }

        base.Dispose(disposing);
    }

    private static string Extension(ImagePrintFormat format) => format switch
    {
        ImagePrintFormat.Jpeg => ".jpg",
        ImagePrintFormat.Bmp => ".bmp",
        ImagePrintFormat.Tiff => ".tif",
        ImagePrintFormat.Emf => ".emf",
        _ => ".png",
    };

    /// <summary>
    /// A document's name as a file name: characters a Windows file name cannot hold (control characters and &lt; &gt; : " / \ | ? *)
    /// become underscores, on every OS, so the name is the same everywhere.
    /// </summary>
    private static string FileName(string document)
    {
        string name = new([.. document.Select(c => c < 32 || "<>:\"/\\|?*".Contains(c, StringComparison.Ordinal) ? '_' : c)]);
        return name.Trim().Length == 0 ? "document" : name.Trim();
    }

    private static FileStream Created(string path) => new(path, FileMode.Create, FileAccess.Write, FileShare.None);

    /// <summary>The stream for a per-page file: the path for the first page; from the second, each page's numbered name.</summary>
    private Stream PageStream(int page)
    {
        if (_path is null)
        {
            return _open!(page);
        }

        string path = _path;
        if (page > 1)
        {
            if (page == 2)
            {
                // The first page had the plain name while it was the only one; it takes its number now.
                string first = Numbered(1);
                File.Move(_files[0], first, overwrite: true);
                _files[0] = first;
            }

            path = Numbered(page);
        }

        FileStream stream = Created(path);
        _files.Add(path);
        return stream;
    }

    private string Numbered(int page)
    {
        string dir = System.IO.Path.GetDirectoryName(_path) ?? "";
        return System.IO.Path.Combine(dir, $"{System.IO.Path.GetFileNameWithoutExtension(_path)}-{page}{System.IO.Path.GetExtension(_path)}");
    }

    /// <summary>Closes a file the writer opened; a caller's stream is flushed and left open.</summary>
    private void FinishStream(ref Stream? stream)
    {
        if (stream is null)
        {
            return;
        }

        if (_path is not null)
        {
            stream.Dispose();
        }
        else
        {
            stream.Flush();
        }

        stream = null;
    }

    /// <summary>The page in the writer's colors: 24-bit color, 8-bit gray, or gray of only black and white.</summary>
    private Raster Converted(Raster<Rgba8> page)
    {
        if (_mode == ImageColorMode.Color)
        {
            return page.As<Rgb8>();
        }

        Raster<Gray8> gray = page.As<Gray8>();
        if (_mode == ImageColorMode.BlackAndWhite)
        {
            for (int y = 0; y < gray.Height; y++)
            {
                foreach (ref Gray8 p in gray.Row(y))
                {
                    p = new Gray8(p.L < 128 ? (byte)0 : (byte)255);
                }
            }
        }

        return gray;
    }

    private FormatInfo Info() => Format switch
    {
        ImagePrintFormat.Jpeg => JpegFormat.Info,
        ImagePrintFormat.Bmp => BmpFormat.Info,
        _ => PngFormat.Info,
    };

    private WriterOptions Options(Raster image)
    {
        bool bilevel = _mode == ImageColorMode.BlackAndWhite;
        return Format switch
        {
            ImagePrintFormat.Jpeg => new JpegWriterOptions { Quality = _options.JpegQuality },
            ImagePrintFormat.Bmp => new BmpWriterOptions { PixelFormat = bilevel ? BmpPixelFormat.Indexed1 : image is Raster<Gray8> ? BmpPixelFormat.Indexed8 : BmpPixelFormat.Bgr24 },
            ImagePrintFormat.Tiff => new TiffWriterOptions { Compression = bilevel ? TiffCompression.CcittGroup4 : TiffCompression.Deflate },
            _ => new PngWriterOptions { BitDepth = bilevel ? 1 : null },
        };
    }

    private void DisposePages()
    {
        foreach (Raster page in _tiffPages)
        {
            page.Dispose();
        }

        _tiffPages.Clear();
    }
}

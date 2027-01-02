using System.CommandLine;
using System.Text;

using Egami.Cli.Host;
using Egami.Cli.Pipeline;
using Egami.Formats.Extended.DjVu;
using Egami.Metadata;
using Egami.Ocr;
using Egami.Pixels;

namespace Egami.Cli.Commands;

/// <summary>
/// <c>egami ocr</c> (2.12, design Q10): the text of images through an OCR program the user names, such as Tesseract, written
/// as plain text, hOCR or ALTO. Egami ships no engine; the program runs once per image, as <see cref="CommandOcrEngine"/>.
/// Without a program, a DjVu document's hidden text is read instead, every page, through <see cref="DjVuFormat"/>.
/// </summary>
internal static class OcrCommand
{
    public static Command Create(CliSession session)
    {
        ImageOptions options = new();
        Option<string> engine = new("--engine-command")
        {
            Description = "The OCR program and its arguments, run once per image: {image} is the image (PNG), {output} the result file without extension, {langs} the languages, {dpi} the resolution. It must write hOCR or ALTO, such as \"tesseract {image} {output} -l {langs} --dpi {dpi} hocr\". Without it, DjVu files give the text they hide under their pages.",
            HelpName = "command",
        };
        Option<string?> output = new("--output", "-o")
        {
            Description = "Where to write: a file, a folder, a template with {name}, {ext}, {dir} and {index}, or - (the default) for standard output.",
            HelpName = "path",
        };
        Option<string?> asFormat = new("--as") { Description = "text, hocr or alto; by default from -o's extension (.txt, .hocr or .html, .xml), else text.", HelpName = "text|hocr|alto" };
        Option<string?> languages = new("--lang", "-l") { Description = "The languages to read, as the program names them, joined by + or commas, such as eng+nor.", HelpName = "languages" };
        Option<int?> timeout = new("--engine-timeout") { Description = "Seconds one run of the program may take; 300 by default.", HelpName = "seconds" };
        Command command = new("ocr", "Read the text of images with an OCR program (Tesseract or any that writes hOCR or ALTO), or a DjVu file's hidden text, as plain text, hOCR or ALTO.");
        command.Arguments.Add(options.Inputs);
        command.Options.Add(engine);
        command.Options.Add(output);
        command.Options.Add(asFormat);
        command.Options.Add(languages);
        command.Options.Add(timeout);
        command.Options.Add(options.Recursive);
        command.Options.Add(options.Jobs);
        command.Options.Add(options.FailFast);
        command.SetAction(result =>
        {
            string? engineCommand = result.GetValue(engine) is { Length: > 0 } text ? text : null;
            string[] langs = (result.GetValue(languages) ?? string.Empty).Split(['+', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            int seconds = result.GetValue(timeout) ?? 300;
            if (seconds <= 0)
            {
                throw new UsageException("--engine-timeout must be more than 0 seconds.");
            }

            List<InputFile> inputs = options.ExpandInputs(session, result);
            if (engineCommand is null && inputs.Any(input => input.Path is not { } path || !DjVuFormat.Info.Extensions.Contains(Path.GetExtension(path).TrimStart('.'), StringComparer.OrdinalIgnoreCase)))
            {
                throw new UsageException("--engine-command names the OCR program, such as \"tesseract {image} {output} -l {langs} --dpi {dpi} hocr\"; only DjVu files (.djvu, .djv) give their hidden text without one.");
            }

            OutputTemplate template = OutputTemplate.Parse(result.GetValue(output) ?? "-");
            if (inputs.Count > 1 && !template.IsStdout && !template.IsPerInput && !template.IsFolder(session))
            {
                throw new UsageException($"{inputs.Count} inputs would all be written to '{template.Text}'; give a folder or a template with {{name}}, such as text/{{name}}.txt.");
            }

            string kind = result.GetValue(asFormat)?.ToLowerInvariant() ?? (template.IsStdout || template.IsFolder(session) ? "text" : Path.GetExtension(template.Text).ToLowerInvariant() switch
            {
                ".hocr" or ".html" or ".htm" => "hocr",
                ".xml" or ".alto" => "alto",
                _ => "text",
            });
            if (kind is not ("text" or "hocr" or "alto"))
            {
                throw new UsageException($"--as '{kind}' is not text, hocr or alto.");
            }

            CommandOcrEngine? ocr = engineCommand is null ? null : new(engineCommand, new CommandOcrOptions { Languages = langs, Timeout = TimeSpan.FromSeconds(seconds) });
            string extension = kind switch { "hocr" => "hocr", "alto" => "xml", _ => "txt" };
            BatchOptions batch = options.Batch(session, result) with { Jobs = template.IsStdout ? 1 : result.GetValue(options.Jobs) };

            // A folder gets a file named after each input, as the image commands write it.
            string Target(InputFile file) => template.IsStdout ? "-"
                : template.IsFolder(session) ? Path.Combine(template.FolderFor(session, file, extension), $"{file.Name}.{extension}")
                : session.ResolvePath(template.Resolve(file, extension));

            // hOCR and ALTO are one document each, so on standard output the pages of all inputs go into one.
            List<OcrResult>? together = template.IsStdout && kind != "text" ? [] : null;
            Batch.CheckOutputs(session, inputs, file => [Target(file)]);
            int code = Batch.Run(session, inputs, batch, InputSource.Each(input =>
            {
                IReadOnlyList<OcrResult> pages = ocr is null
                    ? DjVuFormat.ReadText(input.File.Path!, session.Context, session.Reading(null, input.File.Path))
                    : [Recognize(session, input, ocr, langs)];

                if (together is not null)
                {
                    together.AddRange(pages);
                    return [];
                }

                if (template.IsStdout)
                {
                    if (inputs.Count > 1)
                    {
                        session.Console.Text.WriteLine($"== {input.File.Display} ==");
                    }

                    Print(session, kind, pages);
                    return [];
                }

                string path = Target(input.File);
                Output.Write(session, path, stream => WritePages(stream, kind, pages));
                session.Info($"{input.File.Display}: {pages.Sum(page => page.Words.Count())} words");
                return [path];
            }));

            if (together is { Count: > 0 })
            {
                Print(session, kind, together);
            }

            return code;
        });
        return command;
    }

    private static void WritePages(Stream stream, string kind, IReadOnlyList<OcrResult> pages)
    {
        switch (kind)
        {
            case "hocr":
                Hocr.Write(stream, pages);
                break;
            case "alto":
                Alto.Write(stream, pages);
                break;
            default:
                stream.Write(Encoding.UTF8.GetBytes(string.Join("\n\f", pages.Select(page => page.Text)) + "\n"));
                break;
        }
    }

    private static void Print(CliSession session, string kind, IReadOnlyList<OcrResult> pages)
    {
        using MemoryStream buffer = new();
        WritePages(buffer, kind, pages);
        session.Console.Text.Write(Encoding.UTF8.GetString(buffer.ToArray()));
        session.Console.Text.Flush();
    }

    /// <summary>Runs the OCR program on the input's image.</summary>
    private static OcrResult Recognize(CliSession session, InputSource input, CommandOcrEngine ocr, string[] langs)
    {
        // The program gets the picture as it is seen: upright, in sRGB.
        using Raster image = input.Load(session, new Formats.ReaderOptions { ConvertColorTo = Colors.ColorProfile.Srgb });
        image.Apply(ops => ops.AutoOrient());
        using Raster<Rgba8> pixels = image.As<Rgba8>();
        // The shared --dpi (CommonOptions), which also draws a drawing input at that resolution.
        double resolution = session.Dpi ?? Dpi(image.Metadata.Resolution) ?? 300;
        OcrRequest request = new(pixels) { Dpi = resolution, Languages = langs };
        OcrResult read = ocr.RecognizeAsync(request, session.Cancellation).GetAwaiter().GetResult();
        return read.ImageSize.Width == 0 ? read with { ImageSize = new Size(pixels.Width, pixels.Height) } : read;
    }

    /// <summary>The image's resolution in pixels per inch, or <see langword="null"/> when it does not say.</summary>
    private static double? Dpi(Resolution? resolution)
    {
        return resolution switch
        {
            { Unit: ResolutionUnit.PerInch, X: > 0 } r => r.X,
            { Unit: ResolutionUnit.PerCentimeter, X: > 0 } r => r.X * 2.54,
            { Unit: ResolutionUnit.PerMeter, X: > 0 } r => r.X * 0.0254,
            _ => null,
        };
    }
}

using System.CommandLine;
using System.Text;

using Egami.Cli.Host;
using Egami.Cli.Pipeline;
using Egami.Colors;
using Egami.Formats;
using Egami.Formats.Extended.Sixel;
using Egami.Pixels;
using Egami.Quantization;

namespace Egami.Cli.Commands;

/// <summary><c>egami show</c>: pictures drawn in the terminal, as Sixel or in half blocks.</summary>
internal static class ShowCommand
{
    // How long the terminal has to say what it can do.
    private static readonly TimeSpan Patience = TimeSpan.FromMilliseconds(200);

    // The sixteen colors of a Windows console, in ConsoleColor's order (its default palette, "Campbell"), and transparency.
    private static readonly Palette ConsolePalette = Palette.FromColors(
        [
            new(12, 12, 12, 255), new(0, 55, 218, 255), new(19, 161, 14, 255), new(58, 150, 221, 255), new(197, 15, 31, 255), new(136, 23, 152, 255),
            new(193, 156, 0, 255), new(204, 204, 204, 255), new(118, 118, 118, 255), new(59, 120, 255, 255), new(22, 198, 12, 255), new(97, 214, 214, 255),
            new(231, 72, 86, 255), new(180, 0, 158, 255), new(249, 241, 165, 255), new(242, 242, 242, 255), new(0, 0, 0, 0),
        ],
        transparentIndex: 16);

    public static Command Create(CliSession session)
    {
        Argument<string[]> inputs = new("inputs") { Description = "Files or globs, or - for standard input.", Arity = ArgumentArity.OneOrMore };
        Option<int?> width = new("--width") { Description = "Fit the picture into this many character columns instead of the window's.", HelpName = "cells" };
        Option<int?> height = new("--height") { Description = "Fit the picture into this many lines instead of the window's.", HelpName = "cells" };
        Option<string> protocol = new("--protocol")
        {
            Description = "How to draw: auto (Sixel where the terminal says it can, else half blocks), sixel or blocks.",
            HelpName = "auto|sixel|blocks",
            DefaultValueFactory = _ => "auto",
        };
        protocol.AcceptOnlyFromAmong("auto", "sixel", "blocks");
        Option<int?> frame = new("--frame") { Description = "Show this frame of an animation, from 0.", HelpName = "number" };
        Option<bool> play = new("--play") { Description = "Play an animation in place, until a key or its last loop." };
        Command command = new("show", "Draw pictures in the terminal, fitted to the window, each under its name.");
        command.Arguments.Add(inputs);
        command.Options.Add(width);
        command.Options.Add(height);
        command.Options.Add(protocol);
        command.Options.Add(frame);
        command.Options.Add(play);
        command.SetAction(result =>
        {
            GlobalOptions.Configure(session, result);
            Request request = new(result.GetValue(width), result.GetValue(height), result.GetValue(protocol)!, result.GetValue(frame), result.GetValue(play));
            if (request.Width is < 1 or > 10_000 || request.Height is < 1 or > 10_000)
            {
                throw new UsageException("--width and --height are a number of character cells from 1 to 10000.");
            }

            if (request.Frame is < 0)
            {
                throw new UsageException("--frame counts from 0.");
            }

            if (request.Play && request.Frame is not null)
            {
                throw new UsageException("Give --play or --frame, not both.");
            }

            List<InputFile> files = Globber.Expand(session, result.GetValue(inputs) ?? [], recursive: false);
            Screen screen = Screen.Open(session, request);

            // Sixel written to a file or a pipe for one picture is a Sixel file, so no name goes above it.
            bool named = screen.Terminal is not null || !screen.Sixel || files.Count > 1;
            using Stream output = session.Console.Out();
            int code = ExitCodes.Success;
            foreach (InputFile file in files)
            {
                session.Cancellation.ThrowIfCancellationRequested();
                try
                {
                    Show(session, screen, request, file, named, output);
                }
                catch (Exception error) when (error is not UsageException && session.Failure(error) is { } failed)
                {
                    session.Error($"{file.Display}: {session.Message(error)}");
                    code = code == ExitCodes.Success ? failed : code;
                }
            }

            output.Flush();
            return code;
        });
        return command;
    }

    private static void Show(CliSession session, Screen screen, Request request, InputFile file, bool named, Stream output)
    {
        InputSource source = new(file);
        ReaderOptions read = new() { ConvertColorTo = ColorProfile.Srgb };
        bool play = request.Play && screen.Terminal is not null && screen.Ansi;
        if (request.Play && !play)
        {
            session.Warn("--play needs a terminal that takes escape sequences; showing the first frame.");
        }

        if (request.Frame is { } number)
        {
            int count = source.Probe(session).FrameCount ?? 1;
            if (number >= count)
            {
                throw new InvalidOperationException($"it has {count} frame{(count == 1 ? string.Empty : "s")}, numbered from 0, so there is no frame {number}.");
            }

            read = read with { Frames = number..(number + 1) };
        }
        else if (!play)
        {
            read = read with { Frames = ..1 };
        }

        using Raster loaded = source.Load(session, read);
        using Raster<Rgba8> upright = loaded.As<Rgba8>();
        upright.Apply(ops => ops.AutoOrient());
        (int pixelsWide, int pixelsHigh, int rows) = screen.Fit(upright.Width, upright.Height);
        using Raster<Rgba8> sized = upright.Derive(ops => ops.Resize(pixelsWide, pixelsHigh));
        // Only the pixels are drawn: a writer would warn that it cannot hold the rest.
        sized.Metadata.FormatDetails = null;
        sized.Metadata.Exif = null;
        sized.Metadata.Iptc = null;
        sized.Metadata.Xmp = default;
        sized.Metadata.IccProfile = default;

        string name = named ? file.Display + "\n" : string.Empty;
        if (!screen.Ansi)
        {
            screen.Terminal!.Write(name, null, null);
            using IndexedImage indexed = sized.ToIndexed(new PaletteOptions { FixedPalette = ConsolePalette });
            HalfBlocks.Write(screen.Terminal, indexed.Indices, indexed.Width, indexed.Height);
            return;
        }

        output.Write(Encoding.UTF8.GetBytes(name));
        if (!play || sized.Frames.Count < 2)
        {
            output.Write(screen.Encode(sized, animated: false));
            output.Flush();
            return;
        }

        // Every frame is encoded once, ahead of the first, so playing costs only the writing.
        List<byte[]> frames = [];
        List<TimeSpan> delays = [];
        for (int i = 0; i < sized.Frames.Count; i++)
        {
            using Raster<Rgba8> still = sized.CopyFrame(i);
            frames.Add(screen.Encode(still, animated: true));

            // A frame with no time of its own shows for a tenth of a second, as in a browser.
            TimeSpan delay = sized.Frames[i].Metadata.Delay;
            delays.Add(delay > TimeSpan.Zero ? delay : TimeSpan.FromMilliseconds(100));
        }

        TerminalAnimation.Play(screen.Terminal!, output, rows, frames, delays, loaded.Metadata.LoopCount, session.Cancellation);
    }

    /// <summary>What the command line asked for.</summary>
    private sealed record Request(int? Width, int? Height, string Protocol, int? Frame, bool Play);

    /// <summary>Where the pictures go: the terminal if there is one, how to draw, and the box to fit them into.</summary>
    private sealed record Screen(ITerminal? Terminal, bool Ansi, bool Sixel, int Columns, int Rows, int CellWidth, int CellHeight, bool Given)
    {
        public static Screen Open(CliSession session, Request request)
        {
            ITerminal? terminal = session.Console.Terminal;
            bool ansi = terminal?.Ansi ?? true;
            if (!ansi && request.Protocol == "sixel")
            {
                throw new UsageException("This console does not take escape sequences, so it cannot draw Sixel; use Windows Terminal, or --protocol blocks.");
            }

            TerminalReport report = terminal is { CanRead: true } && ansi ? TerminalReport.Query(terminal, Patience) : TerminalReport.Silent;
            bool sixel = request.Protocol == "sixel" || (request.Protocol == "auto" && report.Sixel);

            // One line for the name above the picture and one for the prompt below it.
            int columns = request.Width ?? report.Columns ?? terminal?.Size?.Columns ?? 80;
            int rows = request.Height ?? Math.Max(1, (report.Rows ?? terminal?.Size?.Rows ?? 24) - 2);
            return new Screen(terminal, ansi, sixel, columns, rows, report.CellWidth ?? 10, report.CellHeight ?? 20, request.Width is not null || request.Height is not null);
        }

        /// <summary>
        /// The pixels to resize a picture to, and the lines it then takes. It keeps its shape on screen, and is enlarged only
        /// into a box the command line gave: else a small picture keeps a pixel of its own a pixel, or a half block, of the screen.
        /// </summary>
        public (int Width, int Height, int Rows) Fit(int width, int height)
        {
            // A half block is a cell wide and half a cell high.
            double boxWidth = (double)Columns * CellWidth, boxHeight = (double)Rows * CellHeight, half = CellHeight / 2.0;
            double scale = Math.Min(boxWidth / width, boxHeight / height);
            if (!Given)
            {
                scale = Math.Min(scale, Sixel ? 1 : CellWidth);
            }

            if (Sixel)
            {
                int across = Round(width * scale, (int)boxWidth), down = Round(height * scale, (int)boxHeight);
                return (across, down, ((down - 1) / CellHeight) + 1);
            }

            int columns = Round(width * scale / CellWidth, Columns), halves = Round(height * scale / half, Rows * 2);
            return (columns, halves, (halves + 1) / 2);
        }

        /// <summary>A frame as the bytes that draw it.</summary>
        public byte[] Encode(Raster<Rgba8> picture, bool animated)
        {
            if (Sixel)
            {
                if (animated)
                {
                    // What a frame does not draw would leave the one before it showing through.
                    picture.Apply(ops => ops.Flatten(new Rgba8(0, 0, 0, 255)));
                }

                using MemoryStream coded = new();
                picture.Save(coded, SixelFormat.Info);
                if (!animated)
                {
                    coded.WriteByte((byte)'\n');
                }

                return coded.ToArray();
            }

            byte[] pixels = new byte[picture.Width * picture.Height * 4];
            for (int y = 0; y < picture.Height; y++)
            {
                System.Runtime.InteropServices.MemoryMarshal.AsBytes(picture.Row(y)).CopyTo(pixels.AsSpan(y * picture.Width * 4));
            }

            return HalfBlocks.Encode(pixels, picture.Width, picture.Height);
        }

        private static int Round(double value, int most) => Math.Clamp((int)Math.Round(value), 1, Math.Max(1, most));
    }
}

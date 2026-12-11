using System.Net;
using System.Text;

using Egami.Formats;
using Egami.Streaming;

namespace Egami.Fuzz;

/// <summary>
/// The httprange fuzz target (COG stage C). The first 32 bytes script a web server in a handler, one byte per request in turn:
/// an honest 206, the whole file with 200, 404, 412, 416, a Content-Range header made of input bytes (parsed by
/// System.Net.Http as a real response's would be), a body cut short or too long, a total that differs, a weak or a changing
/// ETag. The rest of the input is the file. <see cref="HttpRangeStream"/> is then probed and loaded (whole, a window and an
/// overview, synchronously and asynchronously), read at offsets and copied from start to end. Only an <see cref="IOException"/>,
/// a <see cref="NotSupportedException"/>, an <see cref="EgamiException"/> or, for a region off the image, an
/// <see cref="ArgumentOutOfRangeException"/> may come out; while the server tells the truth,
/// what the stream reads must be the file's bytes, and a load must give what a load of the same bytes in memory gives.
/// </summary>
internal static class HttpRangeFuzzTarget
{
    private const int Script = 32;

    private static readonly Uri Address = new("https://fuzz.example/file.tif");

    private static readonly EgamiContext s_context = EgamiContext.Default with
    {
        MaxParallelism = 1,
        Limits = SafetyLimits.Default with { MaxPixels = 1 << 20, MaxTotalBytes = 64L * 1024 * 1024, MaxMetadataBytes = 1024 * 1024 },
    };

    public static void Run(byte[] data)
    {
        if (data.Length < Script)
        {
            return;
        }

        byte[] file = data[Script..];
        Server server = new(data.AsSpan(0, Script).ToArray(), file);
        using HttpClient client = new(server, disposeHandler: false);

        // Reads at offsets the script's last bytes pick, then from start to end.
        Guard(() =>
        {
            using HttpRangeStream stream = new(Address, client);
            long length = stream.Length;
            Check(server, length == file.Length, "length");
            byte[] part = new byte[1 + (data[30] * 97)];
            long at = Math.Min(length, data[31] * 251L);
            stream.Position = at;
            int got = stream.ReadAtLeast(part, part.Length, throwOnEndOfStream: false);
            Check(server, got <= length - at, "read past the end");

            // A dishonest server may give another length; the bytes are compared only where the file has them.
            bool same = at + got <= file.Length && part.AsSpan(0, got).SequenceEqual(file.AsSpan((int)at, got));
            Check(server, same, "read at an offset");
            stream.Position = 0;
            using MemoryStream copy = new();
            stream.CopyTo(copy);
            Check(server, copy.ToArray().AsSpan().SequenceEqual(file), "copy");
        });

        // Probes and loads, which must agree with the same bytes in memory while the server is honest.
        Load(server, client, file, ReaderOptions.Default);
        Load(server, client, file, new ReaderOptions { Region = new Rect(data[28] % 64, data[29] % 64, 1 + (data[30] % 64), 1 + (data[31] % 64)) });
        Load(server, client, file, new ReaderOptions { MinimumSize = new Size(1 + (data[29] % 32), 1 + (data[30] % 32)) });

        Guard(() =>
        {
            using HttpRangeStream stream = HttpRangeStream.OpenAsync(Address, client).GetAwaiter().GetResult();
            _ = Raster.ProbeAsync(stream, s_context).GetAwaiter().GetResult();
            using Raster raster = Raster.LoadAsync(stream, s_context, new ReaderOptions { Region = new Rect(0, 0, 16, 16) }).GetAwaiter().GetResult();
        });
    }

    private static void Load(Server server, HttpClient client, byte[] file, ReaderOptions options)
    {
        string? expected = Describe(() =>
        {
            using Raster<Pixels.Rgba16> raster = Raster.Load<Pixels.Rgba16>(new MemoryStream(file), s_context, options);
            return Hash(raster);
        });

        server.Restart();
        string? actual = null;
        Guard(() =>
        {
            using HttpRangeStream stream = new(Address, client);
            _ = Raster.Probe(stream, s_context, options);
            stream.Position = 0;
            using Raster<Pixels.Rgba16> raster = Raster.Load<Pixels.Rgba16>(stream, s_context, options);
            actual = Hash(raster);
        });

        if (expected is not null && actual is not null)
        {
            Check(server, expected == actual, "a load differs from the same bytes in memory");
        }
    }

    private static string? Describe(Func<string> load)
    {
        try
        {
            return load();
        }
        catch (Exception e) when (Expected(e))
        {
            return null;
        }
    }

    private static string Hash(Raster<Pixels.Rgba16> pixels)
    {
        HashCode hash = new();
        hash.Add(pixels.Width);
        hash.Add(pixels.Height);
        for (int y = 0; y < pixels.Height; y++)
        {
            hash.AddBytes(System.Runtime.InteropServices.MemoryMarshal.AsBytes(pixels.Row(y)));
        }

        return hash.ToHashCode().ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private static void Guard(Action work)
    {
        try
        {
            work();
        }
        catch (Exception e) when (e is IOException || Expected(e))
        {
        }
    }

    /// <summary>What a load of the bytes in memory may throw too: a damaged or unsupported file, or a region off the image.</summary>
    private static bool Expected(Exception e) =>
        e is EgamiException or NotSupportedException || (e is ArgumentOutOfRangeException { ParamName: "region" });

    private static void Check(Server server, bool holds, string what)
    {
        if (!holds && server.Honest)
        {
            throw new InvalidOperationException($"An honest server, and yet: {what}.");
        }
    }

    /// <summary>A web server whose answers the script picks, one byte per request.</summary>
    private sealed class Server(byte[] script, byte[] file) : HttpMessageHandler
    {
        private int _request;

        /// <summary>Gets whether every answer so far told the truth.</summary>
        public bool Honest { get; private set; } = true;

        /// <summary>Starts the script again, for the next read.</summary>
        public void Restart()
        {
            _request = 0;
            Honest = true;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            byte step = script[_request++ % script.Length];
            System.Net.Http.Headers.RangeItemHeaderValue? range = request.Headers.Range?.Ranges.FirstOrDefault();
            long from = range?.From ?? 0;
            long to = Math.Min(range?.To ?? file.Length - 1, file.Length - 1);
            HttpResponseMessage response = new(HttpStatusCode.PartialContent);
            string tag = (step & 0x80) != 0 ? "W/\"a\"" : "\"a\"";
            if ((step & 0x40) != 0 && _request > 1)
            {
                // The file changed: the tag no longer matches what If-Match carries.
                tag = "\"b\"";
                if (request.Headers.IfMatch.Count > 0)
                {
                    response.StatusCode = HttpStatusCode.PreconditionFailed;
                    response.Content = new ByteArrayContent([]);
                    return Task.FromResult(response);
                }
            }

            response.Headers.TryAddWithoutValidation("ETag", tag);
            switch (step & 7)
            {
                case 4:
                    response.StatusCode = HttpStatusCode.OK;
                    response.Content = new ByteArrayContent(file);
                    return Task.FromResult(response);
                case 5:
                    Honest = false;
                    response.StatusCode = (step & 8) != 0 ? HttpStatusCode.NotFound : HttpStatusCode.RequestedRangeNotSatisfiable;
                    response.Content = new ByteArrayContent([]);
                    response.Content.Headers.TryAddWithoutValidation("Content-Range", $"bytes */{file.Length}");
                    return Task.FromResult(response);
                default:
                    break;
            }

            if (from >= file.Length)
            {
                response.StatusCode = HttpStatusCode.RequestedRangeNotSatisfiable;
                response.Content = new ByteArrayContent([]);
                response.Content.Headers.TryAddWithoutValidation("Content-Range", $"bytes */{file.Length}");
                return Task.FromResult(response);
            }

            byte[] body = file.AsSpan((int)from, (int)(to - from + 1)).ToArray();
            string contentRange = $"bytes {from}-{to}/{file.Length}";
            switch (step & 7)
            {
                case 6:
                    // A Content-Range of the script's own bytes, parsed as a server's would be.
                    Honest = false;
                    contentRange = Encoding.Latin1.GetString(script, (step >> 3) % 8, 12);
                    break;
                case 7:
                    Honest = false;
                    body = (step & 8) != 0 ? body[..(body.Length / 2)] : [.. body, .. body];
                    contentRange = (step & 16) != 0 ? $"bytes {from}-{to}/{file.Length + 1}" : contentRange;
                    break;
                default:
                    break;
            }

            response.Content = new ByteArrayContent(body);
            response.Content.Headers.TryAddWithoutValidation("Content-Range", contentRange);
            return Task.FromResult(response);
        }
    }
}

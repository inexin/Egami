using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace Egami.Cli.Hosting;

/// <summary>
/// The <c>--trace &lt;file.json&gt;</c> switch of the family's tools: an in-process <see cref="ActivityListener"/> on Egami's
/// activity sources ("Egami" and every "Egami.*" package source) that writes what it heard as Chrome Trace Event JSON when the
/// command ends, for Perfetto or chrome://tracing. Each activity is a complete ("X") event with its tags as arguments, and each
/// of its events an instant ("i") event on the same thread.
/// </summary>
internal sealed class TraceFile : IDisposable
{
    /// <summary>The switch, as written on the command line.</summary>
    public const string Switch = "--trace";

    /// <summary>The description the tools' help shows.</summary>
    public const string Description = "Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.";

    private const string ThreadProperty = "egami.cli.thread";

    private readonly ConcurrentQueue<Activity> _stopped = new();
    private readonly ActivityListener _listener;
    private readonly string _path;
    private readonly string _tool;

    private TraceFile(string path, string tool)
    {
        _path = path;
        _tool = tool;
        _listener = new ActivityListener
        {
            ShouldListenTo = source => IsEgami(source.Name),
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStarted = activity => activity.SetCustomProperty(ThreadProperty, Environment.CurrentManagedThreadId),
            ActivityStopped = _stopped.Enqueue,
        };
        ActivitySource.AddActivityListener(_listener);
    }

    /// <summary>
    /// Takes <c>--trace &lt;file&gt;</c> or <c>--trace=&lt;file&gt;</c> out of the arguments, before a <c>--</c> that ends the
    /// options, so every command takes it, the ones that parse their own arguments included.
    /// </summary>
    /// <param name="args">The command line.</param>
    /// <param name="path">The file named, or <see langword="null"/>.</param>
    /// <returns>The arguments without the switch.</returns>
    /// <exception cref="UsageException">The switch names no file, or comes twice.</exception>
    public static string[] Take(string[] args, out string? path)
    {
        path = null;
        List<string> rest = new(args.Length);
        int i = 0;
        for (; i < args.Length && args[i] != "--"; i++)
        {
            string arg = args[i];
            string? value;
            if (arg == Switch)
            {
                value = i + 1 < args.Length && !args[i + 1].StartsWith('-') ? args[++i] : null;
            }
            else if (arg.StartsWith(Switch + "=", StringComparison.Ordinal))
            {
                value = arg[(Switch.Length + 1)..];
            }
            else
            {
                rest.Add(arg);
                continue;
            }

            if (string.IsNullOrEmpty(value))
            {
                throw new UsageException("--trace needs a file to write, such as --trace trace.json.");
            }

            if (path is not null)
            {
                throw new UsageException("--trace is given twice.");
            }

            path = value;
        }

        if (path is null)
        {
            return args;
        }

        rest.AddRange(args[i..]);
        return [.. rest];
    }

    /// <summary>
    /// Runs a tool's command line, first taking <c>--trace</c> out of it; with a file named, listens while the command runs and
    /// writes the file after it, whatever its exit code.
    /// </summary>
    /// <param name="args">The command line.</param>
    /// <param name="tool">The tool's name, for messages and as the process's name in the trace.</param>
    /// <param name="console">Where errors go.</param>
    /// <param name="workingDirectory">The folder a relative file is in.</param>
    /// <param name="run">Runs the rest of the command line and returns its exit code.</param>
    /// <returns>The command's exit code, or <see cref="ExitCodes.Failed"/> when it worked but the trace could not be written.</returns>
    public static int Run(string[] args, string tool, CliConsole console, string workingDirectory, Func<string[], int> run)
    {
        string[] rest;
        string? path;
        try
        {
            rest = Take(args, out path);
        }
        catch (UsageException error)
        {
            console.Error.WriteLine($"{tool}: error: {error.Message}");
            return ExitCodes.Usage;
        }

        if (path is null)
        {
            return run(rest);
        }

        TraceFile trace = new(Path.GetFullPath(path, workingDirectory), tool);
        int code;
        try
        {
            code = run(rest);
        }
        catch
        {
            trace._listener.Dispose();
            throw;
        }

        try
        {
            trace.Dispose();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            console.Error.WriteLine($"{tool}: error: the trace could not be written: {error.Message}");
            return code == ExitCodes.Success ? ExitCodes.Failed : code;
        }

        return code;
    }

    /// <summary>Gets whether a source is one of Egami's: "Egami" or "Egami.&lt;package&gt;".</summary>
    public static bool IsEgami(string name) => name == "Egami" || name.StartsWith("Egami.", StringComparison.Ordinal);

    /// <summary>Stops listening and writes the file.</summary>
    public void Dispose()
    {
        _listener.Dispose();
        Activity[] activities = [.. _stopped.OrderBy(a => a.StartTimeUtc)];
        DateTime origin = activities.Length > 0 ? activities[0].StartTimeUtc : DateTime.UtcNow;
        string? folder = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(folder))
        {
            Directory.CreateDirectory(folder);
        }

        using FileStream file = new(_path, FileMode.Create, FileAccess.Write, FileShare.None);
        using Utf8JsonWriter json = new(file, new JsonWriterOptions { Indented = false });
        json.WriteStartObject();
        json.WriteString("displayTimeUnit", "ms");
        json.WriteStartArray("traceEvents");
        int pid = Environment.ProcessId;
        json.WriteStartObject();
        json.WriteString("name", "process_name");
        json.WriteString("ph", "M");
        json.WriteNumber("pid", pid);
        json.WriteStartObject("args");
        json.WriteString("name", _tool);
        json.WriteEndObject();
        json.WriteEndObject();
        foreach (Activity activity in activities)
        {
            int tid = activity.GetCustomProperty(ThreadProperty) is int thread ? thread : 0;
            json.WriteStartObject();
            json.WriteString("name", activity.DisplayName);
            json.WriteString("cat", activity.Source.Name);
            json.WriteString("ph", "X");
            json.WriteNumber("ts", Microseconds(activity.StartTimeUtc - origin));
            json.WriteNumber("dur", Microseconds(activity.Duration));
            json.WriteNumber("pid", pid);
            json.WriteNumber("tid", tid);
            json.WriteStartObject("args");
            json.WriteString("span", activity.SpanId.ToHexString());
            if (activity.ParentSpanId != default)
            {
                json.WriteString("parent", activity.ParentSpanId.ToHexString());
            }

            if (activity.Status == ActivityStatusCode.Error)
            {
                json.WriteString("status", "error");
            }

            foreach (KeyValuePair<string, object?> tag in activity.TagObjects)
            {
                Write(json, tag.Key, tag.Value);
            }

            json.WriteEndObject();
            json.WriteEndObject();
            foreach (ActivityEvent e in activity.Events)
            {
                json.WriteStartObject();
                json.WriteString("name", e.Name);
                json.WriteString("cat", activity.Source.Name);
                json.WriteString("ph", "i");
                json.WriteString("s", "t");
                json.WriteNumber("ts", Microseconds(e.Timestamp.UtcDateTime - origin));
                json.WriteNumber("pid", pid);
                json.WriteNumber("tid", tid);
                json.WriteStartObject("args");
                foreach (KeyValuePair<string, object?> tag in e.Tags)
                {
                    // An exception event's stack trace holds paths of the machine that built the tool: the type and message are enough.
                    if (tag.Key != "exception.stacktrace")
                    {
                        Write(json, tag.Key, tag.Value);
                    }
                }

                json.WriteEndObject();
                json.WriteEndObject();
            }
        }

        json.WriteEndArray();
        json.WriteEndObject();
    }

    private static double Microseconds(TimeSpan time) => Math.Round(time.Ticks / (double)TimeSpan.TicksPerMicrosecond, 3);

    private static void Write(Utf8JsonWriter json, string name, object? value)
    {
        switch (value)
        {
            case null:
                json.WriteNull(name);
                break;
            case string text:
                json.WriteString(name, text);
                break;
            case bool flag:
                json.WriteBoolean(name, flag);
                break;
            case int number:
                json.WriteNumber(name, number);
                break;
            case long number:
                json.WriteNumber(name, number);
                break;
            case double number when double.IsFinite(number):
                json.WriteNumber(name, number);
                break;
            case float number when float.IsFinite(number):
                json.WriteNumber(name, number);
                break;
            default:
                json.WriteString(name, Convert.ToString(value, CultureInfo.InvariantCulture));
                break;
        }
    }
}

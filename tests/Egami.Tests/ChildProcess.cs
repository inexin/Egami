using System.Diagnostics;

namespace Egami.Tests;

/// <summary>
/// Runs a test method again in its own process: a stack overflow ends that process and fails the test, not the whole run.
/// </summary>
internal static class ChildProcess
{
    private const string Variable = "EGAMI_TESTS_CHILD";

    internal static bool IsChild => Environment.GetEnvironmentVariable(Variable) == "1";

    internal static void AssertPasses(Type type, string method)
    {
        ProcessStartInfo start = new("dotnet", ["exec", type.Assembly.Location, "-method", type.FullName + "." + method])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.Environment[Variable] = "1";
        using Process process = Process.Start(start)!;
        Task<string> output = process.StandardOutput.ReadToEndAsync(), errors = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(TimeSpan.FromMinutes(2)))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail("The process did not end.");
        }

        Assert.True(process.ExitCode == 0 && output.Result.Contains("Total: 1,", StringComparison.Ordinal),
            $"exit code {process.ExitCode}: {output.Result} {errors.Result[..Math.Min(errors.Result.Length, 2000)]}");
    }

    /// <summary>Runs <paramref name="action"/> on a thread with a small stack.</summary>
    internal static void OnSmallStack(Action action)
    {
        Exception? failure = null;
        Thread thread = new(
            () =>
            {
                try
                {
                    action();
                }
                catch (Exception e)
                {
                    failure = e;
                }
            },
            256 * 1024);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
    }
}

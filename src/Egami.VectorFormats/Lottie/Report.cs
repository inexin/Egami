namespace Egami.VectorFormats.Lottie;

/// <summary>What a load skipped or changed, each thing once.</summary>
internal sealed class LottieReport
{
    private const int MaxWarnings = 100;

    private readonly List<EgamiDiagnostic> _warnings = [];
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);

    public IReadOnlyList<EgamiDiagnostic> Warnings => _warnings;

    public void Warn(string id, string message)
    {
        if (_warnings.Count < MaxWarnings && _seen.Add(id + "\n" + message))
        {
            _warnings.Add(new EgamiDiagnostic(DiagnosticLevel.Warning, "Lottie", id, message, null, null));
        }
    }

    public void Deliver(EgamiContext context)
    {
        if (_warnings.Count == 0 || context.Diagnostics is null)
        {
            return;
        }

        using DiagnosticReporter reporter = context.StartDiagnostics();
        foreach (EgamiDiagnostic warning in _warnings)
        {
            reporter.Report(warning);
        }
    }
}

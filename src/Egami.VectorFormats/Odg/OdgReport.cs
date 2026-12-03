namespace Egami.VectorFormats.Odg;

/// <summary>
/// Collects what a load or a drawing skipped or assumed, as warnings with Odg.* or Cdr.* ids, their source the id's prefix, each message once, and hands them to the
/// context.
/// </summary>
internal sealed class OdgReport
{
    /// <summary>The most warnings one report keeps; a broken file must not fill memory with them.</summary>
    private const int MaxWarnings = 1000;

    private readonly List<EgamiDiagnostic> _warnings = [];
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);

    /// <summary>Gets the warnings so far.</summary>
    public IReadOnlyList<EgamiDiagnostic> Warnings => _warnings;

    /// <summary>Gets or sets the page the warnings are about, from 0, or null.</summary>
    public int? Page { get; set; }

    /// <summary>Reports something skipped or assumed, once per id and message.</summary>
    /// <param name="id">The id, such as <c>Odg.ShapeSkipped</c>.</param>
    /// <param name="message">What happened and what was done, as a sentence.</param>
    public void Warn(string id, string message)
    {
        if (_warnings.Count < MaxWarnings && _seen.Add(id + "\n" + message))
        {
            _warnings.Add(new EgamiDiagnostic(DiagnosticLevel.Warning, id[..Math.Max(0, id.IndexOf('.'))], id, message, null, Page));
        }
    }

    /// <summary>Sends the warnings to the context's diagnostics handler.</summary>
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

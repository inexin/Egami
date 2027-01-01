using Egami.GdiPlus;

namespace Egami.Metafiles.Reading;

/// <summary>Collects what a load or a playback skipped, as warnings with Metafile.* ids, and hands them to the context.</summary>
internal sealed class MetafileReport
{
    /// <summary>The bytes of metafiles inside metafiles one playback plays in all, each play counted.</summary>
    private const long MaxNestedBytes = 256 << 20;

    private readonly List<EgamiDiagnostic> _warnings = [];
    private long _decoded;
    private long _nested;

    /// <summary>What the compound pens of one playback may still cost, nested metafiles included.</summary>
    public GdiPlusWorkBudget Pens { get; } = new();

    /// <summary>
    /// What combining the clips and regions of one playback may still cost, nested metafiles included: some seconds of the
    /// path solver in all, past which only operations that cost next to nothing are run.
    /// </summary>
    public GdiPlusWorkBudget Clips { get; } = new() { Left = 1 << 23 };

    /// <summary>
    /// Counts a bitmap's pixels toward what one playback, nested metafiles included, decodes in all. False, with nothing counted
    /// and a warning, past <paramref name="limit"/>.
    /// </summary>
    public bool TryDecode(long width, long height, long limit)
    {
        // Four bytes a pixel; the sizes are checked apart so that their product cannot overflow.
        if (width > 0 && height > 0 && (width > (limit - _decoded) / 4 || height > (limit - _decoded) / 4 / width))
        {
            if (_overBudget.Add("bitmap"))
            {
                Warn("Metafile.BadBitmap", "Bitmaps past what one playback decodes in all (SafetyLimits.MaxTotalBytes) are not drawn.");
            }

            return false;
        }

        _decoded += Math.Max(0, width) * Math.Max(0, height) * 4;
        return true;
    }

    /// <summary>Counts one play of a metafile inside a metafile. False, with a warning, once they are past the budget.</summary>
    public bool TryPlayNested(long length)
    {
        if (_nested >= MaxNestedBytes)
        {
            if (_overBudget.Add("nested"))
            {
                Warn("Metafile.TooDeep", "Metafiles inside this one are drawn so often that the rest of them are left out.");
            }

            return false;
        }

        _nested += length + 4096;
        return true;
    }

    private readonly HashSet<string> _overBudget = [];

    /// <summary>Gets the warnings so far.</summary>
    public IReadOnlyList<EgamiDiagnostic> Warnings => _warnings;

    /// <summary>Reports something skipped or assumed.</summary>
    /// <param name="id">The id, such as <c>Metafile.TruncatedRecord</c>.</param>
    /// <param name="message">What happened and what was done, as a sentence.</param>
    /// <param name="offset">The byte offset in the (inflated) file, if known.</param>
    public void Warn(string id, string message, long? offset = null) =>
        _warnings.Add(new EgamiDiagnostic(DiagnosticLevel.Warning, "Metafile", id, message, offset, null));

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

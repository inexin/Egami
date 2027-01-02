using Egami.Operations.Color;
using Egami.Operations.Geometry;
using Egami.Pixels;

namespace Egami.Operations.Tone;

/// <summary>
/// Runs a <see cref="ColorFilter"/> in one pass over the frame: the planner fuses adjacent filters and color matrices into one, so a
/// chain of tone steps reads and writes each pixel once.
/// </summary>
internal sealed class FilterOperation(ColorFilter filter, List<float[]>? owned = null, ColorFilter? opaque = null)
    : IRasterOperation, Scopes.IRunsOnViews, IHoldsBuffers
{
    internal ColorFilter Filter => filter;

    /// <summary>Gets the filter that runs on pixel types without alpha, when steps fused into this one change alpha.</summary>
    internal ColorFilter? Opaque => opaque;

    public Size OutputSize(Size input) => input;

    /// <summary>Returns a color matrix chain as a filter step, stage for stage.</summary>
    internal static FilterOperation From(ColorMatrixOperation matrices)
    {
        return new FilterOperation(Stages(matrices), opaque: matrices.Opaque is null ? null : Stages(matrices.Opaque));

        ColorFilter Stages(ColorMatrixOperation chain) =>
            ColorFilter.FromStages([.. chain.Stages.Select(m => new MatrixStage(m))]).OnlyChannels(matrices.Channels);
    }

    /// <summary>Returns the tables a measured step rented for this filter, once the chain has run.</summary>
    public void ReleaseBuffers()
    {
        if (owned is null)
        {
            return;
        }

        foreach (float[] table in owned)
        {
            System.Buffers.ArrayPool<float>.Shared.Return(table);
        }

        owned.Clear();
    }

    /// <summary>Returns this step followed by <paramref name="next"/> as one step.</summary>
    internal FilterOperation Then(FilterOperation next)
    {
        ColorFilter fused = filter.Then(next.Filter);
        ColorFilter first = opaque ?? filter;
        bool changesAlpha = first.Stages.Any(stage => stage.ChangesAlpha);
        if (!changesAlpha && next.Opaque is null)
        {
            return new(fused);
        }

        // A pixel type without alpha stores none between two steps, so the step after reads 1.
        if (changesAlpha)
        {
            first = first.Then(ColorFilter.FromStages(new MatrixStage(OpaqueAlpha)));
        }

        return new(fused, opaque: first.Then(next.Opaque ?? next.Filter));
    }

    private static ColorMatrix OpaqueAlpha { get; } = new([1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 1]);

    public void Run<TPixel>(OperationInput<TPixel> input)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        ColorFilter run = opaque is not null && TPixel.Layout.Alpha == AlphaKind.None ? opaque : filter;
        if (run.IsIdentity)
        {
            OperationRows.CopyIfSeparate(input);
            return;
        }

        using FilterProgram<TPixel> program = new(run.Stages);
        input.ForEachBand((start, end) =>
        {
            for (int y = start; y < end; y++)
            {
                program.RunRow(input.Source.Row(y), input.Destination.Row(y));
            }
        });
    }
}

using Egami.Fonts.Parsing;
using Egami.Fonts.Variations;

namespace Egami.Fonts.Subsetting;

/// <summary>
/// The axes a <see cref="SubsetOptions.KeepVariations"/> subset pins (those <see cref="SubsetOptions.Variations"/> names) and the
/// position it pins them at, for partial instancing as fontTools' instancer does it: each variation region or tuple is scaled by its
/// tents over the pinned axes at their pins and keeps only the other axes; one that no longer varies along any of them folds into
/// the default values, which are the face's at the pins with the other axes at their defaults (<see cref="Base"/>).
/// </summary>
internal sealed class AxisPins
{
    private AxisPins(Typeface root, Typeface @base, bool[] pinned, float[] user, float[] coords, float[] mapped)
    {
        Root = root;
        Base = @base;
        Pinned = pinned;
        User = user;
        Coords = coords;
        Mapped = mapped;
        NewIndex = new int[pinned.Length];
        for (int a = 0; a < pinned.Length; a++)
        {
            NewIndex[a] = pinned[a] ? -1 : Remaining++;
        }
    }

    /// <summary>Gets the face at its default position.</summary>
    public Typeface Root { get; }

    /// <summary>Gets the face at the pins, its other axes at their defaults: the new default position.</summary>
    public Typeface Base { get; }

    /// <summary>Gets the base position, or null when every pin is its axis's default.</summary>
    public VariationInstance? Instance => Base.Instance;

    /// <summary>Gets whether each of the face's axes is pinned.</summary>
    public bool[] Pinned { get; }

    /// <summary>Gets the user coordinates of the base position, one per axis of the face.</summary>
    public float[] User { get; }

    /// <summary>Gets the normalized coordinates of the base position: the pins, and 0 on every other axis.</summary>
    public float[] Coords { get; }

    /// <summary>Gets the base position after avar version 1's segment maps, before rounding, where avar version 2's store is read.</summary>
    public float[] Mapped { get; }

    /// <summary>Gets each axis's index among the axes left, or -1 for a pinned one.</summary>
    public int[] NewIndex { get; }

    /// <summary>Gets the number of axes left.</summary>
    public int Remaining { get; }

    /// <summary>Gets the number of axes of the face.</summary>
    public int AxisCount => Pinned.Length;

    /// <summary>
    /// The pins for <paramref name="variations"/> on <paramref name="root"/>: every axis with a tag they name (and a finite value) is
    /// pinned at it, clamped to the axis; null when they name none.
    /// </summary>
    /// <exception cref="NotSupportedException">
    /// avar version 2 moves an axis left from its default at the pins, or makes a pinned axis's coordinate vary along the axes
    /// left, which no variable font can hold.
    /// </exception>
    public static AxisPins? For(Typeface root, IReadOnlyList<FontVariation>? variations)
    {
        if (variations is null || root.VariationData is not VariationData data)
        {
            return null;
        }

        FvarAxis[] axes = data.Space.Axes;
        bool[] pinned = new bool[axes.Length];
        bool any = false;
        foreach (FontVariation v in variations)
        {
            for (int a = 0; a < axes.Length && float.IsFinite(v.Value); a++)
            {
                if (axes[a].Tag == v.Axis)
                {
                    pinned[a] = any = true;
                }
            }
        }

        if (!any)
        {
            return null;
        }

        Typeface @base = root.WithVariations([.. variations]);
        float[] user = @base.Instance is VariationInstance instance ? (float[])instance.User.Clone() : [.. axes.Select(a => a.Default)];
        float[] coords = data.Space.Normalize(user, out float[] mapped);
        var pins = new AxisPins(root, @base, pinned, user, coords, mapped);
        if (pins.Remaining > 0 && data.Space.HasAvar2)
        {
            for (int a = 0; a < axes.Length; a++)
            {
                if (!pinned[a] && coords[a] != 0)
                {
                    throw new NotSupportedException($"avar version 2 moves the {axes[a].Tag} axis off its default at the pinned position, so the axes cannot be pinned in a variable subset.");
                }
            }

            AvarRows(pins);
        }

        return pins;
    }

    /// <summary>
    /// A region's scalar over the pinned axes at their pins: the product of each pinned axis's tent (OpenType's region scalar), with
    /// starts, peaks and ends in F2Dot14 units, one per axis of the face; <paramref name="mapped"/> reads avar version 2's store,
    /// which is evaluated at <see cref="Mapped"/>.
    /// </summary>
    public float Scalar(ReadOnlySpan<short> start, ReadOnlySpan<short> peak, ReadOnlySpan<short> end, bool mapped = false)
    {
        float[] coords = mapped ? Mapped : Coords;
        float scalar = 1;
        for (int a = 0; a < Pinned.Length && scalar != 0; a++)
        {
            if (Pinned[a])
            {
                scalar *= ItemVariationStore.AxisScalar(coords[a], start[a] / 16384f, peak[a] / 16384f, end[a] / 16384f);
            }
        }

        return scalar;
    }

    /// <summary>Whether a region varies along an axis left: one whose tent is not 1 everywhere, as <see cref="ItemVariationStore.AxisScalar"/> reads it.</summary>
    public bool Varies(ReadOnlySpan<short> start, ReadOnlySpan<short> peak, ReadOnlySpan<short> end)
    {
        for (int a = 0; a < Pinned.Length; a++)
        {
            if (!Pinned[a] && !Neutral(start[a], peak[a], end[a]))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether one axis of a region leaves its scalar alone: no peak, a malformed range or one crossing zero.</summary>
    public static bool Neutral(int start, int peak, int end) => peak == 0 || start > peak || peak > end || (start < 0 && end > 0);

    /// <summary>The coordinate of the base position on a pinned axis, in F2Dot14 units, as condition ranges compare it.</summary>
    public int Pin(int axis) => (int)MathF.Round(Coords[axis] * 16384);

    // avar version 2: a pinned axis's row of the store must be constant along the axes left, or its coordinate would vary with them.
    private static void AvarRows(AxisPins pins)
    {
        if (!pins.Root.TryGetTable(Tags.Avar, out ReadOnlyMemory<byte> avar))
        {
            return;
        }

        (int mapAt, int storeAt) = AvarOffsets(avar.Span);
        if (storeAt == 0)
        {
            return;
        }

        DeltaSetIndexMap? map = mapAt == 0 ? null : DeltaSetIndexMap.Read(avar.Span, mapAt, 0);
        StoreCut cut = StoreCut.Read(avar, storeAt, 0, pins, mapped: true);
        for (int a = 0; a < pins.AxisCount; a++)
        {
            if (pins.Pinned[a] && cut.VariesAlongAxesLeft(map?.Get(a) ?? (uint)a))
            {
                throw new NotSupportedException($"avar version 2 varies the pinned {pins.Root.VariationData!.Space.Axes[a].Tag} axis along the axes left, so the axes cannot be pinned in a variable subset.");
            }
        }
    }

    /// <summary>avar version 2's axis index map and store offsets (0 for none, and for version 1).</summary>
    public static (int Map, int Store) AvarOffsets(ReadOnlySpan<byte> avar)
    {
        if (avar.Length < 8 || BigEndian.UInt16(avar, 0) != 2)
        {
            return (0, 0);
        }

        int at = 8;
        int count = BigEndian.UInt16(avar, 6);
        for (int i = 0; i < count && at + 2 <= avar.Length; i++)
        {
            at += 2 + (4 * BigEndian.UInt16(avar, at));
        }

        return at + 8 > avar.Length ? (0, 0) : ((int)BigEndian.UInt32(avar, at), (int)BigEndian.UInt32(avar, at + 4));
    }
}

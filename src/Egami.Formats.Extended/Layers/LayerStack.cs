using Egami.Formats.Layers;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Formats.Extended.Layers;

/// <summary>A layer or group to flatten: its settings, its group's contents bottom to top, and how to get its pixels.</summary>
/// <param name="Layer">The settings.</param>
/// <param name="Children">A group's contents, or <see langword="null"/> for a layer.</param>
/// <param name="Pixels">Gets the layer's pixels, or is <see langword="null"/> when it has none.</param>
/// <param name="Owned">Whether the pixels are disposed once drawn.</param>
/// <param name="X">The left edge on the canvas.</param>
/// <param name="Y">The top edge on the canvas.</param>
/// <param name="Mask">The mask, or <see langword="null"/>.</param>
internal sealed record LayerNode(StackLayer Layer, List<LayerNode>? Children, Func<Raster?>? Pixels, bool Owned, int X, int Y, StackMask? Mask = null);

/// <summary>Flattens a tree of layers with <see cref="StackFlattener"/>, one layer at a time.</summary>
internal static class LayerStack
{
    public static bool Is16Bit(Raster pixels) => pixels.Layout.ChannelType == PixelChannelType.Unorm16;

    public static Raster Flatten(int width, int height, int depth, List<LayerNode> nodes, EgamiContext context, WarningList warnings, bool gray = false, bool linear = false)
    {
        StackFlattener flattener = new(width, height, context, warnings, linear, depth == 32);
        try
        {
            Add(flattener, nodes);
            return flattener.Finish(depth, gray);
        }
        finally
        {
            flattener.ReleaseAll();
        }
    }

    private static void Add(StackFlattener flattener, List<LayerNode> nodes)
    {
        for (int i = 0; i < nodes.Count; i++)
        {
            LayerNode node = nodes[i];
            if (node.Children is List<LayerNode> children)
            {
                // A pass-through group that something is clipped to is isolated: the clip needs its contents as one layer.
                StackLayer group = i + 1 < nodes.Count && nodes[i + 1].Layer.IsClipped ? node.Layer with { IsPassThrough = false } : node.Layer;
                flattener.BeginGroup(group, node.Mask);
                Add(flattener, children);
                flattener.EndGroup();
                continue;
            }

            Raster? pixels = node.Layer.IsVisible ? node.Pixels?.Invoke() : null;
            try
            {
                flattener.Add(node.Layer, pixels, node.X, node.Y, node.Mask);
            }
            finally
            {
                if (node.Owned)
                {
                    pixels?.Dispose();
                }
            }
        }
    }
}

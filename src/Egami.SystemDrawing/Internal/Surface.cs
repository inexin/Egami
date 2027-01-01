using System.Buffers;
using System.Runtime.InteropServices;

using Egami.Drawing;
using Egami.Pixels;
using Egami.SystemDrawing.Imaging;

namespace Egami.SystemDrawing.Internal;

/// <summary>
/// Where a Graphics draws: a canvas over the bitmap's own memory for 32-bit ARGB and premultiplied ARGB, or over a premultiplied copy of the
/// area a call touches for every other format, converted in and out as GDI+ converts.
/// </summary>
internal static class Surface
{
    /// <summary>Runs a drawing call on a canvas whose coordinates are the bitmap's device pixels.</summary>
    /// <param name="frame">The frame to draw on.</param>
    /// <param name="bounds">The device area the call can touch, or null for all of it.</param>
    /// <param name="options">The canvas settings: GDI+'s antialiasing and compositing as the Graphics has them.</param>
    /// <param name="draw">The call.</param>
    /// <param name="cache">The canvas kept between calls for formats drawn in place, renewed when the frame or the settings change.</param>
    /// <param name="copies">Whether 32-bit ARGB must round as GDI+ does, through a premultiplied copy: for SourceCopy, and for
    /// <see cref="ArgbDrawing.Exact"/>.</param>
    /// <param name="replaces">Whether the call copies its colors over what is there, SourceCopy: every pixel it covers is then
    /// written, one it leaves with the same premultiplied color too.</param>
    public static void Draw(Frame frame, RectF? bounds, CanvasOptions options, Action<Canvas> draw, ref InPlaceCanvas? cache, bool copies = false, bool replaces = false)
    {
        // Premultiplied ARGB draws in place, and so does 32-bit ARGB, through Egami's blending of straight alpha: far faster than a
        // premultiplied copy, and within a level of GDI+'s rounding where colors blend. Copies keep GDI+'s exact rounding.
        if (frame.CanWrap && (frame.Format == PixelFormat.Format32bppPArgb || (frame.Format == PixelFormat.Format32bppArgb && !copies)))
        {
            if (cache is null || !ReferenceEquals(cache.Frame, frame) || !ReferenceEquals(cache.Options, options))
            {
                cache?.Dispose();
                cache = new InPlaceCanvas(frame, options);
            }

            Canvas canvas = cache.Canvas;
            int count = canvas.Save();
            try
            {
                draw(canvas);
            }
            finally
            {
                canvas.RestoreToCount(count);
            }

            return;
        }

        // Other formats: draw on a premultiplied copy of the area, then write it back.
        int x0 = 0, y0 = 0, x1 = frame.Width, y1 = frame.Height;
        if (bounds is RectF b)
        {
            x0 = Math.Clamp((int)MathF.Floor(b.X) - 2, 0, frame.Width);
            y0 = Math.Clamp((int)MathF.Floor(b.Y) - 2, 0, frame.Height);
            x1 = Math.Clamp((int)MathF.Ceiling(b.Right) + 2, 0, frame.Width);
            y1 = Math.Clamp((int)MathF.Ceiling(b.Bottom) + 2, 0, frame.Height);
        }

        if (x1 <= x0 || y1 <= y0)
        {
            return;
        }

        // GDI+ draws in premultiplied ARGB: with alpha it premultiplies and unpremultiplies by its own rounding, and without
        // alpha it keeps the premultiplied bytes, so a translucent copy darkens.
        bool alpha = GdiPixels.HasAlpha(frame.Format);
        using Raster<PremulBgra8> shadow = Raster.Create<PremulBgra8>(x1 - x0, y1 - y0);
        for (int y = y0; y < y1; y++)
        {
            ReadOnlySpan<byte> row = frame.Row(y);
            Span<uint> target = MemoryMarshal.Cast<PremulBgra8, uint>(shadow.Row(y - y0));
            for (int x = x0; x < x1; x++)
            {
                uint v = GdiPixels.Read(frame.Format, row, x, frame.Palette);
                target[x - x0] = alpha ? Premultiply(v) : v;
            }
        }

        // Where reading a pixel and writing it again is not exact, only the pixels the call changed are written back.
        uint[]? before = frame.Format is PixelFormat.Format24bppRgb or PixelFormat.Format32bppRgb or PixelFormat.Format16bppRgb565 or PixelFormat.Format16bppRgb555
            ? null
            : ArrayPool<uint>.Shared.Rent(shadow.Width * shadow.Height);
        if (before is not null)
        {
            for (int y = 0; y < shadow.Height; y++)
            {
                MemoryMarshal.Cast<PremulBgra8, uint>(shadow.Row(y)).CopyTo(before.AsSpan(y * shadow.Width));
            }
        }

        using (RasterCanvas<PremulBgra8> canvas = new(shadow, options))
        {
            canvas.Translate(-x0, -y0);
            draw(canvas);
        }

        if (before is null)
        {
            WriteBack(frame, shadow, x0, y0, alpha);
        }
        else
        {
            WriteChanges(frame, shadow, before, x0, y0, alpha);
            if (replaces)
            {
                WriteCopiesOver(frame, shadow, before, x0, y0, alpha, options, draw);
            }

            ArrayPool<uint>.Shared.Return(before);
        }
    }

    private static void WriteBack(Frame frame, Raster<PremulBgra8> shadow, int x0, int y0, bool alpha)
    {
        for (int y = 0; y < shadow.Height; y++)
        {
            Span<byte> row = frame.Row(y0 + y);
            ReadOnlySpan<uint> source = MemoryMarshal.Cast<PremulBgra8, uint>(shadow.Row(y));
            for (int x = 0; x < source.Length; x++)
            {
                uint v = source[x];
                GdiPixels.Write(frame.Format, row, x0 + x, alpha ? Unpremultiply(v) : v | 0xFF000000);
            }
        }
    }

    private static void WriteChanges(Frame frame, Raster<PremulBgra8> shadow, uint[] before, int x0, int y0, bool alpha)
    {
        for (int y = 0; y < shadow.Height; y++)
        {
            Span<byte> row = frame.Row(y0 + y);
            ReadOnlySpan<uint> source = MemoryMarshal.Cast<PremulBgra8, uint>(shadow.Row(y));
            ReadOnlySpan<uint> old = before.AsSpan(y * shadow.Width, source.Length);
            for (int x = 0; x < source.Length; x++)
            {
                uint v = source[x];
                if (v != old[x])
                {
                    GdiPixels.Write(frame.Format, row, x0 + x, alpha ? Unpremultiply(v) : v | 0xFF000000);
                }
            }
        }
    }

    // A pixel can hold more than its premultiplied color keeps, such as a color under no alpha. Where a call that copies left
    // that color as it was, the pixel's value does not say whether the call covered it: the call is drawn again over another
    // color there, and the pixels it covers are written.
    private static void WriteCopiesOver(Frame frame, Raster<PremulBgra8> shadow, uint[] before, int x0, int y0, bool alpha, CanvasOptions options, Action<Canvas> draw)
    {
        System.Collections.BitArray? unsure = null;
        for (int y = 0; y < shadow.Height; y++)
        {
            ReadOnlySpan<byte> row = frame.Row(y0 + y);
            ReadOnlySpan<uint> source = MemoryMarshal.Cast<PremulBgra8, uint>(shadow.Row(y));
            ReadOnlySpan<uint> old = before.AsSpan(y * shadow.Width, source.Length);
            for (int x = 0; x < source.Length; x++)
            {
                uint v = source[x];
                if (v >= 0xFF000000)
                {
                    // An opaque pixel is never in doubt, and a run of them is passed over many at a time.
                    int run = source[x..].IndexOfAnyExceptInRange(0xFF000000u, uint.MaxValue);
                    x += (run < 0 ? source.Length - x : run) - 1;
                    continue;
                }

                if (v == old[x] && GdiPixels.Read(frame.Format, row, x0 + x, frame.Palette) != (alpha ? Unpremultiply(v) : v | 0xFF000000))
                {
                    (unsure ??= new(shadow.Width * shadow.Height))[(y * shadow.Width) + x] = true;
                }
            }
        }

        if (unsure is null)
        {
            return;
        }

        using Raster<PremulBgra8> probe = Raster.Create<PremulBgra8>(shadow.Width, shadow.Height);
        for (int y = 0; y < probe.Height; y++)
        {
            before.AsSpan(y * probe.Width, probe.Width).CopyTo(MemoryMarshal.Cast<PremulBgra8, uint>(probe.Row(y)));
        }

        static uint Other(uint v) => v == 0xFF000000 ? 0 : 0xFF000000;
        for (int i = 0; i < unsure.Length; i++)
        {
            if (unsure[i])
            {
                MemoryMarshal.Cast<PremulBgra8, uint>(probe.Row(i / probe.Width))[i % probe.Width] = Other(before[i]);
            }
        }

        using (RasterCanvas<PremulBgra8> canvas = new(probe, options))
        {
            canvas.Translate(-x0, -y0);
            draw(canvas);
        }

        for (int i = 0; i < unsure.Length; i++)
        {
            if (!unsure[i])
            {
                continue;
            }

            (int x, int y) = (i % probe.Width, i / probe.Width);
            uint v = before[i];
            if (MemoryMarshal.Cast<PremulBgra8, uint>(probe.Row(y))[x] != Other(v))
            {
                GdiPixels.Write(frame.Format, frame.Row(y0 + y), x0 + x, alpha ? Unpremultiply(v) : v | 0xFF000000);
            }
        }
    }

    /// <summary>
    /// Runs a drawing call on an opaque 8-bit RGB copy of an area, for ClearType text, which Egami blends per channel only onto
    /// opaque RGB; the copy is written back opaque. Nothing is drawn, and false returned, when a pixel of the area is not opaque.
    /// </summary>
    /// <param name="frame">The frame to draw on.</param>
    /// <param name="bounds">The device area the call can touch.</param>
    /// <param name="options">The canvas options, such as Egami.Drawing's GDI+ ClearType preset.</param>
    /// <param name="draw">The call.</param>
    /// <returns>Whether the area was opaque and the call ran.</returns>
    public static bool DrawOpaque(Frame frame, RectF bounds, CanvasOptions options, Action<Canvas> draw)
    {
        int x0 = Math.Clamp((int)MathF.Floor(bounds.X) - 2, 0, frame.Width);
        int y0 = Math.Clamp((int)MathF.Floor(bounds.Y) - 2, 0, frame.Height);
        int x1 = Math.Clamp((int)MathF.Ceiling(bounds.Right) + 2, 0, frame.Width);
        int y1 = Math.Clamp((int)MathF.Ceiling(bounds.Bottom) + 2, 0, frame.Height);
        if (x1 <= x0 || y1 <= y0)
        {
            return true;
        }

        using Raster<Rgb8> shadow = Raster.Create<Rgb8>(x1 - x0, y1 - y0);
        for (int y = y0; y < y1; y++)
        {
            ReadOnlySpan<byte> row = frame.Row(y);
            Span<Rgb8> target = shadow.Row(y - y0);
            for (int x = x0; x < x1; x++)
            {
                uint v = GdiPixels.Read(frame.Format, row, x, frame.Palette);
                if (v >> 24 != 255)
                {
                    return false;
                }

                target[x - x0] = new Rgb8((byte)(v >> 16), (byte)(v >> 8), (byte)v);
            }
        }

        // A 16-bit channel keeps more than the 8-bit copy holds, so there only the pixels the call changed are written back.
        Rgb8[]? before = frame.Format is PixelFormat.Format48bppRgb or PixelFormat.Format64bppArgb or PixelFormat.Format64bppPArgb
            ? ArrayPool<Rgb8>.Shared.Rent(shadow.Width * shadow.Height)
            : null;
        if (before is not null)
        {
            for (int y = 0; y < shadow.Height; y++)
            {
                shadow.Row(y).CopyTo(before.AsSpan(y * shadow.Width));
            }
        }

        using (RasterCanvas<Rgb8> canvas = new(shadow, options))
        {
            canvas.Translate(-x0, -y0);
            draw(canvas);
        }

        for (int y = y0; y < y1; y++)
        {
            Span<byte> row = frame.Row(y);
            ReadOnlySpan<Rgb8> source = shadow.Row(y - y0);
            if (before is null)
            {
                for (int x = x0; x < x1; x++)
                {
                    Rgb8 c = source[x - x0];
                    GdiPixels.Write(frame.Format, row, x, 0xFF000000u | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B);
                }

                continue;
            }

            ReadOnlySpan<Rgb8> old = before.AsSpan((y - y0) * shadow.Width, shadow.Width);
            for (int x = x0; x < x1; x++)
            {
                Rgb8 c = source[x - x0];
                if (c != old[x - x0])
                {
                    GdiPixels.Write(frame.Format, row, x, 0xFF000000u | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B);
                }
            }
        }

        if (before is not null)
        {
            ArrayPool<Rgb8>.Shared.Return(before);
        }

        return true;
    }

    private static uint Premultiply(uint argb)
    {
        byte a = (byte)(argb >> 24);
        if (a == 255)
        {
            return argb;
        }

        return ((uint)a << 24) | ((uint)GdiPixels.Premultiply((byte)(argb >> 16), a) << 16) | ((uint)GdiPixels.Premultiply((byte)(argb >> 8), a) << 8) | GdiPixels.Premultiply((byte)argb, a);
    }

    private static uint Unpremultiply(uint argb)
    {
        byte a = (byte)(argb >> 24);
        if (a is 255 or 0)
        {
            return a == 0 ? 0 : argb;
        }

        return ((uint)a << 24) | ((uint)GdiPixels.Unpremultiply((byte)(argb >> 16), a) << 16) | ((uint)GdiPixels.Unpremultiply((byte)(argb >> 8), a) << 8) | GdiPixels.Unpremultiply((byte)argb, a);
    }
}

/// <summary>A canvas over a 32-bit frame's own pixels, kept by a Graphics between calls.</summary>
internal sealed class InPlaceCanvas : IDisposable
{
    private readonly PointerMemory _memory;
    private readonly Raster _raster;

    public InPlaceCanvas(Frame frame, CanvasOptions options)
    {
        Frame = frame;
        Options = options;
        _memory = new PointerMemory(frame.Scan0, frame.Stride * frame.Height, frame);
        if (frame.Format == PixelFormat.Format32bppPArgb)
        {
            Raster<PremulBgra8> premul = Raster.Wrap<PremulBgra8>(_memory.Memory, frame.Width, frame.Height, frame.Stride);
            _raster = premul;
            Canvas = new RasterCanvas<PremulBgra8>(premul, options);
        }
        else
        {
            Raster<Bgra8> straight = Raster.Wrap<Bgra8>(_memory.Memory, frame.Width, frame.Height, frame.Stride);
            _raster = straight;
            Canvas = new RasterCanvas<Bgra8>(straight, options);
        }
    }

    /// <summary>Gets the frame the canvas draws on.</summary>
    public Frame Frame { get; }

    /// <summary>Gets the canvas settings it was made with.</summary>
    public CanvasOptions Options { get; }

    /// <summary>Gets the canvas.</summary>
    public Canvas Canvas { get; }

    public void Dispose()
    {
        Canvas.Dispose();
        _raster.Dispose();
        ((IDisposable)_memory).Dispose();
    }
}

/// <summary>
/// Memory over a pointer to pinned or caller-owned pixels. It holds on to the object that owns them (a frame's pinned array lives
/// only while the frame does), so the pointer stays valid for as long as the memory is in use.
/// </summary>
internal sealed unsafe class PointerMemory(IntPtr pointer, int length, object? owner = null) : MemoryManager<byte>
{
    /// <summary>Gets the object that keeps the pixels alive.</summary>
    public object? Owner { get; } = owner;

    public override Span<byte> GetSpan() => new((void*)pointer, length);

    public override MemoryHandle Pin(int elementIndex = 0) => new((byte*)pointer + elementIndex);

    public override void Unpin()
    {
    }

    protected override void Dispose(bool disposing)
    {
    }
}

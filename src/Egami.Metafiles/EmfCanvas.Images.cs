using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

using Egami.Drawing;
using Egami.Formats.Png;
using Egami.GdiPlus;
using Egami.Metadata;
using Egami.Metafiles.Writing;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Metafiles;

public sealed partial class EmfCanvas
{
    /// <summary>PixelFormat32bppARGB and PixelFormat24bppRGB, the formats GDI+ gives PNG and JPEG images.</summary>
    private const uint Argb32 = 0x0026200A, Rgb24 = 0x00021808;

    /// <summary>The EmfPlusImage of each encoded image drawn, its file's bytes as they are, or null when it is decoded instead.</summary>
    private readonly Dictionary<EncodedImage, byte[]?> _passthrough = [];

    /// <inheritdoc/>
    protected override void OnDrawImage(Raster image, RectF source, RectF destination, SamplingOptions sampling, Paint? paint)
    {
        NoteBlur(paint);
        if (Recording())
        {
            _recorder!.DrawImage(Pinned(Snapshot(image)), source, destination, sampling, paint);
            _foldable = false;
            Note(BlendsPixels(paint));
        }
        else if (_quiet == 0)
        {
            DrawBitmap(Hold(Snapshot(image)).Pixels, null, source, destination, sampling, paint);
            TrimSnapshots();
        }
    }

    /// <inheritdoc/>
    protected override void OnDrawEncodedImage(EncodedImage image, RectF source, RectF destination, SamplingOptions sampling, Paint? paint)
    {
        NoteBlur(paint);
        if (Recording())
        {
            _recorder!.DrawImage(image, source, destination, sampling, paint);
            _foldable = false;
            Note(BlendsPixels(paint));
        }
        else if (_quiet == 0)
        {
            DrawBitmap(null, image, source, destination, sampling, paint);
        }
    }

    /// <summary>
    /// Draws an image whose EMF+ part takes another image and source rectangle than its GDI part. GDI+ samples an image half a
    /// pixel apart from Egami (unless PixelOffsetModeHalf is set) and fades its edges, while GDI's AlphaBlend takes whole pixels.
    /// Egami.SystemDrawing records <c>Graphics.DrawImage</c> this way: a bordered copy with a moved source rectangle for GDI+, and
    /// the image as it is for GDI, so both players draw what Windows' own recordings draw. Use it when a file must match GDI+'s
    /// own recordings; <see cref="Canvas.DrawImage(Raster, RectF, RectF, SamplingOptions?, Paint?)"/> is right otherwise.
    /// Drawn on another canvas (a fallback image, a layer), the call is the plain image.
    /// </summary>
    /// <param name="image">The image the GDI part draws, and the fallbacks.</param>
    /// <param name="source">The rectangle of <paramref name="image"/> to draw, in its pixels.</param>
    /// <param name="destination">Where the image goes, in local coordinates.</param>
    /// <param name="emfPlusImage">The image the EMF+ part draws.</param>
    /// <param name="emfPlusSource">
    /// The rectangle of <paramref name="emfPlusImage"/> the EMF+ part draws into <paramref name="destination"/>. Where
    /// <paramref name="source"/> reaches past <paramref name="image"/>, it is cut in the same proportion.
    /// </param>
    /// <param name="sampling">How the image is sampled; Egami's default sampling when <see langword="null"/>.</param>
    /// <param name="paint">The blend mode, opacity and antialiasing; its color is not used.</param>
    /// <exception cref="ArgumentNullException"><paramref name="image"/> or <paramref name="emfPlusImage"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A rectangle is not finite.</exception>
    /// <exception cref="ObjectDisposedException">The canvas is disposed.</exception>
    /// <example>
    /// <code source="../../tests/Egami.DocSamples/Metafiles.cs" region="emf-plus-image" language="csharp"/>
    /// </example>
    public void DrawImage(Raster image, RectF source, RectF destination, Raster emfPlusImage, RectF emfPlusSource, SamplingOptions? sampling = null, Paint? paint = null)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(emfPlusImage);
        ObjectDisposedException.ThrowIf(_finished, this);
        Finite(source, nameof(source));
        Finite(destination, nameof(destination));
        Finite(emfPlusSource, nameof(emfPlusSource));

        RectF clipped = source.Intersect(new RectF(0, 0, image.Width, image.Height));
        if (clipped.IsEmpty || destination.IsEmpty || emfPlusSource.IsEmpty)
        {
            return;
        }

        // Clipping the source shrinks the destination and the EMF+ source in proportion.
        if (clipped != source)
        {
            float sx = destination.Width / source.Width, sy = destination.Height / source.Height;
            float px = emfPlusSource.Width / source.Width, py = emfPlusSource.Height / source.Height;
            destination = new RectF(destination.X + ((clipped.X - source.X) * sx), destination.Y + ((clipped.Y - source.Y) * sy), clipped.Width * sx, clipped.Height * sy);
            emfPlusSource = new RectF(emfPlusSource.X + ((clipped.X - source.X) * px), emfPlusSource.Y + ((clipped.Y - source.Y) * py), clipped.Width * px, clipped.Height * py);
        }

        NoteBlur(paint);
        SamplingOptions how = sampling ?? new SamplingOptions();
        if (Recording())
        {
            _recorder!.DrawImage(Pinned(Snapshot(image)), clipped, destination, how, paint);
            _foldable = false;
            Note(BlendsPixels(paint));
        }
        else if (_quiet == 0)
        {
            DrawBitmap(Hold(Snapshot(image)).Pixels, null, clipped, destination, how, paint, (Hold(Snapshot(emfPlusImage)).Pixels!, emfPlusSource));
            TrimSnapshots();
        }
    }

    private static void Finite(RectF rect, string name)
    {
        if (!rect.IsFinite)
        {
            throw new ArgumentException("The rectangle must be finite.", name);
        }
    }

    /// <inheritdoc/>
    protected override void OnDrawPicture(Picture picture, Matrix3x2 matrix, Paint? paint, bool cacheAsImage)
        => base.OnDrawPicture(picture, matrix, paint, cacheAsImage: false); // played inline, so it stays vectors at any scale

    /// <summary>
    /// Writes an image (a raster, or an encoded file) drawn from a source rectangle into a local one: an EMF+ image object with
    /// DrawImagePoints, the source rectangle and the interpolation mode, where a PNG or JPEG keeps its bytes as they are; and in
    /// the GDI part, an AlphaBlend of a premultiplied 32-bit DIB of the source's pixels. A paint's opacity is baked into the
    /// pixels; other blend modes and blurs fall back to an image of the call, and so does the GDI part of a turned or mirrored one.
    /// </summary>
    private void DrawBitmap(Raster<Rgba8>? raster, EncodedImage? encoded, RectF source, RectF destination, SamplingOptions sampling, Paint? paint, (Raster Image, RectF Source)? plus = null)
    {
        if (paint?.BlendMode == BlendMode.Destination)
        {
            return;
        }

        KeptImage? held = raster is null ? null : Hold(raster);

        void Draw(Canvas c)
        {
            if (encoded is not null)
            {
                c.DrawImage(encoded, source, destination, sampling, paint);
            }
            else
            {
                held!.Use(pixels => c.DrawImage(pixels, source, destination, sampling, paint));
            }
        }

        Remember(Draw);
        if (paint is not null && Unsupported(paint, null) is string what)
        {
            Fallback(destination, 1, Draw, $"an image with {what}", backdrop: paint.BlendMode != BlendMode.SourceOver, removes: RemovesAlpha(paint.BlendMode));
            return;
        }

        Matrix3x2 m = Matrix;
        float opacity = Math.Clamp((paint?.Opacity ?? 1) * _fold, 0, 1);
        if (!Invertible(m) || opacity <= 0)
        {
            return;
        }

        Touch(destination, 1);
        if (_plus)
        {
            byte[] image = plus is ({ } plusImage, _) ? BitmapObject(plusImage, opacity) : (opacity >= 1 && encoded is not null ? Passthrough(encoded) : null) ?? BitmapObject(raster ?? encoded!.Decode(), opacity);
            RectF plusSource = plus?.Source ?? source;
            int id = _w.PlusObject(5, image);

            // Image attributes that mirror at the image's edges, so GDI+ does not fade them toward transparent black.
            int attributes = _w.PlusObject(8, new RecordBuffer(24).U32(GdiPlusData.Version).U32(0).I32(GdiPlusBrushes.WrapTileFlipXY).U32(0).I32(0).U32(0).ToArray());
            SetPlusWorld(m);
            SetSmooth(paint?.Antialias ?? true);
            SetInterpolation(Interpolation(sampling.Filter));
            RecordBuffer b = _w.Data().U32((uint)attributes).I32(2); // UnitPixel
            b.F32(plusSource.X).F32(plusSource.Y).F32(plusSource.Width).F32(plusSource.Height).I32(3);
            b.F32(destination.Left).F32(destination.Top).F32(destination.Right).F32(destination.Top).F32(destination.Left).F32(destination.Bottom);
            _w.Plus(0x401B, (ushort)id, b.Span); // DrawImagePoints: the source's top-left, top-right and bottom-left corners
        }

        if (_gdi && (m.M12 != 0 || m.M21 != 0 || m.M11 < 0 || m.M22 < 0))
        {
            // GDI blends bitmaps upright and unmirrored: a turned or mirrored one is an image of the call in device pixels.
            Fallback(destination, 1, Draw, "a turned or mirrored image", plus: false);
        }
        else if (_gdi)
        {
            using Raster<Rgba8>? decoded = raster is null ? encoded!.Decode().As<Rgba8>() : null;
            Raster<Rgba8> rgba = raster ?? decoded!;

            // AlphaBlend takes whole source pixels: a source between pixels is widened to them and clipped to its destination.
            int x0 = (int)MathF.Floor(source.Left), y0 = (int)MathF.Floor(source.Top), x1 = (int)MathF.Ceiling(source.Right), y1 = (int)MathF.Ceiling(source.Bottom);
            float sx = destination.Width / source.Width, sy = destination.Height / source.Height;
            RectF box = RectF.FromEdges(destination.X + ((x0 - source.X) * sx), destination.Y + ((y0 - source.Y) * sy), destination.X + ((x1 - source.X) * sx), destination.Y + ((y1 - source.Y) * sy));
            bool whole = x0 == source.Left && y0 == source.Top && x1 == source.Right && y1 == source.Bottom;
            if (!whole)
            {
                GdiSave();
            }

            try
            {
                if (whole || WriteGdiPath(Path.Rect(destination), m))
                {
                    if (!whole)
                    {
                        _w.Gdi(67, _w.Data().I32(1).Span); // EMR_SELECTCLIPPATH RGN_AND
                    }

                    WriteAlphaBlend(rgba, RectF.FromEdges(x0, y0, x1, y1), box, m, opacity);
                }
            }
            finally
            {
                if (!whole)
                {
                    GdiRestore();
                }
            }
        }
    }

    // Calls are replayed, and a recorded layer is played, after the caller may have changed or disposed an image: the pixels as
    // they are at the call are kept, once while they stay the same.
    private readonly Dictionary<Raster, Raster<Rgba8>> _snapshots = [];
    private readonly Dictionary<Raster, Raster<Rgba8>> _masks = [];
    private readonly HashSet<Raster> _kept = [];

    private Raster<Rgba8> Snapshot(Raster image)
    {
        if (image is Raster<Rgba8> own && _kept.Contains(own))
        {
            return own;
        }

        Raster<Rgba8>? same = image as Raster<Rgba8>;
        Raster<Rgba8> now = same ?? image.As<Rgba8>();
        if (_snapshots.TryGetValue(image, out Raster<Rgba8>? last) && SamePixels(last, now))
        {
            if (same is null)
            {
                now.Dispose();
            }

            return last;
        }

        Raster<Rgba8> copy = same is null ? now : same.Copy();
        _snapshots[image] = copy;
        _kept.Add(copy);
        Revive(copy);
        return copy;
    }

    /// <summary>A mask's snapshot: as it is when it has alpha, else white with its gray level as alpha, as a mask is read.</summary>
    private Raster<Rgba8> MaskSnapshot(Raster mask)
    {
        if (mask.Layout.HasAlpha || (mask is Raster<Rgba8> own && _kept.Contains(own)))
        {
            return Snapshot(mask);
        }

        Raster<Rgba8> now = mask.As<Rgba8>();
        for (int y = 0; y < now.Height; y++)
        {
            foreach (ref Rgba8 p in now.Row(y))
            {
                p = new Rgba8(255, 255, 255, (byte)(((p.R * 54) + (p.G * 183) + (p.B * 19) + 128) >> 8));
            }
        }

        if (_masks.TryGetValue(mask, out Raster<Rgba8>? last) && SamePixels(last, now))
        {
            now.Dispose();
            return last;
        }

        _masks[mask] = now;
        _kept.Add(now);
        Revive(now);
        return now;
    }

    /// <summary>
    /// A snapshot that only the calls remembered for a later blend draw from: its pixels, or past the budget, its pixels
    /// deflated. They come back as they were, not through a codec, so no limit on files read applies to the canvas's own.
    /// </summary>
    private sealed class KeptImage(Raster<Rgba8> pixels)
    {
        private byte[]? _packed;
        private readonly EgamiContext _context = pixels.Context;
        private readonly int _width = pixels.Width, _height = pixels.Height;
        private LinkedListNode<KeptImage>? _node;

        public Raster<Rgba8>? Pixels { get; private set; } = pixels;

        /// <summary>Gets the place in the order of drawing.</summary>
        public LinkedListNode<KeptImage> Node => _node ??= new(this);

        public void Compress()
        {
            if (_packed is null)
            {
                using MemoryStream stream = new();
                using (ZLibStream deflate = new(stream, CompressionLevel.Optimal, leaveOpen: true))
                {
                    for (int y = 0; y < _height; y++)
                    {
                        deflate.Write(MemoryMarshal.AsBytes(Pixels!.Row(y)));
                    }
                }

                _packed = stream.ToArray();
            }

            Pixels!.Dispose();
            Pixels = null;
        }

        /// <summary>Takes the same pixels back, as when the image is drawn again.</summary>
        public void Restore(Raster<Rgba8> same) => Pixels = same;

        public void Use(Action<Raster<Rgba8>> draw)
        {
            if (Pixels is not null)
            {
                draw(Pixels);
                return;
            }

            using Raster<Rgba8> unpacked = Raster.Create<Rgba8>(_width, _height, _context);
            using ZLibStream inflate = new(new MemoryStream(_packed!), CompressionMode.Decompress);
            for (int y = 0; y < _height; y++)
            {
                inflate.ReadExactly(MemoryMarshal.AsBytes(unpacked.Row(y)));
            }

            draw(unpacked);
        }
    }

    private readonly Dictionary<Raster, KeptImage> _held = [];
    private readonly LinkedList<KeptImage> _decoded = new(); // those with pixels, the least recently drawn first
    private long _decodedBytes;

    // The compressed ones by their pixels: the same image drawn again is the same one, encoded once.
    private readonly Dictionary<(int Width, int Height, UInt128 Hash), (KeptImage Held, Raster Was)> _compressed = [];
    private readonly HashSet<Raster> _pinned = []; // snapshots that a paint or a recorded layer holds, which keep their pixels

    /// <summary>Gets or sets the most bytes of snapshot pixels kept for images drawn, before the oldest are compressed.</summary>
    internal long MaxSnapshotBytes { get; set; } = 1L << 28;

    /// <summary>Gets the bytes of pixels the canvas holds in snapshots now.</summary>
    internal long SnapshotBytes => _kept.Sum(r => (long)r.Width * r.Height * 4);

    private Raster<Rgba8> Pinned(Raster<Rgba8> snapshot)
    {
        _pinned.Add(snapshot);
        return snapshot;
    }

    private KeptImage Hold(Raster<Rgba8> snapshot)
    {
        if (!_held.TryGetValue(snapshot, out KeptImage? held))
        {
            _held[snapshot] = held = new KeptImage(snapshot);
        }

        if (held.Node.List is null)
        {
            _decodedBytes += Bytes(snapshot);
        }
        else
        {
            _decoded.Remove(held.Node);
        }

        _decoded.AddLast(held.Node);
        return held;
    }

    private static long Bytes(Raster<Rgba8> pixels) => (long)pixels.Width * pixels.Height * 4;

    /// <summary>Compresses the snapshots least recently drawn while their pixels are past the budget.</summary>
    private void TrimSnapshots()
    {
        while (_decodedBytes > MaxSnapshotBytes && _decoded.First is LinkedListNode<KeptImage> oldest)
        {
            _decoded.RemoveFirst();
            KeptImage held = oldest.Value;
            Raster<Rgba8> pixels = held.Pixels!;
            _decodedBytes -= Bytes(pixels);
            if (_pinned.Contains(pixels))
            {
                continue;
            }

            _compressed[Content(pixels)] = (held, pixels);
            held.Compress();
            _held.Remove(pixels);
            _kept.Remove(pixels);
            Forget(_snapshots, pixels);
            Forget(_masks, pixels);
        }

        static void Forget(Dictionary<Raster, Raster<Rgba8>> map, Raster<Rgba8> snapshot)
        {
            foreach (Raster key in map.Where(p => p.Value == snapshot).Select(p => p.Key).ToArray())
            {
                map.Remove(key);
            }
        }
    }

    // A new snapshot of pixels already compressed takes their place again, with what was encoded from them.
    private void Revive(Raster<Rgba8> snapshot)
    {
        if (_compressed.Count == 0 || !_compressed.Remove(Content(snapshot), out (KeptImage Held, Raster Was) was))
        {
            return;
        }

        was.Held.Restore(snapshot);
        _held[snapshot] = was.Held;
        foreach ((Raster Image, float Opacity) key in _textures.Keys.Where(k => k.Image == was.Was).ToArray())
        {
            _textures.Remove(key, out byte[]? encoded);
            _textures[(snapshot, key.Opacity)] = encoded!;
        }
    }

    private static (int Width, int Height, UInt128 Hash) Content(Raster<Rgba8> pixels)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (int y = 0; y < pixels.Height; y++)
        {
            hash.AppendData(MemoryMarshal.AsBytes(pixels.Row(y)));
        }

        return (pixels.Width, pixels.Height, BinaryPrimitives.ReadUInt128LittleEndian(hash.GetHashAndReset()));
    }

    private static bool SamePixels(Raster<Rgba8> a, Raster<Rgba8> b)
    {
        if (a.Width != b.Width || a.Height != b.Height)
        {
            return false;
        }

        for (int y = 0; y < a.Height; y++)
        {
            if (!a.Row(y).SequenceEqual(b.Row(y)))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>A paint whose images are snapshots.</summary>
    private Paint Owned(Paint paint) => paint switch
    {
        ImagePaint image => image with { Image = Pinned(Snapshot(image.Image)) },
        ColorMatrixPaint matrix => matrix with { Source = Owned(matrix.Source) },
        BlendPaint blend => blend with { Destination = Owned(blend.Destination), Source = Owned(blend.Source) },
        _ => paint,
    };

    private void ReleaseSnapshots()
    {
        foreach (Raster kept in _kept)
        {
            kept.Dispose();
        }
    }

    /// <summary>
    /// The EmfPlusImage of an encoded PNG, or of a baseline or progressive 8-bit JPEG, stored upright: a compressed bitmap holding
    /// the file's bytes unchanged, as GDI+ writes them. Null for any other file, which is decoded and written as PNG.
    /// </summary>
    private byte[]? Passthrough(EncodedImage image)
    {
        if (_passthrough.TryGetValue(image, out byte[]? cached))
        {
            return cached;
        }

        ReadOnlySpan<byte> data = image.Data.Span;
        bool png = data.Length > 8 && data[0] == 0x89 && data[1] == (byte)'P' && data[2] == (byte)'N' && data[3] == (byte)'G';
        byte[]? result = null;
        if ((png || PlainJpeg(data)) && image.Info.Orientation is ImageOrientation.Normal or ImageOrientation.Unknown && image.Width > 0 && image.Height > 0)
        {
            RecordBuffer o = new(data.Length + 32);
            o.U32(GdiPlusData.Version).U32(1); // EmfPlusImage: ImageDataTypeBitmap
            o.I32(image.Width).I32(image.Height).I32(0).U32(png ? Argb32 : Rgb24).U32(1); // EmfPlusBitmap: compressed
            o.Bytes(data).Align();
            result = o.ToArray();
        }

        _passthrough[image] = result;
        return result;
    }

    /// <summary>Whether a JPEG's frame is baseline or progressive Huffman coding with 8-bit samples, which every GDI+ decodes.</summary>
    private static bool PlainJpeg(ReadOnlySpan<byte> b)
    {
        if (b.Length < 4 || b[0] != 0xFF || b[1] != 0xD8)
        {
            return false;
        }

        int at = 2;
        while (at + 4 <= b.Length)
        {
            if (b[at] != 0xFF)
            {
                return false;
            }

            byte marker = b[at + 1];
            if (marker == 0xFF)
            {
                at++;
                continue;
            }

            if (marker is 0xC0 or 0xC1 or 0xC2)
            {
                return at + 4 < b.Length && b[at + 4] == 8;
            }

            if (marker is (>= 0xC3 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC) or 0xDA or 0xD9)
            {
                return false; // lossless, hierarchical or arithmetic coding, or no frame before the scan
            }

            at += 2 + ((b[at + 2] << 8) | b[at + 3]);
        }

        return false;
    }

    /// <summary>
    /// EMR_ALPHABLEND of a premultiplied 32-bit DIB: the pixels of a whole-pixel source rectangle of an image, their alpha times an
    /// opacity, into a local rectangle under a transform.
    /// </summary>
    private void WriteAlphaBlend(Raster<Rgba8> rgba, RectF source, RectF destination, Matrix3x2 m, float opacity)
    {
        int x0 = (int)source.X, y0 = (int)source.Y, w = (int)source.Width, h = (int)source.Height;
        if (w <= 0 || h <= 0)
        {
            return;
        }

        float extent = MathF.Max(MathF.Max(MathF.Abs(destination.Left), MathF.Abs(destination.Right)), MathF.Max(MathF.Abs(destination.Top), MathF.Abs(destination.Bottom)));
        SetGdiWorld(m, FixedFor(m, MathF.Max(extent, MathF.Max(destination.Width, destination.Height))));
        RecordBuffer b = new((w * h * 4) + 160);
        b.Bytes(Bounds16(MapRect(destination, m)));
        int left = Fix(destination.Left), top = Fix(destination.Top);
        b.I32(left).I32(top).I32(Fix(destination.Right) - left).I32(Fix(destination.Bottom) - top);
        b.U32(0x01FF0000); // BLENDFUNCTION: AC_SRC_OVER, constant alpha 255, AC_SRC_ALPHA
        b.I32(0).I32(0).Matrix(Matrix3x2.Identity).U32(0).U32(0); // source corner, source transform, background, DIB_RGB_COLORS
        const int Header = 108, Info = 40;
        b.U32(Header).U32(Info).U32(Header + Info).U32((uint)(w * h * 4)).I32(w).I32(h);

        // BITMAPINFOHEADER of a bottom-up 32-bit BI_RGB DIB, then its premultiplied BGRA rows.
        b.U32(Info).I32(w).I32(h).U16(1).U16(32).U32(0).U32((uint)(w * h * 4)).I32(0).I32(0).U32(0).U32(0);
        for (int y = y0 + h - 1; y >= y0; y--)
        {
            foreach (Rgba8 p in rgba.Row(y).Slice(x0, w))
            {
                int a = opacity >= 1 ? p.A : (int)MathF.Round(p.A * opacity);
                b.Bytes([(byte)(((p.B * a) + 127) / 255), (byte)(((p.G * a) + 127) / 255), (byte)(((p.R * a) + 127) / 255), (byte)a]);
            }
        }

        _w.Gdi(114, b.Span); // EMR_ALPHABLEND
    }
}

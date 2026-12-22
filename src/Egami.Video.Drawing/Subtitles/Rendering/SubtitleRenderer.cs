using System.Numerics;

using Egami.Colors;
using Egami.Drawing;
using Egami.Pixels;
using Egami.Video.Containers;
using Egami.Video.Editing;

namespace Egami.Video.Subtitles.Rendering;

/// <summary>
/// Draws the cues of a <see cref="SubtitleDocument"/> or of <see cref="PictureSubtitles"/> into video frames, as FFmpeg's
/// <c>subtitles</c> and <c>overlay</c> filters do: into a
/// <see cref="YuvVideoFrame"/>'s planes in its own matrix, range and bit depth, or onto an RGBA raster. Each cue is laid out with
/// Egami.Fonts (shaping, bidi, UAX #14 line breaking, per-character font fallback), drawn once when it first shows and kept
/// while it stays on screen, so a frame whose cues have not changed only blends and allocates nothing.
/// </summary>
/// <remarks>
/// <para>
/// Picture subtitles (Blu-ray, DVD and DVB) are drawn from their own pixels: each is decoded when it first shows, scaled when the
/// video is not the size of the disc's frame (<see cref="SubtitleRenderOptions.PictureFit"/> says where it goes) and kept
/// while it stays on screen. The font and style options do not apply to them. A DVB stream may send colours of its own
/// for PQ or HLG video; those are drawn into such frames as they are, and other colours go in as SDR at 203 cd/m² white.
/// </para>
/// <para>
/// The renderer draws ASS and SSA styles (font, size, bold, italic, underline, strikeout, colors with alpha, outline and shadow,
/// the opaque box of <c>BorderStyle</c> 3, <c>ScaleX</c>, <c>ScaleY</c>, spacing, the nine alignments and the margins),
/// scaled from <c>PlayResX</c> and <c>PlayResY</c> to the frame; span styles inside a cue (bold, italic, underline, strikeout,
/// color, font and size); and hard line breaks. Lines wrap at the margins as libass wraps them for the script's
/// <c>WrapStyle</c>. <c>\pos</c> and <c>\move</c> place a cue by its alignment's point, <c>\fad</c> and <c>\fade</c> fade it,
/// and cues shown together on one layer stack out of each other's way as libass stacks them. Fonts attached to the file (an
/// ASS <c>[Fonts]</c> section, or a Matroska file's attachments through <see cref="FromTrack"/>) are found before the
/// font folders and the system's fonts.
/// </para>
/// <para>
/// SRT cues get the look FFmpeg gives them (Arial 16 at a 384×288 script, a thin black outline). WebVTT cues get the W3C
/// default look (white text, 5% of the frame's height, on a box of 80% black) and are placed as W3C WebVTT places them: the
/// <c>line</c>, <c>position</c>, <c>size</c> and <c>align</c> cue settings, cues moved out of each other's way, and regions
/// with <c>scroll:up</c>. The file's <c>::cue</c> style sheets and the default color classes set colors, the box's
/// background, fonts, sizes, weights, slants, decorations, opacity and visibility.
/// </para>
/// <para>
/// Not drawn yet: ASS override tags beyond these (<c>\t</c>, karaoke, clips, blur, rotation, drawings), vertical WebVTT cues
/// (drawn across), ruby, and the <c>::cue</c> properties <c>text-shadow</c>, <c>outline</c> and <c>line-height</c>. They are
/// reported once each through <see cref="MediaContext.Warnings"/>.
/// </para>
/// <para>The cues are read when the renderer is made; later changes to the document are not seen. A renderer is not thread safe.</para>
/// </remarks>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/SubtitleBurnIn.cs" region="burnin-frames"/>
/// </example>
public sealed class SubtitleRenderer : IDisposable
{
    /// <summary>The media types of attachments FFmpeg's <c>subtitles</c> filter hands to libass as fonts.</summary>
    private static readonly string[] FontTypes =
    [
        "font/ttf", "font/otf", "font/sfnt", "font/woff", "font/woff2", "font/collection", "application/font-sfnt", "application/font-woff",
        "application/x-font-ttf", "application/x-font", "application/x-truetype-font", "application/x-font-otf", "application/vnd.ms-opentype",
    ];

    private readonly CueEntry[] _entries;
    private readonly long _longest;
    private readonly CueLayout _layout;
    private readonly ScriptSettings _script;
    private readonly MediaContext _context;
    private readonly Dictionary<string, SubtitleStyle> _styles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SubtitleStyle?> _named = new(StringComparer.Ordinal);
    private readonly SubtitleStyle _defaultStyle;
    private readonly List<SubtitleStyle> _documentStyles;
    private readonly WebVttStyles? _css;
    private readonly List<CueRect> _used = [];
    private readonly List<RectF> _output = [];
    private readonly List<CueEntry> _cueOrder = [];
    private List<CueEntry> _active = [];
    private List<CueEntry> _previous = [];
    private long _frame;
    private int _width, _height;
    private bool _disposed;
    private readonly PictureTrack? _pictures;

    /// <summary>Creates a renderer for picture subtitles.</summary>
    /// <param name="pictures">The subtitles, from a Blu-ray, DVD or DVB track or a disc subtitle file.</param>
    /// <param name="options">Which of them to draw and where, or <see langword="null"/> for the defaults.</param>
    /// <param name="context">Where warnings go, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="pictures"/> is <see langword="null"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../../../tests/Egami.DocSamples/SubtitleBurnIn.cs" region="burnin-pictures"/>
    /// </example>
    public SubtitleRenderer(PictureSubtitles pictures, SubtitleRenderOptions? options = null, MediaContext? context = null)
        : this(new SubtitleDocument(), options, context)
    {
        ArgumentNullException.ThrowIfNull(pictures);
        Pictures = pictures;
        _pictures = new PictureTrack(pictures, Options, _context);
    }

    /// <summary>Creates a renderer for a document's cues.</summary>
    /// <param name="document">The subtitles, read from SRT, WebVTT, ASS or SSA.</param>
    /// <param name="options">Where fonts come from and how styles change, or <see langword="null"/> for the defaults.</param>
    /// <param name="context">Where warnings go (fonts not found, features not drawn), or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is <see langword="null"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../../../tests/Egami.DocSamples/SubtitleBurnIn.cs" region="burnin-options"/>
    /// </example>
    public SubtitleRenderer(SubtitleDocument document, SubtitleRenderOptions? options = null, MediaContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        Document = document;
        Options = options ?? new SubtitleRenderOptions();
        _context = context ?? MediaContext.Default;
        var fonts = new FontResolver(Options, _context, document.Attachments);
        _script = ScriptSettings.Of(document, Options.AuthoredSize);
        _layout = new CueLayout(fonts, _script);
        _documentStyles = [.. document.Styles];
        _defaultStyle = Force(DefaultStyle(document.Format));
        bool webVtt = document.Format == SubtitleFormat.WebVtt;

        var unsupported = new HashSet<string>(StringComparer.Ordinal);
        var unknownTags = new SortedSet<string>(StringComparer.Ordinal);
        if (webVtt)
        {
            _css = WebVttStyles.Of(document, unsupported);
        }

        var entries = new List<CueEntry>();
        for (int i = 0; i < document.Cues.Count; i++)
        {
            SubtitleCue cue = document.Cues[i];
            long start = Nanoseconds(cue.Start), end = Nanoseconds(cue.End);
            if (cue.IsComment || end <= start || cue.Spans.Count == 0)
            {
                continue;
            }

            Unsupported(cue, unsupported);
            (AssMove? move, AssFade? fade) = webVtt ? (null, null) : AssEffects.Read(cue, null);
            AssOverrides? overrides = webVtt ? null : AssOverrides.Read(cue, Milliseconds(end - start), unknownTags);
            if (overrides is { IsAdvanced: false })
            {
                overrides = null;
            }
            else if (overrides is not null)
            {
                overrides.Script = [0, 0, _script.PlayResX, _script.PlayResY];
            }

            SubtitleRegion? region = null;
            if (webVtt && cue.WebVtt?.Region is string id)
            {
                region = document.Regions.Find(r => r.Id == id);
            }

            var entry = new CueEntry(cue, i, start, end) { Move = cue.Position is null ? move : null, Fade = fade, Region = region };
            if (overrides is not null)
            {
                // The cue's own style, found once: the tags are evaluated every frame an animated cue shows.
                SubtitleStyle own = StyleOf(cue);
                entry.Advanced(overrides, name => name is null ? own : StyleNamed(name) ?? own);
            }

            entries.Add(entry);
        }

        entries.Sort(static (a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : a.Order.CompareTo(b.Order));
        _entries = [.. entries];
        foreach (CueEntry entry in _entries)
        {
            _longest = Math.Max(_longest, entry.End - entry.Start);
        }

        if (unknownTags.Count > 0)
        {
            unsupported.Add($"the ASS override tags {string.Join(", ", unknownTags.Select(t => "\\" + t))}");
        }

        foreach (string feature in unsupported.Order(StringComparer.Ordinal))
        {
            _context.Warnings?.Invoke(new MediaWarning("subtitle-not-drawn", $"Subtitles use {feature}, which the renderer does not draw yet."));
        }
    }

    /// <summary>Gets the document the cues come from; an empty one for picture subtitles.</summary>
    public SubtitleDocument Document { get; }

    /// <summary>Gets the picture subtitles the renderer draws, or <see langword="null"/> when it draws text.</summary>
    public PictureSubtitles? Pictures { get; }

    /// <summary>Gets the options the renderer was made with.</summary>
    public SubtitleRenderOptions Options { get; }

    /// <summary>
    /// Creates a renderer for a subtitle track of a media file: a text track, with the fonts the file has attached, as
    /// FFmpeg's <c>subtitles=file:si=track</c> does, or a picture track (<see cref="PictureSubtitles.IsPictureCodec"/>).
    /// </summary>
    /// <param name="path">The file: Matroska, WebM, MP4 or another container with subtitle tracks.</param>
    /// <param name="track">Which of the file's subtitle tracks, from 0, in container order.</param>
    /// <param name="options">Where fonts come from and how styles change, or <see langword="null"/> for the defaults.</param>
    /// <param name="context">The context to read with and where warnings go, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <returns>
    /// The renderer. For a text track its <see cref="Document"/> holds the cues, with the attached fonts in its attachments;
    /// for a picture track, <see cref="Pictures"/> holds the subtitles.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The file has no subtitle track <paramref name="track"/>.</exception>
    /// <exception cref="NotSupportedException">The track holds subtitles Egami.Video does not read.</exception>
    /// <exception cref="UnsupportedFormatException">No registered container matches the file.</exception>
    /// <exception cref="CorruptDataException">The file's headers break the format's rules.</exception>
    /// <example>
    /// <code language="csharp" source="../../../../tests/Egami.DocSamples/SubtitleBurnIn.cs" region="burnin-track"/>
    /// </example>
    public static SubtitleRenderer FromTrack(string path, int track = 0, SubtitleRenderOptions? options = null, MediaContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentOutOfRangeException.ThrowIfNegative(track);
        using IDemuxer demuxer = MediaFile.OpenDemuxer(path, context);
        TrackInfo? chosen = null;
        int count = 0;
        foreach (TrackInfo info in demuxer.Tracks)
        {
            if (info.Kind == TrackKind.Subtitle && count++ == track)
            {
                chosen = info;
                break;
            }
        }

        if (chosen is null)
        {
            throw new ArgumentOutOfRangeException(nameof(track), track, $"The file has {count} subtitle track{(count == 1 ? "" : "s")}.");
        }

        if (PictureSubtitles.IsPictureCodec(chosen.CodecId))
        {
            return new SubtitleRenderer(PictureSubtitles.ReadTrack(demuxer, chosen, context), options, context);
        }

        SubtitleDocument document = SubtitleDocument.ReadTrack(demuxer, chosen, null, context);
        foreach (AttachmentInfo attachment in demuxer.Info.Attachments)
        {
            if (IsFont(attachment))
            {
                document.Attachments.Add(new SubtitleAttachment(attachment.Name, attachment.Data));
            }
        }

        return new SubtitleRenderer(document, options, context);
    }

    /// <summary>Draws the cues showing at a frame's time into its planes.</summary>
    /// <param name="frame">The frame, changed in place: 8 to 16 bits, any chroma layout; HDR frames (PQ and HLG) get white at 203 cd/m².</param>
    /// <exception cref="ArgumentNullException"><paramref name="frame"/> is <see langword="null"/>.</exception>
    /// <exception cref="ObjectDisposedException">The renderer is disposed.</exception>
    /// <example>
    /// <code language="csharp" source="../../../../tests/Egami.DocSamples/SubtitleBurnIn.cs" region="burnin-frames"/>
    /// </example>
    public void Draw(YuvVideoFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ObjectDisposedException.ThrowIf(_disposed, this);
        YuvRaster raster = frame.Raster;
        long time = Nanoseconds(frame.Timestamp);
        if (_pictures is not null)
        {
            int transfer = frame.Color?.TransferCharacteristics is 16 or 18 ? frame.Color.Value.TransferCharacteristics : 0;
            CueImage[] images = _pictures.Select(time, raster.Width, raster.Height, transfer, _context.Egami);
            for (int i = 0; i < images.Length; i++)
            {
                images[i].BlendInto(raster, KeyOf(frame));
            }

            return;
        }

        if (!Select(time))
        {
            return;
        }

        Prepare(raster.Width, raster.Height, _context.Egami, time);
        YuvFormatKey key = KeyOf(frame);
        if (_script.Colors is (YuvMatrix matrix, YuvRange range) && key.Transfer == HdrTransfer.Sdr && !key.Bt2020Primaries
            && key.Matrix is YuvMatrix.Bt601 or YuvMatrix.Bt709)
        {
            // An ASS script's colors go in as its YCbCr Matrix says, on SD and HD video, as FFmpeg's subtitles filter has them.
            key = key with { Matrix = matrix, Range = range };
        }

        foreach (CueEntry entry in _active)
        {
            entry.Image?.BlendInto(raster, key, entry.Opacity);
        }
    }

    /// <summary>Draws the cues showing at a time onto an RGBA raster, blended in its encoded values.</summary>
    /// <param name="raster">The raster, changed in place; the subtitles are laid out for its size.</param>
    /// <param name="time">The time on the subtitles' clock.</param>
    /// <exception cref="ArgumentNullException"><paramref name="raster"/> is <see langword="null"/>.</exception>
    /// <exception cref="ObjectDisposedException">The renderer is disposed.</exception>
    /// <example>
    /// <code language="csharp" source="../../../../tests/Egami.DocSamples/SubtitleBurnIn.cs" region="burnin-raster"/>
    /// </example>
    public void Draw(Raster<Rgba8> raster, MediaTime time)
    {
        ArgumentNullException.ThrowIfNull(raster);
        ObjectDisposedException.ThrowIf(_disposed, this);
        long at = Nanoseconds(time);
        if (_pictures is not null)
        {
            foreach (CueImage image in _pictures.Select(at, raster.Width, raster.Height, 0, raster.Context))
            {
                image.BlendInto(raster);
            }

            return;
        }

        if (!Select(at))
        {
            return;
        }

        Prepare(raster.Width, raster.Height, raster.Context, at);
        foreach (CueEntry entry in _active)
        {
            entry.Image?.BlendInto(raster, entry.Opacity);
        }
    }

    /// <summary>Returns an effect for <see cref="EditEffect.Of"/> that draws the subtitles on a <see cref="VideoEdit"/>'s frames.</summary>
    /// <returns>The effect. It draws at each frame's time from the start of what it is attached to, one frame at a time.</returns>
    /// <example>
    /// <code language="csharp" source="../../../../tests/Egami.DocSamples/SubtitleBurnIn.cs" region="burnin-edit"/>
    /// </example>
    public IFrameEffect AsEffect() => new Effect(this);

    /// <summary>Frees the drawn cues.</summary>
    public void Dispose()
    {
        _disposed = true;
        _pictures?.Release();
        foreach (CueEntry entry in _entries)
        {
            entry.Release();
        }

        _active.Clear();
        _previous.Clear();
    }

    private static YuvFormatKey KeyOf(YuvVideoFrame frame)
    {
        YuvRaster raster = frame.Raster;
        return new YuvFormatKey(raster.Color.Matrix, raster.Color.Range, raster.BitDepth, raster.ChromaFormat, Transfer(frame.Color), frame.Color?.Primaries == 9);
    }

    /// <summary>Finds the cues showing at a time, drops the drawings of those that went, and orders them by layer.</summary>
    private bool Select(long time)
    {
        _frame++;
        (_previous, _active) = (_active, _previous);
        _active.Clear();

        // The cues starting at or before the time, back to the longest cue's length.
        int lo = Lower(time - _longest), hi = Lower(time + 1);
        for (int i = lo; i < hi; i++)
        {
            CueEntry entry = _entries[i];
            if (entry.End > time)
            {
                entry.Seen = _frame;
                Insert(entry);
            }
        }

        foreach (CueEntry entry in _previous)
        {
            if (entry.Seen != _frame)
            {
                entry.Release();
            }
        }

        return _active.Count > 0;
    }

    /// <summary>Lays out, places and draws the cues showing, for a frame of a size at a time; unchanged cues keep their drawing.</summary>
    private void Prepare(int width, int height, EgamiContext egami, long time)
    {
        if (width != _width || height != _height)
        {
            // libass forgets where collisions put cues when the frame size changes.
            foreach (CueEntry entry in _entries)
            {
                entry.Reset();
            }

            _width = width;
            _height = height;
        }

        foreach (CueEntry entry in _active)
        {
            // Full ASS: the tags at this time; an animated cue is laid out again when its look changed.
            if (entry.Overrides is AssOverrides overrides && (!entry.Evaluated || overrides.IsAnimated))
            {
                overrides.Apply(entry.Cue, entry.StyleOf!, Milliseconds(time - entry.Start), entry.Next!, entry.NextEvent!);
                if (!entry.Evaluated || !entry.LooksSame())
                {
                    entry.SwapLooks();
                    entry.IsLaid = false;
                }

                entry.Evaluated = true;
            }

            if (!entry.IsLaid)
            {
                Lay(entry, width, height);
            }
        }

        if (_css is not null)
        {
            // Text track cue order: by start time, the one ending later first, then file order.
            _cueOrder.Clear();
            _cueOrder.AddRange(_active);
            Sort(_cueOrder);
            WebVttPlacement.Place(_cueOrder, time, width, height, _output);
        }
        else
        {
            double scaleX = width / _script.PlayResX, scaleY = height / _script.PlayResY;
            foreach (CueEntry entry in _active)
            {
                // A moving cue is laid out at its first position and moved from there.
                entry.Offset = entry.Move is AssMove move
                    ? move.At(Milliseconds(time - entry.Start), Milliseconds(entry.End - entry.Start), scaleX, scaleY) - move.Start(scaleX, scaleY)
                    : Vector2.Zero;
            }

            Collide();
        }

        foreach (CueEntry entry in _active)
        {
            entry.Opacity = entry.Fade is AssFade fade ? fade.OpacityAt(Milliseconds(time - entry.Start), Milliseconds(entry.End - entry.Start)) : 255;
            Vector2 offset = entry.Offset + new Vector2(0, entry.Shift);
            if (!entry.Rendered || entry.RenderedOffset != offset || !Nullable.Equals(entry.RenderedClip, entry.Clip))
            {
                entry.Image = entry.Laid is LaidCue laid && !entry.Hidden ? CueLayout.Render(laid, offset, entry.Clip, width, height, egami) : null;
                entry.Rendered = true;
                entry.RenderedOffset = offset;
                entry.RenderedClip = entry.Clip;
            }
        }
    }

    /// <summary>Lays a cue out for a frame size: by its \pos or \move, its WebVTT box or region, or its alignment and margins.</summary>
    private void Lay(CueEntry entry, int width, int height)
    {
        SubtitleCue cue = entry.Cue;
        SubtitleStyle style = StyleOf(cue);
        IReadOnlyList<SubtitleSpan> spans = cue.Spans;
        CueFrame frame = default;
        if (_css is not null)
        {
            (List<SubtitleSpan> styled, style) = _css.Apply(cue, style, height);
            spans = styled;
            frame = WebVttPlacement.FrameOf(cue, entry.Region, width, height);
        }
        else
        {
            double scaleX = width / _script.PlayResX, scaleY = height / _script.PlayResY;
            if (entry.Move is AssMove move)
            {
                frame = new CueFrame(Anchor: move.Start(scaleX, scaleY));
            }
            else if (cue.Position is SubtitlePosition position)
            {
                frame = new CueFrame(Anchor: new Vector2((float)(position.X * scaleX), (float)(position.Y * scaleY)));
            }
        }

        entry.Laid = _layout.Lay(cue, spans, style, width, height, frame, entry.Looks, entry.Event);
        entry.Row = ((int)(cue.Alignment ?? style.Alignment) - 1) / 3;
        entry.IsLaid = true;
        entry.Rendered = false;
        entry.Placed = false;
        entry.Clip = null;
    }

    /// <summary>
    /// Stacks the cues shown together on each layer as libass does: a cue keeps the place it got when it first showed while
    /// that place stays free; a new one moves up (bottom-aligned) or down (the others) past the cues in its way.
    /// </summary>
    private void Collide()
    {
        int i = 0;
        while (i < _active.Count)
        {
            int layer = _active[i].Cue.Layer, j = i;
            while (j < _active.Count && _active[j].Cue.Layer == layer)
            {
                j++;
            }

            Collide(i, j);
            i = j;
        }
    }

    private void Collide(int from, int to)
    {
        _used.Clear();
        for (int i = from; i < to; i++)
        {
            CueEntry entry = _active[i];
            entry.Shift = 0;
            if (!Stacks(entry, out CueRect natural) || entry.Fixed is not CueRect place)
            {
                continue;
            }

            bool still = place.Height == natural.Height;
            foreach (CueRect used in _used)
            {
                still &= !Overlap(place, used);
            }

            if (!still)
            {
                entry.Fixed = null;
                continue;
            }

            _used.Add(place);
            entry.Shift = place.Top - natural.Top;
        }

        SortByTop(_used);
        for (int i = from; i < to; i++)
        {
            CueEntry entry = _active[i];
            if (!Stacks(entry, out CueRect natural) || entry.Fixed is not null)
            {
                continue;
            }

            int shift = Fit(natural, entry.Row == 0 ? -1 : 1);
            entry.Shift = shift;
            entry.Fixed = natural with { Top = natural.Top + shift };
        }
    }

    /// <summary>Whether a cue takes part in collision stacking, and its rectangle where its alignment and margins put it.</summary>
    private static bool Stacks(CueEntry entry, out CueRect natural)
    {
        natural = default;
        if (!entry.Collides || entry.Laid is not LaidCue laid)
        {
            return false;
        }

        natural = laid.Collision;
        return natural.Width > 0 && natural.Height > 0;
    }

    /// <summary>libass's fit: the shift that moves a rectangle past every fixed one in its way, in the given direction; it then joins them.</summary>
    private int Fit(CueRect s, int direction)
    {
        int shift = 0;
        if (direction == 1)
        {
            for (int i = 0; i < _used.Count; i++)
            {
                CueRect f = _used[i];
                if (s.Bottom + shift <= f.Top || s.Top + shift >= f.Bottom || s.Right <= f.Left || s.Left >= f.Right)
                {
                    continue;
                }

                shift = f.Bottom - s.Top;
            }
        }
        else
        {
            for (int i = _used.Count - 1; i >= 0; i--)
            {
                CueRect f = _used[i];
                if (s.Bottom + shift <= f.Top || s.Top + shift >= f.Bottom || s.Right <= f.Left || s.Left >= f.Right)
                {
                    continue;
                }

                shift = f.Top - s.Bottom;
            }
        }

        _used.Add(s with { Top = s.Top + shift });
        SortByTop(_used);
        return shift;
    }

    private static bool Overlap(CueRect a, CueRect b) => !(a.Right <= b.Left || a.Left >= b.Right || a.Bottom <= b.Top || a.Top >= b.Bottom);

    /// <summary>Sorts rectangles by their top in place, without allocating.</summary>
    private static void SortByTop(List<CueRect> rects)
    {
        for (int i = 1; i < rects.Count; i++)
        {
            CueRect r = rects[i];
            int j = i - 1;
            while (j >= 0 && rects[j].Top > r.Top)
            {
                rects[j + 1] = rects[j];
                j--;
            }

            rects[j + 1] = r;
        }
    }

    /// <summary>Adds a cue in drawing order: by layer, then file order.</summary>
    private void Insert(CueEntry entry)
    {
        int at = _active.Count;
        while (at > 0 && (_active[at - 1].Cue.Layer > entry.Cue.Layer || (_active[at - 1].Cue.Layer == entry.Cue.Layer && _active[at - 1].Order > entry.Order)))
        {
            at--;
        }

        _active.Insert(at, entry);
    }

    /// <summary>The first entry starting at or after a time.</summary>
    private int Lower(long time)
    {
        int lo = 0, hi = _entries.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (_entries[mid].Start < time)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }

    /// <summary>The cue's style with <see cref="SubtitleRenderOptions.ForceStyle"/> applied: named, else Default, else the format's own.</summary>
    private SubtitleStyle StyleOf(SubtitleCue cue)
    {
        if (_documentStyles.Count == 0)
        {
            return _defaultStyle;
        }

        string name = (cue.Style ?? "Default").TrimStart('*');
        if (_styles.TryGetValue(name, out SubtitleStyle? known))
        {
            return known;
        }

        SubtitleStyle? style = _documentStyles.Find(s => s.Name == name) ?? _documentStyles.Find(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? _documentStyles.Find(s => s.Name.Equals("Default", StringComparison.OrdinalIgnoreCase));
        SubtitleStyle forced = style is null ? _defaultStyle : Force(style);
        _styles[name] = forced;
        return forced;
    }

    /// <summary>The style a <c>\r</c> names, with <see cref="SubtitleRenderOptions.ForceStyle"/> applied, or <see langword="null"/> if there is none.</summary>
    private SubtitleStyle? StyleNamed(string name)
    {
        if (_named.TryGetValue(name, out SubtitleStyle? known))
        {
            return known;
        }

        SubtitleStyle? forced = null;
        foreach (SubtitleStyle style in _documentStyles)
        {
            if (style.Name == name)
            {
                forced = Force(style);
                break;
            }
        }

        _named[name] = forced;
        return forced;
    }

    private SubtitleStyle Force(SubtitleStyle style) => Options.ForceStyle is { } force ? force(style) ?? style : style;

    /// <summary>The look of a format without styles: FFmpeg's for SRT, the W3C default for WebVTT, ASS's defaults otherwise.</summary>
    private static SubtitleStyle DefaultStyle(SubtitleFormat format) => format switch
    {
        SubtitleFormat.Srt => new SubtitleStyle("Default") { FontSize = 16, Outline = 1, Shadow = 0, BackColor = new Rgba8(0, 0, 0, 255) },
        SubtitleFormat.WebVtt => new SubtitleStyle("Default")
        {
            FontName = "sans-serif",
            FontSize = 288 * 0.05,
            BorderStyle = 3,
            Outline = 0,
            Shadow = 0,
            OutlineColor = new Rgba8(0, 0, 0, 204),
            MarginLeft = 0,
            MarginRight = 0,
            MarginVertical = 0,
        },
        _ => new SubtitleStyle("Default"),
    };

    /// <summary>Whether a container attachment is a font: by its media type, as FFmpeg picks them, or its file name.</summary>
    private static bool IsFont(AttachmentInfo attachment)
    {
        if (Array.IndexOf(FontTypes, attachment.MediaType.ToLowerInvariant()) >= 0)
        {
            return true;
        }

        string extension = System.IO.Path.GetExtension(attachment.Name).ToLowerInvariant();
        return extension is ".ttf" or ".otf" or ".ttc" or ".otc" or ".woff" or ".woff2";
    }

    private static HdrTransfer Transfer(ColorCodePoints? color) => color?.TransferCharacteristics switch
    {
        16 => HdrTransfer.Pq,
        18 => HdrTransfer.Hlg,
        _ => HdrTransfer.Sdr,
    };

    /// <summary>
    /// A time in nanoseconds, held within about 73 years either way so that times far outside any video (a damaged file's)
    /// neither overflow nor make the differences between them overflow.
    /// </summary>
    internal static long Nanoseconds(MediaTime time)
    {
        const long Limit = 1L << 61;
        long ticks;
        try
        {
            ticks = time.Rescale(Rational.Nanosecond).Ticks;
        }
        catch (OverflowException)
        {
            ticks = time.Ticks < 0 ? -Limit : Limit;
        }

        return Math.Clamp(ticks, -Limit, Limit);
    }

    /// <summary>Whole milliseconds, the clock libass times tags on.</summary>
    private static long Milliseconds(long nanoseconds) => nanoseconds >= 0 ? nanoseconds / 1_000_000 : ((nanoseconds + 1) / 1_000_000) - 1;

    /// <summary>Notes the features a cue uses that the renderer does not draw.</summary>
    private static void Unsupported(SubtitleCue cue, HashSet<string> found)
    {
        if (cue.WebVtt is { Vertical: not WebVttVertical.Horizontal })
        {
            found.Add("vertical WebVTT cues");
        }

        foreach (SubtitleSpan span in cue.Spans)
        {
            if (span.Ruby is not null)
            {
                found.Add("WebVTT ruby");
            }
        }
    }

    /// <summary>Sorts cues in WebVTT's text track cue order, in place and without allocating: by start time, then the cue ending later, then file order.</summary>
    private static void Sort(List<CueEntry> cues)
    {
        static bool Before(CueEntry x, CueEntry y) =>
            x.Start != y.Start ? x.Start < y.Start : x.End != y.End ? x.End > y.End : x.Order < y.Order;

        for (int i = 1; i < cues.Count; i++)
        {
            CueEntry entry = cues[i];
            int j = i - 1;
            while (j >= 0 && Before(entry, cues[j]))
            {
                cues[j + 1] = cues[j];
                j--;
            }

            cues[j + 1] = entry;
        }
    }

    /// <summary>The renderer as an edit effect, drawing one frame at a time.</summary>
    private sealed class Effect(SubtitleRenderer renderer) : IFrameEffect
    {
        public void Apply(Raster<Rgba8> frame, FrameEffectContext context)
        {
            lock (renderer)
            {
                renderer.Draw(frame, context.LocalTime);
            }
        }
    }
}

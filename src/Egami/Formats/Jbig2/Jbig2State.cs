namespace Egami.Formats.Jbig2;

/// <summary>
/// Counts the bytes of every bitmap a decode makes (regions, symbols, patterns, auxiliary buffers) against
/// <see cref="SafetyLimits.MaxTotalBytes"/>, and checks each bitmap's size against the frame limits, before allocating. The
/// pixels decoded in all are bounded too, at <see cref="WorkFactor"/> times <see cref="SafetyLimits.MaxPixels"/>: a few hundred
/// bytes of arithmetic-coded data can describe millions of symbols, so memory alone does not bound the time a decode takes.
/// The pixels drawn from symbols and patterns are bounded likewise, at <see cref="ComposeFactor"/> times
/// <see cref="SafetyLimits.MaxPixels"/>.
/// </summary>
internal sealed class Jbig2Budget(SafetyLimits limits, CancellationToken cancellationToken = default)
{
    /// <summary>How many times <see cref="SafetyLimits.MaxPixels"/> one decode may decode in all; real pages stay far below.</summary>
    internal const int WorkFactor = 8;

    /// <summary>How many times <see cref="SafetyLimits.MaxPixels"/> one decode may draw in all.</summary>
    internal const int ComposeFactor = 64;

    /// <summary>The pixels of drawing an empty height class counts as, so that <see cref="ComposeFactor"/> limits their number.</summary>
    private const int EmptyHeightClassPixels = 4096;

    /// <summary>The bytes a bitmap holds besides its words.</summary>
    private const int BitmapOverhead = 64;

    private long _used;
    private long _pixels;
    private long _composed;

    internal SafetyLimits Limits => limits;

    /// <summary>Creates a bitmap after checking its size and the running total.</summary>
    internal Jbig2Bitmap Bitmap(long width, long height)
    {
        Reserve(width, height);
        return new Jbig2Bitmap((int)width, (int)height);
    }

    /// <summary>Checks a bitmap's size and counts its bytes, for a bitmap another procedure allocates.</summary>
    internal void Reserve(long width, long height)
    {
        if (width < 0 || height < 0)
        {
            throw new InvalidDataException("A bitmap has a negative size.");
        }

        if (width > limits.MaxWidth || height > limits.MaxHeight || width * height > limits.MaxPixels)
        {
            limits.CheckFrameSize(Math.Max(width, 1), Math.Max(height, 1));
        }

        Count(width, height);
    }

    /// <summary>
    /// As <see cref="Reserve"/>, for a collective bitmap: symbols or patterns side by side, which is not a picture, so it may
    /// be wider than <see cref="SafetyLimits.MaxWidth"/>. Its height, pixels and bytes are limited, and the reference rows MMR
    /// coding keeps for its width.
    /// </summary>
    internal void ReserveCollective(long width, long height)
    {
        if (width < 0 || height < 0)
        {
            throw new InvalidDataException("A bitmap has a negative size.");
        }

        if (height > limits.MaxHeight || width * height > limits.MaxPixels)
        {
            limits.CheckFrameSize(Math.Max(width, 1), Math.Max(height, 1));
        }

        Charge(width * 2 * sizeof(int));
        Count(width, height);
    }

    private void Count(long width, long height)
    {
        Charge((((width + 63) >> 6) * 8 * height) + BitmapOverhead);
        _pixels += width * height;
        long most = limits.MaxPixels > long.MaxValue / WorkFactor ? long.MaxValue : limits.MaxPixels * WorkFactor;
        if (_pixels > most)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxPixels), most, _pixels);
        }
    }

    /// <summary>Counts the pixels about to be drawn by one symbol instance or pattern, at least 64, and checks for cancellation.</summary>
    internal void Compose(long pixels)
    {
        ThrowIfCancellationRequested();
        _composed += Math.Max(pixels, 64);
        if (_composed / ComposeFactor > limits.MaxPixels)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxPixels), limits.MaxPixels * ComposeFactor, _composed);
        }
    }

    /// <summary>Counts a height class without symbols, which costs decoding work and nothing else.</summary>
    internal void EmptyHeightClass() => Compose(EmptyHeightClassPixels);

    internal void ThrowIfCancellationRequested() => cancellationToken.ThrowIfCancellationRequested();

    /// <summary>Counts bytes about to be allocated.</summary>
    internal void Charge(long bytes)
    {
        _used += bytes;
        if (_used > limits.MaxTotalBytes)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), limits.MaxTotalBytes, _used);
        }
    }
}

/// <summary>
/// The arithmetic decoding state a segment works in: the MQ decoder, the generic and refinement contexts (GB and GR), and the
/// integer decoders of Annex A. A symbol dictionary's text regions for aggregate symbols share it, as T.88 6.5.8.2 implies.
/// </summary>
internal sealed class Jbig2ArithState
{
    internal MqDecoder Mq { get; } = new();

    internal byte[] Gb { get; set; } = [];

    internal byte[] Gr { get; set; } = [];

    internal Jbig2IntegerDecoder Iaai { get; } = new();

    internal Jbig2IntegerDecoder Iadh { get; } = new();

    internal Jbig2IntegerDecoder Iads { get; } = new();

    internal Jbig2IntegerDecoder Iadt { get; } = new();

    internal Jbig2IntegerDecoder Iadw { get; } = new();

    internal Jbig2IntegerDecoder Iaex { get; } = new();

    internal Jbig2IntegerDecoder Iafs { get; } = new();

    internal Jbig2IntegerDecoder Iait { get; } = new();

    internal Jbig2IntegerDecoder Iardh { get; } = new();

    internal Jbig2IntegerDecoder Iardw { get; } = new();

    internal Jbig2IntegerDecoder Iardx { get; } = new();

    internal Jbig2IntegerDecoder Iardy { get; } = new();

    internal Jbig2IntegerDecoder Iari { get; } = new();

    internal Jbig2SymbolIdDecoder? Iaid { get; set; }

    /// <summary>Gets or sets whether MMR data this segment decoded ended or broke before its last row.</summary>
    internal bool MmrShort { get; set; }

    /// <summary>
    /// Throws when the data has run out: the MQ decoder has read far past its end (it feeds 1-bits forever), or the Huffman bits
    /// have. A count read from a header (instances, symbols) can then not drive an endless decode.
    /// </summary>
    internal void CheckExhausted(Jbig2BitReader? bits)
    {
        if (Mq.Overrun > Jbig2Generic.MqDecoderExhausted || (bits is not null && bits.Overrun))
        {
            throw new EndOfStreamException("The data ends before everything its header counts was decoded.");
        }
    }
}

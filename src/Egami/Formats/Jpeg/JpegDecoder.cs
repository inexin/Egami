using System.Buffers;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

using Egami.Pixels;
using Egami.Simd;

namespace Egami.Formats.Jpeg;

/// <summary>
/// Decodes a Huffman-coded JPEG. A sequential file whose first scan holds every component is decoded one MCU row at a time:
/// entropy decoding, dequantization and IDCT into a strip of samples per component, then upsampling and color conversion of the
/// rows above into the raster, so memory is the raster plus a few rows. Progressive files and sequential files with a scan per
/// component are decoded into a buffer of every coefficient first, scan by scan, and converted the same way after the last scan.
/// </summary>
internal sealed partial class JpegDecoder<TPixel> : IDisposable
    where TPixel : unmanaged, IPixelType<TPixel>
{
    /// <summary>Images with fewer pixels than this decode on one thread; the pipeline only pays off on large ones.</summary>
    private const long ParallelPixels = 1 << 20;

    /// <summary>Gets or sets whether a parallel decode uses the pipeline whatever the image size, so tests can run it on small files.</summary>
    internal bool ForcePipeline { get; set; }

    /// <summary>MCU rows of coefficients between the entropy decoder and the rest of the pipeline.</summary>
    private const int PipelineSlots = 4;

    /// <summary>The most scans a file may have. Real progressive files have about 10; more only slows a hostile file down.</summary>
    internal const int MaxScans = 1000;

    private readonly JpegHeader _header;
    private readonly ReaderOptions _options;
    private readonly Raster<TPixel>? _raster;
    private readonly YuvRaster<byte>? _planes;
    private readonly WarningList _warnings;
    private readonly Component[] _components;
    private readonly int _maxH;
    private readonly int _maxV;
    private readonly int _mcusX;
    private readonly int _mcusY;
    private readonly int _mcuRows;
    private readonly int _blockSize;
    private readonly int _width;
    private readonly int _height;
    private readonly bool _fast;
    private readonly bool _wide;
    private readonly int _channels;
    private byte[] _rowBuffer;
    private byte[] _sampleBuffer;
    private short[] _sums;
    private readonly List<(JpegHuffmanSpec Spec, JpegHuffmanTable Table)> _tables = [];
    private bool _warned;

    // Pull mode (RasterDecoder): the decode advances only as far as the rows asked for.
    private JpegBitReader? _reader;
    private bool _pullSequential;
    private JpegHuffmanTable[] _pullDc = [];
    private JpegHuffmanTable[] _pullAc = [];
    private Component[] _pullOrder = [];
    private int[] _pullFirstBlock = [];
    private EntropyState? _pullState;
    private EntropyState? _saved;
    private JpegArithmeticDecoder? _arithmetic;
    private JpegArithmeticDecoder? _savedArithmetic;
    private short[]? _pullCoefficients;
    private byte[]? _pullHasAc;
    private int _pullBlocks;
    private int _pullSlots = 1;
    private Task? _producer;
    private SemaphoreSlim? _filled;
    private SemaphoreSlim? _free;
    private bool _stopProducer;
    private System.Runtime.ExceptionServices.ExceptionDispatchInfo? _producerFailure;
    private int _transformed = -1;
    private int _firstNeeded;
    private EgamiInput? _input;
    private JpegScan? _scan;
    private int _scans;
    private bool _scansDone;
    private bool _scanDecoded;
    private bool _previewed;
    private int _previewRow = int.MaxValue;

    /// <summary>Creates a decoder whose output is the image scaled by 1/<paramref name="scale"/> (1, 2, 4 or 8).</summary>
    internal JpegDecoder(JpegHeader header, ReaderOptions options, Raster<TPixel> raster, bool fastUpsampling, int scale = 1)
        : this(header, options, raster, null, raster.Metadata.WarningList, fastUpsampling, scale)
    {
    }

    /// <summary>Creates a decoder for pull mode, with no raster: rows come from <see cref="ReadRow"/>, warnings go to <paramref name="warnings"/>.</summary>
    internal JpegDecoder(JpegHeader header, ReaderOptions options, WarningList warnings, bool fastUpsampling, int scale)
        : this(header, options, null, null, warnings, fastUpsampling, scale)
    {
    }

    /// <summary>
    /// Creates a decoder that writes the components' samples, after the IDCT and before upsampling and color conversion, into the
    /// planes of <paramref name="planes"/>. Chroma keeps its own resolution when the planes' format matches the file's sampling;
    /// otherwise it is replicated up to the planes' (4:4:4).
    /// </summary>
    internal JpegDecoder(JpegHeader header, ReaderOptions options, YuvRaster<byte> planes, int scale)
        : this(header, options, null, planes, planes.Metadata.WarningList, fastUpsampling: true, scale)
    {
    }

    private JpegDecoder(JpegHeader header, ReaderOptions options, Raster<TPixel>? raster, YuvRaster<byte>? planes, WarningList warnings, bool fastUpsampling, int scale)
    {
        _header = header;
        _options = options;
        _raster = raster;
        _planes = planes;
        _warnings = warnings;
        _fast = fastUpsampling;
        _wide = header.Wide;
        bool single = header.Components.Length == 1;

        // A one-component frame is coded non-interleaved: its MCU is one block whatever its sampling factors say.
        _maxH = single ? 1 : header.MaxH;
        _maxV = single ? 1 : header.MaxV;
        _mcusX = (header.Width + (8 * _maxH) - 1) / (8 * _maxH);
        _mcusY = (header.Height + (8 * _maxV) - 1) / (8 * _maxV);

        // At 1/n scale a full-resolution block becomes 8/n samples a side.
        _blockSize = 8 / scale;
        _width = ScaledSize(header.Width, scale);
        _height = ScaledSize(header.Height, scale);
        _mcuRows = _blockSize * _maxV;
        _channels = single ? 1 : 3;
        _components = new Component[header.Components.Length];
        for (int i = 0; i < _components.Length; i++)
        {
            JpegFrameComponent c = header.Components[i];
            int h = single ? 1 : c.H;
            int v = single ? 1 : c.V;
            if (_maxH % h != 0 || _maxV % v != 0)
            {
                // As in libjpeg: a component sampled at, say, 3/4 of another has no whole upsampling ratio.
                throw new UnsupportedFormatException($"Fractional chroma sampling ({c.H}×{c.V} against {_maxH}×{_maxV}) is not supported.");
            }

            // Subsampled components are scaled up in the IDCT where they can be, a doubling at a time while it still divides
            // evenly in both directions, so a scaled decode upsamples less or not at all; this is libjpeg's choice too. Planes keep
            // every component at the scale asked for, as libjpeg's raw output does.
            int size = _blockSize;
            while (planes is null && size < 8 && (_maxH * _blockSize) % (h * size * 2) == 0 && (_maxV * _blockSize) % (v * size * 2) == 0)
            {
                size *= 2;
            }

            _components[i] = new Component(
                h, v, size, _maxH * _blockSize, _maxV * _blockSize, _mcusX * h * size,
                (int)(((long)header.Width * h * size) + (_maxH * 8) - 1) / (_maxH * 8), (int)(((long)header.Height * v * size) + (_maxV * 8) - 1) / (_maxV * 8), _wide);
        }

        (_rowBuffer, _sampleBuffer, _sums) = RentBuffers();
    }

    /// <summary>Rents the row buffers of one decoder: converted rows, upsampled samples and filter sums, 16-bit ones too for a 12-bit file.</summary>
    private (byte[] Rows, byte[] Samples, short[] Sums) RentBuffers()
    {
        int width = _header.Width;
        if (_wide)
        {
            _wideRow = ArrayPool<ushort>.Shared.Rent(width * 4);
            _wideSamples = ArrayPool<ushort>.Shared.Rent(width * _components.Length);
            _wideSums = ArrayPool<int>.Shared.Rent(width + 2);
        }

        return (ArrayPool<byte>.Shared.Rent(width * Math.Max(_channels, _components.Length)), ArrayPool<byte>.Shared.Rent(width * _components.Length), ArrayPool<short>.Shared.Rent(width + 2));
    }

    /// <summary>Returns the output size of a dimension at 1/<paramref name="scale"/> scale, rounded up as libjpeg does.</summary>
    internal static int ScaledSize(int size, int scale)
    {
        return (size + scale - 1) / scale;
    }

    /// <summary>Decodes the image data from the first scan, whose header has just been read, to the end, filling the raster.</summary>
    internal void Decode(EgamiInput input)
    {
        JpegBitReader reader = new(input);
        try
        {
            DecodeScans(input, ref reader);
        }
        finally
        {
            reader.Dispose();
        }
    }

    /// <summary>Decodes every scan with <paramref name="reader"/>, which a parallel decode may replace with one over the bytes in memory.</summary>
    private void DecodeScans(EgamiInput input, ref JpegBitReader reader)
    {
        _arithmetic = _header.Arithmetic ? new JpegArithmeticDecoder(reader, _header) : null;
        JpegScan scan = _header.FirstScan!;
        if (!_wide && !_header.Progressive && scan.Components.Length == _components.Length)
        {
            DecodeStreaming(input, reader, scan);
            return;
        }

        foreach (Component c in _components)
        {
            c.AllocateCoefficients(input.Memory, _mcusX * c.H, _mcusY * c.V);
        }

        if (DecodeScansTogether(input, ref reader, scan))
        {
            return;
        }

        int scans = 0;
        while (true)
        {
            if (++scans > MaxScans)
            {
                throw new CorruptDataException(JpegFormat.Info.Name, -1, string.Create(CultureInfo.InvariantCulture, $"The file has more than {MaxScans:N0} scans."));
            }

            input.CancellationToken.ThrowIfCancellationRequested();

            // At 1/8 scale a block is its DC term alone, so a progressive AC scan of such a component is skipped unread.
            bool skip = _header.Progressive && scan.SpectralStart > 0 && _components[scan.Components[0].ComponentIndex].BlockSize == 1;
            if (skip)
            {
                reader.BeginScan();
            }

            if ((!skip && !DecodeBufferedScan(reader, scan)) || NextScan(input, reader) is not JpegScan next)
            {
                break;
            }

            scan = next;
        }

        for (int i = 0; i < _components.Length; i++)
        {
            // A component no scan reached is all zeros, mid-gray, and still needs a table.
            LatchQuant(i);
        }

        FinishBuffered(input);
    }

    /// <summary>
    /// Pull mode: reads every scan of a buffered file, or gets a sequential file's single scan ready. Only the MCU rows and block
    /// columns of <paramref name="region"/> (in output pixels) are transformed, and MCU rows above it are skipped at restart
    /// markers when the file has them.
    /// </summary>
    internal void Begin(EgamiInput input, Rect region)
    {
        _input = input;
        _reader = new JpegBitReader(input);
        _arithmetic = _header.Arithmetic ? new JpegArithmeticDecoder(_reader, _header) : null;
        _firstNeeded = Math.Max(0, (region.Y / _mcuRows) - 1);
        foreach (Component c in _components)
        {
            // Block columns covering the region, with one more each side for the upsampling filters.
            int samples = c.HorizontalRatio * c.BlockSize;
            c.FirstColumn = Math.Max(0, (region.X / samples) - 1);
            c.EndColumn = ((region.Right + samples - 1) / samples) + 1;
        }

        JpegScan scan = _header.FirstScan!;
        if (!_wide && !_header.Progressive && scan.Components.Length == _components.Length)
        {
            _pullSequential = true;
            int count = scan.Components.Length;
            _pullDc = new JpegHuffmanTable[count];
            _pullAc = new JpegHuffmanTable[count];
            _pullOrder = new Component[count];
            _pullFirstBlock = new int[count];
            for (int i = 0; i < count; i++)
            {
                JpegScanComponent sc = scan.Components[i];
                _pullOrder[i] = _components[sc.ComponentIndex];
                LatchQuant(sc.ComponentIndex);
                if (_arithmetic is null)
                {
                    _pullDc[i] = Table(_header.DcTables[sc.DcTable] ?? throw Missing("DC", sc.DcTable));
                    _pullAc[i] = Table(_header.AcTables[sc.AcTable] ?? throw Missing("AC", sc.AcTable));
                }

                _pullFirstBlock[i] = _pullBlocks;
                _pullBlocks += _mcusX * _pullOrder[i].H * _pullOrder[i].V;
            }

            _reader.BeginScan();
            _arithmetic?.BeginScan(scan);
            _pullState = new EntropyState(count);

            // A large image read whole and from the top entropy-decodes on another thread a few MCU rows ahead, as Load does,
            // while the caller's thread transforms and converts.
            bool parallel = !input.Incremental && _firstNeeded == 0 && input.Context.MaxParallelism > 1 && _mcusY >= 4
                && (ForcePipeline || (_blockSize == 8 && (long)_header.Width * _header.Height >= ParallelPixels));
            _pullSlots = parallel ? PipelineSlots : 1;
            _pullCoefficients = ArrayPool<short>.Shared.Rent(_pullSlots * _pullBlocks * 64);
            _pullHasAc = ArrayPool<byte>.Shared.Rent(_pullSlots * _pullBlocks);
            if (parallel)
            {
                _filled = new SemaphoreSlim(0);
                _free = new SemaphoreSlim(_pullSlots);
                _producer = Task.Factory.StartNew(Produce, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            }

            return;
        }

        foreach (Component c in _components)
        {
            c.AllocateCoefficients(input.Memory, _mcusX * c.H, _mcusY * c.V);
        }

        // Rows pulled from a large buffered file come after all its scans, which decode on several cores as Load's do; only the
        // last pass, transforming and converting rows, is left to the caller's reads.
        JpegBitReader reader = _reader;
        _scansDone = DecodeScansTogether(input, ref reader, scan, finish: false);
        _reader = reader;
        _scan = scan;
        PumpScans();
    }

    /// <summary>
    /// Decodes the scans of a buffered file into the coefficients, one after another. An incremental decode decodes a scan once
    /// all of it has arrived and stops (with <see cref="Streaming.NeedsInputException"/>) at the first that has not.
    /// </summary>
    private void PumpScans()
    {
        EgamiInput input = _input!;
        JpegBitReader reader = _reader!;
        while (!_scansDone)
        {
            JpegScan scan = _scan!;
            if (!_scanDecoded)
            {
                if (_scans + 1 > MaxScans)
                {
                    throw new CorruptDataException(JpegFormat.Info.Name, -1, string.Create(CultureInfo.InvariantCulture, $"The file has more than {MaxScans:N0} scans."));
                }

                input.CancellationToken.ThrowIfCancellationRequested();
                bool skip = _header.Progressive && scan.SpectralStart > 0 && _components[scan.Components[0].ComponentIndex].BlockSize == 1;
                if (!skip && !reader.ScanArrived())
                {
                    throw new Streaming.NeedsInputException();
                }

                _scans++;
                if (skip)
                {
                    reader.BeginScan();
                }

                _scanDecoded = true;
                if (!skip && !DecodeBufferedScan(reader, scan))
                {
                    _scansDone = true;
                    break;
                }
            }

            // The segments up to the next scan are read whole or, if they have not all arrived, read again later.
            JpegBitReader.Checkpoint mark = reader.Mark();
            int warnings = _warnings.Count;
            bool warned = _warned;
            JpegScan? next;
            try
            {
                next = NextScan(input, reader);
            }
            catch (Streaming.NeedsInputException)
            {
                reader.Rewind(mark);
                _warnings.RemoveRange(warnings, _warnings.Count - warnings);
                _warned = warned;
                throw;
            }

            if (next is null)
            {
                _scansDone = true;
                break;
            }

            _scan = next;
            _scanDecoded = false;
            reader.ResetSearch();
        }

        for (int i = 0; i < _components.Length; i++)
        {
            // A component no scan reached is all zeros, mid-gray, and still needs a table.
            LatchQuant(i);
        }
    }

    /// <summary>Gets whether a preview can be drawn: a buffered file whose rows have not been read yet.</summary>
    internal bool CanPreview => !_pullSequential && (_transformed < 0 || _previewed);

    /// <summary>
    /// Pull mode: converts a row of a preview of a buffered file from the scans decoded so far, transforming the coefficients as
    /// they stand; the first real row starts the transform over.
    /// </summary>
    internal void PreviewRow<TOut>(int y, int x, Span<TOut> destination)
        where TOut : unmanaged, IPixelType<TOut>
    {
        try
        {
            PumpScans();
        }
        catch (Streaming.NeedsInputException)
        {
            // The scans so far are what the preview shows.
        }

        if (y <= _previewRow)
        {
            _transformed = -1;
        }

        _previewRow = y;
        _previewed = true;
        int my = y / _mcuRows;
        AdvanceTo(Math.Min(my + 1, _mcusY - 1));
        if (_wide)
        {
            ConvertWideRow(x, y, destination);
            return;
        }

        int count = _components.Length;
        ReadOnlySpan<byte> a = SampleRow(0, y);
        ReadOnlySpan<byte> b = count > 1 ? SampleRow(1, y) : default;
        ReadOnlySpan<byte> c = count > 2 ? SampleRow(2, y) : default;
        ReadOnlySpan<byte> k = count > 3 ? SampleRow(3, y) : default;
        ConvertRow(x, a, b, c, k, destination);
    }

    /// <summary>Returns the bytes pull mode holds: strips, row buffers, and the coefficients of one MCU row or of the whole image.</summary>
    internal long WorkingBytes(bool buffered)
    {
        long bytes = ((long)_header.Width * Math.Max(_channels, _components.Length)) + ((long)_header.Width * _components.Length) + ((_header.Width + 2) * 2L);
        if (_wide)
        {
            bytes += (_header.Width * (4L + _components.Length) * sizeof(ushort)) + ((_header.Width + 2L) * sizeof(int));
        }

        long blocks = 0;
        foreach (Component c in _components)
        {
            bytes += 3L * c.StripWidth * c.V * c.BlockSize * (_wide ? sizeof(ushort) : 1);
            blocks += (long)_mcusX * c.H * (buffered ? _mcusY * c.V : c.V);
        }

        return bytes + (blocks * 64 * sizeof(short)) + (buffered ? 0 : blocks);
    }

    /// <summary>
    /// Pull mode: converts the part of output row <paramref name="y"/> from column <paramref name="x"/> into
    /// <paramref name="destination"/>, decoding and transforming MCU rows only as far as it needs. Rows are asked for in order.
    /// </summary>
    internal void ReadRow<TOut>(int y, int x, Span<TOut> destination)
        where TOut : unmanaged, IPixelType<TOut>
    {
        if (!_pullSequential)
        {
            // Every scan must have arrived before a row is final; a preview's transforms are started over.
            PumpScans();
            if (_previewed)
            {
                _previewed = false;
                _previewRow = int.MaxValue;
                _transformed = -1;
            }
        }

        int my = y / _mcuRows;
        AdvanceTo(Math.Min(my + 1, _mcusY - 1));
        if (_wide)
        {
            ConvertWideRow(x, y, destination);
            return;
        }

        int count = _components.Length;
        ReadOnlySpan<byte> a = SampleRow(0, y);
        ReadOnlySpan<byte> b = count > 1 ? SampleRow(1, y) : default;
        ReadOnlySpan<byte> c = count > 2 ? SampleRow(2, y) : default;
        ReadOnlySpan<byte> k = count > 3 ? SampleRow(3, y) : default;
        ConvertRow(x, a, b, c, k, destination);
    }

    /// <summary>Transforms MCU rows up to <paramref name="my"/>, entropy-decoding them first in a sequential file.</summary>
    private void AdvanceTo(int my)
    {
        while (_transformed < my)
        {
            int next = _transformed + 1;
            if (_pullSequential)
            {
                // An incremental decode that runs out of bytes inside an MCU row goes back to its start and waits.
                bool incremental = _input!.Incremental;
                JpegBitReader.Checkpoint mark = incremental ? _reader!.Mark() : default;
                EntropyState state = _pullState!;
                EntropyState? saved = incremental ? state.CopyTo(_saved ??= new EntropyState(state.Predictors.Length)) : null;
                if (incremental && _arithmetic is not null)
                {
                    _arithmetic.CopyTo(_savedArithmetic ??= new JpegArithmeticDecoder(_reader!, _header));
                }

                int warnings = _warnings.Count;
                bool warned = _warned;
                try
                {
                    if (next < _firstNeeded)
                    {
                        _transformed = SkipRows(next) - 1;
                        continue;
                    }

                    if (_producer is not null)
                    {
                        // The row was entropy-decoded ahead on the producer thread.
                        _filled!.Wait();
                        if (_producerFailure is { } failure)
                        {
                            // The producer has ended: its signal goes back, so every later read fails too instead of waiting.
                            _filled.Release();
                            failure.Throw();
                        }

                        TransformRow(next, _pullOrder, PullSlot(next));
                        _free!.Release();
                    }
                    else
                    {
                        RowSlot slot = PullSlot(0);
                        DecodeRow(_reader!, _arithmetic, _pullDc, _pullAc, _pullOrder, state, slot);
                        TransformRow(next, _pullOrder, slot);
                    }
                }
                catch (Streaming.NeedsInputException) when (incremental)
                {
                    _reader!.Rewind(mark);
                    state.Restore(saved!);
                    _arithmetic?.Restore(_savedArithmetic!);
                    _warnings.RemoveRange(warnings, _warnings.Count - warnings);
                    _warned = warned;
                    throw;
                }
            }
            else if (next >= _firstNeeded)
            {
                TransformBufferedRow(next);
            }

            _transformed = next;
        }
    }

    /// <summary>Gets the coefficient slot MCU row <paramref name="my"/> is decoded into.</summary>
    private RowSlot PullSlot(int my)
    {
        int slot = my % _pullSlots;
        return new RowSlot(_pullCoefficients!, slot * _pullBlocks * 64, _pullHasAc!, slot * _pullBlocks, _pullFirstBlock);
    }

    /// <summary>Entropy-decodes every MCU row in order into the slots, waiting for a free one each time; runs on its own thread.</summary>
    private void Produce()
    {
        try
        {
            for (int my = 0; my < _mcusY; my++)
            {
                _free!.Wait();
                if (Volatile.Read(ref _stopProducer))
                {
                    return;
                }

                DecodeRow(_reader!, _arithmetic, _pullDc, _pullAc, _pullOrder, _pullState!, PullSlot(my));
                _filled!.Release();
            }
        }
        catch (Exception e)
        {
            // The reading side sees the failure at its next row instead of waiting for a filled slot forever.
            _producerFailure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e);
            _filled!.Release();
        }
    }

    /// <summary>Stops the producer thread, if any, and waits for it, before the reader and the slots go away.</summary>
    private void StopProducer()
    {
        if (_producer is null)
        {
            return;
        }

        Volatile.Write(ref _stopProducer, true);
        _free!.Release();
        try
        {
            _producer.Wait();
        }
        catch (AggregateException)
        {
            // Reported to the reading side, if it was still reading.
        }

        _producer = null;
        _filled!.Dispose();
        _free.Dispose();
    }

    /// <summary>
    /// Moves a sequential decode past MCU rows nobody needs, starting at row <paramref name="from"/>: straight to the last restart
    /// marker that starts a row before the first needed one, when the file has markers, else by entropy-decoding one row without
    /// its IDCT. Returns the row the entropy decoder is at now.
    /// </summary>
    private int SkipRows(int from)
    {
        EntropyState state = _pullState!;
        int restart = _header.RestartInterval;
        int target = -1;
        if (restart > 0 && !state.Ended)
        {
            for (int row = _firstNeeded; row > from; row--)
            {
                if ((long)row * _mcusX % restart == 0)
                {
                    target = row;
                    break;
                }
            }
        }

        if (target < 0)
        {
            RowSlot slot = new(_pullCoefficients!, 0, _pullHasAc!, 0, _pullFirstBlock);
            DecodeRow(_reader!, _arithmetic, _pullDc, _pullAc, _pullOrder, state, slot);
            return from + 1;
        }

        // The markers before MCUs below the current one are behind; those up to the target MCU's are skipped over unread.
        long mcu = state.Mcu;
        long passed = mcu == 0 ? 0 : (mcu - 1) / restart;
        long wanted = (long)target * _mcusX / restart;
        for (long marker = passed + 1; marker <= wanted; marker++)
        {
            if (!_reader!.Restart((int)((marker - 1) & 7)))
            {
                Problem("Jpeg.RestartResync", "A restart marker is missing or out of order; the data was resynchronized at the next one.");
                state.Ended = _reader.Marker != 0;
                break;
            }
        }

        state.Mcu = target * _mcusX;
        state.NextRestart = _reader!.LastRestart >= 0 ? _reader.LastRestart + 1 : (int)wanted;
        state.Resynced = true;
        Array.Clear(state.Predictors);
        _arithmetic?.Restart();
        return target;
    }

    /// <summary>Dequantizes and transforms MCU row <paramref name="my"/> of the coefficient buffer into the strips.</summary>
    private void TransformBufferedRow(int my)
    {
        if (_wide)
        {
            TransformWideRow(my);
            return;
        }

        Span<short> natural = stackalloc short[64];
        foreach (Component c in _components)
        {
            Span<byte> strip = c.Strip(my);
            int end = Math.Min(_mcusX * c.H, c.EndColumn);
            for (int v = 0; v < c.V; v++)
            {
                int by = (my * c.V) + v;
                Span<short> row = c.BlockRow(by);
                for (int bx = c.FirstColumn; bx < end; bx++)
                {
                    Span<short> block = row.Slice(bx * 64, 64);
                    Span<byte> target = strip[(((v * c.StripWidth) + bx) * c.BlockSize)..];
                    if (c.Quant is null)
                    {
                        // A preview before the component's first scan: every coefficient is still 0, which is mid-gray.
                        JpegIdct.FillDc(0, target, c.StripWidth, c.BlockSize);
                        continue;
                    }

                    ulong nonzero = JpegBlock.NonZero(block);
                    if (c.BlockSize > 1 && (nonzero & ~1UL) == 0)
                    {
                        JpegIdct.FillDc(block[0] * c.Quant![0], target, c.StripWidth, c.BlockSize);
                        continue;
                    }

                    // Back to natural order, visiting only the nonzero coefficients.
                    natural.Clear();
                    for (; nonzero != 0; nonzero &= nonzero - 1)
                    {
                        int z = BitOperations.TrailingZeroCount(nonzero);
                        natural[JpegTables.ZigZag[z]] = block[z];
                    }

                    c.Idct(natural, target);
                }
            }
        }
    }

    /// <summary>Converts columns from <paramref name="x"/> of one row of component samples, as <see cref="WriteRow"/> does for a whole row.</summary>
    private void ConvertRow<TOut>(int x, ReadOnlySpan<byte> a, ReadOnlySpan<byte> b, ReadOnlySpan<byte> c, ReadOnlySpan<byte> k, Span<TOut> target)
        where TOut : unmanaged, IPixelType<TOut>
    {
        int width = target.Length;
        a = a.Slice(x, width);
        b = b.IsEmpty ? b : b.Slice(x, width);
        c = c.IsEmpty ? c : c.Slice(x, width);
        k = k.IsEmpty ? k : k.Slice(x, width);
        if (_channels == 1)
        {
            if (typeof(TOut) == typeof(Gray8))
            {
                a.CopyTo(MemoryMarshal.AsBytes(target));
            }
            else
            {
                PixelConvert.Convert(MemoryMarshal.Cast<byte, Gray8>(a), target);
            }

            return;
        }

        if (_header.Details.ColorSpace is JpegColorSpace.Cmyk or JpegColorSpace.Ycck && CmykInk.Is<TOut>())
        {
            Span<byte> inks = typeof(TOut) == typeof(Cmyk8) ? MemoryMarshal.AsBytes(target) : _rowBuffer.AsSpan(0, width * 4);
            JpegColor.ToInk(_header.Details.ColorSpace, a, b, c, k, inks);
            if (typeof(TOut) != typeof(Cmyk8))
            {
                PixelConvert.Convert(MemoryMarshal.Cast<byte, Cmyk8>(inks), target);
            }

            return;
        }

        Span<byte> rgb = typeof(TOut) == typeof(Rgb8) ? MemoryMarshal.AsBytes(target) : _rowBuffer.AsSpan(0, width * 3);
        JpegColor.ToRgb(_header.Details.ColorSpace, a, b, c, k, rgb);
        if (typeof(TOut) != typeof(Rgb8))
        {
            PixelConvert.Convert(MemoryMarshal.Cast<byte, Rgb8>(rgb), target);
        }
    }

    public void Dispose()
    {
        StopProducer();
        _reader?.Dispose();
        _reader = null;
        if (_pullCoefficients is not null)
        {
            ArrayPool<short>.Shared.Return(_pullCoefficients);
            _pullCoefficients = null;
        }

        if (_pullHasAc is not null)
        {
            ArrayPool<byte>.Shared.Return(_pullHasAc);
            _pullHasAc = null;
        }

        foreach (Component c in _components)
        {
            c.Dispose();
        }

        foreach ((_, JpegHuffmanTable table) in _tables)
        {
            table.Dispose();
        }

        _tables.Clear();

        ArrayPool<byte>.Shared.Return(Interlocked.Exchange(ref _rowBuffer, null!));
        ArrayPool<byte>.Shared.Return(Interlocked.Exchange(ref _sampleBuffer, null!));
        ArrayPool<short>.Shared.Return(Interlocked.Exchange(ref _sums, null!));
        DisposeWide();
        DisposeParallel();
    }

    /// <summary>Converts a quantization table from zigzag to natural order.</summary>
    private static ushort[] Natural(ushort[] zigzag)
    {
        ushort[] natural = new ushort[64];
        for (int k = 0; k < 64; k++)
        {
            natural[JpegTables.ZigZag[k]] = zigzag[k];
        }

        return natural;
    }

    private static CorruptDataException Missing(string kind, int slot)
    {
        return new CorruptDataException(JpegFormat.Info.Name, -1, $"The scan uses {kind} Huffman table {slot}, which is missing.");
    }

    /// <summary>Decodes one block's coefficients into natural order (T.81 F.2.2).</summary>
    /// <returns>Whether any AC coefficient is nonzero; a block without one is flat.</returns>
    private static bool DecodeBlock(JpegBitReader reader, JpegHuffmanTable dc, JpegHuffmanTable ac, ref int predictor, Span<short> block)
    {
        block.Clear();
        bool any = false;

        // The bit buffer lives in locals for the block. Each symbol needs at most 16 bits of code and 15 of value, so one refill
        // to more than 32 bits covers both.
        reader.Load(out ulong bits, out int count);
        if (count < 32)
        {
            reader.Refill(ref bits, ref count);
        }

        int s = dc.Decode(ref bits, ref count) & 15;
        predictor += Receive(ref bits, ref count, s);
        block[0] = (short)predictor;
        ref byte zigzag = ref MemoryMarshal.GetReference(JpegTables.ZigZag);
        ref int fast = ref MemoryMarshal.GetArrayDataReference(ac.FastAc);
        for (int k = 1; k < 64; k++)
        {
            if (count < 32)
            {
                reader.Refill(ref bits, ref count);
            }

            int entry = Unsafe.Add(ref fast, (nint)(bits >> 55));
            if (entry != 0)
            {
                int used = entry & 0xFF;
                bits <<= used;
                count -= used;
                k += (entry >> 8) & 15;
                if (k < 64)
                {
                    block[Unsafe.Add(ref zigzag, k)] = (short)(entry >> 16);
                    any = true;
                }

                continue;
            }

            int rs = ac.Decode(ref bits, ref count);
            int r = rs >> 4;
            s = rs & 15;
            if (s == 0)
            {
                if (r != 15)
                {
                    break;
                }

                k += 15;
                continue;
            }

            k += r;
            int value = Receive(ref bits, ref count, s);
            if (k < 64)
            {
                block[Unsafe.Add(ref zigzag, k)] = (short)value;
                any = true;
            }
        }

        reader.Store(bits, count);
        return any;
    }

    /// <summary>Takes <paramref name="size"/> bits (0 to 15) and extends them to a signed value (T.81 figure F.12).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Receive(ref ulong bits, ref int count, int size)
    {
        if (size == 0)
        {
            return 0;
        }

        int value = (int)(bits >> (64 - size));
        bits <<= size;
        count -= size;
        return value - ((((value >> (size - 1)) & 1) - 1) & ((1 << size) - 1));
    }

    /// <summary>The first DC scan of a progressive file (T.81 G.1.2.1): the DC difference, scaled up by the point transform.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void DecodeDcFirst(JpegBitReader reader, ref ulong bits, ref int count, JpegHuffmanTable dc, ref int predictor, Span<short> block, int al)
    {
        if (count < 32)
        {
            reader.Refill(ref bits, ref count);
        }

        int s = dc.Decode(ref bits, ref count) & 15;
        predictor += Receive(ref bits, ref count, s);
        block[0] = (short)(predictor << al);
    }

    /// <summary>A DC refinement scan: one more bit of the DC coefficient.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void DecodeDcRefine(JpegBitReader reader, ref ulong bits, ref int count, Span<short> block, int al)
    {
        if (TakeBit(reader, ref bits, ref count))
        {
            block[0] |= (short)(1 << al);
        }
    }

    /// <summary>The first scan of an AC band (T.81 G.1.2.2), with end-of-band runs that span blocks.</summary>
    private static void DecodeAcFirst(JpegBitReader reader, ref ulong bits, ref int count, JpegHuffmanTable ac, ref int eobRun, Span<short> block, int ss, int se, int al)
    {
        if (eobRun > 0)
        {
            eobRun--;
            return;
        }

        ref int fast = ref MemoryMarshal.GetArrayDataReference(ac.FastAc);
        for (int k = ss; k <= se; k++)
        {
            if (count < 32)
            {
                reader.Refill(ref bits, ref count);
            }

            // Most coefficients: the code and value together in the one-step lookup.
            int entry = Unsafe.Add(ref fast, (nint)(bits >> 55));
            if (entry != 0)
            {
                int used = entry & 0xFF;
                bits <<= used;
                count -= used;
                k += (entry >> 8) & 15;
                if (k <= se)
                {
                    block[k] = (short)((entry >> 16) << al);
                }

                continue;
            }

            int rs = ac.Decode(ref bits, ref count);
            int r = rs >> 4;
            int s = rs & 15;
            if (s != 0)
            {
                k += r;
                int value = Receive(ref bits, ref count, s);
                if (k <= se)
                {
                    block[k] = (short)(value << al);
                }
            }
            else if (r == 15)
            {
                k += 15;
            }
            else
            {
                // EOBn: this block and 2^r + extra bits - 1 more end here.
                eobRun = (1 << r) - 1 + Take(ref bits, ref count, r);
                break;
            }
        }
    }

    /// <summary>
    /// An AC refinement scan (T.81 G.1.2.3): one correction bit for each coefficient already nonzero, and new coefficients of
    /// magnitude one placed by runs that count only the coefficients still zero. The block is in zigzag order, and a bit mask of
    /// its nonzero coefficients finds the next zero, and the nonzero ones passed on the way, without visiting each position.
    /// </summary>
    private static void DecodeAcRefine(JpegBitReader reader, ref ulong bits, ref int count, JpegHuffmanTable ac, ref int eobRun, Span<short> block, int ss, int se, int al)
    {
        int p1 = 1 << al;
        int m1 = -1 << al;
        ulong nonzero = JpegBlock.NonZero(block);
        int k = ss;
        if (eobRun == 0)
        {
            while (k <= se)
            {
                if (count < 32)
                {
                    reader.Refill(ref bits, ref count);
                }

                int rs = ac.Decode(ref bits, ref count);
                int r = rs >> 4;
                int s = rs & 15;
                int value = 0;
                if (s != 0)
                {
                    // The size is always 1 here; the next bit is the sign.
                    value = Take(ref bits, ref count, 1) != 0 ? p1 : m1;
                }
                else if (r != 15)
                {
                    eobRun = (1 << r) + Take(ref bits, ref count, r);
                    break;
                }

                // The run ends at the (r + 1)th zero coefficient from k (for ZRL, the 16th), or past the band if there are fewer.
                ulong zeros = ~nonzero & Range(k, se);
                for (int z = 0; z < r && zeros != 0; z++)
                {
                    zeros &= zeros - 1;
                }

                int end = zeros == 0 ? se + 1 : BitOperations.TrailingZeroCount(zeros);
                RefineAll(reader, ref bits, ref count, block, nonzero & Range(k, end - 1), p1, al);
                k = end;
                if (value != 0 && k <= 63)
                {
                    block[k] = (short)value;
                    nonzero |= 1UL << k;
                }

                k++;
            }
        }

        if (eobRun > 0)
        {
            // The band ends in this block: only the corrections of the nonzero coefficients remain.
            if (k <= se)
            {
                RefineAll(reader, ref bits, ref count, block, nonzero & Range(k, se), p1, al);
            }

            eobRun--;
        }
    }

    /// <summary>Applies a correction bit to each coefficient in <paramref name="positions"/>, in order, taking up to 32 bits at once.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void RefineAll(JpegBitReader reader, ref ulong bits, ref int count, Span<short> block, ulong positions, int p1, int al)
    {
        while (positions != 0)
        {
            if (count < 32)
            {
                reader.Refill(ref bits, ref count);
            }

            int n = Math.Min(BitOperations.PopCount(positions), 32);
            ulong taken = bits;
            bits <<= n;
            count -= n;
            ref short first = ref MemoryMarshal.GetReference(block);
            for (int t = 0; t < n; t++)
            {
                // Without branches: the correction bits are close to random, so a branch on them mispredicts half the time.
                // A coefficient already holding this bit is left alone; otherwise the bit moves it away from zero.
                ref short coefficient = ref Unsafe.Add(ref first, BitOperations.TrailingZeroCount(positions));
                int c = coefficient;
                int apply = (int)(taken >> 63) & (~c >> al) & 1;
                coefficient = (short)(c + (apply * (((c >> 31) | 1) * p1)));
                taken <<= 1;
                positions &= positions - 1;
            }
        }
    }

    /// <summary>Returns the bits <paramref name="first"/> to <paramref name="last"/> inclusive, or none if <paramref name="last"/> is smaller.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Range(int first, int last)
    {
        if (last < first)
        {
            return 0;
        }

        ulong upTo = last >= 63 ? ulong.MaxValue : (1UL << (last + 1)) - 1;
        return upTo & (ulong.MaxValue << first);
    }

    /// <summary>Takes one bit, refilling first if the buffer is empty.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TakeBit(JpegBitReader reader, ref ulong bits, ref int count)
    {
        if (count < 1)
        {
            reader.Refill(ref bits, ref count);
        }

        bool bit = (long)bits < 0;
        bits <<= 1;
        count--;
        return bit;
    }

    /// <summary>Takes <paramref name="n"/> bits (0 to 16) as an unsigned number; the buffer must hold them.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Take(ref ulong bits, ref int count, int n)
    {
        if (n == 0)
        {
            return 0;
        }

        int value = (int)(bits >> (64 - n));
        bits <<= n;
        count -= n;
        return value;
    }

    /// <summary>
    /// Decodes a sequential file whose first scan holds every component, one MCU row at a time: the entropy decoder fills a slot
    /// of coefficients for a row, then the row is transformed into the strips and the rows above it are written out. With
    /// <see cref="EgamiContext.MaxParallelism"/> above 1 and a large image, the two halves run on two threads with a few slots
    /// between them, so the IDCT, upsampling and color conversion overlap the entropy decoding.
    /// </summary>
    private void DecodeStreaming(EgamiInput input, JpegBitReader reader, JpegScan scan)
    {
        int count = scan.Components.Length;
        JpegHuffmanTable[] dc = new JpegHuffmanTable[count];
        JpegHuffmanTable[] ac = new JpegHuffmanTable[count];
        Component[] order = new Component[count];
        int[] firstBlock = new int[count];
        int blocks = 0;
        for (int i = 0; i < count; i++)
        {
            JpegScanComponent sc = scan.Components[i];
            order[i] = _components[sc.ComponentIndex];
            LatchQuant(sc.ComponentIndex);
            if (_arithmetic is null)
            {
                dc[i] = Table(_header.DcTables[sc.DcTable] ?? throw Missing("DC", sc.DcTable));
                ac[i] = Table(_header.AcTables[sc.AcTable] ?? throw Missing("AC", sc.AcTable));
            }

            firstBlock[i] = blocks;
            blocks += _mcusX * order[i].H * order[i].V;
        }

        if (SplitByRestarts(input, ref reader, scan, dc, ac, firstBlock, blocks))
        {
            return;
        }

        reader.BeginScan();
        _arithmetic?.BeginScan(scan);
        EntropyState state = new(count);
        // A scaled decode leaves too little work after the entropy decoder for a second thread to pay off.
        bool parallel = input.Context.MaxParallelism > 1 && _mcusY >= 4 && (ForcePipeline || (_blockSize == 8 && (long)_header.Width * _header.Height >= ParallelPixels));
        int slots = parallel ? PipelineSlots : 1;
        short[] coefficients = ArrayPool<short>.Shared.Rent(slots * blocks * 64);
        byte[] hasAc = ArrayPool<byte>.Shared.Rent(slots * blocks);
        try
        {
            RowSlot Slot(int my)
            {
                int slot = my % slots;
                return new RowSlot(coefficients, slot * blocks * 64, hasAc, slot * blocks, firstBlock);
            }

            if (!parallel)
            {
                for (int my = 0; my < _mcusY; my++)
                {
                    input.CancellationToken.ThrowIfCancellationRequested();
                    DecodeRow(reader, _arithmetic, dc, ac, order, state, Slot(my));
                    TransformRow(my, order, Slot(my));
                    if (my > 0)
                    {
                        EmitRows(my - 1);
                    }
                }

                EmitRows(_mcusY - 1);
                return;
            }

            using SemaphoreSlim free = new(slots);
            using SemaphoreSlim filled = new(0);
            bool stop = false;
            Task consumer = Task.Factory.StartNew(
                () =>
                {
                    try
                    {
                        for (int my = 0; my < _mcusY; my++)
                        {
                            filled.Wait();
                            if (Volatile.Read(ref stop))
                            {
                                return;
                            }

                            TransformRow(my, order, Slot(my));
                            if (my > 0)
                            {
                                EmitRows(my - 1);
                            }

                            free.Release();
                        }

                        EmitRows(_mcusY - 1);
                    }
                    catch
                    {
                        // Let the decoding side see the failure instead of waiting for a free slot forever.
                        Volatile.Write(ref stop, true);
                        free.Release();
                        throw;
                    }
                },
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
            try
            {
                for (int my = 0; my < _mcusY; my++)
                {
                    input.CancellationToken.ThrowIfCancellationRequested();
                    free.Wait();
                    if (Volatile.Read(ref stop))
                    {
                        break;
                    }

                    DecodeRow(reader, _arithmetic, dc, ac, order, state, Slot(my));
                    filled.Release();
                }
            }
            catch
            {
                Volatile.Write(ref stop, true);
                filled.Release();
                try
                {
                    consumer.Wait();
                }
                catch (AggregateException)
                {
                    // The decoding side's exception is the one to report.
                }

                throw;
            }

            consumer.GetAwaiter().GetResult();
        }
        finally
        {
            ArrayPool<short>.Shared.Return(coefficients);
            ArrayPool<byte>.Shared.Return(hasAc);
        }
    }

    /// <summary>
    /// Entropy-decodes the next MCU row of the scan into <paramref name="slot"/>, with <paramref name="arithmetic"/> when the file
    /// is arithmetic-coded and the Huffman tables otherwise.
    /// </summary>
    private void DecodeRow(JpegBitReader reader, JpegArithmeticDecoder? arithmetic, JpegHuffmanTable[] dc, JpegHuffmanTable[] ac, Component[] order, EntropyState state, RowSlot slot, int fromColumn = 0)
    {
        int restart = _header.RestartInterval;
        for (int mx = fromColumn; mx < _mcusX; mx++, state.Mcu++)
        {
            if (restart > 0 && state.Mcu > 0 && state.Mcu % restart == 0 && !state.Ended && !state.TakeResynced())
            {
                int next = state.NextRestart;
                state.Ended = !RestartInterval(reader, ref next);
                state.NextRestart = next;
                Array.Clear(state.Predictors);
                arithmetic?.Restart();
            }

            for (int i = 0; i < order.Length; i++)
            {
                Component c = order[i];
                int across = _mcusX * c.H;
                for (int v = 0; v < c.V; v++)
                {
                    for (int h = 0; h < c.H; h++)
                    {
                        int b = slot.FirstBlock[i] + (v * across) + (mx * c.H) + h;
                        Span<short> block = slot.Block(b);
                        if (state.Ended)
                        {
                            // After the data ends, the rest of the image is mid-gray: every coefficient 0.
                            block.Clear();
                            slot.HasAc[slot.FlagStart + b] = 0;
                        }
                        else if (arithmetic is not null)
                        {
                            slot.HasAc[slot.FlagStart + b] = arithmetic.DecodeBlock(i, ref state.Predictors[i], block, natural: true) ? (byte)1 : (byte)0;
                        }
                        else
                        {
                            slot.HasAc[slot.FlagStart + b] = DecodeBlock(reader, dc[i], ac[i], ref state.Predictors[i], block) ? (byte)1 : (byte)0;
                        }
                    }
                }
            }

            state.Ended = state.Ended || (arithmetic is null
                ? EndedEarly(reader, "The image data ends early. The rest of the image is gray.")
                : ArithmeticFailed(reader, arithmetic, "The arithmetic-coded data is damaged. The rest of the image is gray."));
        }
    }

    /// <summary>Dequantizes and transforms the blocks of MCU row <paramref name="my"/> into the strips.</summary>
    private void TransformRow(int my, Component[] order, RowSlot slot)
    {
        for (int i = 0; i < order.Length; i++)
        {
            Component c = order[i];
            Span<byte> strip = c.Strip(my);
            int across = _mcusX * c.H;
            int end = Math.Min(across, c.EndColumn);
            for (int v = 0; v < c.V; v++)
            {
                for (int bx = c.FirstColumn; bx < end; bx++)
                {
                    int b = slot.FirstBlock[i] + (v * across) + bx;
                    Span<byte> target = strip[(((v * c.StripWidth) + bx) * c.BlockSize)..];
                    Span<short> block = slot.Block(b);
                    if (slot.HasAc[slot.FlagStart + b] == 0 && c.BlockSize > 1)
                    {
                        JpegIdct.FillDc(block[0] * c.Quant![0], target, c.StripWidth, c.BlockSize);
                    }
                    else
                    {
                        c.Idct(block, target);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Decodes one scan into the coefficient buffer. Returns false if the data ended early, so no scan can follow; the coefficients
    /// so far are kept, as libjpeg does.
    /// </summary>
    /// <param name="reader">The scan's data.</param>
    /// <param name="scan">The scan header.</param>
    /// <param name="dcTables">The DC tables as they stood for this scan, or null for the header's current ones.</param>
    /// <param name="acTables">The AC tables as they stood for this scan, or null for the header's current ones.</param>
    /// <param name="restartInterval">The restart interval for this scan, or null for the header's current one.</param>
    /// <param name="follower">In a pipelined decode, where the scan waits for earlier ones and says how far it has come.</param>
    /// <param name="scanArithmetic">In a pipelined decode of an arithmetic-coded file, the scan's own decoder.</param>
    private bool DecodeBufferedScan(
        JpegBitReader reader, JpegScan scan, JpegHuffmanSpec?[]? dcTables = null, JpegHuffmanSpec?[]? acTables = null, int? restartInterval = null, ScanFollower? follower = null, JpegArithmeticDecoder? scanArithmetic = null)
    {
        JpegArithmeticDecoder? arithmetic = scanArithmetic ?? _arithmetic;
        dcTables ??= _header.DcTables;
        acTables ??= _header.AcTables;
        int count = scan.Components.Length;
        int ss = scan.SpectralStart;
        int se = scan.SpectralEnd;
        int ah = scan.ApproxHigh;
        int al = scan.ApproxLow;
        bool progressive = _header.Progressive;
        if (progressive && ((ss == 0 && se != 0) || (ss > 0 && count != 1) || (ah != 0 && al != ah - 1)))
        {
            throw new CorruptDataException(JpegFormat.Info.Name, -1, $"A progressive scan has an invalid band ({ss} to {se}) or bit position ({ah}, {al}).");
        }

        // Which kind of scan: 0 sequential, 1 DC first, 2 DC refine, 3 AC first, 4 AC refine.
        int kind = !progressive ? 0 : ss == 0 ? (ah == 0 ? 1 : 2) : (ah == 0 ? 3 : 4);
        JpegHuffmanTable?[] dc = new JpegHuffmanTable?[count];
        JpegHuffmanTable?[] ac = new JpegHuffmanTable?[count];
        Component[] order = new Component[count];
        for (int i = 0; i < count; i++)
        {
            JpegScanComponent sc = scan.Components[i];
            order[i] = _components[sc.ComponentIndex];
            LatchQuant(sc.ComponentIndex);
            if (arithmetic is not null)
            {
                continue;
            }

            if (kind is 0 or 1)
            {
                dc[i] = Table(dcTables[sc.DcTable] ?? throw Missing("DC", sc.DcTable));
            }

            if (kind is 0 or 3 or 4)
            {
                ac[i] = Table(acTables[sc.AcTable] ?? throw Missing("AC", sc.AcTable));
            }
        }

        reader.BeginScan();
        arithmetic?.BeginScan(scan);
        Span<int> predictors = stackalloc int[count];
        Span<short> natural = stackalloc short[64];
        int eobRun = 0;
        int restart = restartInterval ?? _header.RestartInterval;
        int nextRestart = 0;
        int mcu = 0;

        // One component is coded non-interleaved: an MCU is one block, over the blocks the component really covers. Several are
        // interleaved in whole MCUs, padding blocks included.
        bool single = count == 1;
        int unitsX = single ? NonInterleavedBlocks(_header.Width, order[0].H, _maxH) : _mcusX;
        int unitsY = single ? NonInterleavedBlocks(_header.Height, order[0].V, _maxV) : _mcusY;
        const string Ended = "The image data ends early. The scans so far were decoded; the rest of the image has less detail or is gray.";
        reader.Load(out ulong bits, out int available);
        for (int uy = 0; uy < unitsY; uy++)
        {
            follower?.Wait(uy);

            // A non-interleaved scan walks one block row of its component.
            Span<short> row = single ? order[0].BlockRow(uy) : default;
            for (int ux = 0; ux < unitsX; ux++, mcu++)
            {
                if (restart > 0 && mcu > 0 && mcu % restart == 0)
                {
                    reader.Store(bits, available);
                    if (!RestartInterval(reader, ref nextRestart))
                    {
                        return false;
                    }

                    reader.Load(out bits, out available);
                    predictors.Clear();
                    eobRun = 0;
                    arithmetic?.Restart();
                }

                for (int i = 0; i < count; i++)
                {
                    Component c = order[i];
                    int blocksX = single ? 1 : c.H;
                    int blocksY = single ? 1 : c.V;
                    for (int v = 0; v < blocksY; v++)
                    {
                        for (int h = 0; h < blocksX; h++)
                        {
                            Span<short> block = single ? row.Slice(ux * 64, 64) : c.Block((ux * c.H) + h, (uy * c.V) + v);
                            if (arithmetic is not null)
                            {
                                DecodeArithmetic(arithmetic, kind, i, ref predictors[i], block, ss, se, al);
                                continue;
                            }

                            switch (kind)
                            {
                                case 0:
                                    reader.Store(bits, available);
                                    _ = DecodeBlock(reader, dc[i]!, ac[i]!, ref predictors[i], natural);
                                    reader.Load(out bits, out available);
                                    for (int z = 0; z < 64; z++)
                                    {
                                        block[z] = natural[JpegTables.ZigZag[z]];
                                    }

                                    break;
                                case 1:
                                    DecodeDcFirst(reader, ref bits, ref available, dc[i]!, ref predictors[i], block, al);
                                    break;
                                case 2:
                                    DecodeDcRefine(reader, ref bits, ref available, block, al);
                                    break;
                                case 3:
                                    DecodeAcFirst(reader, ref bits, ref available, ac[i]!, ref eobRun, block, ss, se, al);
                                    break;
                                default:
                                    DecodeAcRefine(reader, ref bits, ref available, ac[i]!, ref eobRun, block, ss, se, al);
                                    break;
                            }
                        }
                    }
                }

                if (arithmetic is not null ? ArithmeticFailed(reader, arithmetic, Ended) : DataRanOut(reader, reader.PastEndWith(available)))
                {
                    reader.Store(bits, available);
                    if (arithmetic is null)
                    {
                        Problem("Jpeg.DataEnded", Ended);
                    }

                    return false;
                }
            }

            follower?.Publish(uy + 1);
        }

        reader.Store(bits, available);
        return true;
    }

    /// <summary>Reads the segments after a scan up to the next scan header, as <see cref="JpegSegmentReader.NextScan"/> does.</summary>
    private JpegScan? NextScan(EgamiInput input, JpegBitReader reader)
    {
        return JpegSegmentReader.NextScan(input, _header, reader, Problem);
    }

    /// <summary>Returns the blocks a non-interleaved scan codes across a dimension: those the full-size component covers.</summary>
    private static int NonInterleavedBlocks(int size, int factor, int max)
    {
        long samples = (((long)size * factor) + max - 1) / max;
        return (int)((samples + 7) / 8);
    }

    /// <summary>Returns the decoding table for a table definition, built once however many scans use it.</summary>
    private JpegHuffmanTable Table(JpegHuffmanSpec spec)
    {
        foreach ((JpegHuffmanSpec known, JpegHuffmanTable table) in _tables)
        {
            if (ReferenceEquals(known, spec))
            {
                return table;
            }
        }

        JpegHuffmanTable built = new(spec);
        _tables.Add((spec, built));
        return built;
    }

    /// <summary>Uses the quantization table a component has when it first appears in a scan, as libjpeg does.</summary>
    private void LatchQuant(int index)
    {
        Component c = _components[index];
        if (c.Quant is null)
        {
            int slot = _header.Components[index].QuantTable;
            ushort[] quant = _header.QuantTables[slot]
                ?? throw new CorruptDataException(JpegFormat.Info.Name, -1, $"Component {_header.Components[index].Id} uses quantization table {slot}, which is missing.");
            c.Quant = Natural(quant);
        }
    }

    /// <summary>Handles a restart interval boundary. Returns false if the data ended instead.</summary>
    private bool RestartInterval(JpegBitReader reader, ref int nextRestart)
    {
        bool ended = false;
        if (!reader.Restart(nextRestart))
        {
            Problem("Jpeg.RestartResync", "A restart marker is missing or out of order; the data was resynchronized at the next one.");
            // An out-of-order restart marker was consumed and decoding resumes; any other marker ends the data.
            ended = reader.Marker != 0;
        }

        nextRestart = reader.LastRestart >= 0 ? reader.LastRestart + 1 : nextRestart + 1;
        return !ended;
    }

    /// <summary>
    /// Returns whether the data ran out within the MCU just decoded. Running into a restart marker early only loses the rest of
    /// its interval; any other marker or the end of the file ends the data.
    /// </summary>
    private bool EndedEarly(JpegBitReader reader, string message)
    {
        if (DataRanOut(reader, reader.PastEnd))
        {
            Problem("Jpeg.DataEnded", message);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Returns whether the data ended within the MCU just decoded, <paramref name="pastEnd"/> saying whether it used padding. At a
    /// restart marker only the rest of the interval is lost, which is reported here and the decode goes on; a file with no restart
    /// interval has no such boundary, so a restart marker ends its data like any other.
    /// </summary>
    private bool DataRanOut(JpegBitReader reader, bool pastEnd)
    {
        if (!pastEnd || !reader.AtRestartMarker || _header.RestartInterval == 0)
        {
            return pastEnd;
        }

        Problem("Jpeg.DataEnded", "A restart interval's data ends early. The rest of the interval is damaged.");
        return false;
    }

    /// <summary>Decodes one block of a buffered scan of <paramref name="kind"/> (0 sequential to 4 AC refinement) with arithmetic coding.</summary>
    private static void DecodeArithmetic(JpegArithmeticDecoder arithmetic, int kind, int index, ref int predictor, Span<short> block, int ss, int se, int al)
    {
        switch (kind)
        {
            case 0:
                _ = arithmetic.DecodeBlock(index, ref predictor, block, natural: false);
                break;
            case 1:
                arithmetic.DecodeDcFirst(index, ref predictor, block, al);
                break;
            case 2:
                arithmetic.DecodeDcRefine(block, al);
                break;
            case 3:
                arithmetic.DecodeAcFirst(block, ss, se, al);
                break;
            default:
                arithmetic.DecodeAcRefine(block, ss, se, al);
                break;
        }
    }

    /// <summary>
    /// Returns whether arithmetic-coded data went wrong in the MCU just decoded: a magnitude no coefficient can have, which ends the
    /// data with <paramref name="message"/>. Reaching the end of the file only warns; the decoder reads on as zeros, as T.81 has it
    /// read past a marker.
    /// </summary>
    private bool ArithmeticFailed(JpegBitReader reader, JpegArithmeticDecoder arithmetic, string message)
    {
        if (arithmetic.Failed)
        {
            Problem("Jpeg.ArithmeticDamaged", message);
            return true;
        }

        if (reader.Marker == JpegBitReader.EndOfFile)
        {
            Problem("Jpeg.DataEnded", "The file ends inside the image data; the rest was decoded as if zeros followed.");
        }

        return false;
    }

    private void Problem(string id, string message)
    {
        if (_speculative)
        {
            // A parallel decode only goes ahead on clean data; the caller starts over on one thread.
            throw new SpeculationFailedException();
        }

        if (_options.Recovery == RecoveryMode.Strict)
        {
            throw new CorruptDataException(JpegFormat.Info.Name, -1, message);
        }

        if (!_warned)
        {
            _warnings.Add(id, message);
            _warned = true;
        }
    }

    /// <summary>Upsamples, converts and writes the output rows of MCU row <paramref name="my"/>, using its neighbors for context.</summary>
    private void EmitRows(int my)
    {
        if (_planes is not null)
        {
            EmitPlanes(_planes, my);
            return;
        }

        if (_wide)
        {
            EmitWideRows(my);
            return;
        }

        int first = my * _mcuRows;
        int last = Math.Min(_height, first + _mcuRows);
        int count = _components.Length;
        for (int y = first; y < last; y++)
        {
            ReadOnlySpan<byte> a = SampleRow(0, y);
            ReadOnlySpan<byte> b = count > 1 ? SampleRow(1, y) : default;
            ReadOnlySpan<byte> c = count > 2 ? SampleRow(2, y) : default;
            ReadOnlySpan<byte> k = count > 3 ? SampleRow(3, y) : default;
            WriteRow(y, a, b, c, k);
        }
    }

    /// <summary>
    /// Copies the samples of MCU row <paramref name="my"/> into the planes: each component's own rows when its plane has its
    /// resolution, else rows replicated up to luma resolution.
    /// </summary>
    private void EmitPlanes(YuvRaster<byte> planes, int my)
    {
        int first = my * _mcuRows;
        int last = Math.Min(_height, first + _mcuRows);
        for (int index = 0; index < _components.Length; index++)
        {
            YuvPlane<byte> plane = index == 0 ? planes.Y : index == 1 ? planes.U! : planes.V!;
            Component c = _components[index];
            if (plane.Width == _width && plane.Height == _height && (c.HorizontalRatio != 1 || c.VerticalRatio != 1))
            {
                for (int y = first; y < last; y++)
                {
                    SampleRow(index, y).CopyTo(plane.Row(y));
                }

                continue;
            }

            // The component's own rows: the MCU row covers whole sample rows of every component.
            int vr = c.VerticalRatio;
            int end = Math.Min(plane.Height, (last + vr - 1) / vr);
            for (int row = first / vr; row < end; row++)
            {
                c.Row(row)[..plane.Width].CopyTo(plane.Row(row));
            }
        }
    }

    /// <summary>
    /// Returns one full-width row of component <paramref name="index"/> for output row <paramref name="y"/>: the strip row
    /// itself when the component is not subsampled, else the row upsampled into a buffer.
    /// </summary>
    private ReadOnlySpan<byte> SampleRow(int index, int y)
    {
        Component c = _components[index];
        int hr = c.HorizontalRatio;
        int vr = c.VerticalRatio;
        int width = _width;
        int row = y / vr;
        ReadOnlySpan<byte> cur = c.Row(row);
        if (hr == 1 && vr == 1)
        {
            return cur[..width];
        }

        Span<byte> output = _sampleBuffer.AsSpan(index * width, width);

        // libjpeg also replicates at 1/8 scale, where a block is one sample and there is nothing to interpolate within it.
        if (_fast || _blockSize == 1 || (hr != 1 && hr != 2) || (vr != 1 && vr != 2) || !c.WholeRatios)
        {
            JpegUpsample.Replicate(cur, hr, output);
            return output;
        }

        int n = c.Width;
        Span<short> sums = _sums.AsSpan(0, n + 2);
        if (vr == 2)
        {
            // Triangle filter vertically: 3/4 of the nearer row, 1/4 of the next one out (replicated past the edges).
            bool upper = (y & 1) == 0;
            ReadOnlySpan<byte> near = c.Row(Math.Clamp(upper ? row - 1 : row + 1, 0, c.Height - 1));
            if (hr == 1)
            {
                JpegUpsample.Vertical(cur[..width], near[..width], output, upper ? 1 : 2);
                return output;
            }

            // Both directions at once, on column sums, as libjpeg's h2v2 filter does.
            JpegUpsample.ColumnSums(cur, near, n, sums);
            JpegUpsample.Double(sums, n, output, 8, 7, 4);
            return output;
        }

        // Horizontal only (4:2:2): 3/4 of the sample and 1/4 of its neighbor on the side of the output pixel.
        JpegUpsample.Widen(cur, n, sums);
        JpegUpsample.Double(sums, n, output, 1, 2, 2);
        return output;
    }

    /// <summary>Converts one row of component samples to RGB or gray and stores it in the raster.</summary>
    private void WriteRow(int y, ReadOnlySpan<byte> a, ReadOnlySpan<byte> b, ReadOnlySpan<byte> c, ReadOnlySpan<byte> k)
    {
        Span<TPixel> target = _raster!.Row(y);
        int width = _width;
        if (_channels == 1)
        {
            if (typeof(TPixel) == typeof(Gray8))
            {
                a.CopyTo(MemoryMarshal.AsBytes(target));
            }
            else
            {
                PixelConvert.Convert(MemoryMarshal.Cast<byte, Gray8>(a), target);
            }

            return;
        }

        if (_header.Details.ColorSpace is JpegColorSpace.Cmyk or JpegColorSpace.Ycck && CmykInk.Is<TPixel>())
        {
            Span<byte> inks = typeof(TPixel) == typeof(Cmyk8) ? MemoryMarshal.AsBytes(target) : _rowBuffer.AsSpan(0, width * 4);
            JpegColor.ToInk(_header.Details.ColorSpace, a, b, c, k, inks);
            if (typeof(TPixel) != typeof(Cmyk8))
            {
                PixelConvert.Convert(MemoryMarshal.Cast<byte, Cmyk8>(inks), target);
            }

            return;
        }

        Span<byte> rgb = typeof(TPixel) == typeof(Rgb8) ? MemoryMarshal.AsBytes(target) : _rowBuffer.AsSpan(0, width * 3);
        JpegColor.ToRgb(_header.Details.ColorSpace, a, b, c, k, rgb);
        if (typeof(TPixel) != typeof(Rgb8))
        {
            PixelConvert.Convert(MemoryMarshal.Cast<byte, Rgb8>(rgb), target);
        }
    }

    /// <summary>Where the entropy decoder is in the scan, carried from one MCU row to the next.</summary>
    private sealed class EntropyState(int components)
    {
        internal int[] Predictors { get; } = new int[components];

        internal int NextRestart { get; set; }

        internal int Mcu { get; set; }

        internal bool Ended { get; set; }

        /// <summary>Gets or sets whether the restart marker before the current MCU was consumed by a skip already.</summary>
        internal bool Resynced { get; set; }

        /// <summary>Returns whether the marker was consumed already, clearing the flag.</summary>
        internal bool TakeResynced()
        {
            bool resynced = Resynced;
            Resynced = false;
            return resynced;
        }

        /// <summary>Copies this state into <paramref name="copy"/>, to go back to if an incremental decode runs out of bytes.</summary>
        internal EntropyState CopyTo(EntropyState copy)
        {
            Predictors.CopyTo(copy.Predictors, 0);
            copy.NextRestart = NextRestart;
            copy.Mcu = Mcu;
            copy.Ended = Ended;
            copy.Resynced = Resynced;
            return copy;
        }

        /// <summary>Goes back to a copy made with <see cref="CopyTo"/>.</summary>
        internal void Restore(EntropyState saved)
        {
            saved.Predictors.CopyTo(Predictors, 0);
            NextRestart = saved.NextRestart;
            Mcu = saved.Mcu;
            Ended = saved.Ended;
            Resynced = saved.Resynced;
        }
    }

    /// <summary>One MCU row of coefficients in the pipeline, with a flag per block saying whether it has AC terms.</summary>
    private readonly struct RowSlot(short[] coefficients, int start, byte[] hasAc, int flagStart, int[] firstBlock)
    {
        internal byte[] HasAc => hasAc;

        internal int FlagStart => flagStart;

        /// <summary>Gets the index of each scan component's first block in the row.</summary>
        internal int[] FirstBlock => firstBlock;

        internal Span<short> Block(int index)
        {
            return coefficients.AsSpan(start + (index * 64), 64);
        }
    }

    /// <summary>
    /// One component's sampling, quantization table and the ring of three MCU-row strips of samples, plus, for a buffered decode,
    /// every coefficient in zigzag order, in chunks of whole block rows that each fit one memory block.
    /// </summary>
    private sealed unsafe class Component(int h, int v, int blockSize, int mcuWidth, int mcuHeight, int stripWidth, int width, int height, bool wide) : IDisposable
    {
        private readonly int _stripHeight = v * blockSize;
        private byte[] _strips = wide ? [] : ArrayPool<byte>.Shared.Rent(3 * stripWidth * v * blockSize);
        private ushort[] _wideStrips = wide ? ArrayPool<ushort>.Shared.Rent(3 * stripWidth * v * blockSize) : [];
        private IMemoryOwner<byte>?[] _chunks = [];
        private MemoryHandle[] _pins = [];
        private int _blocksX;
        private int _rowsPerChunk = 1;
        private bool _shared;

        internal int H => h;

        internal int V => v;

        /// <summary>Gets or sets the quantization table in natural order, fixed when the component first appears in a scan.</summary>
        internal ushort[]? Quant { get; set; }

        internal int StripWidth => stripWidth;

        /// <summary>Gets or sets the first block column transformed; a region decode leaves the others alone.</summary>
        internal int FirstColumn { get; set; }

        /// <summary>Gets or sets the block column after the last one transformed.</summary>
        internal int EndColumn { get; set; } = int.MaxValue;

        /// <summary>Gets the side of a block in samples after the IDCT: 8 at full scale, less in a scaled decode.</summary>
        internal int BlockSize => blockSize;

        /// <summary>Gets how many output pixels across one sample covers.</summary>
        internal int HorizontalRatio => mcuWidth / (h * blockSize);

        /// <summary>Gets how many output rows one sample row covers.</summary>
        internal int VerticalRatio => mcuHeight / (v * blockSize);

        /// <summary>Gets whether both ratios are whole numbers; odd sampling factors such as 3 can leave a remainder.</summary>
        internal bool WholeRatios => mcuWidth % (h * blockSize) == 0 && mcuHeight % (v * blockSize) == 0;

        /// <summary>Gets the component's real width in samples, before MCU padding.</summary>
        internal int Width => width;

        /// <summary>Gets the component's real height in samples, before MCU padding.</summary>
        internal int Height => height;

        /// <summary>Gets the strip that holds MCU row <paramref name="my"/>.</summary>
        internal Span<byte> Strip(int my)
        {
            return _strips.AsSpan(my % 3 * stripWidth * _stripHeight, stripWidth * _stripHeight);
        }

        /// <summary>Gets sample row <paramref name="row"/>, which must be in one of the three strips held.</summary>
        internal ReadOnlySpan<byte> Row(int row)
        {
            return Strip(row / _stripHeight).Slice(row % _stripHeight * stripWidth, stripWidth);
        }

        /// <summary>Gets the 16-bit strip that holds MCU row <paramref name="my"/> of a 12-bit file.</summary>
        internal Span<ushort> WideStrip(int my)
        {
            return _wideStrips.AsSpan(my % 3 * stripWidth * _stripHeight, stripWidth * _stripHeight);
        }

        /// <summary>Gets 16-bit sample row <paramref name="row"/>, which must be in one of the three strips held.</summary>
        internal ReadOnlySpan<ushort> WideRow(int row)
        {
            return WideStrip(row / _stripHeight).Slice(row % _stripHeight * stripWidth, stripWidth);
        }

        /// <summary>Dequantizes and transforms one block of a 12-bit file into <paramref name="target"/>.</summary>
        internal void WideIdct(ReadOnlySpan<short> block, Span<ushort> target)
        {
            switch (blockSize)
            {
                case 8:
                    JpegIdct12.Transform(block, Quant, target, stripWidth);
                    break;
                case 4:
                    JpegIdct12.Transform4(block, Quant, target, stripWidth);
                    break;
                case 2:
                    JpegIdct12.Transform2(block, Quant, target, stripWidth);
                    break;
                default:
                    JpegIdct12.Transform1(block, Quant, target, stripWidth);
                    break;
            }
        }

        /// <summary>Dequantizes and transforms one block into <paramref name="target"/>, at this component's block size.</summary>
        internal void Idct(ReadOnlySpan<short> block, Span<byte> target)
        {
            switch (blockSize)
            {
                case 8:
                    JpegIdct.Transform(block, Quant, target, stripWidth);
                    break;
                case 4:
                    JpegIdct.Transform4(block, Quant, target, stripWidth);
                    break;
                case 2:
                    JpegIdct.Transform2(block, Quant, target, stripWidth);
                    break;
                default:
                    JpegIdct.Transform1(block, Quant, target, stripWidth);
                    break;
            }
        }

        /// <summary>
        /// Returns a component with strips of its own that shares this one's coefficients and quantization table, for a decoder
        /// that transforms other rows of the same image at the same time.
        /// </summary>
        internal Component Twin()
        {
            return new Component(h, v, blockSize, mcuWidth, mcuHeight, stripWidth, width, height, wide)
            {
                Quant = Quant,
                FirstColumn = FirstColumn,
                EndColumn = EndColumn,
                _chunks = _chunks,
                _pins = _pins,
                _blocksX = _blocksX,
                _rowsPerChunk = _rowsPerChunk,
                _shared = true,
            };
        }

        /// <summary>Sets every coefficient back to zero, after a parallel decode that was abandoned.</summary>
        internal void ClearCoefficients()
        {
            foreach (IMemoryOwner<byte>? chunk in _chunks)
            {
                chunk?.Memory.Span.Clear();
            }
        }

        /// <summary>Allocates zeroed coefficients for <paramref name="blocksX"/> × <paramref name="blocksY"/> blocks, within the load's memory budget.</summary>
        internal void AllocateCoefficients(BudgetedMemorySource memory, int blocksX, int blocksY)
        {
            int rowBytes = blocksX * 64 * sizeof(short);
            memory.Check((long)rowBytes * blocksY);
            _blocksX = blocksX;
            _rowsPerChunk = Math.Clamp(memory.MaxBlockBytes / rowBytes, 1, blocksY);
            _chunks = new IMemoryOwner<byte>?[(blocksY + _rowsPerChunk - 1) / _rowsPerChunk];
            _pins = new MemoryHandle[_chunks.Length];
            for (int i = 0; i < _chunks.Length; i++)
            {
                int rows = Math.Min(_rowsPerChunk, blocksY - (i * _rowsPerChunk));
                _chunks[i] = memory.Allocate(rows * rowBytes, ClearMode.Zero);

                // Pinned for the whole decode, so a block is a pointer away; getting a span from the memory per block was a tenth
                // of a progressive decode.
                _pins[i] = _chunks[i]!.Memory.Pin();
            }
        }

        /// <summary>Gets the coefficients of block row <paramref name="by"/>, 64 per block.</summary>
        internal Span<short> BlockRow(int by)
        {
            return new Span<short>(CoefficientRow(by), _blocksX * 64);
        }

        /// <summary>Gets the 64 coefficients of block (<paramref name="bx"/>, <paramref name="by"/>).</summary>
        internal Span<short> Block(int bx, int by)
        {
            if ((uint)bx >= (uint)_blocksX)
            {
                throw new ArgumentOutOfRangeException(nameof(bx));
            }

            return new Span<short>(CoefficientRow(by) + (bx * 64), 64);
        }

        private short* CoefficientRow(int by)
        {
            // The pins array bounds-checks the row's chunk.
            return (short*)_pins[by / _rowsPerChunk].Pointer + ((long)(by % _rowsPerChunk) * _blocksX * 64);
        }

        public void Dispose()
        {
            byte[] strips = Interlocked.Exchange(ref _strips, []);
            if (strips.Length > 0)
            {
                ArrayPool<byte>.Shared.Return(strips);
            }

            ushort[] wideStrips = Interlocked.Exchange(ref _wideStrips, []);
            if (wideStrips.Length > 0)
            {
                ArrayPool<ushort>.Shared.Return(wideStrips);
            }

            if (!_shared)
            {
                foreach (MemoryHandle pin in _pins)
                {
                    pin.Dispose();
                }

                foreach (IMemoryOwner<byte>? chunk in _chunks)
                {
                    chunk?.Dispose();
                }
            }

            _pins = [];
            _chunks = [];
        }
    }
}

/// <summary>Color conversion from a JPEG's components to RGB, in the fixed point libjpeg uses (16 fraction bits, rounded).</summary>
internal static class JpegColor
{
    private const int ScaleBits = 16;
    private const int Half = 1 << (ScaleBits - 1);

    private static readonly int CrToRFactor = Factor(1.40200);
    private static readonly int CbToBFactor = Factor(1.77200);
    private static readonly int CrToGFactor = Factor(-0.71414);
    private static readonly int CbToGFactor = Factor(-0.34414);
    private static readonly int[] CrToR = Table(CrToRFactor, Half);
    private static readonly int[] CbToB = Table(CbToBFactor, Half);
    private static readonly int[] CrToG = Table(CrToGFactor, 0, shift: false);
    private static readonly int[] CbToG = Table(CbToGFactor, Half, shift: false);

    /// <summary>
    /// Converts a row of planar component samples to packed RGB, as wide as <paramref name="rgb"/> holds. YCbCr uses the
    /// full-range BT.601 (JFIF) equations; CMYK and YCCK as Adobe stores them (inverted) use R = C × K / 255.
    /// </summary>
    internal static void ToRgb(JpegColorSpace space, ReadOnlySpan<byte> a, ReadOnlySpan<byte> b, ReadOnlySpan<byte> c, ReadOnlySpan<byte> k, Span<byte> rgb)
    {
        int width = rgb.Length / 3;
        switch (space)
        {
            case JpegColorSpace.Rgb:
                for (int x = 0; x < width; x++)
                {
                    rgb[3 * x] = a[x];
                    rgb[(3 * x) + 1] = b[x];
                    rgb[(3 * x) + 2] = c[x];
                }

                break;
            case JpegColorSpace.Cmyk or JpegColorSpace.Ycck:
                for (int x = 0; x < width; x++)
                {
                    int c0 = a[x], m0 = b[x], y0 = c[x];
                    if (space == JpegColorSpace.Ycck)
                    {
                        // YCCK holds the inverted CMY as YCbCr: convert, then invert back.
                        int r = Clamp(a[x] + CrToR[c[x]]);
                        int g = Clamp(a[x] + ((CbToG[b[x]] + CrToG[c[x]]) >> ScaleBits));
                        int bl = Clamp(a[x] + CbToB[b[x]]);
                        c0 = 255 - r;
                        m0 = 255 - g;
                        y0 = 255 - bl;
                    }

                    rgb[3 * x] = (byte)(((c0 * k[x]) + 127) / 255);
                    rgb[(3 * x) + 1] = (byte)(((m0 * k[x]) + 127) / 255);
                    rgb[(3 * x) + 2] = (byte)(((y0 * k[x]) + 127) / 255);
                }

                break;
            default:
                int done = Avx2.IsSupported ? YCbCrAvx2(a, b, c, rgb) : Simd128.IsSupported ? YCbCr128(a, b, c, rgb) : 0;
                YCbCrScalar(a, b, c, rgb, done);
                break;
        }
    }

    /// <summary>
    /// Converts a row of CMYK or YCCK samples, stored inverted as Adobe writes them, to ink amounts (0 = no ink), four bytes per
    /// pixel. Converting these inks to RGB with the plain formula gives exactly what <see cref="ToRgb"/> gives.
    /// </summary>
    internal static void ToInk(JpegColorSpace space, ReadOnlySpan<byte> a, ReadOnlySpan<byte> b, ReadOnlySpan<byte> c, ReadOnlySpan<byte> k, Span<byte> cmyk)
    {
        int width = cmyk.Length / 4;
        for (int x = 0; x < width; x++)
        {
            int c0 = a[x], m0 = b[x], y0 = c[x];
            if (space == JpegColorSpace.Ycck)
            {
                c0 = 255 - Clamp(a[x] + CrToR[c[x]]);
                m0 = 255 - Clamp(a[x] + ((CbToG[b[x]] + CrToG[c[x]]) >> ScaleBits));
                y0 = 255 - Clamp(a[x] + CbToB[b[x]]);
            }

            cmyk[4 * x] = (byte)(255 - c0);
            cmyk[(4 * x) + 1] = (byte)(255 - m0);
            cmyk[(4 * x) + 2] = (byte)(255 - y0);
            cmyk[(4 * x) + 3] = (byte)(255 - k[x]);
        }
    }

    /// <summary>The scalar YCbCr conversion from pixel <paramref name="start"/> on.</summary>
    internal static void YCbCrScalar(ReadOnlySpan<byte> luma, ReadOnlySpan<byte> blue, ReadOnlySpan<byte> red, Span<byte> rgb, int start)
    {
        int width = rgb.Length / 3;
        for (int x = start; x < width; x++)
        {
            int y = luma[x], cb = blue[x], cr = red[x];
            rgb[3 * x] = Clamp(y + CrToR[cr]);
            rgb[(3 * x) + 1] = Clamp(y + ((CbToG[cb] + CrToG[cr]) >> ScaleBits));
            rgb[(3 * x) + 2] = Clamp(y + CbToB[cb]);
        }
    }

    /// <summary>
    /// Converts 16 pixels at a time with AVX2, computing the table entries in 32-bit lanes instead of looking them up, so the
    /// bytes equal the scalar ones. Returns how many pixels it did.
    /// </summary>
    internal static int YCbCrAvx2(ReadOnlySpan<byte> luma, ReadOnlySpan<byte> blue, ReadOnlySpan<byte> red, Span<byte> rgb)
    {
        int width = rgb.Length / 3;
        ref byte yRef = ref MemoryMarshal.GetReference(luma);
        ref byte cbRef = ref MemoryMarshal.GetReference(blue);
        ref byte crRef = ref MemoryMarshal.GetReference(red);
        ref byte o = ref MemoryMarshal.GetReference(rgb);

        // Within each 128-bit lane: bytes 0-7 red and 8-15 green of eight pixels, and blue in a second vector; the masks
        // interleave them to 24 bytes, 16 from the first shuffle pair and 8 from the second.
        Vector256<byte> rg0 = Lanes(0, 8, 255, 1, 9, 255, 2, 10, 255, 3, 11, 255, 4, 12, 255, 5);
        Vector256<byte> b0 = Lanes(255, 255, 0, 255, 255, 1, 255, 255, 2, 255, 255, 3, 255, 255, 4, 255);
        Vector256<byte> rg1 = Lanes(13, 255, 6, 14, 255, 7, 15, 255, 255, 255, 255, 255, 255, 255, 255, 255);
        Vector256<byte> b1 = Lanes(255, 5, 255, 255, 6, 255, 255, 7, 255, 255, 255, 255, 255, 255, 255, 255);
        int x = 0;
        for (; x + 16 <= width && x + 16 <= luma.Length && x + 16 <= blue.Length && x + 16 <= red.Length; x += 16)
        {
            Vector256<short> r = Channel(ref yRef, ref cbRef, ref crRef, x, 0);
            Vector256<short> g = Channel(ref yRef, ref cbRef, ref crRef, x, 1);
            Vector256<short> bl = Channel(ref yRef, ref cbRef, ref crRef, x, 2);
            Vector256<byte> redGreen = Avx2.PackUnsignedSaturate(r, g);
            Vector256<byte> blues = Avx2.PackUnsignedSaturate(bl, bl);
            Vector256<byte> first = Avx2.Shuffle(redGreen, rg0) | Avx2.Shuffle(blues, b0);
            Vector256<byte> second = Avx2.Shuffle(redGreen, rg1) | Avx2.Shuffle(blues, b1);
            ref byte at = ref Unsafe.Add(ref o, 3 * x);
            first.GetLower().StoreUnsafe(ref at);
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref at, 16), second.AsUInt64().GetElement(0));
            first.GetUpper().StoreUnsafe(ref at, 24);
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref at, 40), second.AsUInt64().GetElement(2));
        }

        return x;
    }

    /// <summary>
    /// <see cref="YCbCrAvx2"/> in 128-bit vectors (x86 without AVX2, and Arm64), eight pixels at a time with the same integer
    /// steps, so the bytes equal the scalar ones too. Returns how many pixels it did.
    /// </summary>
    internal static int YCbCr128(ReadOnlySpan<byte> luma, ReadOnlySpan<byte> blue, ReadOnlySpan<byte> red, Span<byte> rgb)
    {
        int width = rgb.Length / 3;
        ref byte yRef = ref MemoryMarshal.GetReference(luma);
        ref byte cbRef = ref MemoryMarshal.GetReference(blue);
        ref byte crRef = ref MemoryMarshal.GetReference(red);
        ref byte o = ref MemoryMarshal.GetReference(rgb);
        Vector128<byte> rg0 = Vector128.Create((byte)0, 8, 255, 1, 9, 255, 2, 10, 255, 3, 11, 255, 4, 12, 255, 5);
        Vector128<byte> b0 = Vector128.Create((byte)255, 255, 0, 255, 255, 1, 255, 255, 2, 255, 255, 3, 255, 255, 4, 255);
        Vector128<byte> rg1 = Vector128.Create((byte)13, 255, 6, 14, 255, 7, 15, 255, 255, 255, 255, 255, 255, 255, 255, 255);
        Vector128<byte> b1 = Vector128.Create((byte)255, 5, 255, 255, 6, 255, 255, 7, 255, 255, 255, 255, 255, 255, 255, 255);
        Vector128<int> offset = Vector128.Create(-128);
        Vector128<int> half = Vector128.Create(Half);
        int x = 0;
        for (; x + 8 <= width && x + 8 <= luma.Length && x + 8 <= blue.Length && x + 8 <= red.Length; x += 8)
        {
            Widen8(ref yRef, x, out Vector128<int> y0, out Vector128<int> y1);
            Widen8(ref cbRef, x, out Vector128<int> cb0, out Vector128<int> cb1);
            Widen8(ref crRef, x, out Vector128<int> cr0, out Vector128<int> cr1);
            cb0 += offset;
            cb1 += offset;
            cr0 += offset;
            cr1 += offset;
            Vector128<short> r = Simd128.PackSignedSaturate(
                y0 + (((cr0 * Vector128.Create(CrToRFactor)) + half) >> ScaleBits),
                y1 + (((cr1 * Vector128.Create(CrToRFactor)) + half) >> ScaleBits));
            Vector128<short> g = Simd128.PackSignedSaturate(
                y0 + (((cb0 * Vector128.Create(CbToGFactor)) + half + (cr0 * Vector128.Create(CrToGFactor))) >> ScaleBits),
                y1 + (((cb1 * Vector128.Create(CbToGFactor)) + half + (cr1 * Vector128.Create(CrToGFactor))) >> ScaleBits));
            Vector128<short> bl = Simd128.PackSignedSaturate(
                y0 + (((cb0 * Vector128.Create(CbToBFactor)) + half) >> ScaleBits),
                y1 + (((cb1 * Vector128.Create(CbToBFactor)) + half) >> ScaleBits));
            Vector128<byte> redGreen = Simd128.PackUnsignedSaturate(r, g);
            Vector128<byte> blues = Simd128.PackUnsignedSaturate(bl, bl);
            ref byte at = ref Unsafe.Add(ref o, 3 * x);
            (Simd128.Shuffle(redGreen, rg0) | Simd128.Shuffle(blues, b0)).StoreUnsafe(ref at);
            Vector128<byte> second = Simd128.Shuffle(redGreen, rg1) | Simd128.Shuffle(blues, b1);
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref at, 16), second.AsUInt64().GetElement(0));
        }

        return x;
    }

    /// <summary>Eight bytes from <paramref name="x"/> on, as two vectors of 32-bit lanes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Widen8(ref byte source, int x, out Vector128<int> low, out Vector128<int> high)
    {
        Vector128<ushort> wide = Vector128.WidenLower(Vector64.LoadUnsafe(ref source, (nuint)x).ToVector128Unsafe());
        low = Vector128.WidenLower(wide).AsInt32();
        high = Vector128.WidenUpper(wide).AsInt32();
    }

    /// <summary>One output channel (0 red, 1 green, 2 blue) of 16 pixels as shorts in pixel order, before the clamp.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<short> Channel(ref byte luma, ref byte blue, ref byte red, int x, int channel)
    {
        Vector256<int> low = Channel8(ref luma, ref blue, ref red, x, channel);
        Vector256<int> high = Channel8(ref luma, ref blue, ref red, x + 8, channel);

        // The pack interleaves 128-bit lanes; the permute puts the pixels back in order.
        return Avx2.Permute4x64(Avx2.PackSignedSaturate(low, high).AsInt64(), 0b11_01_10_00).AsInt16();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<int> Channel8(ref byte luma, ref byte blue, ref byte red, int x, int channel)
    {
        Vector256<int> y = Avx2.ConvertToVector256Int32(Vector64.LoadUnsafe(ref luma, (nuint)x).ToVector128Unsafe());
        Vector256<int> offset = Vector256.Create(-128);
        Vector256<int> half = Vector256.Create(Half);
        if (channel == 0)
        {
            Vector256<int> cr = Avx2.ConvertToVector256Int32(Vector64.LoadUnsafe(ref red, (nuint)x).ToVector128Unsafe()) + offset;
            return y + (((cr * Vector256.Create(CrToRFactor)) + half) >> ScaleBits);
        }

        if (channel == 2)
        {
            Vector256<int> cb = Avx2.ConvertToVector256Int32(Vector64.LoadUnsafe(ref blue, (nuint)x).ToVector128Unsafe()) + offset;
            return y + (((cb * Vector256.Create(CbToBFactor)) + half) >> ScaleBits);
        }

        Vector256<int> b = Avx2.ConvertToVector256Int32(Vector64.LoadUnsafe(ref blue, (nuint)x).ToVector128Unsafe()) + offset;
        Vector256<int> r = Avx2.ConvertToVector256Int32(Vector64.LoadUnsafe(ref red, (nuint)x).ToVector128Unsafe()) + offset;
        return y + (((b * Vector256.Create(CbToGFactor)) + half + (r * Vector256.Create(CrToGFactor))) >> ScaleBits);
    }

    private static Vector256<byte> Lanes(params ReadOnlySpan<byte> mask)
    {
        Vector128<byte> lane = Vector128.Create(mask);
        return Vector256.Create(lane, lane);
    }

    private static int Factor(double factor)
    {
        return (int)((factor * (1 << ScaleBits)) + (factor < 0 ? -0.5 : 0.5));
    }

    private static int[] Table(int f, int add, bool shift = true)
    {
        int[] table = new int[256];
        for (int i = 0; i < 256; i++)
        {
            int value = (f * (i - 128)) + add;
            table[i] = shift ? value >> ScaleBits : value;
        }

        return table;
    }

    private static byte Clamp(int value)
    {
        return (byte)(value < 0 ? 0 : value > 255 ? 255 : value);
    }
}

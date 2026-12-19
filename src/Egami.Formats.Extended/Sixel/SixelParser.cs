using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Egami.Formats.Extended.Sixel;

/// <summary>What the parser keeps of an image's pixels.</summary>
internal enum SixelPixels
{
    /// <summary>Nothing: only the size and attributes, as a probe needs.</summary>
    Measure,

    /// <summary>Each pixel's color.</summary>
    Colors,

    /// <summary>Each pixel's register, as 1 plus its place in <see cref="SixelParser.Painted"/>.</summary>
    Indexes,
}

/// <summary>
/// Reads the sixel strings of a file one after another, in one pass: a state machine over the bytes that draws six-pixel columns
/// into bands that grow with the data, so the size is known when the string ends. Text and other escape sequences between the
/// strings are skipped, and color registers keep their colors from one string to the next, as a terminal's do.
/// </summary>
/// <remarks>
/// The control codes follow Table 2-2 and chapter 5 of the Level 2 Sixel Programming Reference and chapter 14 of the VT330/VT340
/// Programmer Reference Manual.
/// </remarks>
internal sealed class SixelParser : IDisposable
{
    private const int BufferSize = 16 * 1024;

    /// <summary>The largest number a parameter is read as; larger ones count as this.</summary>
    private const int MaxParameter = 1_000_000_000;

    /// <summary>The largest position kept, far past any limit, so positions cannot overflow.</summary>
    private const int MaxPosition = int.MaxValue / 8;

    private enum Command
    {
        None,
        Repeat,
        Raster,
        Color,
    }

    [InlineArray(5)]
    private struct Parameters
    {
        private int _first;
    }

    private readonly EgamiInput _input;
    private readonly SixelPixels _keep;
    private readonly byte[] _buffer;
    private int _position;
    private int _end;
    private long _consumed;

    private readonly uint[] _low = new uint[256];
    private Dictionary<int, uint>? _high;

    // The image being read.
    private SixelImage _image = null!;
    private Command _command;
    private Parameters _parameters;
    private int _parameterCount;
    private int _x;
    private int _band;
    private int _register;
    private uint _paint;
    private bool _anySixel;
    private int _advanced;
    private int _paintedWidth;
    private int _paintedHeight;
    private int _sixelBands;
    private int _checkedWidth;
    private int _checkedHeight;
    private long _work;
    private long _bandBytes;
    private readonly HashSet<int> _used = [];

    public SixelParser(EgamiInput input, SixelPixels keep)
    {
        input.CheckMemory(BufferSize);
        _input = input;
        _keep = keep;
        _buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        _consumed = input.Position;
        for (int i = 0; i < _low.Length; i++)
        {
            _low[i] = SixelColors.Default(i);
        }
    }

    /// <summary>Gets the registers the last image painted and the colors they painted with, in the order of their first pixel.</summary>
    public List<(int Register, uint Color)> Painted { get; } = [];

    /// <summary>Gets the registers the last image defined.</summary>
    public HashSet<int> Defined { get; } = [];

    /// <summary>Gets whether a register of the last image painted with two different colors.</summary>
    public bool Repainted { get; private set; }

    /// <summary>Gets the bytes the images' bands hold.</summary>
    public long BandBytes => _bandBytes;

    public void Dispose() => ArrayPool<byte>.Shared.Return(_buffer);

    /// <summary>Returns the color register <paramref name="register"/> holds now.</summary>
    public uint ColorOf(int register)
    {
        if (register < 256)
        {
            return _low[register];
        }

        return _high is not null && _high.TryGetValue(register, out uint color) ? color : SixelColors.Default(register);
    }

    /// <summary>
    /// Returns the next sixel string's image, or <see langword="null"/> when the file has no more. A string that sets no size,
    /// neither by sixels nor by raster attributes, is passed over.
    /// </summary>
    public SixelImage? Read()
    {
        while (FindString(out int shape, out int background, out int grid))
        {
            SixelImage image = new()
            {
                BackgroundMode = background,
                GridSize = grid,
                Pad = 1,
                Pan = shape switch
                {
                    2 => 5,
                    3 or 4 => 3,
                    7 or 8 or 9 => 1,
                    _ => 2,
                },
            };
            try
            {
                Body(image);
            }
            catch
            {
                image.Dispose();
                throw;
            }

            if (image.Width > 0 && image.Height > 0)
            {
                return image;
            }

            image.Dispose();
        }

        return null;
    }

    private bool Fill()
    {
        _input.CancellationToken.ThrowIfCancellationRequested();
        _consumed += _end;
        _position = 0;
        _end = _input.Read(_buffer.AsSpan(0, BufferSize));
        return _end > 0;
    }

    private int Peek() => _position == _end && !Fill() ? -1 : _buffer[_position];

    private int Next()
    {
        int b = Peek();
        if (b >= 0)
        {
            _position++;
        }

        return b;
    }

    /// <summary>Skips to just after the <c>q</c> of the next sixel string, and returns its parameters.</summary>
    private bool FindString(out int shape, out int background, out int grid)
    {
        shape = background = grid = 0;
        int b;
        while ((b = Next()) >= 0)
        {
            if (b == 0x90)
            {
                if (Introducer(out shape, out background, out grid))
                {
                    return true;
                }
            }
            else if (b == 0x1B)
            {
                switch (Peek())
                {
                    case 'P':
                        _position++;
                        if (Introducer(out shape, out background, out grid))
                        {
                            return true;
                        }

                        SkipString();
                        break;
                    case ']' or '_' or '^' or 'X':
                        _position++;
                        SkipString();
                        break;
                    case '[':
                        _position++;
                        while (Peek() is >= 0x20 and <= 0x3F)
                        {
                            _position++;
                        }

                        break;
                }
            }
        }

        return false;
    }

    private bool Introducer(out int shape, out int background, out int grid)
    {
        Span<int> values = stackalloc int[16];
        values.Clear();
        int count = 0;
        int b;
        while ((b = Peek()) >= 0)
        {
            if (b is >= '0' and <= '9')
            {
                if (count < values.Length)
                {
                    values[count] = (int)Math.Min((values[count] * 10L) + (b - '0'), MaxParameter);
                }
            }
            else if (b == ';')
            {
                count = Math.Min(count + 1, values.Length);
            }
            else if (b is >= 0x20 or 0x1B or 0x18 or 0x1A)
            {
                break;
            }

            _position++;
        }

        (shape, background, grid) = (values[0], values[1], values[2]);
        if (b != 'q')
        {
            return false;
        }

        _position++;
        return true;
    }

    /// <summary>Skips a string that is not sixel data, to after its BEL or 0x9C, or to the ESC that ends it.</summary>
    private void SkipString()
    {
        int b;
        while ((b = Peek()) >= 0 && b != 0x1B)
        {
            _position++;
            if (b is 0x07 or 0x9C or 0x18)
            {
                return;
            }
        }
    }

    private void Body(SixelImage image)
    {
        _image = image;
        _command = Command.None;
        _x = _band = _register = 0;
        _paint = 0;
        _anySixel = false;
        _advanced = _paintedWidth = _paintedHeight = _sixelBands = 0;
        _checkedWidth = _checkedHeight = 0;
        Painted.Clear();
        Defined.Clear();
        Repainted = false;
        _used.Clear();

        while (true)
        {
            if (_position == _end && !Fill())
            {
                image.CutOffAt = _consumed;

                // A command the file ends inside is dropped, but raster attributes still give the size.
                if (_command == Command.Raster)
                {
                    FinishCommand();
                }

                break;
            }

            if (_command == Command.None)
            {
                // The common case: a run of sixel characters.
                while (_position < _end && (uint)(_buffer[_position] - '?') <= '~' - '?')
                {
                    Sixel(_buffer[_position++] - '?', 1);
                }

                if (_position == _end)
                {
                    continue;
                }
            }

            int c = _buffer[_position++];
            if (c >= 0xA0)
            {
                c &= 0x7F;
            }

            if (c < 0x20)
            {
                if (c == 0x1A)
                {
                    c = '?';
                }
                else if (c is 0x1B or 0x18)
                {
                    // ESC starts a new sequence (ST among them) and CAN ends the image.
                    if (c == 0x1B)
                    {
                        _position--;
                    }

                    FinishCommand();
                    break;
                }
                else
                {
                    continue;
                }
            }
            else if (c >= 0x80)
            {
                // A C1 control ends the image: ST (0x9C) as it should, any other early; 0x90 starts the next one.
                if (c == 0x90)
                {
                    _position--;
                }

                FinishCommand();
                break;
            }
            else if (c is 0x20 or 0x7F)
            {
                continue;
            }

            if (c is >= '0' and <= '9')
            {
                if (_command != Command.None)
                {
                    int at = _parameterCount - 1;
                    if (at < 5)
                    {
                        _parameters[at] = (int)Math.Min((_parameters[at] * 10L) + (c - '0'), MaxParameter);
                    }
                }
            }
            else if (c == ';')
            {
                if (_command != Command.None)
                {
                    _parameterCount = Math.Min(_parameterCount + 1, 6);
                }
            }
            else if (c >= '?')
            {
                int count = 1;
                if (_command == Command.Repeat)
                {
                    count = Math.Max(1, _parameters[0]);
                    _command = Command.None;
                }
                else
                {
                    FinishCommand();
                }

                Sixel(c - '?', count);
            }
            else
            {
                // A sixel control code cancels a repeat and ends any other command.
                if (_command == Command.Repeat)
                {
                    _command = Command.None;
                }
                else
                {
                    FinishCommand();
                }

                switch (c)
                {
                    case '!':
                        Start(Command.Repeat);
                        break;
                    case '"':
                        Start(Command.Raster);
                        break;
                    case '#':
                        Start(Command.Color);
                        break;
                    case '$':
                        _x = 0;
                        break;
                    case '-':
                        _x = 0;
                        _band = Math.Min(_band + 1, MaxPosition / 6);
                        break;
                }
            }
        }

        Finish(image);
    }

    private void Start(Command command)
    {
        _command = command;
        _parameters = default;
        _parameterCount = 1;
    }

    private void FinishCommand()
    {
        Command command = _command;
        _command = Command.None;
        if (command == Command.Color)
        {
            SelectColor();
        }
        else if (command == Command.Raster && !_anySixel)
        {
            SetRaster();
        }
    }

    /// <summary>DECGRA: the pixel aspect ratio and the size, honored before the first sixel only.</summary>
    private void SetRaster()
    {
        _image.Pan = _parameters[0] == 0 ? 1 : Math.Min(_parameters[0], 32768);
        _image.Pad = _parameters[1] == 0 ? 1 : Math.Min(_parameters[1], 32768);
        _image.DeclaredWidth = _parameters[2];
        _image.DeclaredHeight = _parameters[3];
        CheckSize(Math.Max(1, _parameters[2]), Math.Max(1, _parameters[3]));
    }

    /// <summary>DECGCI: selects a register, defining its color first when the command gives one.</summary>
    private void SelectColor()
    {
        int register = _parameters[0];
        if (_parameterCount > 1)
        {
            int x = _parameters[2];
            int y = _parameters[3];
            int z = _parameters[4];
            uint color;
            if (_parameters[1] == 1 && x <= 360 && y <= 100 && z <= 100)
            {
                color = SixelColors.FromHls(x, y, z);
            }
            else if (_parameters[1] == 2 && x <= 100 && y <= 100 && z <= 100)
            {
                color = SixelColors.Pack(SixelColors.FromPercent(x), SixelColors.FromPercent(y), SixelColors.FromPercent(z));
            }
            else
            {
                // Another color system or a value out of range: the whole sequence is ignored.
                return;
            }

            Define(register, color);
        }

        _register = register;
        _paint = 0;
    }

    private void Define(int register, uint color)
    {
        if (register < 256)
        {
            _low[register] = color;
        }
        else
        {
            _high ??= [];
            _high[register] = color;
            if ((_high.Count & 4095) == 0)
            {
                _input.CheckMemory(_high.Count * 48L);
            }
        }

        if (_keep == SixelPixels.Indexes)
        {
            Defined.Add(register);
        }
    }

    /// <summary>Draws one sixel <paramref name="count"/> times from the position, which moves past them.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Sixel(int bits, int count)
    {
        if (!_anySixel)
        {
            _anySixel = true;
            _image.Background = _low[0];
        }

        int x = _x;
        int end = (int)Math.Min((long)x + count, MaxPosition);
        _x = end;
        if (_band >= _sixelBands || end > _advanced)
        {
            Advance(end);
        }

        if (bits != 0)
        {
            Paint(bits, x, end);
        }
    }

    private void Advance(int end)
    {
        _sixelBands = Math.Max(_sixelBands, _band + 1);
        _advanced = Math.Max(_advanced, end);
        int width = _image.DeclaredWidth > 0 ? _checkedWidth : _advanced;
        int height = _image.DeclaredHeight > 0 ? _checkedHeight : _sixelBands * 6;
        CheckSize(width, height);
    }

    private void CheckSize(int width, int height)
    {
        if (width > _checkedWidth || height > _checkedHeight)
        {
            _checkedWidth = Math.Max(width, _checkedWidth);
            _checkedHeight = Math.Max(height, _checkedHeight);
            _input.CheckFrameSize(_checkedWidth, _checkedHeight);
        }
    }

    private void Paint(int bits, int x, int end)
    {
        int bottom = (_band * 6) + 32 - BitOperations.LeadingZeroCount((uint)bits);
        if (end > _paintedWidth || bottom > _paintedHeight)
        {
            _paintedWidth = Math.Max(end, _paintedWidth);
            _paintedHeight = Math.Max(bottom, _paintedHeight);
            CheckSize(_paintedWidth, _paintedHeight);
        }

        // Overprinting draws the same pixels again, so the work is bounded by itself, not by the size.
        _work += end - x;
        if (_work / 4 > _input.Limits.MaxPixels)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxPixels), _input.Limits.MaxPixels, _work / 4);
        }

        uint paint = _paint == 0 ? Resolve() : _paint;
        if (_keep == SixelPixels.Measure)
        {
            return;
        }

        if (_band >= _image.Bands.Count || end > _image.Bands[_band].Capacity)
        {
            Grow(end);
        }

        ref SixelBand band = ref CollectionsMarshal.AsSpan(_image.Bands)[_band];
        uint[] pixels = band.Pixels!;
        int stride = band.Capacity;
        if (end - x == 1)
        {
            ref uint pixel = ref pixels[x];
            if ((bits & 1) != 0)
            {
                pixel = paint;
            }

            // The band holds six rows of Capacity, and x < Capacity, so every row's pixel is inside it.
            if ((bits & 2) != 0)
            {
                Unsafe.Add(ref pixel, stride) = paint;
            }

            if ((bits & 4) != 0)
            {
                Unsafe.Add(ref pixel, 2 * stride) = paint;
            }

            if ((bits & 8) != 0)
            {
                Unsafe.Add(ref pixel, 3 * stride) = paint;
            }

            if ((bits & 16) != 0)
            {
                Unsafe.Add(ref pixel, 4 * stride) = paint;
            }

            if ((bits & 32) != 0)
            {
                Unsafe.Add(ref pixel, 5 * stride) = paint;
            }

            return;
        }

        for (int row = 0; bits != 0; row++, bits >>= 1)
        {
            if ((bits & 1) != 0)
            {
                pixels.AsSpan((row * stride) + x, end - x).Fill(paint);
            }
        }
    }

    /// <summary>Returns what the selected register paints with, noting the register as used.</summary>
    private uint Resolve()
    {
        uint color = ColorOf(_register);
        if (_keep != SixelPixels.Indexes)
        {
            _used.Add(_register);
            return _paint = color;
        }

        for (int i = 0; i < Painted.Count; i++)
        {
            if (Painted[i].Register == _register)
            {
                Repainted |= Painted[i].Color != color;
                return _paint = (uint)(i + 1);
            }
        }

        if (Painted.Count == 256)
        {
            throw new NotSupportedException("Sixel: the image draws with more than 256 color registers, so it has no 8-bit indices; use Raster.Load.");
        }

        _used.Add(_register);
        Painted.Add((_register, color));
        return _paint = (uint)Painted.Count;
    }

    private void Grow(int end)
    {
        List<SixelBand> bands = _image.Bands;
        while (bands.Count <= _band)
        {
            _input.CancellationToken.ThrowIfCancellationRequested();
            bands.Add(default);
        }

        SixelBand old = bands[_band];
        if (end <= old.Capacity)
        {
            return;
        }

        long wanted = Math.Max(Math.Max(end, old.Capacity * 2L), Math.Max(64, Math.Max(_paintedWidth, _image.DeclaredWidth)));
        int capacity = (int)Math.Max(end, Math.Min(wanted, _input.Limits.MaxWidth));
        long length = capacity * 6L;
        _input.CheckMemory(_bandBytes + (length * sizeof(uint)));
        if (length > Array.MaxLength)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxPixels), Array.MaxLength, length);
        }

        uint[] pixels = ArrayPool<uint>.Shared.Rent((int)length);
        pixels.AsSpan(0, (int)length).Clear();
        if (old.Pixels is not null)
        {
            for (int row = 0; row < 6; row++)
            {
                old.Pixels.AsSpan(row * old.Capacity, old.Capacity).CopyTo(pixels.AsSpan(row * capacity));
            }

            ArrayPool<uint>.Shared.Return(old.Pixels);
        }

        _bandBytes += (capacity - old.Capacity) * 6L * sizeof(uint);
        bands[_band] = new SixelBand { Pixels = pixels, Capacity = capacity };
    }

    private void Finish(SixelImage image)
    {
        if (image.DeclaredWidth > 0)
        {
            image.Width = Math.Max(image.DeclaredWidth, _paintedWidth);
        }
        else
        {
            image.Width = _advanced;
        }

        image.Height = image.DeclaredHeight > 0 ? Math.Max(image.DeclaredHeight, _paintedHeight) : _sixelBands * 6;
        if (!_anySixel)
        {
            image.Background = _low[0];
        }

        if (image.Width > 0 && image.Height > 0)
        {
            _input.CheckFrameSize(image.Width, image.Height);
        }

        (int, uint)[] used = new (int, uint)[_used.Count];
        int n = 0;
        foreach (int register in _used)
        {
            used[n++] = (register, ColorOf(register));
        }

        Array.Sort(used, static (a, b) => a.Item1.CompareTo(b.Item1));
        image.Registers = used;
    }
}

using System.Buffers.Binary;
using System.Numerics;
using System.Text;

using Egami.Formats.Extended.DjVu;

namespace Egami.Formats.Extended.Tests.DjVu;

/// <summary>Writes small DjVu files for tests: the ZP-coder's encoder, BZZ, JB2 records and the IFF structure.</summary>
internal static class DjVuWriter
{
    public static byte[] Chunk(string id, byte[] data)
    {
        byte[] chunk = new byte[8 + data.Length + (data.Length & 1)];
        Encoding.ASCII.GetBytes(id, chunk);
        BinaryPrimitives.WriteInt32BigEndian(chunk.AsSpan(4), data.Length);
        data.CopyTo(chunk, 8);
        return chunk;
    }

    private static byte[] Form(string type, IEnumerable<byte[]> chunks)
        => Chunk("FORM", [.. Encoding.ASCII.GetBytes(type), .. chunks.SelectMany(c => c)]);

    /// <summary>A shared file's FORM:DJVI with the chunks.</summary>
    public static byte[] SharedForm(params byte[][] chunks) => Form("DJVI", chunks);

    /// <summary>An INCL chunk naming the shared file.</summary>
    public static byte[] Include(string id) => Chunk("INCL", Encoding.UTF8.GetBytes(id));

    public static byte[] Info(int width, int height) => Chunk("INFO", [(byte)(width >> 8), (byte)width, (byte)(height >> 8), (byte)height, 26, 0, 44, 1, 22, 1]);

    /// <summary>A single-page document of a width by height page with the chunks after its INFO.</summary>
    public static byte[] Page(int width, int height, params byte[][] chunks) => [.. "AT&T"u8, .. Form("DJVU", [Info(width, height), .. chunks])];

    /// <summary>A page's FORM, to put in a bundled document.</summary>
    public static byte[] PageForm(int width, int height, params byte[][] chunks) => Form("DJVU", [Info(width, height), .. chunks]);

    /// <summary>
    /// A bundled document whose directory lists <paramref name="count"/> pages with the ids given by <paramref name="id"/>,
    /// each at the FORM <paramref name="form"/> names, and its bookmarks when <paramref name="navigation"/> is given.
    /// </summary>
    public static byte[] Bundle(IReadOnlyList<byte[]> forms, int count, Func<int, int> form, Func<int, string> id, byte[]? navigation = null)
    {
        List<byte> table = [.. new byte[3 * count]];
        table.AddRange(Enumerable.Repeat((byte)1, count));
        for (int i = 0; i < count; i++)
        {
            table.AddRange(Encoding.UTF8.GetBytes(id(i)));
            table.Add(0);
        }

        byte[] names = Bzz([.. table]);
        byte[] navm = navigation is null ? [] : Chunk("NAVM", Bzz(navigation));
        int dirmLength = 3 + (4 * count) + names.Length;
        int[] starts = new int[forms.Count];
        int at = 16 + 8 + dirmLength + (dirmLength & 1) + navm.Length;
        for (int i = 0; i < forms.Count; i++)
        {
            starts[i] = at;
            at += forms[i].Length;
        }

        byte[] dirm = new byte[dirmLength];
        dirm[0] = 0x81;
        BinaryPrimitives.WriteUInt16BigEndian(dirm.AsSpan(1), (ushort)count);
        for (int i = 0; i < count; i++)
        {
            BinaryPrimitives.WriteInt32BigEndian(dirm.AsSpan(3 + (4 * i)), starts[form(i)]);
        }

        names.CopyTo(dirm, 3 + (4 * count));
        return [.. "AT&T"u8, .. Form("DJVM", [Chunk("DIRM", dirm), navm, .. forms])];
    }

    /// <summary>Codes data as one BZZ stream of blocks of at most 1 MiB.</summary>
    public static byte[] Bzz(ReadOnlySpan<byte> data)
    {
        ZpEncoder zp = new();
        byte[] contexts = new byte[262];
        for (int start = 0; start < data.Length; start += 1 << 20)
        {
            BzzBlock(zp, contexts, data.Slice(start, Math.Min(1 << 20, data.Length - start)));
        }

        for (int i = 0; i < 24; i++)
        {
            zp.PassThrough(0);
        }

        return zp.Finish();
    }

    private static void BzzBlock(ZpEncoder zp, byte[] contexts, ReadOnlySpan<byte> data)
    {
        // The Burrows-Wheeler transform, the end marker sorting first: suffixes sorted by doubling the compared length.
        int size = data.Length + 1;
        int[] order = new int[size];
        int[] rank = new int[size];
        int[] next = new int[size];
        for (int i = 0; i < size; i++)
        {
            order[i] = i;
            rank[i] = i < data.Length ? data[i] + 1 : 0;
        }

        for (int k = 1; ; k *= 2)
        {
            int Compare(int a, int b)
            {
                int first = rank[a].CompareTo(rank[b]);
                return first != 0 ? first : (a + k < size ? rank[a + k] : -1).CompareTo(b + k < size ? rank[b + k] : -1);
            }

            Array.Sort(order, Compare);
            next[order[0]] = 0;
            for (int i = 1; i < size; i++)
            {
                next[order[i]] = next[order[i - 1]] + (Compare(order[i - 1], order[i]) < 0 ? 1 : 0);
            }

            next.CopyTo(rank, 0);
            if (rank[order[size - 1]] == size - 1)
            {
                break;
            }
        }

        for (int i = 23; i >= 0; i--)
        {
            zp.PassThrough((size >> i) & 1);
        }

        zp.PassThrough(0);
        Span<byte> mtf = stackalloc byte[256];
        for (int i = 0; i < 256; i++)
        {
            mtf[i] = (byte)i;
        }

        Span<int> freq = stackalloc int[4];
        freq.Clear();
        int add = 4;
        int rankBefore = 3;
        for (int i = 0; i < size; i++)
        {
            int context = rankBefore < 2 ? rankBefore : 2;
            int at = order[i];
            byte symbol = at == 0 ? (byte)0 : data[at - 1];
            int r = at == 0 ? 256 : mtf.IndexOf(symbol);
            rankBefore = r;
            zp.Encode(ref contexts[context], r == 0 ? 1 : 0);
            if (r == 0)
            {
                goto coded;
            }

            zp.Encode(ref contexts[context + 3], r == 1 ? 1 : 0);
            if (r == 1)
            {
                goto coded;
            }

            int node = 6;
            for (int bits = 1; bits <= 7; bits++)
            {
                bool inside = r < 2 << bits;
                zp.Encode(ref contexts[node], inside ? 1 : 0);
                if (inside)
                {
                    int tree = 1;
                    for (int bit = bits - 1; bit >= 0; bit--)
                    {
                        int value = ((r - (1 << bits)) >> bit) & 1;
                        zp.Encode(ref contexts[node + 1 + tree - 1], value);
                        tree = (tree << 1) | value;
                    }

                    goto coded;
                }

                node += 1 << bits;
            }

            // Past every range: the end marker.
            continue;

        coded:
            add += add >> 0;
            if (add > 0x10000000)
            {
                add >>= 24;
                for (int j = 0; j < 4; j++)
                {
                    freq[j] >>= 24;
                }
            }

            int estimate = add + (r < 4 ? freq[r] : 0);
            int k = r;
            for (; k > 3; k--)
            {
                mtf[k] = mtf[k - 1];
            }

            for (; k > 0 && estimate >= freq[k - 1]; k--)
            {
                mtf[k] = mtf[k - 1];
                freq[k] = freq[k - 1];
            }

            mtf[k] = symbol;
            freq[k] = estimate;
        }
    }

    /// <summary>The ZP-coder's encoder, the inverse of <see cref="ZpDecoder"/>.</summary>
    internal sealed class ZpEncoder
    {
        private readonly List<byte> _bits = [];
        private int _a;
        private int _low;

        public void Encode(ref byte state, int bit)
        {
            int k = state;
            int z = _a + ZpTables.P[k];
            z = Math.Min(z, 0x6000 + ((z + _a) >> 2));
            if (bit == (k & 1))
            {
                if (z >= 0x8000 && _a >= ZpTables.M[k])
                {
                    state = ZpTables.Up[k];
                }

                Add(z - _a);
                _a = z;
            }
            else
            {
                _a += 0x10000 - z;
                state = ZpTables.Down[k];
            }

            Renormalize();
        }

        public void PassThrough(int bit)
        {
            // The split BZZ reads its block sizes and flags with.
            int z = 0x8000 + (_a >> 1);
            if (bit == 0)
            {
                Add(z - _a);
                _a = z;
            }
            else
            {
                _a += 0x10000 - z;
            }

            Renormalize();
        }

        public byte[] Finish()
        {
            // Bits past the data read as 1: the largest value of the interval, followed by them, stays inside it.
            Add(0x10000 - _a - 1);
            for (int i = 15; i >= 0; i--)
            {
                _bits.Add((byte)((_low >> i) & 1));
            }

            while (_bits.Count % 8 != 0)
            {
                _bits.Add(1);
            }

            byte[] bytes = new byte[_bits.Count / 8];
            for (int i = 0; i < _bits.Count; i++)
            {
                bytes[i / 8] |= (byte)(_bits[i] << (7 - (i % 8)));
            }

            return bytes;
        }

        private void Add(int amount)
        {
            _low += amount;
            if (_low >= 0x10000)
            {
                _low -= 0x10000;
                int i = _bits.Count - 1;
                while (_bits[i] == 1)
                {
                    _bits[i--] = 0;
                }

                _bits[i] = 1;
            }
        }

        private void Renormalize()
        {
            if (_a < 0x8000)
            {
                return;
            }

            int shift = BitOperations.LeadingZeroCount(~((uint)_a << 16));
            for (int i = 0; i < shift; i++)
            {
                _bits.Add((byte)((_low >> 15) & 1));
                _low = (_low << 1) & 0xFFFF;
            }

            _a = (_a << shift) & 0xFFFF;
        }
    }

    /// <summary>A JB2 stream of a page (or, with no size, a dictionary) built record by record; shapes are all black unless said.</summary>
    internal sealed class Jb2
    {
        private const int Max = 262142;
        private readonly ZpEncoder _zp = new();
        private readonly Node[] _roots = [.. Enumerable.Range(0, 16).Select(_ => new Node())];
        private readonly byte[] _direct = new byte[1024];
        private readonly List<int> _libraryWidths = [];
        private byte _offsetType;
        private int _previousRight;
        private bool _placed;

        private readonly int _pageWidth;
        private readonly int _pageHeight;

        /// <summary>
        /// Starts a stream; with <paramref name="shared"/>, it first asks for that many shapes of a shared dictionary (record
        /// 9), of the widths given.
        /// </summary>
        public Jb2(int width, int height, params int[] shared)
        {
            _pageWidth = width;
            _pageHeight = height;
            if (shared.Length > 0)
            {
                Number(Jb2Context.RecordType, 0, 11, 9);
                Number(Jb2Context.DictionarySize, 0, Max, shared.Length);
                _libraryWidths.AddRange(shared);
            }

            Number(Jb2Context.RecordType, 0, 11, 0);
            Number(Jb2Context.ImageSize, 0, Max, width);
            Number(Jb2Context.ImageSize, 0, Max, height);
            byte refinement = 0;
            _zp.Encode(ref refinement, 0);
        }

        /// <summary>Record 1: a new shape, drawn at the page's bottom left and kept in the library.</summary>
        public Jb2 NewShape(int width, int height)
        {
            Shape(1, width, height);
            Place(width, height);
            _libraryWidths.Add(width);
            return this;
        }

        /// <summary>Record 3: a new shape, black where <paramref name="black"/> says, drawn like <see cref="NewShape"/> and not kept.</summary>
        public Jb2 DrawnShape(int width, int height, Func<int, int, bool> black)
        {
            Shape(3, width, height, black);
            Place(width, height);
            return this;
        }

        /// <summary>Record 8: a new shape, black where <paramref name="black"/> says, drawn at the page's top left and not kept.</summary>
        public Jb2 ImageShape(int width, int height, Func<int, int, bool> black)
        {
            Shape(8, width, height, black);
            Number(Jb2Context.ColumnNumber, 1, Math.Max(_pageWidth, 1), 1);
            Number(Jb2Context.RowNumber, 1, Math.Max(_pageHeight, 1), _pageHeight);
            return this;
        }

        /// <summary><see cref="NewShape(int, int)"/> or <see cref="KeptShape(int, int)"/> with pixels of its own.</summary>
        public Jb2 LibraryShape(int width, int height, Func<int, int, bool> black, bool drawn)
        {
            Shape(drawn ? 1 : 2, width, height, black);
            if (drawn)
            {
                Place(width, height);
            }

            _libraryWidths.Add(width);
            return this;
        }

        /// <summary>Record 2: a new shape kept in the library and not drawn.</summary>
        public Jb2 KeptShape(int width, int height)
        {
            Shape(2, width, height);
            _libraryWidths.Add(width);
            return this;
        }

        /// <summary>Record 7: the library's first shape drawn again where the last one was.</summary>
        public Jb2 Repeat(int height)
        {
            Number(Jb2Context.RecordType, 0, 11, 7);
            Number(Jb2Context.MatchIndex, 0, _libraryWidths.Count - 1, 0);
            Place(_libraryWidths[0], height);
            return this;
        }

        public byte[] End()
        {
            Number(Jb2Context.RecordType, 0, 11, 11);
            return _zp.Finish();
        }

        private void Place(int width, int height)
        {
            // Left column 1 and bottom row 1 each time.
            if (!_placed)
            {
                _zp.Encode(ref _offsetType, 1);
                Number(Jb2Context.NewLineColumn, -Max - 1, Max, 1);
                Number(Jb2Context.NewLineRow, -Max - 1, Max, height - _pageHeight);
                _placed = true;
            }
            else
            {
                _zp.Encode(ref _offsetType, 0);
                Number(Jb2Context.SameLineColumn, -Max - 1, Max, 1 - _previousRight);
                Number(Jb2Context.SameLineRow, -Max - 1, Max, 0);
            }

            _previousRight = width;
        }

        private void Shape(int type, int width, int height, Func<int, int, bool>? black = null)
        {
            Number(Jb2Context.RecordType, 0, 11, type);
            Number(Jb2Context.SymbolWidth, 0, Max, width);
            Number(Jb2Context.SymbolHeight, 0, Max, height);
            if (width == 0 || height == 0)
            {
                return;
            }

            Jb2Shape shape = new(width, height);
            byte[] p = shape.Pixels;
            for (int y = 0; y < height; y++)
            {
                int at = shape.Index(0, y);
                int up2 = at - (2 * shape.Stride);
                int up1 = at - shape.Stride;
                int row2 = (p[up2 - 1] << 2) | (p[up2] << 1) | p[up2 + 1];
                int row1 = (p[up1 - 2] << 4) | (p[up1 - 1] << 3) | (p[up1] << 2) | (p[up1 + 1] << 1) | p[up1 + 2];
                int row0 = (p[at - 2] << 1) | p[at - 1];
                for (int x = 0; x < width; x++)
                {
                    int bit = black is null || black(x, y) ? 1 : 0;
                    _zp.Encode(ref _direct[(row2 << 7) | (row1 << 2) | row0], bit);
                    p[at + x] = (byte)bit;
                    row2 = ((row2 << 1) & 7) | p[up2 + x + 2];
                    row1 = ((row1 << 1) & 31) | p[up1 + x + 3];
                    row0 = ((row0 << 1) & 3) | bit;
                }
            }
        }

        private void Number(Jb2Context context, int low, int high, int value)
        {
            Node node = _roots[(int)context];
            bool negative = value < 0;
            if (low < 0 && high >= 0)
            {
                _zp.Encode(ref node.State, negative ? 0 : 1);
            }

            node = node.Child(negative ? 0 : 1);
            int v = negative ? -value - 1 : value;
            int vLow = negative ? -Math.Min(high, -1) - 1 : Math.Max(low, 0);
            int vHigh = negative ? -low - 1 : high;
            int start = 0;
            int bits = 0;
            while (true)
            {
                int end = (2 << bits) - 2;
                bool inside = vLow <= end && (vHigh <= end || v <= end);
                if (vLow <= end && vHigh > end)
                {
                    _zp.Encode(ref node.State, inside ? 0 : 1);
                }

                node = node.Child(inside ? 1 : 0);
                if (inside)
                {
                    break;
                }

                start = end + 1;
                bits++;
            }

            int lower = start;
            for (int bit = bits - 1; bit >= 0; bit--)
            {
                int middle = lower + (1 << bit);
                int decision = v >= middle ? 1 : 0;
                if (vLow < middle && vHigh >= middle)
                {
                    _zp.Encode(ref node.State, decision);
                }

                node = node.Child(decision);
                if (decision != 0)
                {
                    lower = middle;
                }
            }
        }

        private sealed class Node
        {
            public byte State;
            private Node? _no;
            private Node? _yes;

            public Node Child(int side) => side == 0 ? _no ??= new Node() : _yes ??= new Node();
        }
    }
}

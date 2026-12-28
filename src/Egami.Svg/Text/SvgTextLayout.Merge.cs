namespace Egami.Svg.Text;

internal static partial class SvgTextLayout
{
    /// <summary>One shaping of a chunk's characters (or of a part of them): its clusters in visual and in logical order.</summary>
    private sealed class Shaping
    {
        public Shaping(List<Cluster> visual)
        {
            Visual = visual;
            for (int i = 0; i < visual.Count; i++)
            {
                visual[i].Order = i;
            }

            Logical = [.. visual];
            Array.Sort(Logical, static (a, b) => a.Index != b.Index ? a.Index.CompareTo(b.Index) : a.Order.CompareTo(b.Order));
        }

        public List<Cluster> Visual { get; }

        public Cluster[] Logical { get; }

        /// <summary>Where the first cluster at or after an index is in <see cref="Logical"/>.</summary>
        public int At(int index)
        {
            int low = 0, high = Logical.Length;
            while (low < high)
            {
                int middle = (low + high) / 2;
                if (Logical[middle].Index < index)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }

            return low;
        }

        /// <summary>The index after a cluster's characters: the next larger cluster start.</summary>
        public int EndOf(int index, int length)
        {
            int next = At(index + 1);
            return next < Logical.Length ? Logical[next].Index : length;
        }
    }

    /// <summary>
    /// The clusters of a chunk while later spans' shapings replace those of their characters. Each replacement costs the
    /// span's length, not the chunk's.
    /// </summary>
    private sealed class Merger
    {
        private readonly LinkedList<Cluster> _list = new();

        // The clusters that are in the list, by the index of their first character.
        private readonly Cluster?[] _at;

        // The last span that took a shaped cluster covering each index.
        private readonly int[] _covered;
        private readonly List<(Cluster Cluster, int End)> _replaced = [];
        private int _span;

        public Merger(List<Cluster> first, int length)
        {
            _at = new Cluster?[length];
            _covered = new int[length];
            foreach (Cluster c in first)
            {
                Add(c, _list.AddLast(c));
            }
        }

        public IEnumerable<Cluster> Clusters => _list;

        /// <summary>
        /// Gives a span's clusters the glyphs its own shaping gave their characters, which may be more clusters (a ligature
        /// the first font made and this one does not) or fewer (the other way round). Returns the index after the last
        /// character a cluster put in covers, or 0.
        /// </summary>
        public int Replace(SvgTextSpan span, Shaping shaped)
        {
            int length = _at.Length;
            int reached = 0;
            _span++;

            // The span's clusters and where each ends, taken before anything is changed.
            _replaced.Clear();
            int end = Math.Min(span.End, length);
            while (end < length && _at[end] is null)
            {
                end++;
            }

            for (int i = Math.Min(span.End, length) - 1; i >= span.Start; i--)
            {
                if (_at[i] is null)
                {
                    continue;
                }

                for (Cluster? c = _at[i]; c is not null; c = c.NextAtIndex)
                {
                    _replaced.Add((c, end));
                }

                end = i;
            }

            List<Cluster> own = [];
            for (int r = _replaced.Count - 1; r >= 0; r--)
            {
                (Cluster c, int next) = _replaced[r];
                // A cluster put in before may cover this one's start but not all its characters: what the shaping has from
                // where that one ends still goes in.
                bool covered = _covered[c.Index] == _span;
                own.Clear();
                for (int i = shaped.At(covered ? reached : c.Index); i < shaped.Logical.Length && shaped.Logical[i].Index < next; i++)
                {
                    own.Add(shaped.Logical[i]);
                }

                if (!covered && own.Count == 0 && shaped.At(c.Index) is int after and > 0)
                {
                    // A cluster of the shaping that started before and covers this one.
                    own.Add(shaped.Logical[shaped.At(shaped.Logical[after - 1].Index)]);
                }

                if (own.Count == 0)
                {
                    if (covered)
                    {
                        Remove(c);
                    }

                    continue;
                }

                own.Sort(static (a, b) => a.Order.CompareTo(b.Order));
                LinkedListNode<Cluster> place = c.Node!;
                LinkedListNode<Cluster>? last = null;
                bool kept = false;
                foreach (Cluster o in own)
                {
                    if (ReferenceEquals(o, c))
                    {
                        kept = true;
                        last = place;
                    }
                    else if (o.Node is null)
                    {
                        last = last is null ? _list.AddBefore(place, o) : _list.AddAfter(last, o);
                        Add(o, last);
                    }
                    else
                    {
                        continue;
                    }

                    int covers = shaped.EndOf(o.Index, length);
                    reached = Math.Max(reached, covers);
                    _covered.AsSpan(o.Index, Math.Max(1, covers - o.Index)).Fill(_span);
                }

                if (!kept)
                {
                    Remove(c);
                }
            }

            return reached;
        }

        private void Add(Cluster c, LinkedListNode<Cluster> node)
        {
            c.Node = node;
            c.NextAtIndex = _at[c.Index];
            _at[c.Index] = c;
        }

        private void Remove(Cluster c)
        {
            _list.Remove(c.Node!);
            c.Node = null;
            if (ReferenceEquals(_at[c.Index], c))
            {
                _at[c.Index] = c.NextAtIndex;
                return;
            }

            for (Cluster? previous = _at[c.Index]; previous is not null; previous = previous.NextAtIndex)
            {
                if (ReferenceEquals(previous.NextAtIndex, c))
                {
                    previous.NextAtIndex = c.NextAtIndex;
                    return;
                }
            }
        }
    }

    /// <summary>Which clusters each span of a chunk has, in visual order.</summary>
    private readonly struct SpanClusters
    {
        // Null when the chunk has one span, which then has every cluster.
        private readonly int[]? _members;
        private readonly int[]? _first;
        private readonly int _count;

        public SpanClusters(SvgTextChunk chunk, List<Cluster> clusters)
        {
            _count = clusters.Count;
            if (chunk.Spans.Count == 1)
            {
                return;
            }

            int[] owners = new int[clusters.Count];
            int[] first = new int[chunk.Spans.Count + 1];
            for (int i = 0; i < clusters.Count; i++)
            {
                owners[i] = chunk.SpanIndex(clusters[i].Index);
                if (owners[i] >= 0)
                {
                    first[owners[i] + 1]++;
                }
            }

            for (int s = 1; s < first.Length; s++)
            {
                first[s] += first[s - 1];
            }

            int[] members = new int[first[^1]];
            int[] next = [.. first];
            for (int i = 0; i < clusters.Count; i++)
            {
                if (owners[i] >= 0)
                {
                    members[next[owners[i]]++] = i;
                }
            }

            (_members, _first) = (members, first);
        }

        /// <summary>How many clusters a span has.</summary>
        public int Count(int span) => _members is null ? _count : _first![span + 1] - _first[span];

        /// <summary>The position among the chunk's clusters of a span's cluster.</summary>
        public int this[int span, int i] => _members is null ? i : _members[_first![span] + i];
    }
}

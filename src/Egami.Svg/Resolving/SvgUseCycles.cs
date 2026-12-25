using Egami.Svg.Reading;

namespace Egami.Svg.Resolving;

/// <summary>
/// Which elements lie on a reference cycle: in the graph of each element's child elements and each use's target, those that
/// are in a strongly connected component of more than one element, or use themselves. Using such an element would loop. Found
/// by Tarjan's algorithm, without recursion, visiting every element and use once for all questions.
/// </summary>
internal sealed class SvgUseCycles(Func<SvgElement, SvgElement?> target)
{
    private readonly Dictionary<SvgElement, int> _numbers = new(IdentityComparer.Instance);
    private readonly List<(SvgElement Element, int Low, bool Open, bool Cycle)> _nodes = [];
    private readonly Stack<int> _component = new();
    private readonly Stack<(int Node, int Next)> _walk = new();

    /// <summary>Whether <paramref name="element"/> lies on a cycle.</summary>
    public bool Contains(SvgElement element)
    {
        if (!_numbers.TryGetValue(element, out int number))
        {
            number = Walk(element);
        }

        return _nodes[number].Cycle;
    }

    private int Walk(SvgElement start)
    {
        int first = Open(start);
        _walk.Push((first, 0));
        while (_walk.Count > 0)
        {
            (int n, int next) = _walk.Pop();
            SvgElement element = _nodes[n].Element;
            SvgElement? successor = Successor(element, ref next);
            if (successor is null)
            {
                Close(n);
                if (_walk.Count > 0)
                {
                    Lower(_walk.Peek().Node, _nodes[n].Low);
                }

                continue;
            }

            _walk.Push((n, next));
            if (ReferenceEquals(successor, element))
            {
                _nodes[n] = _nodes[n] with { Cycle = true };
            }
            else if (!_numbers.TryGetValue(successor, out int seen))
            {
                _walk.Push((Open(successor), 0));
            }
            else if (_nodes[seen].Open)
            {
                Lower(n, seen);
            }
        }

        return first;
    }

    /// <summary>The next element a node leads to from position <paramref name="next"/>: the use target first, then the children.</summary>
    private SvgElement? Successor(SvgElement element, ref int next)
    {
        if (next == 0)
        {
            next = 1;
            if (target(element) is SvgElement used)
            {
                return used;
            }
        }

        while (next - 1 < element.Children.Count)
        {
            if (element.Children[next++ - 1] is SvgElement child)
            {
                return child;
            }
        }

        return null;
    }

    private int Open(SvgElement element)
    {
        int number = _nodes.Count;
        _numbers.Add(element, number);
        _nodes.Add((element, number, true, false));
        _component.Push(number);
        return number;
    }

    private void Lower(int node, int low)
    {
        if (low < _nodes[node].Low)
        {
            _nodes[node] = _nodes[node] with { Low = low };
        }
    }

    /// <summary>A node whose successors are done: when nothing under it leads higher, it closes its component.</summary>
    private void Close(int node)
    {
        if (_nodes[node].Low != node)
        {
            return;
        }

        bool several = _component.Peek() != node;
        int member;
        do
        {
            member = _component.Pop();
            _nodes[member] = _nodes[member] with { Open = false, Cycle = _nodes[member].Cycle || several };
        }
        while (member != node);
    }
}

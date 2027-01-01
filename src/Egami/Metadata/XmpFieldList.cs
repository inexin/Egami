using System.Collections;

namespace Egami.Metadata;

/// <summary>
/// The fields of a structure in the order they were added, one per name, found by name without a walk of the list once there are
/// more than a few.
/// </summary>
internal sealed class XmpFieldList : IReadOnlyList<XmpField>
{
    private const int Few = 16;

    private readonly List<XmpField> _fields = [];

    // Name to position, built when needed; a removal drops it.
    private Dictionary<XmpName, int>? _positions;

    public int Count => _fields.Count;

    public XmpField this[int index] => _fields[index];

    public XmpField? Find(XmpName name)
    {
        int at = IndexOf(name);
        return at >= 0 ? _fields[at] : null;
    }

    /// <summary>Puts <paramref name="field"/> in the place of the field with its name, or at the end.</summary>
    public void Put(XmpField field)
    {
        int at = IndexOf(field.Name);
        if (at >= 0)
        {
            _fields[at] = field;
            return;
        }

        _positions?.Add(field.Name, _fields.Count);
        _fields.Add(field);
    }

    /// <summary>
    /// Replaces the fields with <paramref name="fields"/>, whose names the caller knows to differ, without reading their names.
    /// </summary>
    public void Reset(IEnumerable<XmpField> fields)
    {
        _fields.Clear();
        _fields.AddRange(fields);
        _positions = null;
    }

    public bool Remove(XmpField field) => Dropped(_fields.Remove(field) ? 1 : 0) > 0;

    public int RemoveAll(Predicate<XmpField> match) => Dropped(_fields.RemoveAll(match));

    public List<XmpField> FindAll(Predicate<XmpField> match) => _fields.FindAll(match);

    public void Clear()
    {
        _fields.Clear();
        _positions = null;
    }

    public List<XmpField>.Enumerator GetEnumerator() => _fields.GetEnumerator();

    IEnumerator<XmpField> IEnumerable<XmpField>.GetEnumerator() => _fields.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => _fields.GetEnumerator();

    private int Dropped(int removed)
    {
        if (removed > 0)
        {
            _positions = null;
        }

        return removed;
    }

    private int IndexOf(XmpName name)
    {
        Dictionary<XmpName, int>? positions = _positions;
        if (positions is null)
        {
            if (_fields.Count <= Few)
            {
                for (int i = 0; i < _fields.Count; i++)
                {
                    if (_fields[i].Name == name)
                    {
                        return i;
                    }
                }

                return -1;
            }

            // Several threads may read at once, so the index is shared only once it is whole.
            positions = new(_fields.Count);
            for (int i = 0; i < _fields.Count; i++)
            {
                positions.Add(_fields[i].Name, i);
            }

            _positions = positions;
        }

        return positions.TryGetValue(name, out int at) ? at : -1;
    }
}

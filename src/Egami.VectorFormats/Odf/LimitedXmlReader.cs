using System.Xml;

namespace Egami.VectorFormats.Odf;

/// <summary>
/// How many XML nodes (elements, attributes, text and the like) all of a package's XML files may hold together: each takes
/// many times its own bytes in the tree the reader builds, so the bytes of the files alone do not bound it.
/// </summary>
internal sealed class XmlNodeBudget(long byteLimit)
{
    private const long Most = 10_000_000;
    private const long Least = 100_000;

    /// <summary>The bytes of the load's limit one node stands for.</summary>
    private const long BytesPerNode = 48;

    private readonly long _limit = Math.Clamp(byteLimit / BytesPerNode, Least, Most);
    private long _used;

    public void Take(int nodes)
    {
        if ((_used += nodes) > _limit)
        {
            throw new LimitExceededException("MaxXmlNodes", _limit, _used);
        }
    }
}

/// <summary>An <see cref="XmlReader"/> that counts the nodes it reads against a budget, and the attributes of each element.</summary>
internal sealed class LimitedXmlReader(XmlReader inner, XmlNodeBudget budget) : XmlReader
{
    /// <summary>The most attributes one element may have; ODF's elements have a few dozen.</summary>
    private const int MaxAttributes = 4096;

    public override int AttributeCount => inner.AttributeCount;

    public override string BaseURI => inner.BaseURI;

    public override int Depth => inner.Depth;

    public override bool EOF => inner.EOF;

    public override bool IsEmptyElement => inner.IsEmptyElement;

    public override string LocalName => inner.LocalName;

    public override string NamespaceURI => inner.NamespaceURI;

    public override XmlNameTable NameTable => inner.NameTable;

    public override XmlNodeType NodeType => inner.NodeType;

    public override string Prefix => inner.Prefix;

    public override ReadState ReadState => inner.ReadState;

    public override string Value => inner.Value;

    public override bool Read()
    {
        if (!inner.Read())
        {
            return false;
        }

        if (inner.NodeType == XmlNodeType.Element)
        {
            int attributes = inner.AttributeCount;
            if (attributes > MaxAttributes)
            {
                throw new LimitExceededException("MaxXmlAttributes", MaxAttributes, attributes);
            }

            budget.Take(1 + attributes);
        }
        else if (inner.NodeType != XmlNodeType.EndElement)
        {
            budget.Take(1);
        }

        return true;
    }

    public override string GetAttribute(int i) => inner.GetAttribute(i);

    public override string? GetAttribute(string name) => inner.GetAttribute(name);

    public override string? GetAttribute(string name, string? namespaceURI) => inner.GetAttribute(name, namespaceURI);

    public override string? LookupNamespace(string prefix) => inner.LookupNamespace(prefix);

    public override bool MoveToAttribute(string name) => inner.MoveToAttribute(name);

    public override bool MoveToAttribute(string name, string? ns) => inner.MoveToAttribute(name, ns);

    public override bool MoveToElement() => inner.MoveToElement();

    public override bool MoveToFirstAttribute() => inner.MoveToFirstAttribute();

    public override bool MoveToNextAttribute() => inner.MoveToNextAttribute();

    public override bool ReadAttributeValue() => inner.ReadAttributeValue();

    public override void ResolveEntity() => inner.ResolveEntity();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            inner.Dispose();
        }

        base.Dispose(disposing);
    }
}

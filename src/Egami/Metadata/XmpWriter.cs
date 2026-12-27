using System.Text;
using System.Xml;

namespace Egami.Metadata;

/// <summary>
/// Writes an <see cref="XmpData"/> as canonical RDF/XML (XMP specification part 1): an xpacket wrapper, x:xmpmeta, one
/// rdf:Description with every property as an element, structures as rdf:parseType="Resource", qualified values with rdf:value,
/// the file's own prefixes where it named them, and 2 KB of padding so other tools can edit in place.
/// </summary>
internal static class XmpWriter
{
    private const string MetaNamespace = "adobe:ns:meta/";
    private const string PacketId = "W5M0MpCehiHzreSzNTczkc9d";
    private const int PaddingLines = 20;

    // The room for the trailer a whole packet ends with: the padding, then the closing instruction.
    private static readonly byte[] Padded = Trailer(PaddingLines);
    private static readonly byte[] Unpadded = Trailer(0);

    public static byte[] Write(XmpData data, bool compact = false, bool wrapper = true)
    {
        Dictionary<string, string> prefixes = Prefixes(data);
        // A whole packet is about as long as the one it was read from plus the padding; sized so, the stream rarely grows.
        using MemoryStream stream = new(compact ? 256 : data.SourceLength + Padded.Length + 1024);
        XmlWriterSettings settings = new()
        {
            Encoding = new UTF8Encoding(false),
            OmitXmlDeclaration = true,
            Indent = !compact,
            IndentChars = " ",
            NewLineChars = "\n",
            ConformanceLevel = ConformanceLevel.Document,
        };
        using (XmlWriter xml = XmlWriter.Create(stream, settings))
        {
            if (wrapper)
            {
                xml.WriteProcessingInstruction("xpacket", $"begin=\"﻿\" id=\"{PacketId}\"");
            }

            xml.WriteStartElement("x", "xmpmeta", MetaNamespace);
            xml.WriteAttributeString("x", "xmptk", MetaNamespace, data.Toolkit ?? "Egami");
            xml.WriteStartElement("rdf", "RDF", XmpNamespaces.Rdf);
            xml.WriteStartElement("rdf", "Description", XmpNamespaces.Rdf);
            xml.WriteAttributeString("rdf", "about", XmpNamespaces.Rdf, data.About ?? string.Empty);
            foreach ((string ns, string prefix) in prefixes.OrderBy(p => p.Value, StringComparer.Ordinal))
            {
                xml.WriteAttributeString("xmlns", prefix, null, ns);
            }

            foreach (XmpField field in data.Fields)
            {
                WriteProperty(xml, prefixes, field.Name, field.Value, field.Qualifiers);
            }

            xml.WriteEndElement();
            xml.WriteEndElement();
            xml.WriteEndElement();
        }

        if (!wrapper)
        {
            return stream.ToArray();
        }

        // Padding, then the trailer; written by hand, since the XML writer would indent it.
        stream.Write(compact ? Unpadded : Padded);
        return stream.ToArray();
    }

    private static byte[] Trailer(int lines)
    {
        StringBuilder tail = new("\n");
        for (int i = 0; i < lines; i++)
        {
            tail.Append(' ', 100).Append('\n');
        }

        tail.Append("<?xpacket end=\"w\"?>");
        return Encoding.UTF8.GetBytes(tail.ToString());
    }

    private static void WriteProperty(XmlWriter xml, Dictionary<string, string> prefixes, XmpName name, object value, XmpQualifiers? qualifiers)
    {
        xml.WriteStartElement(prefixes[name.Namespace], name.Name, name.Namespace);
        WriteValue(xml, prefixes, value, qualifiers);
        xml.WriteEndElement();
    }

    // The inside of a property element or an rdf:li.
    private static void WriteValue(XmlWriter xml, Dictionary<string, string> prefixes, object value, XmpQualifiers? qualifiers)
    {
        if (qualifiers?.Language is string language)
        {
            xml.WriteAttributeString("xml", "lang", XmpNamespaces.Xml, Clean(language));
        }

        if (qualifiers is { Others.Count: > 0 })
        {
            // A qualified value: the value in rdf:value, with the qualifiers beside it.
            xml.WriteAttributeString("rdf", "parseType", XmpNamespaces.Rdf, "Resource");
            xml.WriteStartElement("rdf", "value", XmpNamespaces.Rdf);
            WriteValue(xml, prefixes, value, qualifiers.IsUri ? new XmpQualifiers(null, [], true) : null);
            xml.WriteEndElement();
            foreach ((XmpName qualifier, object q) in qualifiers.Others)
            {
                xml.WriteStartElement(prefixes[qualifier.Namespace], qualifier.Name, qualifier.Namespace);
                WriteValue(xml, prefixes, q, null);
                xml.WriteEndElement();
            }

            return;
        }

        switch (value)
        {
            case string text when qualifiers?.IsUri == true:
                xml.WriteAttributeString("rdf", "resource", XmpNamespaces.Rdf, Clean(text));
                break;
            case string text:
                xml.WriteString(Clean(text));
                break;
            case XmpArray array:
                xml.WriteStartElement("rdf", array.Kind switch { XmpArrayKind.Bag => "Bag", XmpArrayKind.Sequence => "Seq", _ => "Alt" }, XmpNamespaces.Rdf);
                foreach ((object item, XmpQualifiers? q) in array.Items)
                {
                    xml.WriteStartElement("rdf", "li", XmpNamespaces.Rdf);
                    WriteValue(xml, prefixes, item, q);
                    xml.WriteEndElement();
                }

                xml.WriteEndElement();
                break;
            case XmpStruct structure:
                xml.WriteAttributeString("rdf", "parseType", XmpNamespaces.Rdf, "Resource");
                foreach (XmpField field in structure.Fields)
                {
                    WriteProperty(xml, prefixes, field.Name, field.Value, field.Qualifiers);
                }

                break;
        }
    }

    // Text as XML 1.0 can hold it: other characters and unpaired surrogates become U+FFFD.
    private static string Clean(string text)
    {
        char[]? cleaned = null;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (XmlConvert.IsXmlChar(c))
            {
                continue;
            }

            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                i++;
                continue;
            }

            cleaned ??= text.ToCharArray();
            cleaned[i] = '\uFFFD';
        }

        return cleaned is null ? text : new string(cleaned);
    }

    private static void CollectQualifiers(XmpQualifiers? qualifiers, HashSet<string> used)
    {
        foreach ((XmpName name, object value) in qualifiers?.Others ?? [])
        {
            used.Add(name.Namespace);
            Collect(value, used);
        }
    }

    // A prefix for every namespace the properties use: the file's, else the usual one, else ns1, ns2 and so on, each unique.
    private static Dictionary<string, string> Prefixes(XmpData data)
    {
        HashSet<string> used = [];
        Collect(data, used);
        Dictionary<string, string> prefixes = [];
        HashSet<string> taken = ["x", "rdf", "xml", "xmlns"];
        int next = 1;
        foreach (string ns in used.Order(StringComparer.Ordinal))
        {
            string? prefix = data.Prefixes.GetValueOrDefault(ns) ?? XmpNamespaces.DefaultPrefix(ns);
            if (prefix is null || !XmlConvert.IsStartNCNameChar(prefix[0]) || !taken.Add(prefix))
            {
                do
                {
                    prefix = "ns" + next++;
                }
                while (!taken.Add(prefix));
            }

            prefixes[ns] = prefix;
        }

        return prefixes;
    }

    private static void Collect(object value, HashSet<string> used)
    {
        switch (value)
        {
            case XmpStruct structure:
                foreach (XmpField field in structure.Fields)
                {
                    used.Add(field.Name.Namespace);
                    Collect(field.Value, used);
                    CollectQualifiers(field.Qualifiers, used);
                }

                break;
            case XmpArray array:
                foreach ((object item, XmpQualifiers? q) in array.Items)
                {
                    Collect(item, used);
                    CollectQualifiers(q, used);
                }

                break;
        }
    }
}

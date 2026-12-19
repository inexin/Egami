using System.Buffers.Binary;
using System.Text;

namespace Egami.Tests.Credentials;

/// <summary>Builds tiny manifest stores by hand, well formed or not.</summary>
internal static class C2paBuilder
{
    internal static byte[] Box(string type, params byte[][] content)
    {
        int length = 8 + content.Sum(c => c.Length);
        byte[] box = new byte[length];
        BinaryPrimitives.WriteUInt32BigEndian(box, (uint)length);
        Encoding.ASCII.GetBytes(type, box.AsSpan(4));
        int at = 8;
        foreach (byte[] part in content)
        {
            part.CopyTo(box, at);
            at += part.Length;
        }

        return box;
    }

    internal static byte[] Uuid(string code) =>
        [.. Encoding.ASCII.GetBytes(code), 0x00, 0x11, 0x00, 0x10, 0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71];

    internal static byte[] Description(string code, string? label) =>
        label is null ? Box("jumd", Uuid(code), [1]) : Box("jumd", Uuid(code), [3], Encoding.UTF8.GetBytes(label), [0]);

    internal static byte[] Super(string code, string? label, params byte[][] content) =>
        Box("jumb", [Description(code, label), .. content]);

    internal static byte[] Store(params byte[][] manifests) => Super("c2pa", "c2pa", manifests);

    internal static byte[] Assertion(string label, object value) => Super("cbor", label, Box("cbor", Cbor(value)));

    internal static byte[] JsonAssertion(string label, string json) => Super("json", label, Box("json", Encoding.UTF8.GetBytes(json)));

    internal static Dictionary<string, object> Reference(string url) => new() { ["url"] = url, ["hash"] = new byte[32] };

    internal static Dictionary<string, object> ClaimV2(params string[] assertions) => new()
    {
        ["instanceID"] = "xmp:iid:1",
        ["claim_generator_info"] = new Dictionary<string, object> { ["name"] = "tests" },
        ["signature"] = "self#jumbf=c2pa.signature",
        ["created_assertions"] = assertions.Select(a => (object)Reference("self#jumbf=c2pa.assertions/" + a)).ToArray(),
    };

    internal static byte[] Claim(object value, string label = "c2pa.claim.v2") => Super("c2cl", label, Box("cbor", Cbor(value)));

    internal static byte[] Signature() => Super("c2cs", "c2pa.signature", Box("cbor", Cbor(new byte[] { 1, 2, 3 })));

    internal static byte[] Assertions(params byte[][] assertions) => Super("c2as", "c2pa.assertions", assertions);

    /// <summary>A whole well-formed standard manifest with the assertions given.</summary>
    internal static byte[] Manifest(string label, params byte[][] assertions) =>
        Super("c2ma", label, Assertions(assertions), Claim(ClaimV2("c2pa.actions.v2")), Signature());

    internal static byte[] Simple(string label = "urn:c2pa:test") =>
        Store(Manifest(label, Assertion("c2pa.actions.v2", Actions("c2pa.created"))));

    internal static Dictionary<string, object> Actions(params string[] names) => new()
    {
        ["actions"] = names.Select(n => (object)new Dictionary<string, object> { ["action"] = n }).ToArray(),
    };

    internal static byte[] Cbor(object? value)
    {
        List<byte> bytes = [];
        Write(bytes, value);
        return [.. bytes];
    }

    // A CBOR head: the major type and its argument, in the shortest form.
    internal static byte[] Head(int major, ulong argument)
    {
        int extra = argument < 24 ? 0 : argument <= byte.MaxValue ? 1 : argument <= ushort.MaxValue ? 2 : argument <= uint.MaxValue ? 4 : 8;
        byte[] head = new byte[1 + extra];
        head[0] = (byte)((major << 5) | (extra == 0 ? (int)argument : 24 + System.Numerics.BitOperations.Log2((uint)extra)));
        for (int i = 0; i < extra; i++)
        {
            head[extra - i] = (byte)(argument >> (8 * i));
        }

        return head;
    }

    private static void Write(List<byte> bytes, object? value)
    {
        switch (value)
        {
            case null:
                bytes.Add(0xF6);
                break;
            case string s:
                bytes.AddRange(Head(3, (ulong)Encoding.UTF8.GetByteCount(s)));
                bytes.AddRange(Encoding.UTF8.GetBytes(s));
                break;
            case int i:
                bytes.AddRange(i >= 0 ? Head(0, (ulong)i) : Head(1, (ulong)(-1L - i)));
                break;
            case double d:
                byte[] number = new byte[9];
                number[0] = 0xFB;
                BinaryPrimitives.WriteDoubleBigEndian(number.AsSpan(1), d);
                bytes.AddRange(number);
                break;
            case bool b:
                bytes.Add(b ? (byte)0xF5 : (byte)0xF4);
                break;
            case byte[] data:
                bytes.AddRange(Head(2, (ulong)data.Length));
                bytes.AddRange(data);
                break;
            case Tagged tagged:
                bytes.AddRange(Head(6, tagged.Tag));
                Write(bytes, tagged.Value);
                break;
            case IDictionary<string, object> map:
                bytes.AddRange(Head(5, (ulong)map.Count));
                foreach ((string key, object item) in map)
                {
                    Write(bytes, key);
                    Write(bytes, item);
                }

                break;
            case object[] array:
                bytes.AddRange(Head(4, (ulong)array.Length));
                foreach (object item in array)
                {
                    Write(bytes, item);
                }

                break;
            default:
                throw new ArgumentException($"Cannot write {value.GetType()}.", nameof(value));
        }
    }

    internal sealed record Tagged(ulong Tag, object Value);
}

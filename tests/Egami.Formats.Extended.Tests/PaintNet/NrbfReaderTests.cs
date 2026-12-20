using Egami.Formats.Extended.PaintNet;

using Xunit;

namespace Egami.Formats.Extended.Tests.PaintNet;

public class NrbfReaderTests
{
    /// <summary>A root with a number, a flag, a string, an enum-like object, a byte array and a list of two layers.</summary>
    private static byte[] Sample() => new NrbfWriter()
        .Byte(12).Int(2).Text("Some.Library")
        .Byte(5).Int(1).Text("Some.Document").Int(6).Text("width", "shown", "name", "mode", "pixels", "layers")
        .Byte(0, 0, 1, 4, 7, 5) // the member types
        .Byte(8, 1).Text("Some.Mode").Int(2).Byte(2).Int(2) // Int32, Boolean, the class, Byte, then the library
        .Int(640).Byte(1)
        .Byte(6).Int(3).Text("Document")
        .Byte(5).Int(-4).Text("Some.Mode").Int(1).Text("value__").Byte(0, 8).Int(2, 7)
        .Byte(9).Int(5)
        .Byte(9).Int(6)
        .Byte(15).Int(5, 3).Byte(2, 10, 20, 30)
        .Byte(16).Int(6, 5)
        .Byte(5).Int(7).Text("Some.Layer").Int(1).Text("opacity").Byte(0, 2).Int(2).Byte(128)
        .Byte(13, 3)
        .Byte(1).Int(8, 7).Byte(64)
        .End();

    [Fact]
    public void ReadsAnObjectGraphAsPlainValues()
    {
        byte[] data = Sample();

        NrbfGraph graph = NrbfReader.Read([.. data, 1, 2, 3]);

        Assert.Equal(data.Length, graph.End);
        NrbfObject root = Assert.IsType<NrbfObject>(graph.Root);
        Assert.Equal("Some.Document", root.ClassName);
        Assert.Equal(["width", "shown", "name", "mode", "pixels", "layers"], root.MemberNames);
        Assert.Equal(640, root.Values[0]);
        Assert.Equal(true, root.Values[1]);
        Assert.Equal("Document", root.Values[2]);
        Assert.Equal(7, Assert.IsType<NrbfObject>(root.Values[3]).Values[0]);
        Assert.Equal<byte>([10, 20, 30], Assert.IsType<byte[]>(graph.Resolve(root.Values[4])));
        object?[] layers = Assert.IsType<object?[]>(graph.Resolve(root.Values[5]));
        Assert.Equal(5, layers.Length);
        Assert.Equal([(byte)128, (byte)64], layers.OfType<NrbfObject>().Select(l => (byte)l.Values[0]!));
        Assert.All(layers[1..4], Assert.Null);
    }

    [Fact]
    public void EveryCutOfAStreamIsCorrupt()
    {
        byte[] data = Sample();

        for (int length = 0; length < data.Length; length++)
        {
            Assert.Throws<CorruptDataException>(() => NrbfReader.Read(data.AsSpan(0, length)));
        }
    }

    [Fact]
    public void RefusesWhatItDoesNotRead()
    {
        // A record with no member types, a method call, a missing class to repeat, a missing root.
        foreach (byte[] data in new[]
        {
            new NrbfWriter().Byte(2).Int(1).Text("A").Int(0).End(),
            new NrbfWriter().Byte(21).End(),
            new NrbfWriter().Byte(1).Int(1, 9).End(),
            new NrbfWriter().End(),
        })
        {
            Assert.Throws<CorruptDataException>(() => NrbfReader.Read(data));
        }

        NrbfGraph graph = NrbfReader.Read(new NrbfWriter().Byte(6).Int(1).Text("x").End());
        Assert.Throws<CorruptDataException>(() => graph.Resolve(new NrbfReference(2)));
    }

    [Fact]
    public void LimitsNestingAndCounts()
    {
        NrbfWriter deep = new();
        for (int i = 0; i <= NrbfReader.MaxDepth; i++)
        {
            deep.Byte(16).Int(i + 1, 1);
        }

        NrbfWriter nulls = new();
        nulls.Byte(16).Int(1, int.MaxValue).Byte(14).Int(int.MaxValue);

        Assert.Throws<LimitExceededException>(() => NrbfReader.Read(deep.Byte(10).End()));
        Assert.Throws<LimitExceededException>(() => NrbfReader.Read(nulls.End()));
    }
}

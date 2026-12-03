using System.Text;

using Egami.Pixels;
using Egami.VectorFormats.Cdr;

using static Egami.VectorFormats.Tests.CdrFiles;

namespace Egami.VectorFormats.Tests;

/// <summary>CorelDRAW 3 to 6 drawings (cdr-v3-v6-note.md): 16-bit words and coordinates before 6, inline looks in 3.</summary>
public class CdrOldVersionTests
{
    [Theory]
    [InlineData(300)]
    [InlineData(400)]
    [InlineData(500)]
    [InlineData(600)]
    public void ARedSquareIsDrawnInEveryOldVersion(int version)
    {
        OldCdr w = new(version);
        byte[] square = OldCdr.Object(w.Square(fill: 1), w.Trfd(tx: -1, ty: -1));
        using Raster<Rgba8> raster = CdrDrawTests.Draw(w.Document(10, 5, [OldCdr.Uniform(1, w.Red)], [Layer([square])]));
        CdrDrawTests.AssertRedSquare(raster);
    }

    [Fact]
    public void VersionThreeKeepsItsTransformAndOutlineInTheObject()
    {
        OldCdr w = new(300);
        byte[] square = OldCdr.Object(w.Square(fill: 1, inlineTx: -1, inlineTy: -1, outline: true));
        using Raster<Rgba8> raster = CdrDrawTests.Draw(w.Document(10, 5, [], [Layer([square])]));
        CdrDrawTests.AssertRedSquare(raster);
        Assert.True(CdrDrawTests.Near(raster.GetPixel(40, 25), 0, 0, 0, 80));
    }

    [Fact]
    public void OldColoursAreRead()
    {
        // Version 3: a byte model, then the value; version 4: 16-bit components of which the low bytes count.
        CdrData v3 = new([5, 0x00, 0x80, 0xFF, 0x00], 300);
        Assert.Equal(new CdrColor(5, 0, 0xFF8000), CdrColor.Read(ref v3));
        CdrData v4 = new([2, 0, 10, 0x7F, 20, 0x7F, 30, 0, 40, 0, 0, 0], 400);
        Assert.Equal(new CdrColor(2, 0, 0x281E140A), CdrColor.Read(ref v4));
    }

    /// <summary>A writer of CorelDRAW 3 to 6 records: words and coordinates are 16-bit before version 6.</summary>
    private sealed class OldCdr(int version)
    {
        private bool Wide => version >= 600;

        public byte[] Red => version switch
        {
            < 400 => [5, .. U32(0xFF0000)],
            < 500 => [.. U16(5), .. U16(0), .. U16(0), .. U16(0xFF), .. U16(0), .. U16(0)],
            _ => Color(5, 0xFF0000),
        };

        private byte[] Word(int value) => Wide ? U32((uint)value) : U16(value);

        private byte[] Coord(double inches) => Wide ? S32((int)Math.Round(inches * 254000)) : U16((short)Math.Round(inches * 1000));

        private static byte[] Fixed(double value) => S32((int)Math.Round(value * 65536));

        private byte[] Arguments(List<(uint Type, byte[] Data)> args, uint? objectType)
        {
            int word = Wide ? 4 : 2;
            int n = args.Count;
            int head = word * (objectType is null ? 3 : 5);
            List<byte> data = [];
            List<int> offsets = [];
            foreach ((_, byte[] bytes) in args)
            {
                offsets.Add(head + data.Count);
                data.AddRange(bytes);
            }

            int offsetTable = head + data.Count;
            int typeTable = offsetTable + (word * n);
            int total = typeTable + (objectType is null ? 0 : word * n);
            List<byte> result = [.. Word(total), .. Word(n), .. Word(offsetTable)];
            if (objectType is uint type)
            {
                result.AddRange([.. Word(typeTable), .. Word((int)type)]);
            }

            result.AddRange(data);
            result.AddRange(offsets.SelectMany(Word));
            if (objectType is not null)
            {
                for (int i = n - 1; i >= 0; i--)
                {
                    result.AddRange(Word((int)args[i].Type));
                }
            }

            return [.. result];
        }

        /// <summary>A 2-inch square at the origin: in version 3 its fill (red), transform and outline (black) sit inside it.</summary>
        public byte[] Square(uint fill, double inlineTx = 0, double inlineTy = 0, bool outline = false)
        {
            List<(uint, byte[])> args = [(0x1E, [.. Coord(2), .. Coord(2), .. Coord(0)])];
            if (version < 400)
            {
                args.Add((0x14, [1, .. Red]));
                if (outline)
                {
                    args.Add((0x0A, [1, .. Coord(0.3), .. U16(100), .. U16(0), 9, .. U32(0), .. Zeros(7), .. Zeros(11), .. U16(0), .. U16(0)]));
                }

                byte[] matrix = [.. Fixed(1), .. Fixed(0), .. S32((int)Math.Round(inlineTx * 1000)), .. Fixed(0), .. Fixed(1), .. S32((int)Math.Round(inlineTy * 1000))];
                args.Add((0x64, [.. Zeros(10), .. U16(12), .. matrix]));
            }
            else
            {
                args.Add((0x14, U32(fill)));
            }

            return Chunk("loda", Arguments(args, version < 400 ? 0u : 1u));
        }

        public byte[] Trfd(double tx = 0, double ty = 0)
        {
            byte[] body = version switch
            {
                < 500 => [.. U16(8), .. Fixed(1), .. Fixed(0), .. S32((int)Math.Round(tx * 1000)), .. Fixed(0), .. Fixed(1), .. S32((int)Math.Round(ty * 1000))],
                < 600 => [.. U16(8), .. F64(1), .. F64(0), .. F64(tx * 1000), .. F64(0), .. F64(1), .. F64(ty * 1000)],
                _ => [.. U16(8), .. Zeros(6), .. F64(1), .. F64(0), .. F64(tx * 254000), .. F64(0), .. F64(1), .. F64(ty * 254000)],
            };
            return List("trfl", Chunk("trfd", Arguments([(0, body)], null)));
        }

        public static byte[] Object(params byte[][] records) => List("obj ", records);

        public static byte[] Uniform(uint id, byte[] color) => Chunk("fild", [.. U32(id), .. U16(1), .. Zeros(2), .. color]);

        private byte[] Mcfg(double w, double h) => version < 400
            ? Chunk("mcfg", [.. Zeros(2), .. Coord(-w / 2), .. Coord(h / 2), .. Coord(w / 2), .. Coord(-h / 2), .. Zeros(32)])
            : Chunk("mcfg", [.. Zeros(version >= 600 ? 0x1C : 0), .. Coord(w), .. Coord(h), .. Zeros(32)]);

        /// <summary>A one-page file; version 3 keeps the page size in that page and has no master page.</summary>
        public byte[] Document(double w, double h, byte[][] resources, byte[][] layers)
        {
            char letter = version < 400 ? ' ' : (char)('0' + (version / 100));
            byte[] head = [.. Encoding.Latin1.GetBytes("CDR" + letter), .. Chunk("vrsn", U16(version))];
            byte[] body = version < 400
                ? [.. head, .. List("doc ", resources), .. List("page", [Mcfg(w, h), Chunk("flgs", U32(0)), .. layers])]
                : [.. head, .. List("doc ", [Mcfg(w, h), .. resources]), .. Page([], 0x00010000), .. Page(layers)];
            return Chunk("RIFF", body);
        }
    }
}

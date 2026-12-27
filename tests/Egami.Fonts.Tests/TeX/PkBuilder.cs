using System.Buffers.Binary;
using System.Text;

namespace Egami.Fonts.Tests.TeX;

/// <summary>Builds PK files (pktype.web, sections 14 to 29) for the tests, valid or deliberately not.</summary>
internal sealed class PkBuilder
{
    private readonly List<byte> _bytes = [];

    public PkBuilder(string comment = "made here", int designSize = 10 << 20, uint checksum = 0x1234ABCD, int resolution = 272046, int? verticalResolution = null)
    {
        _bytes.AddRange([247, 89, (byte)comment.Length]);
        _bytes.AddRange(Encoding.Latin1.GetBytes(comment));
        Number(designSize, 4).Number(checksum, 4).Number(resolution, 4).Number(verticalResolution ?? resolution, 4);
    }

    public PkBuilder Byte(params byte[] bytes)
    {
        _bytes.AddRange(bytes);
        return this;
    }

    public PkBuilder Number(long value, int length)
    {
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(bytes, value);
        _bytes.AddRange(bytes[(8 - length)..]);
        return this;
    }

    public PkBuilder Special(string text)
    {
        Byte(240).Number(text.Length, 1);
        _bytes.AddRange(Encoding.Latin1.GetBytes(text));
        return this;
    }

    /// <summary>A character in the short form; <paramref name="flag"/> holds dyn_f and the first colour.</summary>
    public PkBuilder Short(int code, int flag, int width, int height, int xOffset, int yOffset, params byte[] raster)
    {
        int length = 8 + raster.Length;
        Byte((byte)(flag | (length >> 8)), (byte)length, (byte)code);
        Number(1 << 19, 3).Number(12, 1).Number(width, 1).Number(height, 1).Number(xOffset, 1).Number(yOffset, 1);
        return Byte(raster);
    }

    /// <summary>The same character with two-byte sizes.</summary>
    public PkBuilder Extended(int code, int flag, int width, int height, int xOffset, int yOffset, params byte[] raster)
    {
        int length = 13 + raster.Length;
        Byte((byte)(flag | 4 | (length >> 16))).Number(length, 2).Number(code, 1);
        Number(1 << 19, 3).Number(12, 2).Number(width, 2).Number(height, 2).Number(xOffset, 2).Number(yOffset, 2);
        return Byte(raster);
    }

    /// <summary>The same character in the long form.</summary>
    public PkBuilder Long(int code, int flag, int width, int height, int xOffset, int yOffset, params byte[] raster)
    {
        Byte((byte)(flag | 7)).Number(28 + raster.Length, 4).Number(code, 4);
        Number(1 << 19, 4).Number(12 << 16, 4).Number(3 << 16, 4);
        Number(width, 4).Number(height, 4).Number(xOffset, 4).Number(yOffset, 4);
        return Byte(raster);
    }

    public byte[] Build()
    {
        var file = new List<byte>(_bytes) { 245 };
        while (file.Count % 4 != 0)
        {
            file.Add(246);
        }

        return [.. file];
    }

    /// <summary>Nybbles as bytes, the last one padded with zero.</summary>
    public static byte[] Nybbles(params int[] nybbles)
    {
        var bytes = new byte[(nybbles.Length + 1) / 2];
        for (int i = 0; i < nybbles.Length; i++)
        {
            bytes[i / 2] |= (byte)(nybbles[i] << ((i & 1) == 0 ? 4 : 0));
        }

        return bytes;
    }
}

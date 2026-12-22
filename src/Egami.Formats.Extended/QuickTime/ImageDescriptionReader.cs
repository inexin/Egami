using System;
using System.Text;

using Egami.Formats.Extended.MacGraphics;

namespace Egami.Formats.Extended.QuickTime;

// QuickTime image descriptions, shared by the PICT opcode and QTIF files.
internal static class ImageDescriptionReader
{
    // An ImageDescription at p (86 bytes: idSize, cType, reserved, version, revision, vendor, temporal and spatial
    // quality, width, height, hRes, vRes, dataSize, frameCount, name[32], depth, clutID), with the color table that
    // follows it when clutID is 0 (else the standard table for the id or depth). Null if it does not fit.
    public static PictImageDescription? Read(ReadOnlyMemory<byte> block, int p, out int idSize)
    {
        idSize = 0;
        if (p < 0 || p + 86 > block.Length)
        {
            return null;
        }

        int idStart = p;
        var reader = new Egami.Formats.Extended.MacGraphics.BigEndianReader(block) { Position = p };
        idSize = reader.ReadInt32();
        string codec = Encoding.Latin1.GetString(reader.ReadBytes(4));
        reader.Skip(8 + 2 + 2 + 4 + 4 + 4);                       // reserved, version, revision, vendor, qualities
        int width = (ushort)reader.ReadInt16(), height = (ushort)reader.ReadInt16();
        double hRes = reader.ReadInt32() / 65536.0, vRes = reader.ReadInt32() / 65536.0;
        reader.ReadInt32();                                      // dataSize
        reader.ReadInt16();                                      // frameCount
        var nameBytes = reader.ReadBytes(32);
        int nameLength = Math.Min(nameBytes[0], (byte)31);
        string name = Encoding.Latin1.GetString(nameBytes.Slice(1, nameLength));
        int depth = reader.ReadInt16(), clutId = reader.ReadInt16();
        RgbaColor[]? table = StandardColorTables.ForDescription(block.Span, idStart, idSize, clutId, depth);
        return new PictImageDescription(codec, width, height, depth, clutId, hRes, vRes, name) { ColorTable = table };
    }
}

using System.Buffers.Binary;

using Egami.Formats;
using Egami.Formats.Exr;
using Egami.Pixels;

namespace Egami.Tests.Formats.Exr;

/// <summary>Damaged ZIP blocks. ExrDecodeTests and ExrWriteTests check what undamaged ones decode to.</summary>
public class ExrZipTests
{
    /// <summary>zlib reports some damage, such as an unknown method, as InvalidDataException rather than IOException.</summary>
    [Theory]
    [InlineData(0x77, 0x85)]
    [InlineData(0x78, 0x00)]
    public void RefusesADamagedZlibHeader(byte method, byte flags)
    {
        using Raster<RgbaF32> source = Raster.Create<RgbaF32>(64, 16);
        using MemoryStream stream = new();
        source.Save(stream, ExrFormat.Info, new ExrWriterOptions { Compression = ExrCompression.Zip });
        byte[] file = stream.ToArray();

        // One block: the offset table's only entry ends the header, and the block is its line, its size and the zlib stream.
        int header = file.AsSpan().LastIndexOf(new byte[] { 0x78 });
        for (int i = 0; i < file.Length - 8; i++)
        {
            if (BinaryPrimitives.ReadInt64LittleEndian(file.AsSpan(i)) == i + 8)
            {
                header = i + 16;
                break;
            }
        }

        file[header] = method;
        file[header + 1] = flags;

        Assert.Throws<CorruptDataException>(() => Raster.Load(file, options: new ExrReaderOptions { Recovery = RecoveryMode.Strict }).Dispose());
    }
}

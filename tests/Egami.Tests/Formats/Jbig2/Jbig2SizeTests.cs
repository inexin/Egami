using System.Buffers.Binary;
using System.Text;

using Egami.Formats.Jbig2;

namespace Egami.Tests.Formats.Jbig2;

/// <summary>Row sizes at the largest widths, and comments of pages loaded together.</summary>
public class Jbig2SizeTests
{
    [Fact]
    public void ABitmapTooShortForTheWidestRowIsRefused()
    {
        Jbig2Page page = new(int.MaxValue, 1) { Bitmap = new byte[1] };

        Assert.Throws<ArgumentException>(() => Jbig2Encoder.Encode(page));
    }

    [Fact]
    public void CommentsEachPageHoldsCountTogether()
    {
        byte[] information = [0, 0, 0, 8, 0, 0, 0, 8, .. new byte[11]];
        byte[] comment = [0x20, 0, 0, 0, .. Encoding.Latin1.GetBytes($"Title\0{new string('v', 200)}\0\0")];
        byte[] file = [0x97, 0x4A, 0x42, 0x32, 0x0D, 0x0A, 0x1A, 0x0A, 1, 0, 0, 0, 1, .. Segment(0, 48, information), .. Segment(1, 48, information), .. Segment(2, 62, comment), .. Segment(3, 49, [])];
        EgamiContext context = new() { Limits = new SafetyLimits { MaxMetadataBytes = 600 } };

        using Raster one = Raster.Load(file, context);

        Assert.Throws<LimitExceededException>(() => Raster.LoadAll(file, context));
    }

    [Fact]
    public void EachKeptCommentCountsBesideItsText()
    {
        byte[] information = [0, 0, 0, 8, 0, 0, 0, 8, .. new byte[11]];
        byte[] comments = [0x20, 0, 0, 0, .. Encoding.Latin1.GetBytes(string.Concat(Enumerable.Repeat("k\0v\0", 40))), 0];
        byte[] file = [0x97, 0x4A, 0x42, 0x32, 0x0D, 0x0A, 0x1A, 0x0A, 1, 0, 0, 0, 1, .. Segment(0, 48, information), .. Segment(1, 62, comments), .. Segment(2, 49, [])];

        // 40 comments of two characters are 160 bytes of text and 640 of entries.
        EgamiContext context = new() { Limits = new SafetyLimits { MaxMetadataBytes = 600 } };

        Assert.Throws<LimitExceededException>(() => Raster.LoadAll(file, context));
    }

    private static byte[] Segment(int number, int type, byte[] data)
    {
        byte[] head = new byte[11];
        BinaryPrimitives.WriteInt32BigEndian(head, number);
        head[4] = (byte)type;
        head[6] = 1;
        BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(7), data.Length);
        return [.. head, .. data];
    }
}

using System.Buffers.Binary;

using Egami.Formats;
using Egami.Formats.Jpeg;
using Egami.Pixels;

namespace Egami.Tests.Formats.Jpeg;

/// <summary>A transform never puts more than ten blocks a unit into one scan (T.81 B.2.3).</summary>
public class JpegScanSizeTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void AUnitOfMoreThanTenBlocksIsSplitIntoScans(bool progressive, bool arithmetic)
    {
        byte[] source = EighteenBlocks();
        using MemoryStream input = new(source);
        using MemoryStream output = new();

        JpegTransform.Apply(input, output, new JpegTransformOptions { Progressive = progressive, Arithmetic = arithmetic });

        byte[] written = output.ToArray();
        for (int at = 0; (at = IndexOfScan(written, at)) >= 0; at += 2)
        {
            int blocks = 0;
            for (int i = 0; i < written[at + 4]; i++)
            {
                blocks += written[at + 5 + (2 * i)] == 1 ? 16 : 1;
            }

            Assert.True(written[at + 4] == 1 || blocks <= 10, $"{blocks} blocks in one scan");
        }

        using Raster<Rgb8> expected = Raster.Load<Rgb8>(source);
        using Raster<Rgb8> actual = Raster.Load<Rgb8>(written);
        for (int y = 0; y < expected.Height; y++)
        {
            Assert.Equal(expected.Row(y).ToArray(), actual.Row(y).ToArray());
        }
    }

    private static int IndexOfScan(byte[] data, int from)
    {
        int found = data.AsSpan(from).IndexOf([(byte)0xFF, JpegMarker.Sos]);
        return found < 0 ? -1 : from + found;
    }

    /// <summary>A 32 × 32 JPEG with luma sampled 4 × 4, a scan per component and a different level in every luma block.</summary>
    private static byte[] EighteenBlocks()
    {
        List<byte> file = [0xFF, JpegMarker.Soi];
        void Segment(byte marker, params byte[] body)
        {
            file.AddRange([0xFF, marker, (byte)((body.Length + 2) >> 8), (byte)(body.Length + 2)]);
            file.AddRange(body);
        }

        Segment(JpegMarker.Dqt, [0, .. Enumerable.Repeat((byte)8, 64)]);
        Segment(JpegMarker.Sof0, 8, 0, 32, 0, 32, 3, 1, 0x44, 0, 2, 0x11, 0, 3, 0x11, 0);

        // DC: categories 0 ("0") and 4 ("10"). AC: end of block only ("0").
        Segment(JpegMarker.Dht, [0x00, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 4]);
        Segment(JpegMarker.Dht, [0x10, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]);
        for (byte component = 1; component <= 3; component++)
        {
            Segment(JpegMarker.Sos, 1, component, 0, 0, 63, 0);
            string bits = component == 1 ? string.Concat(Enumerable.Repeat("10" + "1000" + "0", 16)) : "00";
            bits = bits.PadRight((bits.Length + 7) / 8 * 8, '1');
            for (int i = 0; i < bits.Length; i += 8)
            {
                byte value = Convert.ToByte(bits.Substring(i, 8), 2);
                file.Add(value);
                if (value == 0xFF)
                {
                    file.Add(0);
                }
            }
        }

        file.AddRange([0xFF, JpegMarker.Eoi]);
        return [.. file];
    }
}

using Egami.Formats.Jxl;

namespace Egami.Tests.Formats.Jxl;

/// <summary>
/// The decoder fills a one-block varblock's channel with its LF value instead of transforming it when the channel has no other
/// coefficient, which is only right if every one-block transform (I.9) turns that block into the value all over, bit for bit.
/// </summary>
public class JxlFlatBlockTests
{
    [Theory]
    [InlineData((int)JxlTransformType.Dct8)]
    [InlineData((int)JxlTransformType.Hornuss)]
    [InlineData((int)JxlTransformType.Dct2)]
    [InlineData((int)JxlTransformType.Dct4)]
    [InlineData((int)JxlTransformType.Dct4x8)]
    [InlineData((int)JxlTransformType.Dct8x4)]
    [InlineData((int)JxlTransformType.Afv0)]
    [InlineData((int)JxlTransformType.Afv1)]
    [InlineData((int)JxlTransformType.Afv2)]
    [InlineData((int)JxlTransformType.Afv3)]
    public void ABlockOfOneLowFrequencyValueTransformsToThatValue(int type)
    {
        const int stride = 16;
        float[] block = new float[stride * 8];
        uint seed = 5;
        for (int i = 0; i < 2000; i++)
        {
            seed = (seed * 1664525) + 1013904223;
            float value = ((int)seed / (float)int.MaxValue) * (i % 2 == 0 ? 1f : 0.001f);
            Array.Clear(block);
            block[0] = value;
            JxlDct.Inverse((JxlTransformType)type, block, 0, stride);
            for (int y = 0; y < 8; y++)
            {
                for (int x = 0; x < 8; x++)
                {
                    Assert.Equal(BitConverter.SingleToInt32Bits(value), BitConverter.SingleToInt32Bits(block[(y * stride) + x]));
                }
            }
        }
    }
}

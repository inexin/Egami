using System.Runtime.ExceptionServices;

namespace Egami.Formats.Extended.Tests.Pict;

/// <summary>A Graphics ('smc ') frame of many 8-color opcodes decodes on a thread with a small stack.</summary>
public class GraphicsStackTests
{
    [Fact]
    public void ManyOctetOpcodesNeedNoMoreStackThanOne()
    {
        const int Blocks = 10_000;
        var data = new byte[4 + (Blocks * 8)];
        for (int i = 0; i < Blocks; i++)
        {
            data[4 + (i * 8)] = 0xD0; // one block of the 8-color set that follows by number, set 0
        }

        var octets = new byte[GraphicsDecoder.OctetBytes];
        octets[0] = 7;
        var indices = new byte[Blocks * 16];
        ExceptionDispatchInfo? error = null;
        var thread = new Thread(
            () =>
            {
                try
                {
                    GraphicsDecoder.Decode(data, indices, new byte[GraphicsDecoder.PairBytes], new byte[GraphicsDecoder.QuadBytes], octets);
                }
                catch (CorruptDataException e)
                {
                    error = ExceptionDispatchInfo.Capture(e);
                }
            },
            maxStackSize: 256 * 1024);
        thread.Start();
        thread.Join();
        error?.Throw();
        Assert.Equal(7, indices[^1]);
    }
}

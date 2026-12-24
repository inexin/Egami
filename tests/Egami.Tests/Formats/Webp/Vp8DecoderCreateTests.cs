using System.Diagnostics.Tracing;

using Egami.Formats.Webp;

namespace Egami.Tests.Formats.Webp;

/// <summary>What the still decoder rents is given back when the frame header is refused.</summary>
public class Vp8DecoderCreateTests
{
    [Fact]
    public void ARefusedFrameHeaderGivesItsBuffersBack()
    {
        // A key frame of 1024×16 whose first partition leaves no room for the token partition sizes.
        byte[] data = new byte[80];
        data[0] = 0x10; // key frame, shown
        data[0] |= (byte)((70 & 7) << 5);
        data[1] = 70 >> 3;
        data[3] = 0x9D;
        data[4] = 0x01;
        data[5] = 0x2A;
        data[7] = 0x04;
        data[8] = 16;
        data.AsSpan(10).Fill(0xFF);

        using Rentals rentals = new();
        Assert.Throws<CorruptDataException>(() => Vp8Decoder.Create(data, 0, data.Length));

        Assert.True(rentals.Rented.Count >= 3, "the planes were not seen being rented");
        Assert.Empty(rentals.Outstanding);
    }

    /// <summary>The shared pool's rentals of 4 KB and more on the thread that made this.</summary>
    private sealed class Rentals : EventListener
    {
        private readonly int _thread = Environment.CurrentManagedThreadId;

        public List<int> Rented { get; } = [];

        public HashSet<int> Outstanding { get; } = [];

        protected override void OnEventSourceCreated(EventSource eventSource)
        {
            if (eventSource.Name == "System.Buffers.ArrayPoolEventSource")
            {
                EnableEvents(eventSource, EventLevel.Verbose);
            }
        }

        protected override void OnEventWritten(EventWrittenEventArgs eventData)
        {
            if (Environment.CurrentManagedThreadId != _thread || eventData.Payload is not [int id, int size, ..])
            {
                return;
            }

            if (eventData.EventName == "BufferRented" && size >= 4096)
            {
                Rented.Add(id);
                Outstanding.Add(id);
            }
            else if (eventData.EventName == "BufferReturned")
            {
                Outstanding.Remove(id);
            }
        }
    }
}

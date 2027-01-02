namespace Egami.Tests.Formats;

/// <summary>Cancels once its last byte is taken, so the token is set while the reader decodes what it has buffered.</summary>
internal sealed class CancelAtEndStream(byte[] data, CancellationTokenSource source) : MemoryStream(data, writable: false)
{
    public override bool CanSeek => false;

    public override int Read(byte[] buffer, int offset, int count) => Check(base.Read(buffer, offset, count));

    public override int Read(Span<byte> buffer) => Check(base.Read(buffer));

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => new(Check(base.Read(buffer.Span)));

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => Task.FromResult(Check(base.Read(buffer, offset, count)));

    private int Check(int read)
    {
        if (Position == Length)
        {
            source.Cancel();
        }

        return read;
    }
}

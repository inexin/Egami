using System.IO.Compression;

namespace Egami.Formats.Extended.OpenRaster;

/// <summary>
/// An OpenRaster file's ZIP entries, read by name into memory and never written to disk, each size checked against the
/// context's limits before its bytes are allocated.
/// </summary>
internal sealed class OraPackage : IDisposable
{
    private const int MaxEntries = 20_000;
    private readonly ZipArchive _archive;
    private readonly EgamiContext _context;

    private OraPackage(ZipArchive archive, EgamiContext context)
    {
        (_archive, _context) = (archive, context);
    }

    public static OraPackage Open(byte[] data, int length, EgamiContext context)
    {
        ZipArchive? archive = null;
        try
        {
            archive = new ZipArchive(new MemoryStream(data, 0, length, writable: false), ZipArchiveMode.Read);
            if (archive.Entries.Count > MaxEntries)
            {
                throw new CorruptDataException("OpenRaster", -1, $"the file has more than {MaxEntries} ZIP entries.");
            }
        }
        catch (InvalidDataException e)
        {
            archive?.Dispose();
            throw new CorruptDataException("OpenRaster", -1, $"the file is not a readable ZIP archive. {e.Message}");
        }
        catch
        {
            archive?.Dispose();
            throw;
        }

        return new OraPackage(archive, context);
    }

    /// <summary>Returns whether the file has the entry.</summary>
    public bool Has(string name) => _archive.GetEntry(name) is not null;

    /// <summary>Opens an entry to read it as it decompresses, or returns <see langword="null"/> when there is none.</summary>
    public Stream? Open(string name)
    {
        try
        {
            return _archive.GetEntry(name)?.Open() is Stream stream ? new EntryStream(stream, name) : null;
        }
        catch (InvalidDataException e)
        {
            throw Damaged(name, e);
        }
    }

    /// <summary>Returns an entry's bytes, at most <paramref name="max"/> of them, or <see langword="null"/> when there is none.</summary>
    public byte[]? Read(string name, long max)
    {
        if (_archive.GetEntry(name) is not ZipArchiveEntry entry)
        {
            return null;
        }

        long allowed = Math.Min(Math.Min(max, _context.Limits.MaxTotalBytes), Array.MaxLength);
        if (entry.Length > allowed)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), allowed, entry.Length);
        }

        try
        {
            using Stream stream = entry.Open();
            byte[] data = new byte[(int)entry.Length];
            stream.ReadExactly(data);
            return stream.ReadByte() < 0 ? data : throw new CorruptDataException("OpenRaster", -1, $"{name} is longer than its ZIP entry says.");
        }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException)
        {
            throw Damaged(name, e);
        }
    }

    public void Dispose() => _archive.Dispose();

    private static CorruptDataException Damaged(string name, Exception e) => new("OpenRaster", -1, $"{name} cannot be decompressed. {e.Message}");

    /// <summary>An entry's stream, whose damage surfaces only as it is read: reported as <see cref="CorruptDataException"/>.</summary>
    private sealed class EntryStream(Stream inner, string name) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            try
            {
                return inner.Read(buffer);
            }
            catch (InvalidDataException e)
            {
                throw Damaged(name, e);
            }
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}

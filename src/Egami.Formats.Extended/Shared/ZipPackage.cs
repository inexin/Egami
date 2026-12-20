using System.Buffers;
using System.IO.Compression;

namespace Egami.Formats.Extended.Shared;

/// <summary>
/// A layered file's ZIP entries (OpenRaster, Krita), read by name into memory and never written to disk, each size checked against the
/// context's limits before its bytes are allocated.
/// </summary>
internal sealed class ZipPackage : IDisposable
{
    private const int MaxEntries = 20_000;
    private readonly ZipArchive _archive;
    private readonly EgamiContext _context;
    private readonly string _format;

    private ZipPackage(ZipArchive archive, EgamiContext context, string format)
    {
        (_archive, _context, _format) = (archive, context, format);
    }

    public static ZipPackage Open(byte[] data, int length, EgamiContext context, string format)
    {
        ZipArchive? archive = null;
        try
        {
            archive = new ZipArchive(new MemoryStream(data, 0, length, writable: false), ZipArchiveMode.Read);
            if (archive.Entries.Count > MaxEntries)
            {
                throw new CorruptDataException(format, -1, $"the file has more than {MaxEntries} ZIP entries.");
            }
        }
        catch (InvalidDataException e)
        {
            archive?.Dispose();
            throw new CorruptDataException(format, -1, $"the file is not a readable ZIP archive. {e.Message}");
        }
        catch
        {
            archive?.Dispose();
            throw;
        }

        return new ZipPackage(archive, context, format);
    }

    /// <summary>Gets the names of the entries.</summary>
    public IEnumerable<string> Names => _archive.Entries.Select(e => e.FullName);

    /// <summary>Returns whether the file has the entry.</summary>
    public bool Has(string name) => _archive.GetEntry(name) is not null;

    /// <summary>Opens an entry to read it as it decompresses, or returns <see langword="null"/> when there is none.</summary>
    public Stream? Open(string name)
    {
        try
        {
            return _archive.GetEntry(name)?.Open() is Stream stream ? new EntryStream(stream, name, _format) : null;
        }
        catch (InvalidDataException e)
        {
            throw Damaged(_format, name, e);
        }
    }

    /// <summary>Returns an entry's bytes, at most <paramref name="max"/> of them, or <see langword="null"/> when there is none.</summary>
    public byte[]? Read(string name, long max) =>
        _archive.GetEntry(name) is ZipArchiveEntry entry ? Read(entry, max, pooled: false) : null;

    /// <summary>
    /// <see cref="Read(string, long)"/> into an array from <see cref="ArrayPool{T}.Shared"/>, which the caller returns; the
    /// entry's bytes are the first <paramref name="length"/> of it.
    /// </summary>
    public byte[]? Rent(string name, long max, out int length)
    {
        length = 0;
        if (_archive.GetEntry(name) is not ZipArchiveEntry entry)
        {
            return null;
        }

        byte[] data = Read(entry, max, pooled: true);
        length = (int)entry.Length;
        return data;
    }

    private byte[] Read(ZipArchiveEntry entry, long max, bool pooled)
    {
        string name = entry.FullName;
        long allowed = Math.Min(Math.Min(max, _context.Limits.MaxTotalBytes), Array.MaxLength);
        if (entry.Length > allowed)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), allowed, entry.Length);
        }

        int length = (int)entry.Length;
        byte[] data = pooled ? ArrayPool<byte>.Shared.Rent(length) : new byte[length];
        bool read = false;
        try
        {
            using Stream stream = entry.Open();
            stream.ReadExactly(data, 0, length);
            read = stream.ReadByte() < 0;
            return read ? data : throw new CorruptDataException(_format, -1, $"{name} is longer than its ZIP entry says.");
        }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException)
        {
            throw Damaged(_format, name, e);
        }
        finally
        {
            if (!read && pooled)
            {
                ArrayPool<byte>.Shared.Return(data);
            }
        }
    }

    public void Dispose() => _archive.Dispose();

    private static CorruptDataException Damaged(string format, string name, Exception e) => new(format, -1, $"{name} cannot be decompressed. {e.Message}");

    /// <summary>An entry's stream, whose damage surfaces only as it is read: reported as <see cref="CorruptDataException"/>.</summary>
    private sealed class EntryStream(Stream inner, string name, string format) : Stream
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
                throw Damaged(format, name, e);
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

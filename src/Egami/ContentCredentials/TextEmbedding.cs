namespace Egami.ContentCredentials;

/// <summary>
/// Something put into a text file: the bytes of <see cref="Before"/>, then the manifest store as Base64 if <see cref="Store"/>, then
/// the bytes of <see cref="After"/>. All of it is hashed but the Base64 text.
/// </summary>
internal readonly record struct TextEdit(long At, byte[] Before, bool Store = false, byte[]? After = null);

/// <summary>
/// A manifest store in a text file as Base64 (C2PA A.3.3): the file is the source with ranges taken out and the edits put in at
/// positions of the source. The hard binding leaves out the Base64 text only (16.3.1).
/// </summary>
internal sealed class TextEmbedding : StoreEmbedding
{
    private readonly List<(long Offset, long Length)> _kept;
    private readonly IReadOnlyList<TextEdit> _edits;

    internal TextEmbedding(long length, IEnumerable<(long Offset, long Length)> removed, IReadOnlyList<TextEdit> edits)
        : base(length)
    {
        _kept = Kept(length, removed);
        _edits = [.. edits.OrderBy(e => e.At)];
    }

    internal override long WrappedLength(int storeLength) => ((storeLength + 2L) / 3) * 4;

    internal override IReadOnlyList<Part> Parts(int storeLength)
    {
        List<Part> parts = [];
        long position = 0;
        foreach (TextEdit edit in _edits)
        {
            AddKept(parts, position, edit.At);
            position = edit.At;
            parts.Add(Part.Inline(edit.Before));
            if (edit.Store)
            {
                parts.Add(Part.Wrapped(WrappedLength(storeLength)));
            }

            if (edit.After is not null)
            {
                parts.Add(Part.Inline(edit.After));
            }
        }

        AddKept(parts, position, SourceLength);
        return parts;
    }

    private protected override void WriteWrapped(Stream destination, ReadOnlySpan<byte> store)
    {
        Span<byte> text = stackalloc byte[4096];
        // 3072 bytes of the store make 4096 of text, with no break to put in the Base64.
        for (int at = 0; at < store.Length; at += 3072)
        {
            ReadOnlySpan<byte> piece = store.Slice(at, Math.Min(3072, store.Length - at));
            System.Buffers.Text.Base64.EncodeToUtf8(piece, text, out _, out int written);
            destination.Write(text[..written]);
        }
    }

    // The parts of the source between two positions that are not taken out.
    private void AddKept(List<Part> parts, long from, long to)
    {
        foreach ((long offset, long length) in _kept)
        {
            long start = Math.Max(offset, from);
            long end = Math.Min(offset + length, to);
            if (end > start)
            {
                parts.Add(Part.Of(start, end - start));
            }
        }
    }
}

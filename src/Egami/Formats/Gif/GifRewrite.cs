using System.Globalization;
using System.Text;

using Egami.Metadata;

namespace Egami.Formats.Gif;

/// <summary>
/// Rewrites a GIF's metadata extensions (GIF89a specification): comments, the XMP application extension (XMP specification part 3)
/// and the ICCRGBG1012 one. Everything else, the frames among it, is copied byte for byte. GIF holds no EXIF, IPTC or resolution.
/// </summary>
internal sealed class GifRewrite : RangeRewrite
{
    private const byte ExtensionIntroducer = 0x21;
    private const byte ImageSeparator = 0x2C;
    private const byte Trailer = 0x3B;
    private const byte ControlLabel = 0xF9;
    private const byte CommentLabel = 0xFE;
    private const byte PlainTextLabel = 0x01;
    private const byte ApplicationLabel = 0xFF;

    private const string XmpId = "XMP DataXMP";
    private const string IccId = "ICCRGBG1012";

    private readonly List<Block> _blocks = [];
    private readonly long _start;
    private readonly long _end;

    private GifRewrite(EgamiInput input, RasterMetadata metadata)
        : base(input, metadata)
    {
        // The blocks after the header, the screen descriptor and the global color table.
        int packed = ByteAt(10);
        _start = Math.Min(SourceLength, 13 + ColorTable(packed));
        long at = _start;
        Span<byte> identifier = stackalloc byte[255];
        while (at < SourceLength)
        {
            int introducer = ByteAt(at);
            Kind kind = Kind.Other;
            long next;
            if (introducer == ExtensionIntroducer)
            {
                int label = ByteAt(at + 1);
                long data = at + 2;
                if (label == ApplicationLabel)
                {
                    int size = Math.Max(0, ByteAt(data));
                    string name = TryPeek(data + 1, identifier[..size]) ? Encoding.ASCII.GetString(identifier[..size]) : string.Empty;
                    kind = name == XmpId ? Kind.Xmp : name == IccId ? Kind.Icc
                        : name.StartsWith("C2PA", StringComparison.Ordinal) ? Kind.ContentCredentials : Kind.Other;
                    data += 1 + size;
                }
                else
                {
                    kind = label switch { CommentLabel => Kind.Comment, ControlLabel or PlainTextLabel => Kind.Graphic, _ => Kind.Other };
                }

                next = SkipSubBlocks(data);
            }
            else if (introducer == ImageSeparator)
            {
                // The descriptor, a local color table, the LZW minimum code size and the data.
                kind = Kind.Graphic;
                next = SkipSubBlocks(at + 10 + ColorTable(ByteAt(at + 9)) + 1);
            }
            else
            {
                if (introducer == Trailer)
                {
                    _blocks.Add(new Block(Kind.Trailer, at, 1));
                    at++;
                }

                break;
            }

            _blocks.Add(new Block(kind, at, next - at));
            at = next;
        }

        _end = at;

        static long ColorTable(int packed) => packed >= 0 && (packed & 0x80) != 0 ? 3 * (2 << (packed & 7)) : 0;
    }

    private enum Kind
    {
        Other,
        Comment,
        Xmp,
        Icc,
        ContentCredentials,

        // A graphic control extension, plain text or an image: metadata goes before the first.
        Graphic,
        Trailer,
    }

    internal override MetadataBlocks Supported => MetadataBlocks.Xmp | MetadataBlocks.Icc | MetadataBlocks.Text;

    private readonly record struct Block(Kind Kind, long Offset, long Length);

    internal static GifRewrite Open(EgamiInput input, ReaderOptions options) => new(input, GifReader.Instance.ReadMetadata(input, options));

    internal override (long Before, long After) Write(Stream destination, RasterMetadata target, MetadataBlocks changed, WarningList warnings)
    {
        bool Has(MetadataBlocks block) => (changed & block) != 0;
        Dictionary<int, byte[]> replaced = [];
        List<byte[]> added = [];

        // Drops the blocks of a kind and puts the new one in the first's place.
        void Replace(Kind kind, byte[] block)
        {
            bool placed = block.Length == 0;
            for (int i = 0; i < _blocks.Count; i++)
            {
                if (_blocks[i].Kind == kind)
                {
                    replaced[i] = placed ? [] : block;
                    placed = true;
                }
            }

            if (!placed)
            {
                added.Add(block);
            }
        }

        if (Has(MetadataBlocks.Text))
        {
            ReplaceComments(target.Text, replaced, added, warnings);
        }

        if (Has(MetadataBlocks.Xmp))
        {
            Replace(Kind.Xmp, XmpBlock(target.Xmp.Span));
        }

        if (Has(MetadataBlocks.Icc))
        {
            Replace(Kind.Icc, target.IccProfile.IsEmpty ? [] : Application(IccId, SubBlocks(target.IccProfile.Span)));
        }

        if (RemoveContentCredentials)
        {
            for (int i = 0; i < _blocks.Count; i++)
            {
                if (_blocks[i].Kind == Kind.ContentCredentials)
                {
                    replaced[i] = [];
                    RemovedContentCredentials = true;
                }
            }
        }

        List<Part> output = [];
        bool extensions = added.Count > 0 || replaced.Values.Any(b => b.Length > 0);
        Span<byte> version = stackalloc byte[6];
        if (extensions && TryPeek(0, version) && version.SequenceEqual("GIF87a"u8))
        {
            // Extensions came with 89a.
            output.Add(Part.New("GIF89a"u8.ToArray()));
            output.Add(Part.Source(6, _start - 6));
        }
        else
        {
            output.Add(Part.Source(0, _start));
        }

        int insert = _blocks.FindIndex(b => b.Kind is Kind.Graphic or Kind.Trailer);
        insert = insert < 0 ? _blocks.Count : insert;
        for (int i = 0; i <= _blocks.Count; i++)
        {
            if (i == insert)
            {
                output.AddRange(added.Select(b => Part.New(b)));
            }

            if (i == _blocks.Count)
            {
                break;
            }

            if (!replaced.TryGetValue(i, out byte[]? block))
            {
                output.Add(Part.Source(_blocks[i].Offset, _blocks[i].Length));
            }
            else if (block.Length > 0)
            {
                output.Add(Part.New(block));
            }
        }

        if (_end < SourceLength)
        {
            output.Add(Part.Source(_end, SourceLength - _end));
        }

        if (changed != MetadataBlocks.None)
        {
            WarnOfStaleData(target, changed, _blocks.Exists(b => b.Kind == Kind.ContentCredentials), otherImages: false, warnings);
        }

        return (SourceLength, WriteParts(destination, output));
    }

    private static byte[] XmpBlock(ReadOnlySpan<byte> packet)
    {
        if (packet.IsEmpty)
        {
            return [];
        }

        // The packet's bytes are read as sub-block lengths, so a zero byte would end the block early.
        if (packet.Contains((byte)0))
        {
            throw new InvalidOperationException("A GIF holds XMP as UTF-8 without zero bytes; this packet has one.");
        }

        // The packet raw, then the "magic trailer": 1, 255 down to 0, and the block terminator.
        byte[] data = new byte[packet.Length + 258];
        packet.CopyTo(data);
        data[packet.Length] = 1;
        for (int i = 0; i < 256; i++)
        {
            data[packet.Length + 1 + i] = (byte)(255 - i);
        }

        return Application(XmpId, data);
    }

    private static byte[] Application(string identifier, byte[] data) =>
        [ExtensionIntroducer, ApplicationLabel, 11, .. Encoding.ASCII.GetBytes(identifier), .. data];

    // Data in sub-blocks of up to 255 bytes, each after its length, and the zero length that ends them.
    private static byte[] SubBlocks(ReadOnlySpan<byte> data)
    {
        byte[] blocks = new byte[data.Length + ((data.Length + 254) / 255) + 1];
        for (int at = 0; !data.IsEmpty;)
        {
            int size = Math.Min(255, data.Length);
            blocks[at++] = (byte)size;
            data[..size].CopyTo(blocks.AsSpan(at));
            at += size;
            data = data[size..];
        }

        return blocks;
    }

    private long SkipSubBlocks(long at)
    {
        while (true)
        {
            int size = ByteAt(at);
            if (size < 0)
            {
                return SourceLength;
            }

            at += 1 + size;
            if (size == 0)
            {
                return Math.Min(at, SourceLength);
            }
        }
    }

    private string Comment(Block block)
    {
        using MemoryStream text = new();
        long at = block.Offset + 2;
        long end = block.Offset + block.Length;
        while (at < end && ByteAt(at) is int size and > 0)
        {
            long count = Math.Min(size, end - at - 1);
            text.Write(ReadRange(at + 1, count));
            at += 1 + size;
        }

        return GifReader.DecodeText(text.GetBuffer().AsSpan(0, (int)text.Length));
    }

    // A comment that stays keeps its bytes; a changed one takes an old one's place.
    private void ReplaceComments(IList<TextEntry> text, Dictionary<int, byte[]> replaced, List<byte[]> added, WarningList warnings)
    {
        List<string?> wanted = [];
        foreach (TextEntry entry in text)
        {
            if (entry.Key == "Comment")
            {
                wanted.Add(entry.Value);
            }
            else
            {
                warnings.Add("Metadata.TextNotStored", string.Create(CultureInfo.InvariantCulture, $"GIF holds only comments, so the text entry '{entry.Key}' was not stored."));
            }
        }

        List<int> unmatched = [];
        for (int i = 0; i < _blocks.Count; i++)
        {
            if (_blocks[i].Kind != Kind.Comment)
            {
                continue;
            }

            int same = wanted.IndexOf(Comment(_blocks[i]));
            if (same >= 0)
            {
                wanted[same] = null;
            }
            else
            {
                unmatched.Add(i);
            }
        }

        Queue<byte[]> fresh = new(wanted.OfType<string>().Select(w => (byte[])[ExtensionIntroducer, CommentLabel, .. SubBlocks(Encoding.UTF8.GetBytes(w))]));
        foreach (int i in unmatched)
        {
            replaced[i] = fresh.TryDequeue(out byte[]? block) ? block : [];
        }

        added.AddRange(fresh);
    }
}

using Egami.Metadata;

namespace Egami.Formats.Tiff;

/// <summary>
/// An open TIFF file: its source, header and chain of IFDs, read once. Pages are found by walking the chain, which reads only
/// each IFD's entries, never pixels.
/// </summary>
internal sealed class TiffContainer : IDisposable
{
    private readonly List<TiffIfd> _chain = [];

    private TiffContainer(TiffSource source, TiffFile file, bool strict)
    {
        Source = source;
        File = file;
        Strict = strict;
    }

    public TiffSource Source { get; }

    public TiffFile File { get; }

    public bool Strict { get; }

    /// <summary>Gets every IFD of the main chain, in order.</summary>
    public IReadOnlyList<TiffIfd> Chain => _chain;

    /// <summary>Gets whether the file declares itself a Cloud Optimized GeoTIFF and its IFDs bear it out; see <see cref="TiffCogCheck.Declared"/>.</summary>
    public bool CloudOptimized => _cloudOptimized ??= TiffCogCheck.Declared(this);

    private bool? _cloudOptimized;

    /// <summary>Gets the warnings walking the chain gave.</summary>
    public WarningList Warnings { get; } = new();

    /// <summary>Opens the file and walks its chain of IFDs, checking each offset against the file and against a loop.</summary>
    public static TiffContainer Open(EgamiInput input, ReaderOptions options)
    {
        TiffSource source = TiffSource.Open(input);
        try
        {
            bool strict = options.Recovery == RecoveryMode.Strict;
            TiffContainer image = new(source, TiffFile.Open(source, input), strict);
            image.Walk();
            return image;
        }
        catch
        {
            source.Dispose();
            throw;
        }
    }

    private void Walk()
    {
        HashSet<long> seen = [];
        long offset = File.FirstIfd;
        long limit = File.Input.Limits.MaxFrames;
        long declared = 0;
        while (offset != 0)
        {
            if (!seen.Add(offset))
            {
                Problem("Tiff.IfdLoop", offset, $"The IFD chain loops back to {offset}; it was read up to there.");
                return;
            }

            if (offset < 0 || offset > Source.Length - (File.Big ? 8 : 2))
            {
                if (_chain.Count == 0)
                {
                    throw File.OutOfFile(offset, $"The IFD at {offset} lies outside the {Source.Length}-byte file.");
                }

                Problem("Tiff.IfdOutside", offset, $"The next IFD at {offset} lies outside the file; the pages before it were read.");
                return;
            }

            if (_chain.Count + 1 > limit)
            {
                File.Input.CheckFrameCount(_chain.Count + 1L);
            }

            TiffIfd ifd;
            try
            {
                ifd = File.ReadIfd(offset);
            }
            catch (CorruptDataException) when (!Strict && _chain.Count > 0)
            {
                Warnings.Add("Tiff.IfdDamaged", $"The IFD at {offset} is damaged; the pages before it were read.", offset);
                return;
            }

            // The chain's directories do not share bytes in a sound file, so together they are no longer than it (with room for
            // one that runs past an end).
            declared += ifd.Length;
            if (declared > Source.Length + 65536)
            {
                Problem("Tiff.IfdOverlap", offset, $"The IFD at {offset} overlaps others, together longer than the file; the pages before it were read.");
                return;
            }

            _chain.Add(ifd);
            offset = ifd.Next;
        }
    }

    private void Problem(string id, long offset, string problem)
    {
        if (Strict)
        {
            throw File.Input.Corrupt(offset, problem);
        }

        Warnings.Add(id, problem, offset);
    }

    /// <summary>
    /// Returns whether an IFD of the main chain only holds Content Credentials (C2PA tag 0xCD41, and no image): a directory of its
    /// own at the end of the chain, where a file of several pages keeps its manifest store. It is no page.
    /// </summary>
    private bool IsCredentialsOnly(int index)
    {
        TiffIfd ifd = _chain[index];
        return ifd.Has(0xCD41) && !ifd.Has(TiffTags.ImageWidth) && !ifd.Has(TiffTags.ImageLength);
    }

    /// <summary>Returns whether an IFD of the main chain is a full-resolution page: not reduced, not a transparency mask.</summary>
    public bool IsFullPage(int index)
    {
        if (IsCredentialsOnly(index))
        {
            return false;
        }

        (uint subfile, int photometric) = TiffPage.Kind(File, _chain[index]);
        return (subfile & 5) == 0 && photometric != 4;
    }

    /// <summary>Gets the chain indexes of the full-resolution pages.</summary>
    public List<int> FullPages()
    {
        List<int> pages = [];
        for (int i = 0; i < _chain.Count; i++)
        {
            if (IsFullPage(i))
            {
                pages.Add(i);
            }
        }

        return pages;
    }

    /// <summary>
    /// Returns the chain index of the page Load reads: <see cref="TiffReaderOptions.Page"/> among the full-resolution pages, the
    /// first by default, or the first IFD when the file has no full-resolution page.
    /// </summary>
    public (int Chain, int Sub) PageToLoad(ReaderOptions options)
    {
        if (options is TiffReaderOptions { Directory: (int chain, int sub) } && chain >= 0 && chain < _chain.Count)
        {
            return (chain, sub);
        }

        List<int> pages = FullPages();
        int wanted = (options as TiffReaderOptions)?.Page ?? 0;
        if (wanted < 0 || (pages.Count > 0 && wanted >= pages.Count) || (pages.Count == 0 && wanted > 0))
        {
            throw new ArgumentOutOfRangeException(nameof(options), wanted, $"TIFF: the file has {pages.Count} full-resolution page{(pages.Count == 1 ? string.Empty : "s")}.");
        }

        return (pages.Count > 0 ? pages[wanted] : 0, -1);
    }

    /// <summary>
    /// Returns every directory LoadAll reads, in order: each full-resolution page, and with <see cref="TiffReaderOptions.IncludeReducedPages"/>
    /// the reduced-resolution pages and each page's SubIFDs after it. Transparency masks are never images.
    /// </summary>
    public List<(int Chain, int Sub)> Images(ReaderOptions options)
    {
        bool reduced = options is TiffReaderOptions { IncludeReducedPages: true };
        List<(int, int)> images = [];
        for (int i = 0; i < _chain.Count; i++)
        {
            if (IsCredentialsOnly(i))
            {
                continue;
            }

            (uint subfile, int photometric) = TiffPage.Kind(File, _chain[i]);
            if ((subfile & 4) != 0 || photometric == 4)
            {
                continue;
            }

            if ((subfile & 1) == 0 || reduced)
            {
                images.Add((i, -1));
            }

            if (reduced)
            {
                // The tag is read once for the page: many pages may name one long array, so the images are counted as they come.
                int subs = SubIfdOffsets(i).Length;
                for (int s = 0; s < subs; s++)
                {
                    images.Add((i, s));
                }

                File.Input.CheckFrameCount(images.Count);
            }
        }

        if (images.Count == 0 && _chain.Count > 0)
        {
            images.Add((0, -1));
        }

        return images;
    }

    /// <summary>Reads a page's description: a main-chain IFD, or one of its SubIFDs.</summary>
    public TiffPage Page(int index, int sub = -1)
    {
        TiffIfd ifd = _chain[index];
        if (sub >= 0)
        {
            ifd = File.ReadIfd(SubIfdOffsets(index)[sub]);
        }

        return TiffPage.Read(File, ifd, index, sub, Strict);
    }

    /// <summary>
    /// Returns the reduced-resolution page that serves a reduced decode of <paramref name="page"/>, when the file has a pyramid:
    /// SubIFDs of the page, or reduced pages right after it in the chain, of exactly ceil(size / 2^k) for k = 1, 2 and so on, or of
    /// floor(size / 2^k) (at least 1), as GDAL's COG driver and Egami's own COGs size them, with the page's pixel type. 2.2's plan
    /// then picks the largest power of two the minimum size allows, and the box average does the rest; a level one pixel short of
    /// ceil(size / 2^k) repeats its last column or row (see <see cref="TiffRows{TNatural}"/>). Returns <see langword="null"/> when
    /// no level is used.
    /// </summary>
    public (TiffPage Level, Pyramid Pyramid)? PyramidFor(TiffPage page, ReaderOptions options)
    {
        Dictionary<int, TiffPage> levels = [];
        void Consider(Func<TiffPage> read)
        {
            try
            {
                TiffPage level = read();

                // A transparency mask is no smaller copy of the picture, whatever its size.
                if (level.Natural != page.Natural || (level.IsMask && !page.IsMask))
                {
                    return;
                }

                // Sizes rounded up first, then rounded down: a 1-pixel level of a 3-pixel page is ceil(3 / 4), not floor(3 / 2).
                foreach (bool up in (ReadOnlySpan<bool>)[true, false])
                {
                    for (int k = 2; k <= 1 << 16; k *= 2)
                    {
                        if (level.Width == Reduced(page.Width, k, up) && level.Height == Reduced(page.Height, k, up))
                        {
                            levels.TryAdd(k, level);
                            return;
                        }
                    }
                }
            }
            catch (Exception e) when (e is CorruptDataException or NotSupportedException)
            {
                // A damaged or unsupported level is simply not used.
            }
        }

        int subs = Math.Min(SubIfdOffsets(page.Index).Length, 32);
        for (int s = 0; s < subs; s++)
        {
            int sub = s;
            Consider(() => Page(page.Index, sub));
        }

        for (int i = page.Index + 1; i < _chain.Count && !IsFullPage(i); i++)
        {
            int index = i;
            if ((TiffPage.Kind(File, _chain[i]).SubfileType & 1) != 0)
            {
                Consider(() => Page(index));
            }
        }

        int max = 1;
        while (levels.ContainsKey(max * 2))
        {
            max *= 2;
        }

        if (max == 1)
        {
            return null;
        }

        Streaming.ReadPlan plan = Streaming.ReadPlan.Create(page.Width, page.Height, options.Region, options.MinimumSize, max);
        return plan.NativeScale > 1 ? (levels[plan.NativeScale], new Pyramid(page.Width, page.Height, plan.NativeScale, max, page)) : null;
    }

    /// <summary>Returns a side reduced by <paramref name="k"/>, rounded up, or rounded down to at least 1.</summary>
    private static int Reduced(int size, int k, bool up) => up ? (size + k - 1) / k : Math.Max(1, size / k);

    /// <summary>Returns the offsets of a page's SubIFDs that lie inside the file.</summary>
    public long[] SubIfdOffsets(int index)
    {
        if (!_chain[index].TryGet(TiffTags.SubIfds, out TiffEntry entry) || entry.ValueAt < 0)
        {
            return [];
        }

        ulong[] values = File.Integers(entry, 1024);
        return [.. values.Where(v => v > 0 && v < (ulong)Source.Length).Select(v => (long)v)];
    }

    /// <summary>Builds the metadata of a page: format details, resolution, ICC, XMP, IPTC, EXIF and the warnings so far.</summary>
    public RasterMetadata Metadata(TiffPage page, ReaderOptions options)
    {
        RasterMetadata metadata = new() { FormatName = TiffFormat.Info.Name };
        TiffMetadata.Read(this, page, metadata, options);
        metadata.WarningList.AddRange(Warnings);
        metadata.WarningList.AddRange(page.Warnings, page.Index);

        return metadata;
    }

    public void Dispose()
    {
        Source.Dispose();
    }
}

using Egami.Quantization;

namespace Egami.Formats.Tiff;

/// <summary>The rows of a palette page as its indices.</summary>
internal interface ITiffIndexRows : IDisposable
{
    /// <summary>Gets the page's metadata, complete once every row is read and the page ended.</summary>
    Metadata.RasterMetadata Metadata { get; }

    /// <summary>Reads the indices of row <paramref name="y"/>, one a byte.</summary>
    void ReadIndexRow(int y, Span<byte> indices);

    /// <summary>Ends the page, noting its short strips or tiles.</summary>
    void EndFrame();
}

internal sealed partial class TiffRows<TNatural> : ITiffIndexRows
{
    /// <summary>
    /// Reads a row of a one-sample page of 8 bits or fewer whose units are not image streams of their own: the units ReadRow
    /// decodes, unpacked rather than converted.
    /// </summary>
    public void ReadIndexRow(int y, Span<byte> indices)
    {
        _input.CancellationToken.ThrowIfCancellationRequested();
        TiffPage page = _page;
        int band = y / page.UnitHeight;
        if (band != _bandIndex)
        {
            Load(band);
        }

        int r = y - (band * page.UnitHeight);
        int rowBytes = (int)page.UnitRowBytes;
        Span<byte> raw = _raw is null ? default : _raw.Memory.Span;
        for (int col = 0; col < page.Across; col++)
        {
            if (!_done[col])
            {
                DecodeColumn(band, col);
            }

            ReadOnlySpan<byte> source;
            if (page.Planar)
            {
                TiffConvert.Interleave(page, raw[(col * _unitBytes)..], (long)_unitBytes * page.Across, r * rowBytes, page.UnitWidth, _chunky);
                source = _chunky;
            }
            else if (_inPlace)
            {
                source = InPlaceRow(col, r, rowBytes);
            }
            else
            {
                source = raw.Slice((col * _unitBytes) + (r * rowBytes), rowBytes);
            }

            int x0 = col * page.UnitWidth;
            IndexedImage.Unpack(source, page.Bits, 0, indices.Slice(x0, Math.Min(page.UnitWidth, page.Width - x0)));
        }
    }
}

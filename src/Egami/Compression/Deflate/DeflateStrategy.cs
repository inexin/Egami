namespace Egami.Compression;

/// <summary>How a <see cref="DeflateCompressor"/> finds what goes in its blocks.</summary>
internal enum DeflateStrategy
{
    /// <summary>libdeflate's parser for the level.</summary>
    Standard,

    /// <summary>Matches of one repeated byte only, after fdeflate's run-length parser.</summary>
    RunLength,

    /// <summary>Literals only: Huffman coding with no matches.</summary>
    HuffmanOnly,
}

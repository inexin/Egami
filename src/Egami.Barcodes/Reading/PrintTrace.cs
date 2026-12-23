namespace Egami.Barcodes.Reading;

/// <summary>What the print check of a 2D symbol needs from its decoder beyond the text; reading passes none.</summary>
internal sealed class PrintTrace
{
    /// <summary>The symbol as it should be, its modules row by row (without the quiet zone).</summary>
    public bool[] Dark { get; set; } = [];

    /// <summary>The error correction blocks.</summary>
    public List<PrintBlock> Blocks { get; } = [];
}

/// <summary>
/// One error correction block: the modules of its codewords (eight a codeword, y · width + x, -1 where a codeword is
/// shorter), how many of its codewords are check codewords and how many codewords were wrong.
/// </summary>
internal sealed record class PrintBlock(int[] Modules, int CheckCount, int Errors);

namespace Egami.Barcodes;

/// <summary>How <see cref="Barcode.MicroPdf417(string, MicroPdf417Options?)"/> makes a symbol.</summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Barcodes.cs" region="barcode-micro-pdf417"/>
/// </example>
public sealed record class MicroPdf417Options
{
    /// <summary>Gets the defaults: the size chosen from the amount of data.</summary>
    public static MicroPdf417Options Default { get; } = new();

    /// <summary>
    /// Gets the number of data columns, 1 to 4, or <see langword="null"/>, the default, for a size chosen from the amount of data
    /// (as zint chooses it). With columns set, the symbol has the fewest rows of that many columns that hold the data.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not 1 to 4.</exception>
    public int? Columns
    {
        get;
        init => field = value is null or (>= 1 and <= 4) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The columns must be 1 to 4.");
    }
}

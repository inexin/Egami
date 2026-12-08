using System.ComponentModel;
using System.Globalization;

namespace Egami.SystemDrawing.Printing;

using Point = System.Drawing.Point;
using Size = System.Drawing.Size;

/// <summary>A paper size, in hundredths of an inch. Only a <see cref="PaperKind.Custom"/> size can change its name and size.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="printing-settings"/>
/// </example>
public class PaperSize
{
    private int _width;
    private int _height;
    private string _name;
    private int _exactWidth;
    private int _exactHeight;

    /// <summary>Initializes a new instance of the <see cref="PaperSize"/> class: a custom size of 0 × 0 with no name.</summary>
    public PaperSize()
    {
        _name = string.Empty;
    }

    /// <summary>Initializes a new instance of the <see cref="PaperSize"/> class: a custom size.</summary>
    /// <param name="name">The paper's name; null is kept as empty.</param>
    /// <param name="width">The width, in hundredths of an inch.</param>
    /// <param name="height">The height, in hundredths of an inch.</param>
    public PaperSize(string name, int width, int height)
    {
        _name = name ?? string.Empty;
        _width = width;
        _height = height;
    }

    /// <summary>Initializes a new instance of the <see cref="PaperSize"/> class: a printer's size of a kind.</summary>
    /// <param name="rawKind">The Windows paper number.</param>
    /// <param name="name">The name.</param>
    /// <param name="width">The width, in hundredths of an inch.</param>
    /// <param name="height">The height, in hundredths of an inch.</param>
    /// <param name="exactWidth">The exact width of a metric paper in tenths of a millimeter, or 0 for none.</param>
    /// <param name="exactHeight">The exact height of a metric paper in tenths of a millimeter, or 0 for none.</param>
    internal PaperSize(int rawKind, string name, int width, int height, int exactWidth = 0, int exactHeight = 0)
        : this(name, width, height)
    {
        RawKind = rawKind;
        _exactWidth = exactWidth;
        _exactHeight = exactHeight;
    }

    /// <summary>Gets the kind of paper, from <see cref="RawKind"/>: one of Windows' standard sizes, or Custom.</summary>
    public PaperKind Kind => RawKind <= (int)PaperKind.PrcEnvelopeNumber10Rotated ? (PaperKind)RawKind : PaperKind.Custom;

    /// <summary>Gets or sets the Windows paper number; numbers past the standard sizes are custom.</summary>
    public int RawKind { get; set; }

    /// <summary>Gets or sets the width, in hundredths of an inch.</summary>
    /// <exception cref="ArgumentException">The paper is not a custom size.</exception>
    public int Width
    {
        get => _width;
        set
        {
            _width = Custom(value);
            _exactWidth = 0;
        }
    }

    /// <summary>Gets or sets the height, in hundredths of an inch.</summary>
    /// <exception cref="ArgumentException">The paper is not a custom size.</exception>
    public int Height
    {
        get => _height;
        set
        {
            _height = Custom(value);
            _exactHeight = 0;
        }
    }

    /// <summary>Gets or sets the paper's name.</summary>
    /// <exception cref="ArgumentException">The paper is not a custom size.</exception>
    public string PaperName
    {
        get => _name;
        set => _name = Custom(value);
    }

    /// <summary>Returns the size as System.Drawing writes it.</summary>
    /// <returns>The text, such as <c>[PaperSize A4 Kind=A4 Height=1169 Width=827]</c>.</returns>
    public override string ToString() => string.Create(CultureInfo.CurrentCulture, $"[PaperSize {_name} Kind={Kind} Height={_height} Width={_width}]");

    /// <summary>Gets the width in inches: exact for a metric paper, which the hundredths only round.</summary>
    internal double WidthInches => _exactWidth > 0 ? _exactWidth / 254.0 : Metric(0) is int mm and > 0 ? mm / 25.4 : _width / 100.0;

    /// <summary>Gets the height in inches: exact for a metric paper, which the hundredths only round.</summary>
    internal double HeightInches => _exactHeight > 0 ? _exactHeight / 254.0 : Metric(1) is int mm and > 0 ? mm / 25.4 : _height / 100.0;

    /// <summary>A copy, for settings that hand out their own.</summary>
    internal PaperSize Copy() => (PaperSize)MemberwiseClone();

    /// <summary>
    /// The width (0) or height (1) in millimeters of Windows' standard metric papers, by paper number, 0 for the others: GDI
    /// sizes a printer's page from the millimeters, which the hundredths of an inch round.
    /// </summary>
    private static ReadOnlySpan<short> MetricSizes =>
    [
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 297, 420, 210, 297, 210, 297, 148, 210,
        257, 364, 182, 257, 0, 0, 215, 275, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 110, 220, 162, 229, 324, 458, 229, 324, 114, 162, 114, 229, 250, 353, 176, 250, 176, 125,
        110, 230, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 250, 353, 100, 148, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 210, 297, 0, 0, 227, 356, 305, 487, 0, 0,
        210, 330, 148, 210, 182, 257, 322, 445, 174, 235, 201, 276, 420, 594, 297, 420, 322, 445, 200, 148, 105, 148, 240, 332,
        216, 277, 120, 235, 90, 205, 0, 0, 420, 297, 297, 210, 210, 148, 364, 257, 257, 182, 148, 100, 148, 200, 148, 105,
        332, 240, 277, 216, 235, 120, 205, 90, 128, 182, 182, 128, 0, 0, 105, 235, 235, 105, 146, 215, 97, 151, 97, 151,
        102, 165, 102, 176, 125, 176, 110, 208, 110, 220, 120, 230, 160, 230, 120, 309, 229, 324, 324, 458, 215, 146, 151, 97,
        151, 97, 165, 102, 176, 102, 176, 125, 208, 110, 220, 110, 230, 120, 230, 160, 309, 120, 324, 229, 458, 324,
    ];

    private int? Metric(int side) => RawKind is < 1 or > (int)PaperKind.PrcEnvelopeNumber10Rotated ? null : MetricSizes[(2 * RawKind) + side];

    private T Custom<T>(T value) => Kind == PaperKind.Custom ? value : throw new ArgumentException("Only a custom paper size can change its name or size; set RawKind to 0 first.", nameof(value));
}

/// <summary>Where a printer takes paper from.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="printing-settings"/>
/// </example>
public class PaperSource
{
    private string _name;

    /// <summary>Initializes a new instance of the <see cref="PaperSource"/> class: a custom source with no name.</summary>
    public PaperSource()
    {
        _name = string.Empty;
        RawKind = (int)PaperSourceKind.Custom;
    }

    /// <summary>Initializes a new instance of the <see cref="PaperSource"/> class: a printer's source.</summary>
    internal PaperSource(int rawKind, string name)
    {
        _name = name;
        RawKind = rawKind;
    }

    /// <summary>Gets the kind of source, from <see cref="RawKind"/>: Windows' numbers below 256, Custom from 256 on.</summary>
    public PaperSourceKind Kind => RawKind >= 256 ? PaperSourceKind.Custom : (PaperSourceKind)RawKind;

    /// <summary>Gets or sets the Windows paper source number.</summary>
    public int RawKind { get; set; }

    /// <summary>Gets or sets the source's name.</summary>
    public string SourceName
    {
        get => _name;
        set => _name = value;
    }

    /// <summary>Returns the source as System.Drawing writes it.</summary>
    /// <returns>The text, such as <c>[PaperSource Tray 1 Kind=Upper]</c>.</returns>
    public override string ToString() => string.Create(CultureInfo.CurrentCulture, $"[PaperSource {_name} Kind={Kind}]");

    /// <summary>A copy, for settings that hand out their own.</summary>
    internal PaperSource Copy() => (PaperSource)MemberwiseClone();
}

/// <summary>A printer's resolution: a quality, or dots per inch for <see cref="PrinterResolutionKind.Custom"/>.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="printing-settings"/>
/// </example>
public class PrinterResolution
{
    private PrinterResolutionKind _kind;

    /// <summary>Initializes a new instance of the <see cref="PrinterResolution"/> class: custom, 0 × 0.</summary>
    public PrinterResolution()
    {
        _kind = PrinterResolutionKind.Custom;
    }

    /// <summary>Initializes a new instance of the <see cref="PrinterResolution"/> class: a printer's resolution.</summary>
    internal PrinterResolution(PrinterResolutionKind kind, int x, int y)
    {
        _kind = kind;
        X = x;
        Y = y;
    }

    /// <summary>Gets or sets the kind of resolution.</summary>
    /// <exception cref="InvalidEnumArgumentException">The value is not a <see cref="PrinterResolutionKind"/>.</exception>
    public PrinterResolutionKind Kind
    {
        get => _kind;
        set => _kind = value is >= PrinterResolutionKind.High and <= PrinterResolutionKind.Custom ? value : throw new InvalidEnumArgumentException(nameof(value), (int)value, typeof(PrinterResolutionKind));
    }

    /// <summary>Gets or sets the horizontal resolution in dots per inch, for a custom resolution.</summary>
    public int X { get; set; }

    /// <summary>Gets or sets the vertical resolution in dots per inch, for a custom resolution.</summary>
    public int Y { get; set; }

    /// <summary>Returns the resolution as System.Drawing writes it: the kind, or for a custom one its dots per inch.</summary>
    /// <returns>The text, such as <c>[PrinterResolution X=600 Y=600]</c>.</returns>
    public override string ToString() => _kind != PrinterResolutionKind.Custom
        ? $"[PrinterResolution {_kind}]"
        : string.Create(CultureInfo.CurrentCulture, $"[PrinterResolution X={X} Y={Y}]");

    /// <summary>A copy, for settings that hand out their own.</summary>
    internal PrinterResolution Copy() => (PrinterResolution)MemberwiseClone();
}

/// <summary>Converts sizes and margins between the units printing uses.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="printing-settings"/>
/// </example>
public sealed class PrinterUnitConvert
{
    private PrinterUnitConvert()
    {
    }

    /// <summary>Converts a value between units.</summary>
    /// <param name="value">The value.</param>
    /// <param name="fromUnit">Its unit.</param>
    /// <param name="toUnit">The unit to convert to.</param>
    /// <returns>The value in <paramref name="toUnit"/>.</returns>
    public static double Convert(double value, PrinterUnit fromUnit, PrinterUnit toUnit) => value * PerDisplay(toUnit) / PerDisplay(fromUnit);

    /// <summary>Converts a whole value between units, rounded to the nearest (half to even).</summary>
    /// <param name="value">The value.</param>
    /// <param name="fromUnit">Its unit.</param>
    /// <param name="toUnit">The unit to convert to.</param>
    /// <returns>The value in <paramref name="toUnit"/>.</returns>
    public static int Convert(int value, PrinterUnit fromUnit, PrinterUnit toUnit) => (int)Math.Round(Convert((double)value, fromUnit, toUnit));

    /// <summary>Converts a point between units.</summary>
    /// <param name="value">The point.</param>
    /// <param name="fromUnit">Its unit.</param>
    /// <param name="toUnit">The unit to convert to.</param>
    /// <returns>The point in <paramref name="toUnit"/>.</returns>
    public static Point Convert(Point value, PrinterUnit fromUnit, PrinterUnit toUnit) => new(Convert(value.X, fromUnit, toUnit), Convert(value.Y, fromUnit, toUnit));

    /// <summary>Converts a size between units.</summary>
    /// <param name="value">The size.</param>
    /// <param name="fromUnit">Its unit.</param>
    /// <param name="toUnit">The unit to convert to.</param>
    /// <returns>The size in <paramref name="toUnit"/>.</returns>
    public static Size Convert(Size value, PrinterUnit fromUnit, PrinterUnit toUnit) => new(Convert(value.Width, fromUnit, toUnit), Convert(value.Height, fromUnit, toUnit));

    /// <summary>Converts a rectangle between units, each of its numbers on its own.</summary>
    /// <param name="value">The rectangle.</param>
    /// <param name="fromUnit">Its unit.</param>
    /// <param name="toUnit">The unit to convert to.</param>
    /// <returns>The rectangle in <paramref name="toUnit"/>.</returns>
    public static Rectangle Convert(Rectangle value, PrinterUnit fromUnit, PrinterUnit toUnit)
        => new(Convert(value.X, fromUnit, toUnit), Convert(value.Y, fromUnit, toUnit), Convert(value.Width, fromUnit, toUnit), Convert(value.Height, fromUnit, toUnit));

    /// <summary>Converts margins between units, each side on its own.</summary>
    /// <param name="value">The margins.</param>
    /// <param name="fromUnit">Their unit.</param>
    /// <param name="toUnit">The unit to convert to.</param>
    /// <returns>New margins in <paramref name="toUnit"/>.</returns>
    /// <exception cref="NullReferenceException"><paramref name="value"/> is null, as in System.Drawing.</exception>
    public static Margins Convert(Margins value, PrinterUnit fromUnit, PrinterUnit toUnit)
    {
        Margins margins = value is null ? throw new NullReferenceException() : new Margins();
        margins.Left = Convert(value.Left, fromUnit, toUnit);
        margins.Right = Convert(value.Right, fromUnit, toUnit);
        margins.Top = Convert(value.Top, fromUnit, toUnit);
        margins.Bottom = Convert(value.Bottom, fromUnit, toUnit);
        return margins;
    }

    /// <summary>How many of a unit make a hundredth of an inch; units System.Drawing does not name count as hundredths.</summary>
    private static double PerDisplay(PrinterUnit unit) => unit switch
    {
        PrinterUnit.ThousandthsOfAnInch => 10,
        PrinterUnit.HundredthsOfAMillimeter => 25.4,
        PrinterUnit.TenthsOfAMillimeter => 2.54,
        _ => 1,
    };
}

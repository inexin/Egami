using System.Collections;
using System.ComponentModel;
using System.ComponentModel.Design.Serialization;
using System.Globalization;

namespace Egami.SystemDrawing.Printing;

/// <summary>The margins of a printed page, in hundredths of an inch; 100 on every side by default.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="printing-settings"/>
/// </example>
[TypeConverter(typeof(MarginsConverter))]
public class Margins : ICloneable
{
    private int _left;
    private int _right;
    private int _top;
    private int _bottom;

    /// <summary>Initializes a new instance of the <see cref="Margins"/> class with an inch on every side.</summary>
    public Margins()
        : this(100, 100, 100, 100)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="Margins"/> class.</summary>
    /// <param name="left">The left margin.</param>
    /// <param name="right">The right margin.</param>
    /// <param name="top">The top margin.</param>
    /// <param name="bottom">The bottom margin.</param>
    /// <exception cref="ArgumentOutOfRangeException">A margin is negative.</exception>
    public Margins(int left, int right, int top, int bottom)
    {
        _left = Check(left, nameof(left));
        _right = Check(right, nameof(right));
        _top = Check(top, nameof(top));
        _bottom = Check(bottom, nameof(bottom));
    }

    /// <summary>Gets or sets the left margin, in hundredths of an inch.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public int Left
    {
        get => _left;
        set => _left = Check(value, nameof(value));
    }

    /// <summary>Gets or sets the right margin, in hundredths of an inch.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public int Right
    {
        get => _right;
        set => _right = Check(value, nameof(value));
    }

    /// <summary>Gets or sets the top margin, in hundredths of an inch.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public int Top
    {
        get => _top;
        set => _top = Check(value, nameof(value));
    }

    /// <summary>Gets or sets the bottom margin, in hundredths of an inch.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public int Bottom
    {
        get => _bottom;
        set => _bottom = Check(value, nameof(value));
    }

    /// <summary>Whether two margins are equal, side by side; two nulls are equal.</summary>
    /// <param name="m1">The first margins.</param>
    /// <param name="m2">The second margins.</param>
    /// <returns>Whether they are equal.</returns>
    public static bool operator ==(Margins? m1, Margins? m2) => m1 is null ? m2 is null : m1.Equals(m2);

    /// <summary>Whether two margins differ.</summary>
    /// <param name="m1">The first margins.</param>
    /// <param name="m2">The second margins.</param>
    /// <returns>Whether they differ.</returns>
    public static bool operator !=(Margins? m1, Margins? m2) => !(m1 == m2);

    /// <summary>Returns a copy.</summary>
    /// <returns>The copy.</returns>
    public object Clone() => MemberwiseClone();

    /// <summary>Whether another object is margins with the same four sides.</summary>
    /// <param name="obj">The object.</param>
    /// <returns>Whether they are equal.</returns>
    public override bool Equals(object? obj) => obj is Margins m && m._left == _left && m._right == _right && m._top == _top && m._bottom == _bottom;

    /// <summary>Returns a hash of the four sides.</summary>
    /// <returns>The hash.</returns>
    public override int GetHashCode() => HashCode.Combine(_left, _right, _top, _bottom);

    /// <summary>Returns the margins as System.Drawing writes them.</summary>
    /// <returns>The text, such as <c>[Margins Left=100 Right=100 Top=100 Bottom=100]</c>.</returns>
    public override string ToString() => string.Create(CultureInfo.CurrentCulture, $"[Margins Left={_left} Right={_right} Top={_top} Bottom={_bottom}]");

    private static int Check(int value, string name) => value >= 0 ? value : throw new ArgumentOutOfRangeException(name, value, "A margin cannot be negative.");
}

/// <summary>Converts <see cref="Margins"/> to and from text (four numbers by the culture's list separator) and instance descriptors.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="printing-settings"/>
/// </example>
public class MarginsConverter : ExpandableObjectConverter
{
    /// <summary>Whether text can be converted to margins.</summary>
    /// <param name="context">The context.</param>
    /// <param name="sourceType">The type to convert from.</param>
    /// <returns>Whether it can.</returns>
    public override bool CanConvertFrom(ITypeDescriptorContext? context, Type sourceType) => sourceType == typeof(string) || base.CanConvertFrom(context, sourceType);

    /// <summary>Whether margins can be converted to a type: text, or an instance descriptor.</summary>
    /// <param name="context">The context.</param>
    /// <param name="destinationType">The type to convert to.</param>
    /// <returns>Whether it can.</returns>
    public override bool CanConvertTo(ITypeDescriptorContext? context, Type? destinationType) => destinationType == typeof(InstanceDescriptor) || base.CanConvertTo(context, destinationType);

    /// <summary>Converts text of four numbers, left, right, top and bottom, to margins; empty text gives null.</summary>
    /// <param name="context">The context.</param>
    /// <param name="culture">The culture, whose list separator parts the numbers; the current culture when null.</param>
    /// <param name="value">The text.</param>
    /// <returns>The margins, or null.</returns>
    /// <exception cref="ArgumentException">The text does not hold four whole numbers.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A number is negative.</exception>
    /// <exception cref="NotSupportedException">The value is not text.</exception>
    public override object? ConvertFrom(ITypeDescriptorContext? context, CultureInfo? culture, object value)
    {
        if (value is not string text)
        {
            return base.ConvertFrom(context, culture, value);
        }

        text = text.Trim();
        if (text.Length == 0)
        {
            return null;
        }

        culture ??= CultureInfo.CurrentCulture;
        string[] parts = text.Split(culture.TextInfo.ListSeparator[0]);
        if (parts.Length != 4)
        {
            throw new ArgumentException($"Text \"{text}\" cannot be parsed as margins: it needs four numbers, left, right, top and bottom.", nameof(value));
        }

        TypeConverter numbers = new Int32Converter();
        int[] sides = new int[4];
        for (int i = 0; i < 4; i++)
        {
            sides[i] = (int)numbers.ConvertFromString(context, culture, parts[i])!;
        }

        return new Margins(sides[0], sides[1], sides[2], sides[3]);
    }

    /// <summary>Converts margins to text or to an instance descriptor of its constructor.</summary>
    /// <param name="context">The context.</param>
    /// <param name="culture">The culture, whose list separator joins the numbers; the current culture when null.</param>
    /// <param name="value">The margins.</param>
    /// <param name="destinationType">The type to convert to.</param>
    /// <returns>The converted value.</returns>
    /// <exception cref="NotSupportedException">The conversion is not supported.</exception>
    public override object? ConvertTo(ITypeDescriptorContext? context, CultureInfo? culture, object? value, Type destinationType)
    {
        ArgumentNullException.ThrowIfNull(destinationType);
        if (value is Margins m)
        {
            if (destinationType == typeof(string))
            {
                culture ??= CultureInfo.CurrentCulture;
                TypeConverter numbers = new Int32Converter();
                string separator = culture.TextInfo.ListSeparator + " ";
                return string.Join(separator, new[] { m.Left, m.Right, m.Top, m.Bottom }.Select(v => numbers.ConvertToString(context, culture, v)));
            }

            if (destinationType == typeof(InstanceDescriptor))
            {
                return new InstanceDescriptor(typeof(Margins).GetConstructor([typeof(int), typeof(int), typeof(int), typeof(int)]), new object[] { m.Left, m.Right, m.Top, m.Bottom });
            }
        }

        return base.ConvertTo(context, culture, value, destinationType);
    }

    /// <summary>Makes margins from the values of its Left, Right, Top and Bottom properties.</summary>
    /// <param name="context">The context.</param>
    /// <param name="propertyValues">The property values.</param>
    /// <returns>The margins.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="propertyValues"/> is null.</exception>
    /// <exception cref="ArgumentException">A value is missing or not a number.</exception>
    public override object CreateInstance(ITypeDescriptorContext? context, IDictionary propertyValues)
    {
        ArgumentNullException.ThrowIfNull(propertyValues);
        object? left = propertyValues["Left"], right = propertyValues["Right"], top = propertyValues["Top"], bottom = propertyValues["Bottom"];
        if (left is not int l || right is not int r || top is not int t || bottom is not int b)
        {
            throw new ArgumentException("Margins need whole-number Left, Right, Top and Bottom values.", nameof(propertyValues));
        }

        return new Margins(l, r, t, b);
    }

    /// <summary>Whether <see cref="CreateInstance"/> can make margins: it can.</summary>
    /// <param name="context">The context.</param>
    /// <returns>True.</returns>
    public override bool GetCreateInstanceSupported(ITypeDescriptorContext? context) => true;
}

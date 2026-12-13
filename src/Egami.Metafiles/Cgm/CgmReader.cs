namespace Egami.Metafiles.Cgm;

/// <summary>
/// One CGM element at a time with its parameters read by abstract type (ISO/IEC 8632-1 clause 7.1), whatever the encoding:
/// the binary encoding here (ISO/IEC 8632-3), the clear text encoding later (ISO/IEC 8632-4). Elements that only set how
/// parameters are encoded (the precisions) are applied by the reader itself. A parameter read past the element's end throws
/// <see cref="CorruptDataException"/>; the interpreter skips that element.
/// </summary>
internal abstract class CgmReader
{
    /// <summary>Gets the current element.</summary>
    public CgmElement Element { get; protected set; }

    /// <summary>Gets the current element's offset in the file.</summary>
    public long Offset { get; protected set; }

    /// <summary>Gets a value indicating whether the file ended inside an element.</summary>
    public bool Truncated { get; protected set; }

    /// <summary>Gets a value indicating whether the element has parameters left.</summary>
    public abstract bool HasMore { get; }

    /// <summary>Moves to the next element; false at the end of the data.</summary>
    public abstract bool MoveNext();

    /// <summary>An integer (I).</summary>
    public abstract int ReadInt();

    /// <summary>An index (IX).</summary>
    public abstract int ReadIndex();

    /// <summary>An enumerated value (E): the number, or the position of the word in <paramref name="words"/> in clear text.</summary>
    public abstract int ReadEnum(ReadOnlySpan<string> words);

    /// <summary>A name (N).</summary>
    public abstract int ReadName();

    /// <summary>A real (R).</summary>
    public abstract double ReadReal();

    /// <summary>A metric scale factor, which is floating point whatever the real precision says.</summary>
    public abstract double ReadScaleFactor();

    /// <summary>A virtual device coordinate (VDC).</summary>
    public abstract double ReadVdc();

    /// <summary>A colour index (CI).</summary>
    public abstract int ReadColourIndex();

    /// <summary>One direct colour component (CCO).</summary>
    public abstract uint ReadColourComponent();

    /// <summary>A string (S or SF) as its octets.</summary>
    public abstract ReadOnlySpan<byte> ReadString();

    /// <summary>A reader over the current element's parameters as elements (METAFILE DEFAULTS REPLACEMENT).</summary>
    public abstract CgmReader OpenNested();

    /// <summary>A point (P).</summary>
    public CgmPoint ReadPoint() => new(ReadVdc(), ReadVdc());
}

/// <summary>A point or vector in virtual device coordinates.</summary>
internal readonly record struct CgmPoint(double X, double Y)
{
    public double Length => Math.Sqrt((X * X) + (Y * Y));

    public static CgmPoint operator +(CgmPoint a, CgmPoint b) => new(a.X + b.X, a.Y + b.Y);

    public static CgmPoint operator -(CgmPoint a, CgmPoint b) => new(a.X - b.X, a.Y - b.Y);

    public static CgmPoint operator *(CgmPoint a, double s) => new(a.X * s, a.Y * s);
}

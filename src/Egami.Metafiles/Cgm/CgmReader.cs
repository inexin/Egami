namespace Egami.Metafiles.Cgm;

/// <summary>
/// One CGM element at a time with its parameters read by abstract type (ISO/IEC 8632-1 clause 7.1), whatever the encoding:
/// binary (ISO/IEC 8632-3) or clear text (ISO/IEC 8632-4). Elements that only set how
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

    /// <summary>Gets the current element's name when the clear text encoding has no element of that name, else null.</summary>
    public string? UnknownName { get; protected set; }

    /// <summary>Gets where the next element starts.</summary>
    public abstract int Position { get; }

    /// <summary>Gets a value indicating whether the element has parameters left.</summary>
    public abstract bool HasMore { get; }

    /// <summary>A reader for the data's encoding, at its start.</summary>
    public static CgmReader Create(ReadOnlyMemory<byte> data) => CgmBinaryReader.LooksLikeBinaryCgm(data.Span)
        ? new CgmBinaryReader(data, new CgmPrecisions())
        : new CgmTextReader(data);

    /// <summary>Makes the element at <paramref name="position"/> the next one.</summary>
    public abstract void Seek(int position);

    /// <summary>A reader over the members of a structured data record, ready to read its first parameter.</summary>
    public abstract CgmReader OpenRecord(ReadOnlySpan<byte> record);

    /// <summary>A second reader that goes on from here with the encoding's state as it is now.</summary>
    public abstract CgmReader Fork();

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

    /// <summary>A point (P); in the incremental forms of clear text, the step from the one before is added.</summary>
    public virtual CgmPoint ReadPoint() => new(ReadVdc(), ReadVdc());

    /// <summary>A pattern table's local colour precision, as the largest value a cell holds; 0 for the metafile's.</summary>
    public abstract int ReadLocalPrecision();

    /// <summary>One colour index or colour component of a pattern table whose cells hold up to <paramref name="largest"/>.</summary>
    public abstract uint ReadCellValue(int largest, bool index);

    /// <summary>Whether clear text closes the row of cells here, so that the last cell repeats to its end.</summary>
    public virtual bool RowClosed() => false;

    /// <summary>Whether a cell array's colours are given as runs; clear text has no such form.</summary>
    public virtual bool ReadRunLengthMode() => false;

    /// <summary>Steps to where a row of a cell array starts.</summary>
    public virtual void AlignRow()
    {
    }

    /// <summary>The length of a run of cells.</summary>
    public virtual int ReadRunCount() => ReadInt();

    /// <summary>A bit stream (BS): the element's remaining parameters as octets.</summary>
    public abstract ReadOnlyMemory<byte> ReadBitstream();
}

/// <summary>A point or vector in virtual device coordinates.</summary>
internal readonly record struct CgmPoint(double X, double Y)
{
    public double Length => Math.Sqrt((X * X) + (Y * Y));

    public static CgmPoint operator +(CgmPoint a, CgmPoint b) => new(a.X + b.X, a.Y + b.Y);

    public static CgmPoint operator -(CgmPoint a, CgmPoint b) => new(a.X - b.X, a.Y - b.Y);

    public static CgmPoint operator *(CgmPoint a, double s) => new(a.X * s, a.Y * s);
}

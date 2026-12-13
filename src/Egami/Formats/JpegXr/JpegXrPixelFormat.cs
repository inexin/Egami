using System.Buffers.Binary;

namespace Egami.Formats.JpegXr;

/// <summary>What a pixel format's color channels are.</summary>
internal enum JpegXrFamily
{
    Gray,
    Rgb,
    Cmyk,
    Channels,
    Ycc,
}

/// <summary>How a pixel format's samples are stored.</summary>
internal enum JpegXrNumeric
{
    Unsigned,
    Fixed,
    Half,
    Float,
    Rgbe,
}

/// <summary>A pixel format a JPEG XR file can name (T.832 Annex A), by its identifier.</summary>
/// <param name="Id">The identifier in the file.</param>
/// <param name="Name">The format's name, such as 24bppBGR.</param>
/// <param name="Family">The color channels.</param>
/// <param name="Bits">The bits of the widest sample.</param>
/// <param name="Numeric">How samples are stored.</param>
/// <param name="HasAlpha">Whether there is an alpha channel.</param>
/// <param name="Premultiplied">Whether color is premultiplied by alpha.</param>
/// <param name="Channels">The number of color channels, without alpha.</param>
internal sealed record JpegXrPixelFormat(
    Guid Id,
    string Name,
    JpegXrFamily Family,
    int Bits,
    JpegXrNumeric Numeric,
    bool HasAlpha,
    bool Premultiplied,
    int Channels)
{
    private static readonly Dictionary<Guid, JpegXrPixelFormat> s_all = Build();

    /// <summary>Returns the format of <paramref name="id"/>, or null for one no specification lists.</summary>
    public static JpegXrPixelFormat? Find(Guid id) => s_all.GetValueOrDefault(id);

    /// <summary>
    /// Returns the pixel format that describes a codestream, for files that name none; red first where the specification
    /// lists both orders. Alpha and premultiplication are dropped where no format of the kind has them.
    /// </summary>
    public static JpegXrPixelFormat? For(JpegXrImageHeader header, bool alpha, bool premultiplied)
    {
        JpegXrOutputDepth depth = header.Depth == JpegXrOutputDepth.Bd1Black1 ? JpegXrOutputDepth.Bd1White1 : header.Depth;
        JpegXrPixelFormat? Match(bool a, bool p) => s_all.Values
            .Where(f => f.OutputColor == header.OutputColor && f.Depth == depth && f.HasAlpha == a && f.Premultiplied == p
                && (f.Family != JpegXrFamily.Channels || f.Channels == header.Primary.Channels))
            .OrderBy(f => f.Name.Contains("BGR", StringComparison.Ordinal))
            .ThenBy(f => f.Id)
            .FirstOrDefault();

        return Match(alpha, alpha && premultiplied) ?? Match(alpha, false) ?? Match(false, false);
    }

    /// <summary>Gets the OUTPUT_CLR_FMT a codestream of this format names.</summary>
    public JpegXrOutputColor OutputColor => Family switch
    {
        JpegXrFamily.Gray => JpegXrOutputColor.YOnly,
        JpegXrFamily.Rgb => Numeric == JpegXrNumeric.Rgbe ? JpegXrOutputColor.Rgbe : JpegXrOutputColor.Rgb,
        JpegXrFamily.Cmyk => Name.Contains("DIRECT", StringComparison.Ordinal) ? JpegXrOutputColor.CmykDirect : JpegXrOutputColor.Cmyk,
        JpegXrFamily.Channels => JpegXrOutputColor.NComponent,
        _ => Name.Contains("420", StringComparison.Ordinal) ? JpegXrOutputColor.Yuv420
            : Name.Contains("422", StringComparison.Ordinal) ? JpegXrOutputColor.Yuv422
            : JpegXrOutputColor.Yuv444,
    };

    /// <summary>Gets the OUTPUT_BITDEPTH a codestream of this format names; for BlackWhite, the white-is-one one of the two.</summary>
    public JpegXrOutputDepth Depth => Numeric switch
    {
        JpegXrNumeric.Fixed => Bits == 16 ? JpegXrOutputDepth.Bd16S : JpegXrOutputDepth.Bd32S,
        JpegXrNumeric.Half => JpegXrOutputDepth.Bd16F,
        JpegXrNumeric.Float => JpegXrOutputDepth.Bd32F,
        JpegXrNumeric.Rgbe => JpegXrOutputDepth.Bd8,
        _ => Bits switch
        {
            1 => JpegXrOutputDepth.Bd1White1,
            5 => JpegXrOutputDepth.Bd5,
            6 => JpegXrOutputDepth.Bd565,
            10 => JpegXrOutputDepth.Bd10,
            16 => JpegXrOutputDepth.Bd16,
            _ => JpegXrOutputDepth.Bd8,
        },
    };

    private static Dictionary<Guid, JpegXrPixelFormat> Build()
    {
        const JpegXrFamily Gray = JpegXrFamily.Gray;
        const JpegXrFamily Rgb = JpegXrFamily.Rgb;
        const JpegXrFamily Cmyk = JpegXrFamily.Cmyk;
        const JpegXrFamily Multi = JpegXrFamily.Channels;
        const JpegXrFamily Ycc = JpegXrFamily.Ycc;
        const JpegXrNumeric U = JpegXrNumeric.Unsigned;
        const JpegXrNumeric Fixed = JpegXrNumeric.Fixed;
        const JpegXrNumeric Half = JpegXrNumeric.Half;
        const JpegXrNumeric Float = JpegXrNumeric.Float;
        Dictionary<Guid, JpegXrPixelFormat> all = [];

        void Add(Guid id, string name, JpegXrFamily family, int bits, JpegXrNumeric numeric = U, bool alpha = false, bool premultiplied = false, int channels = 0)
        {
            channels = channels != 0 ? channels : family switch { Gray => 1, Cmyk => 4, _ => 3 };
            all.Add(id, new JpegXrPixelFormat(id, name, family, bits, numeric, alpha, premultiplied, channels));
        }

        // Most identifiers are one base GUID with a different last byte.
        static Guid Id(byte last) => new(0x6fddc324, 0x4e03, 0x4bfe, 0xb1, 0x85, 0x3d, 0x77, 0x76, 0x8d, 0xc9, last);

        Add(Id(0x05), "BlackWhite", Gray, 1);
        Add(Id(0x08), "8bppGray", Gray, 8);
        Add(Id(0x09), "16bppBGR555", Rgb, 5);
        Add(Id(0x0A), "16bppBGR565", Rgb, 6);
        Add(Id(0x0B), "16bppGray", Gray, 16);
        Add(Id(0x0C), "24bppBGR", Rgb, 8);
        Add(Id(0x0D), "24bppRGB", Rgb, 8);
        Add(Id(0x0E), "32bppBGR", Rgb, 8);
        Add(new Guid("d98c6b95-3efe-47d6-bb25-eb1748ab0cf1"), "32bppRGB", Rgb, 8);
        Add(Id(0x0F), "32bppBGRA", Rgb, 8, alpha: true);
        Add(Id(0x10), "32bppPBGRA", Rgb, 8, alpha: true, premultiplied: true);
        Add(new Guid("f5c7ad2d-6a8d-43dd-a7a8-a29935261ae9"), "32bppRGBA", Rgb, 8, alpha: true);
        Add(new Guid("3cc4a650-a527-4d37-a916-3142c7ebedba"), "32bppPRGBA", Rgb, 8, alpha: true, premultiplied: true);
        Add(Id(0x11), "32bppGrayFloat", Gray, 32, Float);
        Add(Id(0x12), "48bppRGBFixedPoint", Rgb, 16, Fixed);
        Add(Id(0x13), "16bppGrayFixedPoint", Gray, 16, Fixed);
        Add(Id(0x14), "32bppRGB101010", Rgb, 10);
        Add(Id(0x15), "48bppRGB", Rgb, 16);
        Add(Id(0x16), "64bppRGBA", Rgb, 16, alpha: true);
        Add(Id(0x17), "64bppPRGBA", Rgb, 16, alpha: true, premultiplied: true);
        Add(Id(0x18), "96bppRGBFixedPoint", Rgb, 32, Fixed);
        Add(new Guid("e3fed78f-e8db-4acf-84c1-e97f6136b327"), "96bppRGBFloat", Rgb, 32, Float);
        Add(Id(0x19), "128bppRGBAFloat", Rgb, 32, Float, alpha: true);
        Add(Id(0x1A), "128bppPRGBAFloat", Rgb, 32, Float, alpha: true, premultiplied: true);
        Add(Id(0x1B), "128bppRGBFloat", Rgb, 32, Float);
        Add(Id(0x1C), "32bppCMYK", Cmyk, 8);
        Add(Id(0x1D), "64bppRGBAFixedPoint", Rgb, 16, Fixed, alpha: true);
        Add(Id(0x1E), "128bppRGBAFixedPoint", Rgb, 32, Fixed, alpha: true);
        Add(Id(0x1F), "64bppCMYK", Cmyk, 16);
        for (int i = 0; i < 6; i++)
        {
            int channels = i + 3;
            Add(Id((byte)(0x20 + i)), $"{channels * 8}bpp{channels}Channels", Multi, 8, channels: channels);
            Add(Id((byte)(0x26 + i)), $"{channels * 16}bpp{channels}Channels", Multi, 16, channels: channels);
            Add(Id((byte)(0x2E + i)), $"{(channels + 1) * 8}bpp{channels}ChannelsAlpha", Multi, 8, alpha: true, channels: channels);
            Add(Id((byte)(0x34 + i)), $"{(channels + 1) * 16}bpp{channels}ChannelsAlpha", Multi, 16, alpha: true, channels: channels);
        }

        Add(Id(0x2C), "40bppCMYKAlpha", Cmyk, 8, alpha: true);
        Add(Id(0x2D), "80bppCMYKAlpha", Cmyk, 16, alpha: true);
        Add(Id(0x3A), "64bppRGBAHalf", Rgb, 16, Half, alpha: true);
        Add(Id(0x3B), "48bppRGBHalf", Rgb, 16, Half);
        Add(Id(0x3D), "32bppRGBE", Rgb, 8, JpegXrNumeric.Rgbe);
        Add(Id(0x3E), "16bppGrayHalf", Gray, 16, Half);
        Add(Id(0x3F), "32bppGrayFixedPoint", Gray, 32, Fixed);
        Add(Id(0x40), "64bppRGBFixedPoint", Rgb, 16, Fixed);
        Add(Id(0x41), "128bppRGBFixedPoint", Rgb, 32, Fixed);
        Add(Id(0x42), "64bppRGBHalf", Rgb, 16, Half);
        Add(Id(0x44), "12bppYCC420", Ycc, 8);
        Add(Id(0x45), "16bppYCC422", Ycc, 8);
        Add(Id(0x46), "20bppYCC422", Ycc, 10);
        Add(Id(0x47), "32bppYCC422", Ycc, 16);
        Add(Id(0x48), "24bppYCC444", Ycc, 8);
        Add(Id(0x49), "30bppYCC444", Ycc, 10);
        Add(Id(0x4A), "48bppYCC444", Ycc, 16);
        Add(Id(0x4B), "48bppYCC444FixedPoint", Ycc, 16, Fixed);
        Add(Id(0x4C), "20bppYCC420Alpha", Ycc, 8, alpha: true);
        Add(Id(0x4D), "24bppYCC422Alpha", Ycc, 8, alpha: true);
        Add(Id(0x4E), "30bppYCC422Alpha", Ycc, 10, alpha: true);
        Add(Id(0x4F), "48bppYCC422Alpha", Ycc, 16, alpha: true);
        Add(Id(0x50), "32bppYCC444Alpha", Ycc, 8, alpha: true);
        Add(Id(0x51), "40bppYCC444Alpha", Ycc, 10, alpha: true);
        Add(Id(0x52), "64bppYCC444Alpha", Ycc, 16, alpha: true);
        Add(Id(0x53), "64bppYCC444AlphaFixedPoint", Ycc, 16, Fixed, alpha: true);
        Add(Id(0x54), "32bppCMYKDIRECT", Cmyk, 8);
        Add(Id(0x55), "64bppCMYKDIRECT", Cmyk, 16);
        Add(Id(0x56), "40bppCMYKDIRECTAlpha", Cmyk, 8, alpha: true);
        Add(Id(0x43), "80bppCMYKDIRECTAlpha", Cmyk, 16, alpha: true);
        return all;
    }
}

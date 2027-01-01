using System.Buffers.Binary;

using Egami.Formats.Avif;
using Egami.Metadata;

namespace Egami.Formats.Heif;

/// <summary>
/// A HEIF file's still image, as the container describes it, whatever codec its items use: the primary item (a coded item, or a
/// grid or overlay of them), its alpha item, the properties that set its size, color and geometry, its gain map, and its Exif and
/// XMP items. Reading it decodes nothing. AVIF (<see cref="AvifFile"/>) and HEIC add their codec's configuration; the readers and
/// the codecs behind <see cref="IHeifCodec"/> build on it (2.9.4 design, question 7).
/// </summary>
internal abstract class HeifImage
{
    /// <summary>What an item is to the primary image; the public AvifItemRole and HeicItemRole have the same members in this order.</summary>
    internal enum HeifItemRole
    {
        Primary,
        Thumbnail,
        Alpha,
        Depth,
        Auxiliary,
        GainMap,
        Derived,
        Metadata,
        Other,
    }

    internal static readonly uint Grid = IsoTypes.Of("grid");
    internal static readonly uint Iovl = IsoTypes.Of("iovl");
    internal static readonly uint Tmap = IsoTypes.Of("tmap");
    internal static readonly uint Altr = IsoTypes.Of("altr");
    internal static readonly uint Exif = IsoTypes.Of("Exif");
    internal static readonly uint Auxl = IsoTypes.Of("auxl");
    internal static readonly uint Dimg = IsoTypes.Of("dimg");
    internal static readonly uint Cdsc = IsoTypes.Of("cdsc");
    internal static readonly uint Prem = IsoTypes.Of("prem");
    internal static readonly uint Sato = IsoTypes.Of("sato");

    private protected HeifImage(HeifFile heif, HeifItem primary)
    {
        Heif = heif;
        Primary = primary;
    }

    /// <summary>Gets the container.</summary>
    internal HeifFile Heif { get; }

    /// <summary>Gets the primary item: a coded item, a grid or an overlay.</summary>
    internal HeifItem Primary { get; }

    /// <summary>Gets the grid's cells or the overlay's layers in order; otherwise the primary item alone.</summary>
    internal IReadOnlyList<HeifItem> Cells { get; private set; } = [];

    /// <summary>Gets the grid's rows and columns, or (1, 1).</summary>
    internal (int Rows, int Columns) GridSize { get; private set; } = (1, 1);

    /// <summary>Gets the image size before clap, irot and imir: the grid's output size, or the ispe of the coded item.</summary>
    internal int Width { get; private set; }

    /// <inheritdoc cref="Width"/>
    internal int Height { get; private set; }

    /// <summary>Gets the nclx colr property, or <see langword="null"/>.</summary>
    internal NclxColor? Nclx { get; private set; }

    /// <summary>Gets the ICC profile of a colr property, or an empty block.</summary>
    internal ReadOnlyMemory<byte> Icc { get; private set; }

    /// <summary>Gets the alpha item (a coded item or a grid, or the first cell's when each cell has its own), or <see langword="null"/>.</summary>
    internal HeifItem? Alpha { get; private set; }

    /// <summary>Gets the alpha image's coded items: the alpha grid's cells, one for each color cell, or the alpha item alone.</summary>
    internal IReadOnlyList<HeifItem> AlphaCells { get; private set; } = [];

    /// <summary>Gets how the alpha cells tile: the alpha grid's layout, the color grid's when each cell has its own alpha, or (1, 1).</summary>
    internal (int Rows, int Columns, int Width, int Height) AlphaLayout { get; private set; }

    /// <summary>Gets the overlay (iovl) when the primary item is one: its canvas fill, size and each layer's offset.</summary>
    internal HeifOverlay? Overlay { get; private set; }

    /// <summary>
    /// Gets, for each overlay layer item that has an alpha image (auxl), that image and whether the layer's color is premultiplied
    /// by it (prem); empty when the primary item is no overlay.
    /// </summary>
    internal IReadOnlyDictionary<uint, (HeifItem Item, bool Premultiplied)> LayerAlphas { get; private set; } =
        System.Collections.ObjectModel.ReadOnlyDictionary<uint, (HeifItem, bool)>.Empty;

    /// <summary>
    /// Gets the tone-mapped derived image (tmap) whose gain map applies to the primary item, found as libavif finds it: the file
    /// has the tmap brand, an altr group holds the tmap item and the primary item, and the tmap item's dimg references are the
    /// primary item and the gain map image. Otherwise <see langword="null"/>.
    /// </summary>
    internal HeifItem? ToneMap { get; private set; }

    /// <summary>
    /// Gets Apple's HDRGainMap auxiliary image of the primary item (auxC urn:com:apple:photo:2020:aux:hdrgainmap), used when there
    /// is no tmap item; its cells are <see cref="GainMapCells"/>. Otherwise <see langword="null"/>.
    /// </summary>
    internal HeifItem? AppleGainMap { get; private set; }

    /// <summary>Gets the XMP item that describes <see cref="AppleGainMap"/> (newer iPhones put its headroom there), or null.</summary>
    internal HeifItem? AppleGainMapXmp { get; private set; }

    /// <summary>Gets the gain map image's coded items (a grid's cells, or the item alone).</summary>
    internal IReadOnlyList<HeifItem> GainMapCells { get; private set; } = [];

    /// <summary>Gets how the gain map's cells tile: rows, columns and output size.</summary>
    internal (int Rows, int Columns, int Width, int Height) GainMapLayout { get; private set; }

    /// <summary>
    /// Gets the sample transform derived image (sato, AVIF 1.2) that the file prefers to the primary item, when it is used: its
    /// expression and its input images, the primary among them. Load then gives its output, at its own depth. Otherwise
    /// <see langword="null"/>.
    /// </summary>
    internal HeifSampleTransform? SampleTransform { get; private set; }

    /// <summary>Gets or sets whether <see cref="Resolve"/> looks for a sample transform (AVIF's do); set before it runs.</summary>
    private protected bool UseSampleTransforms { get; set; }

    /// <summary>Gets whether Load gives alpha: there is an alpha image, or an overlay's canvas is not opaque.</summary>
    internal bool HasAlpha => Alpha is not null || Overlay is { Fill: [_, _, _, < 0xFFFF] };

    /// <summary>Gets whether the color is premultiplied by the alpha (a prem reference from the color item to the alpha item).</summary>
    internal bool AlphaPremultiplied { get; private set; }

    /// <summary>Gets the clean aperture's crop of the image, or <see langword="null"/>.</summary>
    internal (int X, int Y, int Width, int Height)? Crop { get; private set; }

    /// <summary>Gets the clap property, valid or not, or <see langword="null"/>.</summary>
    internal CleanAperture? CleanAperture { get; private set; }

    /// <summary>Gets irot's quarter turns anticlockwise, or 0.</summary>
    internal int Rotation { get; private set; }

    /// <summary>Gets imir's axis (0 top to bottom, 1 left to right), or <see langword="null"/>.</summary>
    internal int? Mirror { get; private set; }

    /// <summary>Gets clli's levels, or <see langword="null"/>.</summary>
    internal (int MaxCll, int MaxFall)? ContentLightLevel { get; private set; }

    /// <summary>Gets mdcv, or <see langword="null"/>.</summary>
    internal MasteringDisplay? MasteringDisplay { get; private set; }

    /// <summary>Gets the Exif items that describe the primary item, in iinf order.</summary>
    internal List<HeifItem> ExifItems { get; } = [];

    /// <summary>Gets the XMP items (mime application/rdf+xml) that describe the primary item, in iinf order.</summary>
    internal List<HeifItem> XmpItems { get; } = [];

    /// <summary>Gets the color (CICP and range) the image is in: the nclx property's, else the coded stream's.</summary>
    internal Colors.ColorCodePoints CodePoints => Nclx is NclxColor n
        ? new Colors.ColorCodePoints((byte)n.Primaries, (byte)n.Transfer, (byte)n.Matrix, n.FullRange)
        : StreamCodePoints;

    /// <summary>Gets the display orientation irot and imir give, applied after clap.</summary>
    internal ImageOrientation Orientation => Orient(Rotation, Mirror);

    /// <summary>Gets the bits a sample has, from the coding configuration of the (first cell of the) primary image.</summary>
    internal abstract int BitDepth { get; }

    /// <summary>Gets whether the image is coded as luma only.</summary>
    internal abstract bool Monochrome { get; }

    /// <summary>Gets 1 when chroma has half the luma columns.</summary>
    internal abstract int SubsamplingX { get; }

    /// <summary>Gets 1 when chroma has half the luma rows.</summary>
    internal abstract int SubsamplingY { get; }

    /// <summary>Gets the chroma format.</summary>
    internal Pixels.ChromaFormat Chroma => Monochrome ? Pixels.ChromaFormat.Yuv400
        : SubsamplingX == 0 ? Pixels.ChromaFormat.Yuv444
        : SubsamplingY == 0 ? Pixels.ChromaFormat.Yuv422
        : Pixels.ChromaFormat.Yuv420;

    /// <summary>Gets where chroma samples sit relative to luma, as the coding configuration gives it.</summary>
    internal abstract Pixels.ChromaSiting ChromaSiting { get; }

    /// <summary>Gets the type of the items the codec reads, such as av01 or hvc1.</summary>
    private protected abstract uint CodedType { get; }

    /// <summary>Gets the first part of the image's diagnostic ids, such as "Avif".</summary>
    private protected abstract string DiagnosticPrefix { get; }

    /// <summary>Gets the color the coded stream itself gives, for when there is no nclx property.</summary>
    private protected abstract Colors.ColorCodePoints StreamCodePoints { get; }

    // Each orientation as the matrix that maps stored coordinates (x right, y down) to displayed ones, in EXIF order 1 to 8.
    private static ReadOnlySpan<sbyte> Matrices => [1, 0, 0, 1, -1, 0, 0, 1, -1, 0, 0, -1, 1, 0, 0, -1, 0, 1, 1, 0, 0, -1, 1, 0, 0, -1, -1, 0, 0, 1, -1, 0];

    /// <summary>Gets the orientation that shows pixels as <paramref name="first"/> and then <paramref name="second"/> do.</summary>
    internal static ImageOrientation Combine(ImageOrientation first, ImageOrientation second)
    {
        ReadOnlySpan<sbyte> x = Matrices.Slice(4 * ((int)first - 1), 4), y = Matrices.Slice(4 * ((int)second - 1), 4);
        return Of((y[0] * x[0]) + (y[1] * x[2]), (y[0] * x[1]) + (y[1] * x[3]), (y[2] * x[0]) + (y[3] * x[2]), (y[2] * x[1]) + (y[3] * x[3]));
    }

    private static ImageOrientation Of(int a, int b, int c, int d)
    {
        for (int o = 0; o < 8; o++)
        {
            if (Matrices[4 * o] == a && Matrices[(4 * o) + 1] == b && Matrices[(4 * o) + 2] == c && Matrices[(4 * o) + 3] == d)
            {
                return (ImageOrientation)(o + 1);
            }
        }

        return ImageOrientation.Normal;
    }

    /// <summary>Gets the EXIF orientation that rotating anticlockwise by <paramref name="quarterTurns"/>, then mirroring, gives.</summary>
    internal static ImageOrientation Orient(int quarterTurns, int? mirror)
    {
        (int a, int b, int c, int d) = (1, 0, 0, 1);
        for (int i = 0; i < (quarterTurns & 3); i++)
        {
            // A quarter turn anticlockwise on screen: (x, y) to (y, -x).
            (a, b, c, d) = (c, d, -a, -b);
        }

        if (mirror == 1)
        {
            (a, b) = (-a, -b);
        }
        else if (mirror == 0)
        {
            (c, d) = (-c, -d);
        }

        return Of(a, b, c, d);
    }

    /// <summary>Gets a parsed container's primary item, checking that it is one of <paramref name="types"/>.</summary>
    private protected static HeifItem FindPrimary(HeifFile heif, Func<uint, bool> understood, params uint[] types)
    {
        string name = heif.FormatName;
        if (!heif.HasMeta)
        {
            throw new UnsupportedFormatException($"The {name} file has no meta box: it holds an image sequence only, which Egami does not read yet.");
        }

        heif.MarkUnsupportedEssential(understood);
        if (heif.PrimaryItem is not HeifItem primary)
        {
            throw Corrupt(heif, heif.PrimaryItemId == 0 ? $"The {name} file has no primary item (pitm box)." : $"The primary item, {heif.PrimaryItemId}, has no iinf entry.");
        }

        if (Array.IndexOf(types, primary.Type) < 0)
        {
            throw new UnsupportedFormatException($"The {name} file's primary item is a \"{IsoTypes.ToString(primary.Type)}\" item; Egami reads {string.Join(", ", types[..^1].Select(IsoTypes.ToString))} and {IsoTypes.ToString(types[^1])} items.");
        }

        return primary;
    }

    /// <summary>Finds the image's cells, color, geometry, alpha, gain map and metadata items.</summary>
    private protected void Resolve()
    {
        HeifFile heif = Heif;
        if (Primary.UnsupportedEssential != 0)
        {
            throw new UnsupportedFormatException($"The {heif.FormatName} file's primary item has an essential \"{IsoTypes.ToString(Primary.UnsupportedEssential)}\" property Egami does not understand.");
        }

        if (Primary.Type == Grid)
        {
            (List<HeifItem> cells, int rows, int columns, int width, int height) = ReadGrid(Primary);
            (Cells, GridSize, Width, Height) = (cells, (rows, columns), width, height);
        }
        else if (Primary.Type == Iovl)
        {
            ReadOverlay();
        }
        else
        {
            Cells = [Primary];
            (Width, Height) = Extents(Primary);
        }

        HeifItem first = Cells[0];
        ReadCoding(first);

        // The color, geometry and HDR properties sit on the primary item; a grid's cells may carry them too.
        foreach ((HeifProperty property, _) in heif.PropertiesOf(Primary))
        {
            if (property.Type == AvifProperties.Colr)
            {
                (NclxColor? nclx, ReadOnlyMemory<byte> icc) = AvifProperties.ReadColor(heif, property);
                Nclx ??= nclx;
                if (Icc.IsEmpty)
                {
                    Icc = icc;
                }
            }
            else if (property.Type == AvifProperties.Clap)
            {
                CleanAperture = AvifProperties.ReadCleanAperture(heif, property);
                Crop = CleanAperture.Value.CropRectangle(Width, Height);
            }
            else if (property.Type == AvifProperties.Irot)
            {
                Rotation = AvifProperties.ReadRotation(heif, property);
            }
            else if (property.Type == AvifProperties.Imir)
            {
                Mirror = AvifProperties.ReadMirror(heif, property);
            }
            else if (property.Type == AvifProperties.Clli)
            {
                ContentLightLevel = AvifProperties.ReadContentLightLevel(heif, property);
            }
            else if (property.Type == AvifProperties.Mdcv)
            {
                MasteringDisplay = AvifProperties.ReadMasteringDisplay(heif, property);
            }
        }

        if (Nclx is null && Icc.IsEmpty && Primary.Type != CodedType)
        {
            foreach ((HeifProperty property, _) in heif.PropertiesOf(first))
            {
                if (property.Type == AvifProperties.Colr)
                {
                    (NclxColor? nclx, ReadOnlyMemory<byte> icc) = AvifProperties.ReadColor(heif, property);
                    Nclx ??= nclx;
                    Icc = Icc.IsEmpty ? icc : Icc;
                }
            }
        }

        FindAlpha();
        if (Overlay is not null)
        {
            LayerAlphas = AlphasOf(Cells, grids: true).ToDictionary(pair => pair.Key,
                pair => (pair.Value, Array.IndexOf(heif.Item(pair.Key)!.ReferencesOf(Prem), pair.Value.Id) >= 0));
        }

        if (UseSampleTransforms)
        {
            FindSampleTransform();
        }

        FindGainMap();
        if (ToneMap is null)
        {
            FindAppleGainMap();
        }

        foreach (HeifItem item in heif.Items)
        {
            if (Array.IndexOf(item.ReferencesOf(Cdsc), Primary.Id) < 0 || item.UnsupportedEssential != 0)
            {
                continue;
            }

            if (item.Type == Exif)
            {
                ExifItems.Add(item);
            }
            else if (item.Type == IsoTypes.Mime && item.ContentType == "application/rdf+xml")
            {
                XmpItems.Add(item);
            }
        }
    }

    private void FindAlpha()
    {
        HeifFile heif = Heif;
        foreach (HeifItem item in heif.Items)
        {
            if (item.UnsupportedEssential != 0 || (item.Type != CodedType && item.Type != Grid))
            {
                continue;
            }

            uint[] owners = item.ReferencesOf(Auxl);
            if (owners.Length == 0 || owners[0] != Primary.Id)
            {
                continue;
            }

            if (!IsAlpha(item))
            {
                continue;
            }

            Alpha = item;
            AlphaPremultiplied = Array.IndexOf(Primary.ReferencesOf(Prem), item.Id) >= 0;
            if (item.Type == Grid)
            {
                (List<HeifItem> cells, int rows, int columns, int width, int height) = ReadGrid(item);
                (AlphaCells, AlphaLayout) = (cells, (rows, columns, width, height));
            }
            else
            {
                (int width, int height) = Extents(item);
                (AlphaCells, AlphaLayout) = ([item], (1, 1, width, height));
            }

            return;
        }

        // libavif's grid files may give each color cell its own alpha item instead of an alpha grid; every cell needs one.
        if (Primary.Type == Grid)
        {
            Dictionary<uint, HeifItem> byCell = AlphasOf(Cells, grids: false);
            List<HeifItem> alphas = [];
            foreach (HeifItem cell in Cells)
            {
                if (!byCell.TryGetValue(cell.Id, out HeifItem? found))
                {
                    return;
                }

                alphas.Add(found);
            }

            Alpha = alphas[0];
            (AlphaCells, AlphaLayout) = (alphas, (GridSize.Rows, GridSize.Columns, Width, Height));
            AlphaPremultiplied = Array.IndexOf(Cells[0].ReferencesOf(Prem), alphas[0].Id) >= 0;
        }
    }

    // The alpha image of each of the items that has one, the first in iinf order: found in one pass over the file's items, as a grid
    // or overlay has many inputs and a file many items.
    private Dictionary<uint, HeifItem> AlphasOf(IReadOnlyList<HeifItem> inputs, bool grids)
    {
        HashSet<uint> ids = [.. inputs.Select(i => i.Id)];
        Dictionary<uint, HeifItem> alphas = [];
        foreach (HeifItem item in Heif.Items)
        {
            if (item.UnsupportedEssential != 0 || (item.Type != CodedType && !(grids && item.Type == Grid)))
            {
                continue;
            }

            uint[] owners = item.ReferencesOf(Auxl);
            if (owners.Length > 0 && ids.Contains(owners[0]) && !alphas.ContainsKey(owners[0]) && IsAlpha(item))
            {
                alphas.Add(owners[0], item);
            }
        }

        return alphas;
    }

    /// <summary>
    /// Finds a sato item that an altr group prefers to the primary item (listed before it), as libavif finds it, whose inputs are
    /// all coded items or grids of the image's size, the primary's alpha matched by an alpha on every other input. An item readers
    /// ignore (another version, reserved tokens) or one of a depth Egami cannot hold leaves the primary item, the fallback, in use.
    /// </summary>
    private void FindSampleTransform()
    {
        HeifFile heif = Heif;
        if (Overlay is not null)
        {
            return;
        }

        uint thmb = IsoTypes.Of("thmb");
        foreach (HeifEntityGroup group in heif.Groups)
        {
            int primaryAt = Array.IndexOf(group.Entities, Primary.Id);
            if (group.Type != Altr || primaryAt <= 0)
            {
                continue;
            }

            foreach (uint id in group.Entities.AsSpan(0, primaryAt))
            {
                if (heif.Item(id) is not HeifItem sato || sato.Type != Sato || sato.UnsupportedEssential != 0 || sato.ReferencesOf(thmb).Length > 0)
                {
                    continue;
                }

                uint[] inputs = sato.ReferencesOf(Dimg);
                if (inputs.Length is 0 or > 32 || heif.Property(sato, AvifProperties.Pixi) is not HeifProperty pixi
                    || AvifProperties.ReadPixelInformation(heif, pixi) is not [byte depth, ..] || depth is < 1 or > 16 || heif.Property(sato, AvifProperties.Clap) is not null)
                {
                    continue;
                }

                if (AvifSampleTransform.Parse(heif.ItemPrefix(sato, AvifSampleTransform.MaxDataLength + 1).Span, inputs.Length, depth, heif.FormatName) is not AvifSampleTransform expression)
                {
                    continue;
                }

                List<HeifSampleInput> sources = [];
                foreach (uint input in inputs)
                {
                    if (SampleInput(input) is not HeifSampleInput source)
                    {
                        break;
                    }

                    sources.Add(source);
                }

                if (sources.Count == inputs.Length)
                {
                    SampleTransform = new HeifSampleTransform(sato, expression, sources);
                    return;
                }
            }
        }
    }

    /// <summary>Gets an input of a sample transform: the primary image itself, or another coded item or grid of the same size, with its alpha.</summary>
    private HeifSampleInput? SampleInput(uint id)
    {
        HeifFile heif = Heif;
        if (id == Primary.Id)
        {
            return new HeifSampleInput(Primary, Cells, (GridSize.Rows, GridSize.Columns, Width, Height), AlphaCells, AlphaLayout);
        }

        if (heif.Item(id) is not HeifItem item || item.UnsupportedEssential != 0 || (item.Type != CodedType && item.Type != Grid))
        {
            return null;
        }

        (IReadOnlyList<HeifItem> cells, (int Rows, int Columns, int Width, int Height) layout) = Tiles(item);
        if (layout.Width != Width || layout.Height != Height)
        {
            return null;
        }

        IReadOnlyList<HeifItem> alphaCells = [];
        (int Rows, int Columns, int Width, int Height) alphaLayout = default;
        foreach (HeifItem candidate in heif.Items)
        {
            uint[] owners = candidate.ReferencesOf(Auxl);
            if (candidate.UnsupportedEssential == 0 && owners.Length > 0 && owners[0] == id && (candidate.Type == CodedType || candidate.Type == Grid) && IsAlpha(candidate))
            {
                (alphaCells, alphaLayout) = Tiles(candidate);
                break;
            }
        }

        return (alphaCells.Count > 0) != (Alpha is not null) ? null : new HeifSampleInput(item, cells, layout, alphaCells, alphaLayout);
    }

    /// <summary>Gets an image item's coded items and how they tile: a grid's cells, or the coded item alone.</summary>
    internal (IReadOnlyList<HeifItem> Cells, (int Rows, int Columns, int Width, int Height) Layout) Tiles(HeifItem item)
    {
        if (item.Type == Grid)
        {
            (List<HeifItem> cells, int rows, int columns, int width, int height) = ReadGrid(item);
            return (cells, (rows, columns, width, height));
        }

        (int w, int h) = Extents(item);
        return ([item], (1, 1, w, h));
    }

    private void FindGainMap()
    {
        HeifFile heif = Heif;
        if (!heif.HasBrand(Tmap))
        {
            return;
        }

        foreach (HeifEntityGroup group in heif.Groups)
        {
            if (group.Type != Altr || Array.IndexOf(group.Entities, Primary.Id) < 0)
            {
                continue;
            }

            // The group lists its alternatives by preference; libavif takes the gain map only when the tmap item comes first.
            foreach (uint id in group.Entities.AsSpan(0, Math.Min(1, group.Entities.Length)))
            {
                if (heif.Item(id) is not HeifItem tmap || tmap.Type != Tmap || tmap.UnsupportedEssential != 0)
                {
                    continue;
                }

                uint[] inputs = tmap.ReferencesOf(Dimg);
                if (inputs.Length != 2 || inputs[0] != Primary.Id || heif.Item(inputs[1]) is not HeifItem map || map.UnsupportedEssential != 0)
                {
                    continue;
                }

                if (map.Type == Grid)
                {
                    try
                    {
                        (List<HeifItem> cells, int rows, int columns, int width, int height) = ReadGrid(map);
                        (GainMapCells, GainMapLayout) = (cells, (rows, columns, width, height));
                    }
                    catch (EgamiException e)
                    {
                        heif.Problems.Add(new HeifProblem($"{DiagnosticPrefix}.GainMapDropped", $"The gain map grid could not be read ({e.Message}); the image loads as SDR only.", null));
                        return;
                    }
                }
                else if (map.Type == CodedType)
                {
                    (int width, int height) = Extents(map);
                    (GainMapCells, GainMapLayout) = ([map], (1, 1, width, height));
                }
                else
                {
                    continue;
                }

                ToneMap = tmap;
                return;
            }
        }
    }

    /// <summary>Finds Apple's HDRGainMap auxiliary image of the primary item, and the XMP item that describes it.</summary>
    private void FindAppleGainMap()
    {
        HeifFile heif = Heif;
        foreach (HeifItem item in heif.Items)
        {
            if (item.UnsupportedEssential != 0 || (item.Type != CodedType && item.Type != Grid) || Array.IndexOf(item.ReferencesOf(Auxl), Primary.Id) < 0
                || AuxiliaryType(item) != AppleGainMapUrn)
            {
                continue;
            }

            try
            {
                if (item.Type == Grid)
                {
                    (List<HeifItem> cells, int rows, int columns, int width, int height) = ReadGrid(item);
                    (GainMapCells, GainMapLayout) = (cells, (rows, columns, width, height));
                }
                else
                {
                    (int width, int height) = Extents(item);
                    (GainMapCells, GainMapLayout) = ([item], (1, 1, width, height));
                }
            }
            catch (EgamiException e)
            {
                heif.Problems.Add(new HeifProblem($"{DiagnosticPrefix}.GainMapDropped", $"The gain map grid could not be read ({e.Message}); the image loads as SDR only.", null));
                return;
            }

            AppleGainMap = item;
            AppleGainMapXmp = heif.Items.FirstOrDefault(x => x.Type == IsoTypes.Mime && x.ContentType == "application/rdf+xml"
                && Array.IndexOf(x.ReferencesOf(Cdsc), item.Id) >= 0);
            return;
        }
    }

    /// <summary>
    /// Lists every item with what it is to the primary image: alpha and gain map roles first, then thumbnails (thmb), depth and
    /// other auxiliary images (auxl), the inputs of derived images (dimg) and tmap items, Exif and XMP, and the rest.
    /// </summary>
    internal List<(HeifItem Item, HeifItemRole Role, Size Size, string? AuxiliaryType)> ItemRoles()
    {
        HeifFile heif = Heif;
        HashSet<uint> alpha = [.. AlphaCells.Select(i => i.Id), .. SampleTransform?.Inputs.SelectMany(i => i.AlphaCells).Select(i => i.Id) ?? []];
        if (Alpha is HeifItem a)
        {
            alpha.Add(a.Id);
        }

        HashSet<uint> derived = [.. heif.Items.SelectMany(i => i.ReferencesOf(Dimg)), .. heif.Items.Where(i => i.Type == Tmap || i.Type == Sato).Select(i => i.Id)];
        derived.Remove(Primary.Id);
        uint gainMap = ToneMap is HeifItem tmap ? tmap.ReferencesOf(Dimg)[1] : AppleGainMap?.Id ?? 0;
        uint thmb = IsoTypes.Of("thmb");
        List<(HeifItem, HeifItemRole, Size, string?)> roles = [];
        foreach (HeifItem item in heif.Items)
        {
            string? auxType = null;
            Size size = default;
            foreach ((HeifProperty property, _) in heif.PropertiesOf(item))
            {
                if (property.Type == AvifProperties.AuxC)
                {
                    auxType = AuxiliaryType(property);
                }
                else if (property.Type == AvifProperties.Ispe)
                {
                    (int w, int h) = AvifProperties.ReadSpatialExtents(heif, property);
                    size = new Size(w, h);
                }
            }

            uint[] auxl = item.ReferencesOf(Auxl);
            HeifItemRole role = item.Id == Primary.Id ? HeifItemRole.Primary
                : alpha.Contains(item.Id) ? HeifItemRole.Alpha
                : item.Id == gainMap ? HeifItemRole.GainMap
                : item.ReferencesOf(thmb).Length > 0 ? HeifItemRole.Thumbnail
                : auxl.Length > 0 && auxType is "urn:mpeg:mpegB:cicp:systems:auxiliary:depth" or "urn:mpeg:hevc:2015:auxid:2" ? HeifItemRole.Depth
                : auxl.Length > 0 ? HeifItemRole.Auxiliary
                : derived.Contains(item.Id) ? HeifItemRole.Derived
                : item.Type == Exif || item.Type == IsoTypes.Mime ? HeifItemRole.Metadata
                : HeifItemRole.Other;
            roles.Add((item, role, size, auxType));
        }

        return roles;
    }

    /// <summary>
    /// Gets the rectangle an item's own clean aperture keeps of its image of the size given; all of it without a clap property
    /// that fits the image.
    /// </summary>
    internal (int X, int Y, int Width, int Height) CropOf(HeifItem item, int width, int height) =>
        Heif.Property(item, AvifProperties.Clap) is HeifProperty clap
            && AvifProperties.ReadCleanAperture(Heif, clap).CropRectangle(width, height) is (int x, int y, int w, int h)
            ? (x, y, w, h)
            : (0, 0, width, height);

    /// <summary>Gets the display orientation an item's own irot and imir give.</summary>
    internal ImageOrientation OrientationOf(HeifItem item)
    {
        int rotation = 0;
        int? mirror = null;
        foreach ((HeifProperty property, _) in Heif.PropertiesOf(item))
        {
            if (property.Type == AvifProperties.Irot)
            {
                rotation = AvifProperties.ReadRotation(Heif, property);
            }
            else if (property.Type == AvifProperties.Imir)
            {
                mirror = AvifProperties.ReadMirror(Heif, property);
            }
        }

        return Orient(rotation, mirror);
    }

    /// <summary>The auxiliary type of Apple's HDR gain map image.</summary>
    internal const string AppleGainMapUrn = "urn:com:apple:photo:2020:aux:hdrgainmap";

    /// <summary>Gets an item's auxiliary type (auxC), or null.</summary>
    private string? AuxiliaryType(HeifItem item)
    {
        foreach ((HeifProperty property, _) in Heif.PropertiesOf(item))
        {
            if (property.Type == AvifProperties.AuxC)
            {
                return AuxiliaryType(property);
            }
        }

        return null;
    }

    // Many items, and many associations of one item, may name one property; its string is made once.
    private readonly Dictionary<HeifProperty, string> _auxiliaryTypes = new(ReferenceEqualityComparer.Instance);

    private string AuxiliaryType(HeifProperty property)
    {
        if (!_auxiliaryTypes.TryGetValue(property, out string? type))
        {
            _auxiliaryTypes[property] = type = AvifProperties.ReadAuxiliaryType(Heif, property);
        }

        return type;
    }

    private bool IsAlpha(HeifItem item)
    {
        foreach ((HeifProperty property, _) in Heif.PropertiesOf(item))
        {
            if (property.Type == AvifProperties.AuxC
                && (AvifProperties.IsAuxiliaryType(Heif, property, AvifProperties.AlphaUrnUtf8)
                    || AvifProperties.IsAuxiliaryType(Heif, property, AvifProperties.HevcAlphaUrnUtf8)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Reads a grid item (HEIF 6.6.2.3.2): its coded cells in order, rows, columns and output size.</summary>
    internal (List<HeifItem> Cells, int Rows, int Columns, int Width, int Height) ReadGrid(HeifItem grid)
    {
        HeifFile heif = Heif;
        ReadOnlySpan<byte> data = heif.ItemPrefix(grid, 12).Span;
        if (data.Length < 8 || data[0] != 0)
        {
            throw Corrupt(heif, data.Length < 8 ? "The grid item's data is cut off." : $"The grid item's version is {data[0]}, not 0.");
        }

        bool large = (data[1] & 1) != 0;
        int rows = data[2] + 1, columns = data[3] + 1;
        if (large && data.Length < 12)
        {
            throw Corrupt(heif, "The grid item's data is cut off.");
        }

        uint width = large ? BinaryPrimitives.ReadUInt32BigEndian(data[4..]) : BinaryPrimitives.ReadUInt16BigEndian(data[4..]);
        uint height = large ? BinaryPrimitives.ReadUInt32BigEndian(data[8..]) : BinaryPrimitives.ReadUInt16BigEndian(data[6..]);
        if (width == 0 || height == 0 || width > int.MaxValue || height > int.MaxValue)
        {
            throw Corrupt(heif, $"The grid's output size is {width} x {height}.");
        }

        uint[] ids = grid.ReferencesOf(Dimg);
        if (ids.Length != rows * columns)
        {
            throw Corrupt(heif, $"The {rows} x {columns} grid has {ids.Length} cells.");
        }

        return (Coded(ids, "grid cell"), rows, columns, (int)width, (int)height);
    }

    /// <summary>Reads an overlay item (HEIF 6.6.2.3.3): the canvas fill and size, and where each layer goes.</summary>
    private void ReadOverlay()
    {
        HeifFile heif = Heif;
        uint[] ids = Primary.ReferencesOf(Dimg);

        // At most version, flags, the fill, the canvas size and an offset for each layer in 32-bit fields.
        ReadOnlySpan<byte> data = heif.ItemPrefix(Primary, 18 + (8 * ids.Length)).Span;
        if (data.Length < 2 || data[0] != 0)
        {
            throw Corrupt(heif, data.Length < 2 ? "The overlay item's data is cut off." : $"The overlay item's version is {data[0]}, not 0.");
        }

        if (ids.Length == 0)
        {
            throw Corrupt(heif, "The overlay item has no layers (dimg references).");
        }

        // version, flags (bit 0: 32-bit fields), the RGBA canvas fill, the canvas size, then each layer's offset.
        bool large = (data[1] & 1) != 0;
        int field = large ? 4 : 2;
        if (data.Length < 10 + (2 * field) + (ids.Length * 2 * field))
        {
            throw Corrupt(heif, "The overlay item's data is cut off.");
        }

        ushort[] fill = new ushort[4];
        for (int i = 0; i < 4; i++)
        {
            fill[i] = BinaryPrimitives.ReadUInt16BigEndian(data[(2 + (2 * i))..]);
        }

        long width = Unsigned(data, 10), height = Unsigned(data, 10 + field);
        if (width == 0 || height == 0 || width > int.MaxValue || height > int.MaxValue)
        {
            throw Corrupt(heif, $"The overlay's canvas is {width} x {height}.");
        }

        (int X, int Y)[] offsets = new (int, int)[ids.Length];
        for (int i = 0, at = 10 + (2 * field); i < ids.Length; i++, at += 2 * field)
        {
            offsets[i] = large
                ? (BinaryPrimitives.ReadInt32BigEndian(data[at..]), BinaryPrimitives.ReadInt32BigEndian(data[(at + 4)..]))
                : (BinaryPrimitives.ReadInt16BigEndian(data[at..]), BinaryPrimitives.ReadInt16BigEndian(data[(at + 2)..]));
        }

        Cells = Coded(ids, "overlay layer");
        Overlay = new HeifOverlay(fill, (int)width, (int)height, offsets);
        (Width, Height) = ((int)width, (int)height);

        long Unsigned(ReadOnlySpan<byte> d, int position) => large ? BinaryPrimitives.ReadUInt32BigEndian(d[position..]) : BinaryPrimitives.ReadUInt16BigEndian(d[position..]);
    }

    /// <summary>Gets the coded items a derived image references, which must exist and be understood.</summary>
    private List<HeifItem> Coded(uint[] ids, string role)
    {
        HeifFile heif = Heif;
        List<HeifItem> cells = [];
        foreach (uint id in ids)
        {
            HeifItem cell = heif.Item(id) ?? throw Corrupt(heif, $"A {role}, item {id}, has no iinf entry.");
            if (cell.Type != CodedType)
            {
                throw new UnsupportedFormatException($"A {role} is a \"{IsoTypes.ToString(cell.Type)}\" item; Egami reads {IsoTypes.ToString(CodedType)} ones.");
            }

            if (cell.UnsupportedEssential != 0)
            {
                throw new UnsupportedFormatException($"A {role} has an essential \"{IsoTypes.ToString(cell.UnsupportedEssential)}\" property Egami does not understand.");
            }

            cells.Add(cell);
        }

        return cells;
    }

    /// <summary>Gets an item's ispe size.</summary>
    internal (int Width, int Height) Extents(HeifItem item) =>
        Heif.Property(item, AvifProperties.Ispe) is HeifProperty ispe
            ? AvifProperties.ReadSpatialExtents(Heif, ispe)
            : throw Corrupt(Heif, $"{Capital(item)} has no ispe property.");

    /// <summary>Reads the codec's configuration of the (first cell of the) primary image.</summary>
    private protected abstract void ReadCoding(HeifItem first);

    private protected static string Capital(HeifItem item) => "I" + item.ToString()[1..];

    private protected static CorruptDataException Corrupt(HeifFile heif, string problem) => new(heif.FormatName, -1, problem);
}

/// <summary>A sample transform derived image (sato) in use: the item, its expression, and its inputs in reference order.</summary>
/// <param name="Item">The sato item.</param>
/// <param name="Expression">Its expression.</param>
/// <param name="Inputs">Its input images.</param>
internal sealed record HeifSampleTransform(HeifItem Item, AvifSampleTransform Expression, IReadOnlyList<HeifSampleInput> Inputs);

/// <summary>An input image of a sample transform: the item, its coded cells and their layout, and its alpha image's cells and layout.</summary>
/// <param name="Item">The coded item or grid.</param>
/// <param name="Cells">Its coded items: a grid's cells, or the item alone.</param>
/// <param name="Layout">How the cells tile.</param>
/// <param name="AlphaCells">Its alpha image's coded items, or none.</param>
/// <param name="AlphaLayout">How the alpha cells tile.</param>
internal sealed record HeifSampleInput(HeifItem Item, IReadOnlyList<HeifItem> Cells, (int Rows, int Columns, int Width, int Height) Layout,
    IReadOnlyList<HeifItem> AlphaCells, (int Rows, int Columns, int Width, int Height) AlphaLayout);

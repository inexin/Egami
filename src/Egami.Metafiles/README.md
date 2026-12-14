# Egami.Metafiles

Egami.Metafiles plays Windows metafiles and CGM.

- Reads WMF, EMF and EMF+ (and WMZ and EMZ) and plays them onto Egami.Drawing's canvas, so they stay vectors in PDF and SVG
  output and rasterize on any OS.
- Reads CGM (ISO/IEC 8632) in the binary and clear text encodings, a `Metafile` for each picture: lines, filled, hatched and
  gradient areas, arcs, splines, text, cell arrays, tiled images and segments, with a warning for what is not drawn.
  Lists a picture's WebCGM objects (`Metafile.Objects`): hotspots with their links, and layers, whose visibility it follows.
- Draws them at a DPI or a size onto rasters, or stretched to a box on any canvas, as Word does.
- Registered in a context (`WithFormat(MetafileFormat.Info)`), `Raster.Load` reads all of these, and core Egami draws the
  WMF previews of EPS files.

See the [Windows metafiles guide](https://inexin.github.io/Egami/v1/articles/guides/metafiles.html).

Egami is MIT-licensed, fully managed C# for .NET 10: no native binaries, no P/Invoke and no third-party dependencies, trimming
and Native AOT clean. Documentation: [inexin.github.io/Egami](https://inexin.github.io/Egami/). Source and changelog:
[github.com/inexin/Egami](https://github.com/inexin/Egami).

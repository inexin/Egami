# Egami.Metafiles

Egami.Metafiles plays Windows metafiles and CGM.

- Reads WMF, EMF and EMF+ (and WMZ and EMZ) and plays them onto Egami.Drawing's canvas, so they stay vectors in PDF and SVG
  output and rasterize on any OS.
- Reads binary CGM (ISO/IEC 8632), a `Metafile` for each picture: lines, markers, filled areas, arcs and text so far, with a
  warning for what is not drawn yet.
- Draws them at a DPI or a size onto rasters, or stretched to a box on any canvas, as Word does.
- Registered in a context (`WithFormat(MetafileFormat.Info)`), draws the WMF previews of EPS files when core Egami loads them.

See the [Windows metafiles guide](https://inexin.github.io/Egami/v1/articles/guides/metafiles.html).

Egami is MIT-licensed, fully managed C# for .NET 10: no native binaries, no P/Invoke and no third-party dependencies, trimming
and Native AOT clean. Documentation: [inexin.github.io/Egami](https://inexin.github.io/Egami/). Source and changelog:
[github.com/inexin/Egami](https://github.com/inexin/Egami).

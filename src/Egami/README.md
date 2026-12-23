# Egami

Egami loads, edits and saves images in .NET 10.

- Reads and writes PNG and APNG, JPEG, GIF, WebP, AVIF, BMP, TGA, QOI, the Netpbm formats, TIFF, Radiance and OpenEXR, JPEG XL,
  ICO, CUR and ANI animated cursors; reads JPEG 2000, JPEG XR, JBIG2, CCITT fax, PSD with its layers, and EPS by Photoshop's
  image or the preview the file carries.
- Resizing and geometry, color management, tone and color, filters, compositing, masks, analysis and palettes; an OCR engine interface with hOCR and ALTO.
- C2PA Content Credentials of image files read and verified: signatures, trust and content hashes.
- Metadata (EXIF, XMP, IPTC, ICC) read without decoding, and edited without re-encoding in JPEG, PNG, WebP, GIF, TIFF, PSD, AVIF, HEIC and JPEG XL.
- Safe on untrusted files: size limits are checked before anything is allocated, and every reader is fuzz-tested.

```csharp
using Egami;

using Raster image = Raster.Load("photo.jpg");
image.Apply(ops => ops.AutoOrient().Fit(800, 800));
image.Save("photo-small.png");
```

Start with [Getting started](https://inexin.github.io/Egami/v1/articles/getting-started.html), the [formats](https://inexin.github.io/Egami/v1/articles/formats/index.html) and the
[guides](https://inexin.github.io/Egami/v1/articles/guides/index.html).

## Patents

The core package reads, writes and applies the adaptive HDR metadata of SMPTE ST 2094-50. SMPTE says patents are claimed for
that standard, to be licensed on reasonable and non-discriminatory terms. On the forms filed with SMPTE
(https://www.smpte.org/patent-statements), Google and NBCUniversal offer a licence free of charge; Apple offers one on
reasonable terms, which are not promised to be free. Egami's authors grant no patent rights and are not lawyers. Conversions
leave the curve alone with `ColorTransformOptions.FollowHeadroomCurve = false`.

Egami is MIT-licensed, fully managed C# for .NET 10: no native binaries, no P/Invoke and no third-party dependencies, trimming
and Native AOT clean. Documentation: [inexin.github.io/Egami](https://inexin.github.io/Egami/). Source and changelog:
[github.com/inexin/Egami](https://github.com/inexin/Egami).

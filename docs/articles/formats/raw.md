# Camera RAW

Camera RAW files hold the sensor data a camera recorded, before any processing. Egami reads DNG (.dng), the open RAW format
Adobe publishes, which phones, Leica, Pentax, Ricoh, Hasselblad and Adobe DNG Converter write, and the makers' own formats:
Canon CR2 and CR3, Nikon NEF and NRW, Pentax PEF, Sony ARW and SR2, Olympus ORF, Panasonic RW2 and RAW, Leica RWL,
Fujifilm RAF, Samsung SRW, GoPro GPR, Epson ERF, Mamiya MEF, Hasselblad 3FR and FFF, Canon CRW and Minolta MRW. It develops them into an image on load
([Canon CR3](#canon-cr3), [Samsung SRW](#samsung-srw), [GoPro GPR](#gopro-gpr),
[Epson, Mamiya and Hasselblad](#epson-erf-mamiya-mef-and-hasselblad-3fr-and-fff) and
[Canon CRW and Minolta MRW](#canon-crw-and-minolta-mrw) have what is particular to those).
[Developing camera RAW](../guides/camera-raw.md) is about choosing the develop. It reads through the Egami.Formats.Extended
package: register it with `WithRaw()` or `WithExtendedFormats()`
([Extended formats](extended.md)). RAW is detected ahead of TIFF, since a DNG file (like most maker formats) is a TIFF file;
without it, a DNG opens as TIFF and only its preview pages load.

| | |
| --- | --- |
| Reads | DNG 1.0 to 1.7: colour filter arrays of any pattern and LinearRaw, uncompressed 1 to 32-bit integers and 16, 24 or 32-bit floats, lossless JPEG, Deflate with the integer and floating-point predictors, lossy JPEG and JPEG XL, in strips or tiles, rows and columns in order or in fields (RowInterleaveFactor and ColumnInterleaveFactor, as Adobe DNG Converter stores JPEG XL); linearization tables, black level patterns and deltas, white levels, active area and default crop; opcode lists 1 to 3; camera profiles (dual-illuminant colour matrices, ForwardMatrix, HueSatMap, LookTable, tone curve); embedded previews. The maker formats of [Maker formats](#maker-formats) |
| Writes | DNG: any RAW file Egami reads, with its sensor data unchanged (`RawFormat.ConvertToDng`), and any raster (`Save` with `RawFormat.Info`): a RAW mosaic as a colour filter array DNG, anything else as LinearRaw |
| Natural pixel type | `Rgb16` in sRGB for a develop, or in the RGB space `ConvertColorTo` names; for `RawOutput.Mosaic`, `Gray16` (CFA) or `Rgb16` (LinearRaw), `GrayF32` or `RgbF32` for float data; for a preview, the JPEG's `Rgb8` |
| `FormatInfo` | `RawFormat.Info`: name `RAW`, extensions `.dng`, `.cr2`, `.nef`, `.nrw`, `.pef`, `.arw`, `.sr2`, `.orf`, `.rw2`, `.rwl`, `.raf`, `.cr3`, `.srw`, `.gpr`, `.erf`, `.mef`, `.3fr`, `.fff`, `.crw` and `.mrw`, with each format's MIME type. Panasonic's older `.raw` files are found by their header, not their extension |

[!code-csharp[](../../../tests/Egami.DocSamples/FormatsExtended.cs#raw-load)]

## What Load returns

`RawReaderOptions.Output` (a `RawOutput`) picks it:

- `Developed` (the default) runs the whole develop below.
- `HalfSize` develops at half the width and height: each 2 × 2 block of the mosaic is one pixel, so there is no demosaicing and
  the develop is about four times faster. A file without a color filter array (a LinearRaw or monochrome DNG) averages each
  2 × 2 block.
- `Preview` returns an embedded preview as the camera or converter rendered it, the largest unless `PreviewIndex` picks
  another. A file without one gives a half-size develop.
- `Mosaic` returns the sensor data as stored, nothing scaled, cropped or balanced, for a pipeline of your own; the pattern, the
  black and white levels and the rest are in `RawDetails`.

With `ReaderOptions.MinimumSize` (and no `Region`), Load returns the smallest preview that covers the size, else a half-size
develop if that does, else the full develop. LoadAll gives the developed image, then each preview.

[!code-csharp[](../../../tests/Egami.DocSamples/FormatsExtended.cs#raw-outputs)]

## Maker formats

A maker file goes through the same develop as a DNG. What a DNG carries in its tags comes from elsewhere:

- The sensor data is decoded by each maker's codec: Canon's sliced lossless JPEG and sRAW and mRAW, Nikon's Huffman coding and
  curve, packed uncompressed NEFs (12 and 14 bit, stored LSB-first, the Z series' rows padded to 16 bytes, and the D100's ten MSB-first
  12-bit samples in 16 bytes) and small raws (sNEF), Pentax's Huffman coding, Sony's ARW2, ARW1, lossless JPEG tiles and ARW6 (the Compressed and Compressed
  HQ raw of the ILCE-7RM6 and ILCE-7M5), Olympus's and Panasonic's own codings (Panasonic
  RawFormat 4 to 8, and the 12-bit packed and 16-bit data of older files without a RawFormat tag, such as the DMC-FZ8, FZ50
  and LX1 and the Leica Digilux 3), Fujifilm's compressed codec (lossless and lossy, X-Trans and Bayer), Samsung's three
  SRW codecs and the plain packings. Decoded mosaics are bit for bit those Adobe DNG Converter stores (on 41 CC0 sample files), but for defective
  pixels and clipping.
- White balance, black levels and crops come from the file and its maker note where it has them. The active area is the
  sensor's own (from the maker's sensor border tags, or the one Adobe gives the camera), with the default crop inside it, so a
  develop has the pixels around the crop to work with.
- Colour matrices, and levels and crops a file does not give, come from Egami's camera table: for each camera, what Adobe DNG
  Converter writes in a DNG of a sample file, measured as a black box. A camera that is not in the table develops with a
  generic matrix and a `CameraUnknown` warning. The older Olympus bodies' maker note (`OLYMP`, the E-1's generation) gives their
  white balance and black levels too.
- Canon sRAW and mRAW files and Nikon's small raws (sNEF, of the D810 and D4S) are LinearRaw (three samples a pixel), so `RawOutput.Mosaic` gives `Rgb16`. Fujifilm X-Trans
  sensors (6 × 6 pattern) are demosaiced by Egami's own gradient-weighted method whatever `Demosaic` says. A RAF's
  dynamic-range setting moves the baseline exposure as it does in Adobe's DNGs.

Not read: Sony SRF, Nikon's High Efficiency raws, the Sony A100, RAFs from before 2012 whose CFA section is not
a TIFF, and 14-bit packed RAFs, and the 12-bit Compressed mode of ARW6. They throw `NotSupportedException`.

## Canon CR3

Canon's CR3 files (EOS R and M bodies, the 250D, 850D and 90D, the 1D X Mark III and recent PowerShots) are an ISO base media
file. Egami reads their three previews, all JPEGs: the full-size one, a 1620 × 1080 (or 1440 × 1080) one and a 160 × 120
thumbnail; and their metadata: EXIF, GPS, and Canon's maker note as bytes in `RawDetails.MakerNote`. `Raster.Probe` gives the
sensor data's size, and `RawOutput.Preview` (with `PreviewIndex`, or `ReaderOptions.MinimumSize`) loads a preview.

The sensor data is coded with Canon's CRX codec, which Egami decodes in both its forms: lossless, and C-RAW (a quantised 5/3
wavelet). The mosaic matches Adobe DNG Converter's bit for bit inside the active area, and the black and white levels, the
as-shot white balance, the active area and the crop are read from the file, so a CR3 develops, loads as a mosaic and converts
to DNG like the other maker formats. A Dual Pixel RAW develops its main image, and a RAW burst (roll) file its first frame.
CRX data of encoding type 1 and the 8-bit single-plane form, which no camera is known to write, throw
`NotSupportedException`; their previews still load. The tiles and planes decode in parallel.

## Samsung SRW

Samsung's SRW files (the NX system cameras from the NX5 and NX10 to the NX1 and NX500, the Galaxy NX, and the EX1, EX2F and
WB2000 compacts) are TIFF files whose raw IFD's compression names the layout: 12-bit packed or 16-bit uncompressed data (the
NX5 to NX1100 generation, the EX1 and WB2000), or one of Samsung's three codecs: V0 (the NX300, NX2000, NX30 and Galaxy NX),
V1 (the NX mini, NX3000 and NX3300) and V2 (the NX1 and NX500, 12 or 14-bit). Over 22 CC0 sample files, one per body and
mode, the mosaic matches Adobe DNG Converter's bit for bit inside the active area. The black levels and the as-shot white
balance come from the maker note, the white level, active area, crop and colour matrices from the camera table. 12-bit packed
data under compression 32769, which no sample is known to have, throws `NotSupportedException`. The three codecs predict
from the rows above, so they decode on one thread. The Pentax-made GX-10, GX-20 and GX-1 (make SAMSUNG TECHWIN) are PEF
files.

## GoPro GPR

GoPro's GPR files (the HERO5 to HERO11 Black and the Fusion) are DNG files whose raw data is one VC-5 (SMPTE ST 2073) stream,
compression 9: four channels (green sum and difference, red and blue minus green) of three wavelet levels, run-length and
quantised. Egami decodes it and gets the mosaic back bit for bit as GoPro's own decoder writes it, and as Adobe DNG Converter
stores it, over all 17 CC0 sample files (14-bit red-green-green-blue for the HERO5 to HERO9 and the Fusion, 12-bit
green-blue-red-green for the HERO10 and HERO11). The channels decode in parallel, and peak memory stays under twice the mosaic.
GoPro writes the HERO8's colour matrices into every GPR; Adobe measured its own for the HERO7 and HERO10, so those two
cameras develop with the camera table's matrices, and a zero AsShotNeutral (the HERO10's) counts as none. A stream that is
not a four-channel Bayer image throws `NotSupportedException`; a damaged one leaves its tile black and adds a warning.
## Epson ERF, Mamiya MEF and Hasselblad 3FR and FFF

These four are TIFF files found by the Make in IFD0, as the other maker formats are (some big-endian FFF files put IFD0 after
their thumbnail, far from the file's start, and are found by the maker's name in the first 2 KB instead).
The names of these makers, and of Nikon, Sony, Pentax, Ricoh Imaging and Samsung, are also in ordinary TIFFs, such as scans
and edited pictures. A file whose IFD0 is a full-size picture, with no SubIFD under it and no mosaic, colour filter pattern or
maker's raw compression of its own, reads as a TIFF. The Lunar, Stellar, HV and Lusso, which Hasselblad sold on Sony's cameras,
write Sony's ARW and are read as it.

- **ERF** (Epson R-D1, R-D1s and R-D1x): the raw IFD holds 12-bit samples in 16-byte blocks, ten samples in 15 bytes and a pad
  byte. The maker note gives the four black levels and the picture's size; the picture starts at column 20, row 12 of the
  sensor, where the embedded preview registers against it (Adobe DNG Converter's crop of the same size starts at column 16
  on the R-D1 and R-D1s and at 23, 15 on the R-D1x). The preview is a JPEG whose first byte the file stores as 0xEE; Egami reads it
  as the JPEG it is.
- **MEF** (Mamiya ZD): uncompressed 12-bit data in TIFF's own packing, beside uncompressed RGB previews; the picture is the
  largest preview's size times its ratio to the sensor, centred. The orientation, the loaded picture's EXIF one too, is the raw
  IFD's. No CC0 MEF file was
  available: the reader is tested on files built in code from this layout, not on a camera file.
- **3FR and FFF** (Hasselblad): TIFF files that keep DNG's tags (black and white levels, default crop, AsShotNeutral) in a
  full-size SubIFD without a DNGVersion and without a CFAPattern, which is RGGB from the sensor's origin. The data are
  uncompressed or lossless JPEG with selection value 8, which T.81 does not define: 32-bit little-endian words read from the
  top bit, no byte stuffing, samples coded in pairs. The white level is 96% of full scale for 16-bit data whose tag says 65535,
  as Adobe DNG Converter has it. An FFF carries its original 3FR header in IFD0's private tag 0xC51B and takes its colour from
  it for a camera the table does not have. A digital back is found in the table under any shutter mode its model names, and the
  two backs that are both called H3D take the colour of their own size.

ERF and MEF files record no white balance. The develop measures one from the embedded preview: the mean of each colour of the
mosaic under the preview's neutral pixels, as AsShotNeutral. Without neutral pixels in the preview, or with a black and white
preview, it uses daylight (D65) and warns (`Raw.WhiteBalanceDaylight`). On the three ERF samples the estimate is within 5% of Adobe's for two and 61% off for the
third (a preview lit by tungsten that the camera did not balance); a fixed daylight is 5%, 23% and 56% off.
The H3D's and H4D's 3FR files give no black level, and Adobe's DNGs of them are corrected by amounts the files do not hold
(1% to 2% of the range, per colour): those two bodies develop with black 0.

## Canon CRW and Minolta MRW

Canon's CRW (the EOS D30, D60, 10D, 300D and Digital Rebel, the PowerShot G1 and G6) is a CIFF heap: records for the sensor's
size and borders, the camera's name, the rotation, the white balance and the raw data. The raw data is 10 or 12 bits of
entropy-coded differences (64-sample blocks of run and size codes, one of three frozen code table pairs, two chains of
differences by column parity that start again at every row), and a 12-bit file keeps each sample's two low bits in a plane in
front of the coded high bits. Egami decodes it and gets the same samples craft-raw's decoder does, and Adobe DNG Converter's DNG
holds the same mosaic. The white balance comes from the ColorBalance record where the body has one (D60, 10D, 300D, Rebel), else
from the camera table. The PowerShot G5's coding is not one Egami reads (`NotSupportedException`; the embedded JPEG loads as the
preview), and the G1's sensor is a complementary one (green, magenta, yellow, cyan): the mosaic reads, but it does not develop.
Files whose `.CRW` is a CHDK raw dump, not a CIFF heap, are not read.

Minolta's MRW (Dynax, Maxxum and Alpha 5D and 7D, DiMAGE 5 and A2) is a block container (`PRD` for the sizes, storage and Bayer
layout, `WBG` for the white balance, `TTW` for a TIFF with the camera's name, orientation and Exif) in front of 12-bit samples,
packed two to three bytes or as big-endian words. Egami reads both storages; the mosaic equals Adobe DNG Converter's.

## The develop

The develop follows the DNG specification's processing order:

1. Opcode list 1 on the stored values; then the linearization table, the black levels (per position of the black level pattern,
   plus the per-row and per-column deltas) and the white level map the active area to 0 (black) to 1 (clipping).
2. Opcode list 2 (gain maps for lens shading, polynomial and table maps, bad-pixel fixes).
3. Luminance noise reduction, when `LuminanceNoiseReduction` (0 to 100) is above 0: wavelet shrinkage of each CFA position's
   samples, with the file's NoiseProfile as the noise model, or one measured from the image.
4. White balance (`RawWhiteBalance`): as shot (the camera's AsShotNeutral or AsShotWhiteXY), automatic (the image's average as
   gray), or custom (`Temperature` in kelvin and `Tint`). The colour matrices of the two calibration illuminants are
   interpolated for the white's temperature.
5. Demosaicing (`RawDemosaicMethod`): `Bilinear`, `Malvar` (Malvar, He and Cutler's gradient-corrected interpolation) or `Ahd`
   (Hirakawa and Parks' adaptive homogeneity-directed method, the default). A pattern other than a 2 × 2 Bayer one gets a
   same-colour neighbourhood average.
6. Opcode list 3 (lens distortion through WarpRectilinear and WarpFisheye, radial vignetting); `LensCorrections = false` skips
   the lens opcodes.
7. Highlights (`RawHighlightMode`): `Clip` cuts every colour where the least amplified one clips, so clipped areas turn white;
   `Blend` lifts what clipping removed evenly across the colours; `Rebuild` estimates clipped colours from unclipped ones with
   the colour of the surroundings, which brings detail back when `Exposure` is lowered. Where all three colours clipped, it
   gives white.
8. Colour noise reduction (`ColorNoiseReduction`, 0 to 100, default 25): wavelet shrinkage of two colour-difference planes,
   leaving luminance alone.
9. The default crop; camera RGB to XYZ D50 through the ForwardMatrix, or the inverted ColorMatrix and Bradford adaptation; the
   camera profile's HueSatMap, then exposure (`Exposure` plus the file's BaselineExposure unless `ApplyBaselineExposure` is
   off), then its LookTable and tone curve, all in linear ProPhoto RGB (`ApplyProfile = false` leaves them out); and the output
   colour space. A profile without a tone curve (every maker file's) leaves the develop scene-linear; `DefaultToneCurve = true`
   gives it a contrast curve measured from Adobe Camera Raw's default rendering instead (`tools/measure-raw-tone-curve.py`),
   which lifts the midtones (18 % gray comes out at about 38 %) and rolls off the highlights.

The output is sRGB unless `ReaderOptions.ConvertColorTo` names another RGB space (Display P3, Adobe RGB, ProPhoto, Rec. 2020
or a linear one): the develop renders straight into it, so wide-gamut colours are never clipped to sRGB first, and the raster
carries its ICC profile. Other colour models (CMYK, gray) are converted to after the develop. Orientation is not applied:
`RasterInfo.Orientation` and the EXIF Orientation say how to turn the image, and `AutoOrient` does it.

[!code-csharp[](../../../tests/Egami.DocSamples/FormatsExtended.cs#raw-develop)]

The develop runs in parallel bands, and its output is the same for any `EgamiContext.MaxParallelism`.

## Lens profiles

A file that carries its own lens corrections (a DNG's warp and vignetting opcodes) is corrected with those. So is a file that
records what its camera corrects in its own JPEGs: Panasonic's distortion (on every body, when the camera has it on),
Fujifilm's distortion and vignetting, and Sony's and Nikon Z's distortion. Fujifilm, Sony and Nikon are corrected only on the
bodies whose tables were checked against the camera's JPEG: Sony's ILCE-7RM4A, ILCE-7M3, ILCE-7CR, ILCE-7RM6, ILCE-6700 and
ZV-E10, in a 3:2 frame, and Nikon's Z 6, Z 6II, Z 7, Z 8 and Z f, in their full 3:2 image area. Sony's and Nikon's are applied
when the camera had the correction on. Egami turns that data into the same DNG opcodes, so a converted DNG carries them, and `RawDetails.LensProfile` names the source, for example
"Fujifilm in-camera: distortion, vignetting". Lateral chromatic aberration is not part of it; `AutoChromaticAberration` still
applies on request. Data that is not plausible is not applied, with a `Raw.LensCorrectionSkipped` warning.

How close a corrected develop comes to the camera's own JPEG was measured on one raw per body (CC0 sample files): the
largest shift of the four corners, in pixels of a 1440 pixel wide image.

| Body | Without the correction | With it |
| --- | --- | --- |
| Fujifilm X-T3 | 28.8 | 2.7 |
| Fujifilm X-T4 | 27.6 | 0.8 |
| Fujifilm X-T5 | 25.6 | 1.8 |
| Fujifilm X-E3 | 12.7 | 0.1 (8.9 in one corner of this scene, in Adobe's DNG as well) |
| Fujifilm X-S10 | 9.5 | 1.2 |
| Fujifilm X-Pro3 (little detail in the corners) | 31.2 | 1.2 |
| Fujifilm X-T30 | 22.7 | 1.2 |
| Fujifilm GFX100S | 10.6 | 0.2 |
| Fujifilm X-T2, X100V, X-H2 (no distortion to correct) | 0.1 to 0.2 | 0.1 to 0.2 |
| Panasonic GX85, G9, LX100, TZ100, FZ1000, GH5S, G85, S5, GM1, GX9 | 1.2 to 32.2 | 0.0 |
| Sony ILCE-7RM4A | 15.5 | 0.8 |
| Sony ILCE-6700 (little detail in the corners) | 29 | 3.6 |
| Nikon Z 6 | 22.6 | 0.1 |
| Nikon Z 6II | 22.2 | 0.0 |
| Nikon Z 7 | 22.5 | 0.4 |
| Nikon Z 8 | 5.5 | 0.1 |
| Nikon Z f (little detail in two corners) | 15 | 0.0 |

Where Adobe DNG Converter writes its own correction for these Fujifilm files, its DNG is as far from the JPEG (0.8 to
2.9 pixels); for the X-T5, X-S10 and GFX100S it writes none, and its DNG is 9.5 to 25.5 pixels off. For the Nikon Z 6, Z 6II and Z 7
files its correction and Egami's are within 0.07 % of the half diagonal of each other. It writes no distortion for the Sony,
Z 8 and Z f files, so those have only the camera's JPEG to compare with. Egami develops some Z 6 and Z 7 files a few pixels
past the camera's image area; their figures are for that area. The Sony ILCE-7M3, 7CR, 7RM6, 7M5 and
ZV-E10 samples were shot with the camera's correction off or in 16:9, so their correction was not measured.

For other files,
`RawReaderOptions.LensProfiles` names folders of lens profiles that Egami reads at run time: Lensfun database files (`.xml`)
and Adobe lens profiles (`.lcp`). Two kinds of folders are searched as well when they are there: a system Lensfun install (such
as `/usr/share/lensfun` on Linux), and the folders Adobe's software (Camera Raw, Lightroom, DNG Converter) installs its lens
profiles in, `%ProgramData%\Adobe\CameraRaw\LensProfiles\1.0` and `%AppData%\Adobe\CameraRaw\LensProfiles\1.0` on Windows and
`/Library/Application Support/Adobe/CameraRaw/LensProfiles/1.0` and its counterpart in your own Library on macOS. Egami only
reads them. The profile whose lens name matches the file's EXIF LensModel (an Adobe profile's name as people read it, or as
cameras write it) corrects vignetting, distortion and lateral chromatic aberration, its calibrations interpolated for the
shot's focal length and aperture, at the calibrated focus distance nearest the shot's; `RawDetails.LensProfile` says which one
did. The corrections measure from the output image (the default crop), the image the profiles were made for.

Names match by their words, in any case and order, with "EF24" read as "EF" and "24", and the lens maker's name needed on
neither side. Among profiles that match as well, one calibrated on a sensor no smaller than the camera's (by the crop factor
the file's 35 mm focal length gives) comes first, then the nearest in size, then one for the same maker and camera. An Adobe
profile made on a larger or smaller sensor than the camera's is scaled to it. Where a Lensfun correction reaches past
the image's edge, the picture is enlarged about the optical centre just enough to fill the frame.

Adobe's folder holds thousands of profiles, so Egami reads only those whose file name has the lens's focal length, the first
time a lens is developed (about two seconds for a common zoom), and keeps them for the process.

Egami ships no profiles. Lensfun's database is under CC BY-SA 3.0 and Adobe's profiles come with Adobe's software, so you
supply them, or install that software, and their terms apply to them. `LensCorrections = false` turns every lens correction off.

For a file no profile covers, `AutoChromaticAberration = true` measures lateral chromatic aberration from the image itself and
scales red and blue about the centre to line their edges up with green's. It is off by default: the measurement costs about as
much as the demosaic.

## Details and metadata

`RawDetails`, in `RasterMetadata.FormatDetails`, says what the raster is (`Output`, `PreviewIndex`), the camera (`Make`,
`Model`, `UniqueCameraModel`, `DngVersion`), the sensor data (`SensorWidth`, `SensorHeight`, `ActiveArea`, `CropArea`,
`CfaPattern`, `BitsPerSample`, `Compression`, `BlackLevels`, `WhiteLevels`), the colour the develop used (`AsShotNeutral`,
`WhiteBalance`, `Temperature`, `Tint`, `CameraToXyz`, `ProfileName`, `BaselineExposure`), the `Opcodes`, the `Previews` (each a
`RawPreview` of a `RawPreviewKind`), the exposure settings and lens, and the maker note as bytes.

EXIF (with GPS) and XMP come through as for TIFF.

[!code-csharp[](../../../tests/Egami.DocSamples/FormatsExtended.cs#raw-details)]

## Limits

- The maker formats above.
- A full develop holds three floats a pixel in one .NET array, so an image past about 178 megapixels throws
  `NotSupportedException`; its previews and mosaic load. `MaxPixels`, `MaxWidth` and `MaxHeight` hold the sensor's size, not
  only the cropped picture's.
- Fujifilm GFX 100 files (100 MP) need `MaxTotalBytes` above its 2 GB default for a full develop; their previews, half-size
  develop and mosaic fit.
- Three-colour data only: monochrome DNGs and four-colour (CMYG) sensors are not developed (their mosaic loads). A colour
  filter array with two samples a pixel, as in Adobe's DNG of a Dual Pixel file, develops the first, the main image.
- Non-square pixels (DefaultScale other than 1) are developed square. The third calibration illuminant of DNG 1.6, profile gain
  table maps, semantic masks and extra camera profiles are not read; opcode TrimBounds and WarpRectilinear2 are skipped with a
  warning, as are the opcodes past the first 256 of a list.
- Of the lens corrections cameras record in their own tags, Sony's vignetting and lateral chromatic aberration, Nikon's
  vignetting and lateral chromatic aberration, and those of Olympus and OM System Micro Four Thirds bodies are not read; a lens
  profile, or `AutoChromaticAberration`, corrects those instead. A lens profile is not applied on top of an in-camera
  distortion correction.
- Without a NoiseProfile (maker formats), luminance noise reduction measures the noise from the flattest parts of the image.
  Over the corpus the measure is a median 1.2 times Adobe's calibrated profiles, but for a few files (strongly textured scenes,
  the Canon EOS 350D, the Panasonic GH6) it reads up to several times higher, so the same setting reduces more. Luminance
  noise reduction works on the mosaic, so Canon sRAW and mRAW files get colour noise reduction only.
- Adobe DNG Converter picks a Canon sRAW or mRAW file's white level by its ISO, from its own tables, and moves the baseline
  exposure with it. Egami uses the pair Adobe gave the camera's sample, which develops to the same brightness at every ISO,
  but clips highlights at that sample's white level: at other ISOs Adobe's can be higher (EOS 7D: 9000 at ISO 160 and 1250,
  11400 at most others) or lower (EOS 6D and 70D: 11800 at ISO 160 and 1250, against 13000).
- Adobe DNG Converter stores the Panasonic DMC-L10's values with its black level (15) subtracted; Egami keeps the file's
  values and gives the black level instead, which develops the same.
- DNG writing writes BigTIFF past 4 GB (which DNG readers, Egami's included, may not open), and makes previews from Egami's
  own develop.

## Writing DNG

[!code-csharp[](../../../tests/Egami.DocSamples/FormatsExtended.cs#raw-dng)]

`RawFormat.ConvertToDng` copies the sensor data as Egami decodes it: not demosaiced, scaled or cropped. The file is laid out
as Adobe DNG Converter writes it: a 256-pixel thumbnail and the camera tags in IFD0, the raw data in tiles in a SubIFD, and a
JPEG preview in another. A converted file keeps the source's levels, active area, crop, colour filter pattern, linearization
table and opcode lists, a colour profile from the file or the camera table (both illuminants' ColorMatrix, CameraCalibration
and ForwardMatrix, and the baseline exposure), EXIF, XMP and the maker note, which goes into DNGPrivateData in Adobe's form. A
lossy Nikon NEF is stored as Adobe stores it: the codes before the camera's curve, with the curve as the LinearizationTable,
when the curve rises over the codes the file uses (the codes span a few hundred values, so they compress much better). A
DNG source keeps every tag it had, its values exactly, but for extra camera profiles, which are left out with a
`Raw.DngExtraProfilesDropped` warning. With `StripMetadata`, the EXIF, XMP, maker note, camera make and model and the tags
that identify a photographer or camera are left out, and the file develops as before. A camera with colour data in neither the file nor the table gets the
profile Egami develops it with (the camera treated as sRGB) and a `Raw.DngCameraUnknown` warning through
`EgamiContext.Diagnostics`.

`Raster.Transcode` and `egami convert` take the same route when the output is .dng and there are no operations: the RAW
format's writer is an `IFormatConverter` ([Custom formats](custom.md#converting-without-decoding)). With operations, the
developed image is saved instead, as LinearRaw.

[!code-csharp[](../../../tests/Egami.DocSamples/FormatsExtended.cs#raw-dng-rasters)]

`Save` with `RawFormat.Info` writes a `Gray16` or `GrayF32` raster whose `FormatDetails` is a RAW mosaic's `RawDetails` as a
colour filter array DNG, with the details' pattern, levels and areas, the file's linearization table, black level deltas,
opcode lists and orientation, and the camera table's profile (or, for a camera not in
it, one worked out from `CameraToXyz`). Any other raster becomes LinearRaw: linear RGB in its own primaries (sRGB when it has
no RGB profile), 16-bit or float, black 0, with a ColorMatrix and ForwardMatrix for D50 worked out from the primaries. Its
previews show the raster itself.

A mosaic that an operation has cropped, resized, rotated or flipped no longer matches its pattern, so it too is written as
LinearRaw. A `GrayF32` mosaic of integer data is written as integers again.

| `DngWriterOptions` | Default | Does |
| --- | --- | --- |
| `Compression` | `DngCompression.LosslessJpeg` | Lossless JPEG, as Adobe writes, a Bayer row coded as pairs (other patterns as one component); floating-point data goes in `Deflate` instead. `None`, `Deflate` (with TIFF's integer or floating-point predictor), or DNG 1.7's `JpegXl` (see below) |
| `TileSize` | `null` | Tiles near 256 pixels (JPEG XL: 700 for a colour filter array, 400 for LinearRaw), sized along each axis to leave the least padding, as Adobe sizes them; or a square size, a multiple of 16 |
| `JxlDistance` | `0` | Lossless JPEG XL; 0.1 to 25 for lossy (Adobe uses 0.2 for a colour filter array, 0.5 for LinearRaw) |
| `JxlEffort` | `7` | How hard the JPEG XL encoder works, 1 to 9 as DNG's JXLEffort allows; 7 as Adobe writes |
| `Preview` | `DngPreview.Medium` | A 256-pixel thumbnail and a 1024-pixel JPEG; `Thumbnail`, `Full` (a full-size JPEG) or `None` (the raw data is the first image) |
| `ParallelCompression` | `true` | Codes tiles on several threads; the file is the same |

On the 57 corpus files Egami reads as RAW, a converted DNG loads back with its mosaic (after its linearization table), levels,
areas and pattern bit for bit,
and develops to the source's develop within a level in 16 bits. Adobe DNG Converter, LibRaw (through Magick.NET), Windows'
Raw Image Extension and Adobe's dng_validate open it. Its colour tags are Adobe's for the same file. With lossless JPEG and
the medium preview it is 0.9 % smaller than Adobe's DNG over the corpus and within 2 % file by file. On one thread it
converts the corpus in 70 % of the time Adobe DNG Converter takes pinned to one core, and each file faster than Adobe: the
closest, a 16-bit Fujifilm GFX100S file, in 90 % of Adobe's time.

Limits: a DNG past 4 GB is written as BigTIFF, which Egami's own RAW reader does not open.
`Save` has no context, so it reports no `Raw.DngCameraUnknown` warning; `ConvertToDng` and `Transcode` do. dng_validate warns of
too little padding around the crop of Fujifilm files and the Leica C-Lux, as it does for Adobe's own DNGs of them, and of DNGs
converted from phone DNGs, whose own areas leave none.

### JPEG XL

`DngCompression.JpegXl` writes DNG 1.7's JPEG XL raw data as Adobe DNG Converter lays it out. A colour filter array is
stored in fields, one per pattern row and column (DNG 1.7.1's RowInterleaveFactor and ColumnInterleaveFactor: 2 for a
Bayer, 6 for X-Trans), so each field holds one colour and codes as a smooth gray image; each tile is one bare JPEG XL
codestream. LinearRaw keeps its three samples per tile. The files are DNG 1.7.1 (LinearRaw 1.7.0) and carry JXLDistance
and JXLEffort. Readers older than DNG 1.7.1 cannot open them.

[!code-csharp[](../../../tests/Egami.DocSamples/FormatsExtended.cs#raw-dng-jxl)]

With `JxlDistance` above 0 the raw data is lossy, as Adobe's `-lossyMosaicJXL` writes it: the active area, normalized to
its black and white levels, is coded through the curve x / 16 + 15x³ / 16 stretched over the levels it uses, which gives
the shadows more codes, and a MapPolynomial at the head of OpcodeList2 undoes it. A colour filter array is padded around
its active area to whole tiles that each lie in one field, the padding repeating the nearest photosite of the same colour.
X-Trans and other patterns than 2 × 2 stay lossless, as Adobe keeps them. The file stays a raw file: white balance,
demosaicing and the profile still apply on develop.

On 60 camera files of egami-compare's RAW corpus, Egami's lossless JPEG XL DNGs are 0.4 % smaller in all than Adobe DNG
Converter 18.7's `-losslessJXL` ones (each within +1.1 %), hold the same mosaic as its lossless JPEG DNGs bit for bit, and
convert on one thread 1.8 times as fast as Adobe pinned to one core. Adobe DNG Converter reads every lossless and lossy file,
and dng_validate warns of nothing it does not warn of in Adobe's own JPEG XL DNG of the same file. At the size of Adobe's
`-lossyMosaicJXL` DNGs (distance 0.2, LinearRaw 0.5), the Butteraugli of the develop of Egami's lossy DNGs against the
lossless develop is 20 % lower on average (3-norm 15 %), though higher on some files.

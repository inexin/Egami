# Libraries we may learn from

These permissively licensed projects may be studied for ideas. Study the idea, then write your own C#. If code is ever translated closely, its license notice goes into [THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md) in the same pull request.

Licenses were checked on 2026-10-07 (the HEVC libraries on 2026-10-15, the barcode libraries on 2026-10-19, psd-tools and ag-psd on 2026-10-30, Kvazaar on 2026-11-17) against each project's own license file or package manifest.

| Library | Language | License | What to learn from it | Egami step |
|---|---|---|---|---|
| [Skia](https://skia.org) / [SkiaSharp](https://github.com/mono/SkiaSharp) | C++ / C# | BSD-3 / MIT | Codec design, resampling and blending | All |
| [lottie-web](https://github.com/airbnb/lottie-web) | JavaScript | MIT | How players draw Lottie where the specification is open or says otherwise | Lottie |
| [StbImageSharp](https://github.com/StbSharp/StbImageSharp) | C# | Public domain or MIT | A managed port of stb_image | 1.1, 1.3, 1.5 |
| [stb](https://github.com/nothings/stb) | C | MIT or public domain | Compact decoders and encoders; stb_image_resize2 for SIMD resampling | All |
| [BigGustave](https://github.com/EliotJones/BigGustave) | C# | Public domain | Small, readable managed PNG reader and writer | 1.1 |
| [Wuffs](https://github.com/google/wuffs) | Wuffs, generated C | MIT or Apache 2.0 | One of the fastest PNG decoders | 1.1, 1.4 |
| [image-rs png](https://github.com/image-rs/image-png) | Rust | MIT or Apache 2.0 | Safe, fast PNG close to how C# would look | 1.1 |
| [image-rs image](https://github.com/image-rs/image) | Rust | MIT or Apache 2.0 | Overall library design | Core |
| [zune-image](https://github.com/etemesi254/zune-image) | Rust | MIT or Apache 2.0 | Very fast JPEG and PNG with SIMD | 1.1, 1.3 |
| [fast_image_resize](https://github.com/Cykooz/fast_image_resize) | Rust | MIT or Apache 2.0 | SIMD resize kernels | 1.2 |
| [libspng](https://github.com/randy408/libspng) | C | BSD-2 | Modern, simple PNG reader and writer | 1.1 |
| [LodePNG](https://github.com/lvandeve/lodepng) | C/C++ | zlib | Complete PNG encoder | 1.1, 1.4 |
| [QOI reference](https://github.com/phoboslab/qoi) | C | MIT | The whole QOI format | 1.5 |
| [Pfim](https://github.com/nickbabcock/Pfim) | C# | MIT | Managed TGA and DDS readers | 1.5 |
| [Go image packages](https://github.com/golang/go/tree/master/src/image) | Go | BSD-3 | Readable PNG, JPEG and GIF codecs | 1.1, 1.3, 1.4 |
| [Pillow](https://github.com/python-pillow/Pillow) | C and Python | HPND | Resampling and color operations; how EPS `%ImageData` is read | 1.2, 2.3.14 |
| [ZXing](https://github.com/zxing/zxing) | Java | Apache 2.0 | Barcode reading and writing across 1D and 2D symbologies | 2.11 |
| [ZXing.Net](https://github.com/micjahn/ZXing.Net) | C# | Apache 2.0 | A managed port of ZXing | 2.11 |
| [zxing-cpp](https://github.com/zxing-cpp/zxing-cpp) | C++ | Apache 2.0 | Fast, robust barcode detection and decoding | 2.11 |
| [BoofCV](https://github.com/lessthanoptimal/BoofCV) | Java | Apache 2.0 | QR code and fiducial detection in hard images | 2.11 |
| [QRCoder](https://github.com/codebude/QRCoder) | C# | MIT | Managed QR code generation | 2.11 |
| [Nayuki QR Code generator](https://github.com/nayuki/QR-Code-generator) | Several | MIT | Small, readable QR code encoder with optimal segment modes | 2.11 |
| [bwip-js](https://github.com/metafloor/bwip-js) | JavaScript | MIT | Barcode writing for many symbologies | 2.11 |
| [libdmtx](https://github.com/dmtx/libdmtx) | C | BSD-2 | Data Matrix encoding and decoding | 2.11 |
| [quirc](https://github.com/dlbeer/quirc) | C | ISC | Compact QR code recognition | 2.11 |
| [zint](https://github.com/zint/zint) (backend library only) | C | BSD-3 | Barcode encoding for many symbologies | 2.11 |
| [GS1 Barcode Syntax Dictionary](https://github.com/gs1/gs1-syntax-dictionary) | Data | Apache 2.0 | Application Identifier formats and checks, embedded as it is | 2.11 |
| [HM](https://vcgit.hhi.fraunhofer.de/jvet/HM), the HEVC reference software | C++ | BSD-3 (grants no patent rights) | Where H.265 is unclear; HM's decoder is the bit-exact reference; the JCT-VC HM encoder description for the HEIC encoder's search, RDOQ and SAO, and its fast inter decisions for the HEVC video encoder | 2.9.4, HEIC encoder, V8.1 |
| [libhevc](https://android.googlesource.com/platform/external/libhevc) | C | Apache 2.0 | Fast SIMD structure of an HEVC decoder; its ihevce encoder's decisions for the HEVC video encoder | 2.9.4, V8.1 |
| [Kvazaar](https://github.com/ultravideo/kvazaar) | C | BSD-3 (current LICENSE file: Tampere University, ITU/ISO/IEC and contributors; read only sources under it) | A compact open HEVC encoder: CU search order, merge and AMVP candidate checks, inter search and RDOQ | V8.1 |
| [CrabbyAvif](https://github.com/webmproject/CrabbyAvif) | Rust | Apache 2.0 | HEIF item handling, including HEIC | 2.9.4 |
| [psd-tools](https://github.com/psd-tools/psd-tools) | Python | MIT | PSD layer records, masks, adjustment data and compositing; its composite() is a reference for flattening | 2.3.10 |
| [ag-psd](https://github.com/Agamnentzar/ag-psd) | TypeScript | MIT | PSD layer records, masks and additional layer information as Photoshop writes them | 2.3.10 |
| [libebur128](https://github.com/jiixyj/libebur128) | C | MIT | EBU R 128 loudness: K-weighting at any rate, gating, loudness range | Video V1.4 |
| [skrifa](https://github.com/googlefonts/fontations/tree/main/skrifa) (Google fontations) | Rust | MIT or Apache 2.0 | A complete TrueType interpreter with ClearType compatibility and an autohinter; read under MIT (2.7.5 Q2, Lars 2026-10-28). A close translation gets a THIRD-PARTY-NOTICES entry | 2.7.5 |
| [woff2](https://github.com/google/woff2) | C++ | MIT | The WOFF2 encoder: glyf, loca and hmtx transforms, collection directories; its `woff2_compress` and `woff2_decompress` are the WOFF2 gate oracles | 2.7.7 |
| [fontTools](https://github.com/fonttools/fonttools) | Python | MIT | WOFF and WOFF2 reading and writing; its WOFF at zlib level 9 is the WOFF gate oracle | 2.7.7 |
| [DirectXTex](https://github.com/microsoft/DirectXTex) | C++ | MIT | Every DXGI format, the legacy DDS header mappings and BC1 to BC7 codecs; its `texconv` is the DDS gate oracle | DDS |
| [bcdec](https://github.com/iOrange/bcdec) | C | MIT or Unlicense | Compact BC1 to BC7 block decoders | DDS |
| [bc7enc_rdo](https://github.com/richgel999/bc7enc_rdo) | C++ | MIT or public domain | Fast BC1 to BC7 encoders and their mode searches | DDS |
| [KTX-Software](https://github.com/KhronosGroup/KTX-Software) | C++ | Apache 2.0 | How KTX 1.1 and KTX 2.0 files are written and read; its `ktx` tool (`ktx create`, `ktx extract`, `ktx validate`) and `toktx` make the KTX corpus and are the container oracle | KTX |
| [astc-encoder](https://github.com/ARM-software/astc-encoder) | C++ | Apache 2.0 | ASTC block decoding and encoding, LDR and HDR | KTX |
| [basis_universal](https://github.com/BinomialLLC/basis_universal) | C++ | Apache 2.0 | Basis Universal ETC1S (BasisLZ) and UASTC, and transcoding them | KTX |
| [etc2comp](https://github.com/google/etc2comp) | C++ | Apache 2.0 | ETC1, ETC2 and EAC block decoding and encoding | KTX |
| [etcpak](https://github.com/wolfpld/etcpak) | C++ | BSD-3 | Fast ETC1, ETC2 and EAC block codecs | KTX |
| [Compressonator](https://github.com/GPUOpen-Tools/compressonator) | C++ | MIT | BC, ETC and ASTC codecs and how texture tools map their formats | KTX |
| [zstd](https://github.com/facebook/zstd) | C | BSD-3 or GPL-2.0; read under BSD-3 only | How the reference Zstandard decoder behaves where RFC 8878 leaves room; its compression level parameters and match finder ideas (fast, double fast, lazy, row and binary tree), as behaviour only; its CLI makes the test corpus and the native speed | TIFF ZSTD |
| [ruzstd](https://github.com/KillingSpark/zstd-rs) | Rust | MIT | A pure Rust Zstandard decoder | TIFF ZSTD |
| [jxrlib](https://github.com/4creators/jxrlib) 1.1 (Microsoft) | C | BSD-2 | JPEG XR beside ITU-T T.832: translated closely where bit-exact output depends on it; its `JxrDecApp` is the decode oracle and its `JxrEncApp` makes the test files. THIRD-PARTY-NOTICES entry | JPEG XR |
| [libdeflate](https://github.com/ebiggers/libdeflate) | C | MIT | Ported to C# line by line as Egami's Deflate encoder (1.27, every level and parser, zlib and gzip framing); its library is the byte-for-byte and speed oracle (`tools/deflateref`). THIRD-PARTY-NOTICES entry | Deflate encoder |
| [fdeflate](https://github.com/image-rs/fdeflate) | Rust | MIT or Apache 2.0; read under MIT | Its run-length parser is ported as the encoder's run-length mode; its other modes and decoder are measured as black boxes in egami-compare | Deflate encoder |
| [LZMA SDK](https://www.7-zip.org/sdk.html) | C, C++, C# | Public domain | LZMA and LZMA2 as Igor Pavlov specifies them (lzma-specification.txt) | TIFF LZMA |
| [XZ Utils](https://tukaani.org/xz/) (liblzma) | C | 0BSD (liblzma), public domain (older releases) | How liblzma reads and writes xz streams and LZMA2, as behaviour; its xz CLI makes the test corpus and the native speed | TIFF LZMA |
| [CharLS](https://github.com/team-charls/charls) | C++ | BSD-3 | Run as a black box only: its public C API decodes and encodes for the JPEG-LS gates, and its output showed how HP's colour transforms (APP8 "mrfx") behave. The codec is written from ITU-T T.87 and the LOCO-I paper (Weinberger, Seroussi and Sapiro, IEEE Trans. Image Processing, 2000); its test images (the T.87 conformance set) are the test corpus | JPEG-LS |
| [VectorCraft](https://github.com/storytold/vectorcraft) (`crates/trace`) | Rust | MIT or Apache 2.0 | A clean-room bitmap tracer: the pipeline's shape (quantise, merge small regions, crack-edge loops, fit curves) and its option set | 2.6.6 |
| [VTracer](https://github.com/visioncortex/vtracer) | Rust | MIT | Colour tracing options and behaviour (speckle filter, corner threshold, presets); its CLI is a speed gate | 2.6.6 |
| [ICU4C](https://github.com/unicode-org/icu) (dictionary break engines, `dictbe.cpp`) | C++ | Unicode License v3 | How Thai, Lao, Khmer and Myanmar runs are split into words by maximal matching with look-ahead, as browsers break them; read for behaviour (2.8.5 Q3). A close translation gets a THIRD-PARTY-NOTICES entry. Its word lists (`icu4c/source/data/brkitr/dictionaries`) ship as data under their own licences | 2.8.5 |
| [ICU4X segmenter](https://github.com/unicode-org/icu4x/tree/main/components/segmenter) | Rust | Unicode License v3 | Dictionary word and line segmentation for the same scripts; read for behaviour (2.8.5 Q3) | 2.8.5 |
| [Unicode CLDR](https://github.com/unicode-org/cldr) (`common/segments`) | XML data | Unicode License v3 | The sentence break suppressions (abbreviations such as "Mr." and "z. B.") of seven languages, shipped as data by `tools/make-sentence-abbreviations.py` (notice in THIRD-PARTY-NOTICES.md) | Sentence boundaries |
| [Apache Batik](https://xmlgraphics.apache.org/batik/) | Java | Apache 2.0 | Read for behaviour only, never translated: how a complete SVG 1.1 implementation runs SMIL timing (interval lists, syncbase and repeat dependencies, `min` and `max`) and animation values. The only SVG renderer whose source may be read for SVG animation; browser engines (Blink, WebKit, Gecko) and librsvg are never read, and Chromium only runs as a black box for the animation gate | 2.10.1 |

Specifications, textbooks and papers are always fine.

For bitmap tracing, P. Selinger, "Potrace: a polygon-based tracing algorithm" (2003) is the reference for the boundary walk
(path decomposition with its turn policy), and P. J. Schneider, "An algorithm for automatically fitting digitized curves"
(Graphics Gems, 1990) for the least-squares cubic fit every mode uses. Colors come from P. Heckbert's median cut (1982),
refined by Lloyd's k-means; smoothing is C. Tomasi and R. Manduchi's bilateral filter (1998); circles are fitted with I.
Kåsa's least-squares method (1976). Logo mode's coverage fields are S. Gustavson and R. Strand's "Anti-aliased Euclidean
distance transform" (Pattern Recognition Letters, 2011), interpolated by cubic B-splines after M. Unser, A. Aldroubi and
M. Eden, "B-spline signal processing" (IEEE Trans. Signal Processing, 1993) and P. Thévenaz, T. Blu and M. Unser,
"Interpolation revisited" (IEEE Trans. Medical Imaging, 2000), and read with marching squares, the two-dimensional case
of W. Lorensen and H. Cline's marching cubes (1987). Centerline mode thins ink after T. Y. Zhang and C. Y. Suen, "A fast
parallel algorithm for thinning digital patterns" (Communications of the ACM, 1984), and measures it with P. F.
Felzenszwalb and D. P. Huttenlocher's "Distance transforms of sampled functions" (Theory of Computing, 2012). The tracer
is written from these papers, with VectorCraft and VTracer as the listed
libraries. potrace, autotrace, Inkscape, libdepixelize and their .NET ports (CsPotrace and others) are GPL and never read;
potrace's CLI runs only as a black box in egami-compare's gates.

For inpainting (hub item 2.5.9), A. Telea, "An Image Inpainting Technique Based on the Fast Marching Method" (Journal of
Graphics Tools 9(1), 2004) is the reference for the fast method, with J. A. Sethian's fast marching method ("A fast marching
level set method for monotonically advancing fronts", PNAS 93(4), 1996) for the order the hole fills in. The code is written
from these papers alone: OpenCV's inpainting, G'MIC and GIMP's Resynthesizer are never read, and OpenCV runs only as a black
box in egami-compare's gates. The patch method follows A. Criminisi, P. Pérez and K. Toyama, "Region Filling and Object Removal
by Exemplar-Based Image Inpainting" (IEEE Transactions on Image Processing 13(9), 2004): fill priority is confidence times data
term, the best patch by sum of squared differences is copied, and confidence carries on into the filled pixels. Microsoft's
patent on the method (US 7,551,181) expired in 2023. Its patch search is Egami's own coarse-to-fine pyramid search: the whole
known area on the smallest level, then a small window around the match one level up. PatchMatch (Barnes et al., 2009), with its
propagation of neighbours' matches and random search, is deliberately not used, as its patents are still in force.

For deblurring (hub item 2.5.10), N. Wiener, "Extrapolation, Interpolation, and Smoothing of Stationary Time Series" (1949),
in its textbook form, is the reference for the Wiener filter, and J. Immerkær, "Fast Noise Variance Estimation" (Computer Vision
and Image Understanding 64(2), 1996) for the noise estimate; W. H. Richardson, "Bayesian-Based Iterative Method of Image
Restoration" (JOSA 62(1), 1972), L. B. Lucy, "An iterative technique for the rectification of observed distributions" (AJ 79(6),
1974) and R. L. White, "Image restoration using the damped Richardson-Lucy method" (SPIE 2198, 1994) for Richardson-Lucy. The code is written from these alone; scikit-image and OpenCV run
only as black boxes in egami-compare's gates, and ImageSharp and GPL or LGPL deconvolution code are never read.

For DDS textures, Microsoft's DDS programming guide, the Direct3D 11 BC6H and BC7 format pages and the Khronos Data Format
Specification (its S3TC, RGTC and BPTC chapters) are the references, with DirectXTex, Pfim, bcdec, stb_dxt and bc7enc_rdo as
the listed libraries. ImageSharp.Textures and GIMP's DDS plug-in (GPL) are never read. Code under GPL, LGPL or AGPL, and code with no license, is never used.

For KTX textures, the Khronos KTX File Format Specification 1.1 and KTX 2.0 Specification, the Khronos Data Format
Specification 1.3 (its data format descriptor, S3TC, RGTC, BPTC, ETC and ASTC chapters), the Vulkan and OpenGL format tables
and ITU-T H.273 (to map the descriptor's primaries and transfer function) are the references, with KTX-Software, astc-encoder,
basis_universal, etc2comp, etcpak and Compressonator as the listed libraries, besides DDS's. KTX-Software runs in Docker to make
the corpus (`tools/make-ktx-references.py`). ImageSharp.Textures is never read. Code under GPL, LGPL or AGPL, and code with no
license, is never used.

For DICOM, the DICOM Standard (NEMA, edition 2026d) is the reference: PS3.5 (data structures and encoding, with its Annex H, I
and J character set examples as test data), PS3.6 (the data dictionary and UID registry) and PS3.10 (the file format), with
PS3.3 C.12.1.1.2 for the character set terms. `tools/make-dicom-dictionary.py` generates the embedded dictionary from the
PS3.6 DocBook XML NEMA publishes (https://dicom.nema.org/medical/dicom/current/source/docbook/part06/part06.xml). pydicom
(MIT) and GDCM's command-line tools may serve as black-box oracles; DCMTK, GDCM sources and other GPL, LGPL or AGPL code are
never read. For anonymization (hub step 2.3.15), PS3.15 annex E (edition 2026e: the confidentiality profile, its options and
tables E.1-1 and E.3.10-1) and PS3.16 CID 7050 (the de-identification method codes) are the references, with PS3.3 for the
attributes they name; `tools/make-dicom-deidentification.py` generates the embedded action table from the PS3.15 DocBook XML
(https://dicom.nema.org/medical/dicom/current/source/docbook/part15/part15.xml). gdcmanon and dicognito (MIT) serve as
black-box comparisons only; the sources of GDCM, dicognito, deid, fo-dicom, pydicom's anonymization and DCMTK are not read.

For JPEG XR, ITU-T T.832 (06/2019) is the reference, with ITU-T T.834 for its conformance files and JPX wrapping and jxrlib
as the listed library. Patents: Microsoft's Community Promise
(as of August 2010) covers JPEG XR, a promise not to assert the patents necessary to implement it. The T.835 reference software
is not read: its license is not one of the permissive ones above.

For the Deflate encoder, IETF RFC 1951 (DEFLATE), RFC 1950 (zlib) and RFC 1952 (gzip) are the references, with libdeflate
1.27 ported as the encoder and its library as the oracle (`tools/make-deflate-references.py`), and fdeflate's run-length
parser. The test checker of the streams (`tests/Egami.Tests/Compression/DeflateStreamChecker.cs`) is written from the RFCs.

For C2PA Content Credentials, the C2PA Technical Specification 2.5 (CC BY 4.0; 1.4 for `c2pa.training-mining`) and IETF RFC 8949
(CBOR) are the references. Signature checking follows RFC 9052, 9053, 9360, 9864 and 9964 (COSE), RFC 5280, 5480, 4055, 8410
and 9881 (certificates), RFC 3161, 5652 and 5816 (time stamps), RFC 6960 (OCSP), RFC 8017 (RSA), RFC 8032 (Ed25519, with its
test vectors), NIST FIPS 204 (ML-DSA) and FIPS 202 (SHAKE); NIST's ACVP vectors check ML-DSA where they are downloaded. [c2pa-rs](https://github.com/contentauth/c2pa-rs) (MIT or Apache 2.0) is a behaviour reference; its
c2patool 0.27.23 also runs as a black box, to sign test files and as the oracle of egami-compare's gates. Signing follows clause 11.7 (placeholder and hard binding), 12.1 to 12.3 (claims and signatures), 11.3.3 (no update manifest for a metadata edit), 16.3.1, 16.3.2 (the BMFF hash), 16.4.1, 16.5 and appendix A.3 (JPEG APP11 with its multi-picture offsets, PNG `caBX`, SVG, TIFF, RIFF, GIF and JPEG XL) and A.5 (BMFF `uuid` boxes) of the specification, with CIPA DC-007 for the multi-picture offsets, and RFC 9052 (COSE_Sign1) and RFC 8949 (deterministic CBOR) for the encodings; its tests check the CBOR writer against the examples of RFC 8949 appendix A. The signing tools of `egami` (`credentials sign` and `update`, `--sign`, `egami mcp --sign-cert`) read keys and certificates with .NET's own PEM, PKCS #8 and PKCS #12 readers (IETF RFC 7468, RFC 5958, RFC 7292), put the chain in the order of C2PA clause 13.5 by the issuer and subject names of RFC 5280, and leave a self-signed root out as that clause says; no code of a signing tool was read.

For Zstandard (TIFF ZSTD), IETF RFC 8878 and the xxHash specification (XXH64, for the content checksum) are the references,
with zstd and ruzstd as the listed libraries. zstd is dual-licensed and is read under its BSD-3 licence only; its CLI runs in
Docker to make the corpus (`tools/make-zstd-references.py`).

For GeoTIFF (TIFF GeoTIFF stage A), the OGC GeoTIFF Standard 1.1 (OGC 19-008r4,
https://docs.ogc.org/is/19-008r4/19-008r4.html), which also gives the 1.0 key names, and TIFF 6.0 are the references; GDAL's
GTiff driver documentation (https://gdal.org/drivers/raster/gtiff.html) describes its GDAL_METADATA and GDAL_NODATA tags. GDAL
(MIT) and libgeotiff's listgeo (MIT-style) may serve as black-box oracles for checking output; their sources are not read, nor
PROJ's.

For GeoTIFF coordinates (stage C), the transverse Mercator projection follows C. F. F. Karney, "Transverse Mercator with an
accuracy of a few nanometers", Journal of Geodesy 85 (2011) 475–485 (Krüger's series to sixth order in the third flattening,
the conformal latitude and Newton's method for its inverse), and Web Mercator follows J. P. Snyder, Map Projections: A Working
Manual, USGS Professional Paper 1395 (1987, public domain), chapter 7 (Mercator on the sphere); Snyder's transverse Mercator
example (chapter 8) is a test value. The world file layout is Esri's documented six-line format. GeographicLib, PROJ and GDAL
source is not read; pyproj may serve as a black-box oracle.

For camera RAW, the Adobe DNG Specification 1.7.1 (with its opcode and camera profile chapters), TIFF 6.0, TIFF/EP (ISO
12234-2), EXIF 3.0, ITU-T T.81 (lossless JPEG, process 14), ISO/IEC 14496-12 (ISO BMFF, for CR3) and published papers are the
references: Malvar, He and Cutler, "High-quality linear interpolation for demosaicing of Bayer-patterned color images" (ICASSP
2004); Hirakawa and Parks, "Adaptive homogeneity-directed demosaicing algorithm" (IEEE TIP 2005); Starck, Murtagh and Bijaoui,
*Image Processing and Data Analysis: The Multiscale Approach* (1998) and Starck and Murtagh, *Astronomical Image and Data
Analysis*, for the à trous wavelet transform and its noise levels; Donoho and Johnstone (1994) for soft thresholding; Mäkitalo
and Foi, "Optimal inversion of the generalized Anscombe transformation for Poisson-Gaussian noise" (IEEE TIP 2013); Robertson,
"Computation of correlated color temperature and distribution temperature" (JOSA 1968) and Wyszecki and Stiles, *Color
Science*, for colour temperature; and the Bradford chromatic adaptation transform. Adobe DNG Converter, LibRaw through
Magick.NET and Windows' Raw Image Extension run only as black boxes, for measurements and gates. dcraw, LibRaw and rawspeed
(LGPL), RawTherapee, darktable, ART and Exiv2 (GPL), ExifTool's source, Lensfun's database (CC-BY-SA) and LibRaw's camera
tables are never read by the sessions that implement Egami; ExifTool's public tag-name pages may be read as facts. The maker
codecs (Fujifilm compressed RAF, NEF, PEF, ARW, ORF, RW2 and CR2) were written from clean-room specifications that a separate,
study-only session wrote after reading LibRaw and rawspeed for structure only (the maintainer's 2026-10-24 study-only rule);
the implementing sessions never read those sources, and nothing was copied. Canon's CRX codec (CR3) was written the same way,
from a specification a study-only session wrote after reading LibRaw and the canon_cr3 repository for structure only, and was
checked against the sample files and Adobe DNG Converter's output. Samsung's SRW layouts and codecs were written the same way,
from a specification a study-only session wrote after reading LibRaw and rawspeed for structure only, and checked bit for bit
against Adobe DNG Converter's DNGs of the sample files. Sample files come from raw.pixls.us, CC0 only (BY-NC-SA ones
are measured locally, never committed).

For LZMA (TIFF LZMA), The .xz File Format 1.2.1 and the LZMA SDK's lzma-specification.txt (both public domain) are the
references, with the LZMA SDK and XZ Utils as the listed libraries. The xz CLI runs in Docker to make the corpus
(`tools/make-xz-references.py`) and to time liblzma.

For High-Throughput JPEG 2000 (DICOM Build Plan task 23), ITU-T T.814 | ISO/IEC 15444-15 (2019) is the reference, with Taubman
et al., "High throughput block coding in the HTJ2K compression standard" (ICIP 2019) as background. OpenJPH and OpenJPEG (both
BSD-2) run only as black-box tools in Docker: ojph_compress makes the corpus and opj_decompress the references
(`tools/make-htj2k-references.py`); their code is not read, except OpenJPH's NLT type 4 marker and table, which OpenEXR's LJ2K uses and no standard describes (see
`THIRD-PARTY-NOTICES.md`). Kakadu is never used. The ISO/IEC 15444-4 HTJ2K conformance
codestreams (gitlab.com/wg1/htj2k-codestreams) may be used only for conformance testing, so they stay under `.cache` and are
never committed.

For barcodes, ZBar (LGPL) is never used, and of zint only the backend library (BSD-3) may be studied: its frontends and GUI are
under the GPL and are never used.

For Embedded OpenType, the W3C member submissions *Embedded OpenType (EOT) File Format* and *MicroType Express (MTX) Font
Format* (both 2008, w3.org/submissions/EOT and w3.org/submissions/MTX, with the MTX submission's LZCOMP description and sample
code) are the references. libeot (MPL-2.0) and LibreOffice are not read; PowerPoint runs only as a black box to save decks with
embedded fonts.

For Macintosh fonts (.dfont files, font suitcases, Apple's bitmap-only sfnts), Apple's *Inside Macintosh: More Macintosh
Toolbox* ("Resource File Format"), Apple's TrueType Reference Manual (the `bhed`, `bloc` and `bdat` tables, which share the
layout of `head`, `EBLC` and `EBDT`) and the OpenType specification are the references. The reader is ported from ClassicMac, the
maintainer's own MIT-licensed project. Apple's fonts are never committed: tests build suitcases and .dfont files from open fonts.

For kashida justification (2.8.3), the W3C Arabic Layout Requirements, Microsoft's public notes on Arabic justification and
ECMA-376 (Word's three kashida levels) are the references; HarfBuzz gives the safe-to-insert-tatweel flag. LibreOffice
(MPL-2.0) is not read.

For dictionary line and word breaking of Thai, Lao, Khmer and Myanmar (2.8.5), UAX #14 and UAX #29 are the references, with
ICU4C's dictionary break engines and ICU4X's segmenter (both Unicode License v3) read for behaviour. ICU's four word lists ship
as data (`tools/make-word-dictionaries.py`; notices in THIRD-PARTY-NOTICES.md). libthai and its dictionary (LGPL-2.1) are
never read.

For sentence boundaries, UAX #29's sentence rules (SB1 to SB998) are the reference, with the UCD's SentenceBreakProperty.txt as
data and SentenceBreakTest.txt as the conformance test (`tools/make-unicode-tables.py`). ICU4C and ICU4X (Unicode License v3)
may be read for behaviour only. The abbreviation lists are CLDR's sentence break suppressions (`common/segments/*.xml`, the
"standard" lists of the SentenceBreak segmentation, CLDR 49; Unicode License v3), shipped as data by
`tools/make-sentence-abbreviations.py`; the notice is in THIRD-PARTY-NOTICES.md. How they apply follows UTS #35 part 4
(Segmentation exceptions) and the behaviour of ICU's FilteredBreakIterator, written without reading its code.

For OCR (2.12), Egami ships no engine. The hOCR 1.2 specification (kba/hocr-spec) and the Library of Congress ALTO schemas
(versions 2 to 4) are the references for the readers and writers. Tesseract (Apache-2.0) runs only as an outside program, through
`CommandOcrEngine` or the samples; Windows.Media.Ocr and Azure AI Document Intelligence are used through their public APIs in the
samples only. OCRmyPDF (MPL-2.0) and iText pdfOCR (AGPL) were looked at for behaviour only, never read.

For TeX font metrics (TFM), D. E. Knuth's TFtoPL (`tftopl.web`, CTAN `systems/knuth/dist/texware`, "not copyrighted and can be
used freely") is the reference for the format and its checks, and `TexFontMetrics`' loading and property list follow it closely.
*TeX: The Program* (`tex.web`) may be read and translated closely: its notice permits a modified version that is not named
`tex.web`. `Shape` follows its ligature and kern program (sections 545 and 1032 to 1040), and `DviCommandReader` its
description of DVI files (sections 583 to 591), also given in `dvitype.web`. `VirtualFont` follows VFtoVP (`vftovp.web`), and
`TexBitmapFont` PKtype (`pktype.web`, CTAN `systems/stanford/pkware`) and GFtype (`gftype.web`), all marked not copyrighted and
free to use. Notices are in THIRD-PARTY-NOTICES.md. TeX Live's `tftopl`, `vftovp`, `pktype`, `gftype`, `dvitype`, `mf`,
`gftopk` and `tex` run as black boxes to check them. GPL readers of TFM files (dvips, dvipdfmx, FontForge) are never read.

For Type 1 fonts, Adobe's *Type 1 Font Format* (version 1.1) is the reference, with Adobe Technical Notes #5176 (CFF) and #5177
(Type 2 charstrings) for what they become; `Type1Font` comes from Egap (MIT, the same author). Font map and encoding files follow
the pdfTeX and dvips manuals, and the dvipdfm form follows the map files of an installed TeX Live; `TexFontLibrary` follows the
TeX Directory Structure and Kpathsea's documented variables, with `kpsewhich` run as a black box to check it. pdfTeX, dvips,
dvipdfmx, Kpathsea and FontForge sources are never read.

For the OpenType fonts `TexFont.ToTypeface` makes, the OpenType specification and Technical Note #5176 are the references, and
for the characters of glyph names Adobe's *Adobe Glyph List Specification* with its list (`glyphlist.txt`, Apache 2.0, the copy
in TeX Live; `tools/make-glyph-names.py` writes it into the source, with its notice in THIRD-PARTY-NOTICES.md). The GPL glyph
lists beside it (`texglyphlist.txt`) are not used.

For TrueType hinting (2.7.5), FreeType (FreeType License or GPLv2) is never read; its behaviour comes from the 2.7.5 FreeType
Hinting Study and FreeType's public documentation pages. The OpenType and Apple TrueType specifications, Microsoft's ClearType
backward-compatibility page and *The Raster Tragedy* are the references, with skrifa as the listed library.

For PSD layers (2.3.10), Adobe's Photoshop File Format Specification, the W3C Compositing and Blending specification and
published blend-mode formulas are the references, with psd-tools and ag-psd as the listed libraries. GIMP and Krita (GPL) are
never read; ImageMagick runs only as a black-box tool.

For OpenRaster (layered files, stage A), the OpenRaster file layout and layer stack specifications 0.0.6
(https://www.openraster.org) and W3C Compositing and Blending Level 1 are the references. MyPaint, GIMP and Krita code is
never read.

For XCF (layered files, stage B), GIMP's XCF file format specification and compositing page (developer.gimp.org), the layer
mode pages of the GIMP manual (docs.gimp.org), W3C Compositing and Blending Level 1 and RFC 1950 to 1952 are the references.
GIMP, GEGL and every GPL or LGPL reader of XCF are never read.

For Krita's `.kra` and `.krz` (layered files, stage C), the Krita manual's `*.kra` and blending mode pages
(https://docs.krita.org), KDE's "Tile Data Format" wiki page, the LZF format description in the ning/compress wiki, and public
forum and mailing list posts that describe the tile layout and quote `maindoc.xml` are the references. Details that are
in none of them were confirmed against files made by Krita 5.3.5 as a black box: its own files and exports, and hand-made
files it opened and exported. Those files are not committed, and Krita code is never read.

For the filters of XCF and Krita files (layered files, stage E), no document gives the apps' formulas. They were worked out
from what GIMP 3.2.8 and Krita 5.3.5 did as black boxes: their saved files, and their exports of test ramps and pictures made
with their own scripting. Neither app's installed files or source were read, nor GEGL's, and those files are not committed.
The Gaussian blur, HSL and HSV conversions and the CIE L*a*b* conversion are the published formulas.

For Paint.NET's `.pdn` (layered files, stage D), Microsoft's [MS-NRBF] ".NET Remoting: Binary Format Data Structure"
(Microsoft Open Specifications) is the reference for the serialized data. pypdn (MIT, https://github.com/addisonElliott/pypdn)
is the reference for the layout of the file and of the layers' pixels, and its test files and pictures are in
`tests/images/pdn`. Jens Gruschel's "Blend Modes" article (http://www.pegtop.net/delphi/articles/blendmodes/; its formulas,
not its downloads) gave Reflect, Glow, Negation and Xor. Paint.NET code is never read.

For DPX and Cineon, SMPTE ST 268 (DPX 1.0, 2.0 and 3.0) and Kodak's Cineon "4.5 DRAFT - Image File Format Proposal for Digital
Pictures" are the references, with Kodak's published printing-density to linear conversion (reference white 685, black 95,
0.002 density a code, film gamma 0.6). ImageMagick and FFmpeg run only as black-box tools, to make test files and to compare
code values and speed; their DPX and Cineon code is never read.

For adaptive HDR metadata (`AdaptiveToneMap`), SMPTE ST 2094-50:2026 is the reference for the bytes, the limits, the maths
and the ready-made curve. Image files follow the ICC.1 amendment "Headroom Adaptive Gain Curve Tag and Type"
(https://media.color.org/icc1_amendment_headroom_adaptive_gain_curve.pdf) and, for PNG's hRWL and signed cHRM, the W3C PNG
draft. PNG's haTM chunk is in no published specification: where it sits and that it holds the metadata alone were taken from
MediaInfoLib's reader (BSD-2, pull request 2831), from which no code was taken. Its text is free to read but never committed. Skia (BSD-3) runs in egami-compare as a check of the
curves, their gains and the pixels they are applied to.

For FITS, the FITS Standard 4.0 (IAU FITS Working Group, 2016), the tiled image compression convention (Pence, Seaman and
White, "Lossless astronomical image compression and the effects of noise", PASP 2009, and the FITS registry's tiled image
convention 2.3, with its Rice, PLIO and subtractive dither descriptions) and IRAF's documented zscale algorithm are the
references. CFITSIO and astropy (BSD-3) are not read; ImageMagick runs only as a black-box tool to compare values, orientation
and speed.

For DjVu, the DjVu v3 specification (LizardTech, 2005; https://www.epapyrus.jp/docs/techinfo/DjVu3Spec.pdf, sha256
de2c8e745ac6bff3b04293133d95350de5784011c2df805dab2e95bbae580f6b) and three papers are the references: Bottou, Howard and
Bengio, "The Z-Coder Adaptive Binary Coder" (DCC 1998); Haffner, Bottou, Howard and others, "DjVu: Analyzing and Compressing
Scanned Documents for Internet Distribution" (ICDAR 1999); and Howard, "Text image compression using soft pattern matching"
(The Computer Journal, 1997). Three details of the specification differ from what DjVuLibre's encoders write, found by
decoding their output: the ZP-coder's MPS branch takes a code value equal to Z and adapts only when it renormalizes, the JB2
number coder's range decision is 0 for "in this range", and the first shape's column offset counts from 0. The IW44 wavelet
decoder departs from the specification's text in more places (the activation and refinement values, the contexts of the
second and third passes, when the block-level bit is coded, the edge taps of the lifting, chroma reconstruction and the colour
transform): each was found the same way, by matching ddjvu's rendering of c44's output bit for bit, and docs/articles/formats/
djvu.md lists them. The hidden text's zone placement (which corner of the parent or previous sibling each box is measured
from) and the annotations' string escapes were checked the same way, against djvutxt and djvused on djvused's own output.
AT&T's DjVu
patents, among them the Z-Coder family (US 6,188,334, 6,225,925, 6,281,817 and 6,476,740, from applications filed in 1997
and 1998), were filed between 1996 and 2000 and have passed their 20-year terms (checked 2026-12-02). DjVuLibre (GPL) and its
ports (djvu.js and others) are never read; its tools and minidjvu run only as black boxes, in Docker, to make the corpus and
its references.

For Sixel, DEC's VT330/VT340 Programmer Reference Manual (chapter 14, sixel graphics, and chapter 2, color specification) and Level 2 Sixel Programming
Reference (EK-PPLV2-PM.B01, chapter 5 and Table 2-2) are the references. Other Sixel implementations are never read; some run
only as black boxes in the comparison gates.

For PICT, Apple's *Inside Macintosh: Imaging With QuickDraw* (Appendix A, "Picture Opcodes", and the chapters on regions, patterns,
transfer modes, CopyBits and pixel maps), *Inside Macintosh: Text* and *More Macintosh Toolbox* (the Font Manager, the `FOND`,
`NFNT` and `FONT` resources), the Technical Notes on pictures, and the QuickTime File Format Specification (image descriptions and
the still-image codecs) are the references. The renderer was written by the maintainer as the ClassicMac project (MIT) and moved
here; where the documents were silent, it follows the behaviour of Mac OS 9's and the 68k ROM's QuickDraw, which it checks against
pictures drawn by a Macintosh emulator (the screenshots are not committed; see the PICT guide). Executor (MIT) is the one other
implementation whose code it follows closely: its notice is in `THIRD-PARTY-NOTICES.md`.

For classic QuickTime in Egami.Video, Apple's *QuickTime File Format Specification* (2001-03-01: image and sound sample
descriptions, compressed and reference movies), Technical Note TN1081 (IMA 4:1 packets) and *Imaging With QuickDraw* (color
tables) are the references. FFmpeg runs only as a black box, to make the test files and their reference decodes. Patents
(checked 2026-12-22): Animation, Apple Video, Graphics, Cinepak, Planar RGB, Component Video, raw RGB, MACE, IMA ADPCM and
compressed movies were all in use by the late 1990s, so a patent on any of them was filed long enough ago to have passed its
term. US 5,467,413 (filed 1993-05-20), which is said to describe Cinepak approximately, expired in 2013 at the latest. PNG
was designed to be free of patents. This rests on patent terms, not on a search of the patent databases.

Egami.Video's IMA 4:1 decoder (`Audio/Codecs/QuickTime/Ima4Decoder.cs`) is written from the QuickTime File Format
Specification, TN1081 and the IMA ADPCM algorithm's step tables. Its MACE decoder (`MaceDecoder.cs`, `MaceTables.cs`) was
moved from the maintainer's ClassicMac project (MIT): Apple publishes no description of MACE, and its algorithm and tables
come from a disassembly of the Mac OS 9 Sound Manager (`Exp1to3` and `Exp1to6` in SoundLib), whose output ClassicMac checked
its decoder against byte for byte.

The QuickTime Animation decoder (`Shared/QuickTime/BlockDecoders.cs`, used by Egami.Video and by PICT) has no published
description of its bitstream to follow either. Its 1-bit layout, the header's count of extra bytes and two skip cases at
2, 4 and 8 bits come from a separate analysis of a disassembly of Apple's decompressor (QuickTime 5.0.2): the facts were
taken, no code. FFmpeg was run only as a black box, and a real 1-bit file from the MPlayer sample archive was used to
check the result.

For Egami.Video.Hardware, the Vulkan 1.4 specification (Khronos, with its video coding, decode and encode chapters and the
H.264 and H.265 codec extensions), ITU-T H.264 and H.265 are the references. Its Vulkan bindings are the approved package
Vortice.Vulkan (see Approved packages), used internally; the struct sizes, field offsets and `StdVideo*Flags` bit positions its
tests check come from the C headers of [Vulkan-Headers](https://github.com/KhronosGroup/Vulkan-Headers) (Apache-2.0 OR MIT,
used under MIT; notice in THIRD-PARTY-NOTICES.md). The package calls one system library, under the package-scoped exception
to the no-native-code rule (maintainer's decisions of 2026-11-14 and 2026-11-21): the Vulkan loader the GPU driver installs,
`vulkan-1.dll` on Windows and `libvulkan.so.1` on Linux, which Vortice.Vulkan loads and from which it takes only
`vkGetInstanceProcAddr`. No native binary is shipped. FFmpeg, GStreamer, Mesa and the GPU vendors' video samples (NVIDIA's
Vulkan video samples among them) are never read.

For EPS (2.3.14), Adobe's *Encapsulated PostScript File Format Specification* 3.0 (Technical Note 5002; Adobe's link is
gone, so it was read from a mirror of Adobe's PDF at opennet.ru/docs/formats/ps3.pdf), the *PostScript Language Document Structuring Conventions Specification* 3.0
(Technical Note 5001), Adobe's Photoshop File Format Specification and MS-WMF are the references, with
[Pillow](https://github.com/python-pillow/Pillow) (HPND) as the listed library for how `%ImageData` is read. Ghostscript (AGPL)
runs only as a black-box renderer in egami-compare to check Photoshop images; its source, and ImageMagick's, LibreOffice's and
ExifTool's EPS code, are never read.

For HEIC, libheif and libde265 (LGPL-3), FFmpeg's HEVC decoder and openHEVC (LGPL-2.1) and x265 (GPL-2) are never read; they
only run as black-box tools in Docker to make test files and references. Nokia's HEIF code (non-commercial licence) is never
read.

For CorelDRAW and CMX (2.6.7), the clean-room notes in docs/research/coreldraw are the references, with real files and
LibreOffice (run only as a black-box renderer) to settle what they leave open. Their source:

libcdr (MPL 2.0): read for behaviour by a separate research session that wrote docs/research/coreldraw; never translated, never read by implementers

sK1, UniConvertor, Inkscape, Lazarus fpvectorial, coralcraft and other CorelDRAW readers are never read.

## Approved packages

Core Egami references no packages. A satellite package (Egami.Drawing, Egami.Fonts, Egami.Svg and the others) may reference
a package listed here: managed code under an MIT, BSD or Apache-2.0 licence, approved by name by the maintainer, with its
licence and minimum version, set in `Directory.Packages.props`. Raise a minimum version on purpose, with a full test run.

| Package | Licence | Minimum | Used by | Approved |
| --- | --- | --- | --- | --- |
| System.CommandLine | MIT (.NET Foundation) | 2.0.13 | Egami.Cli and Egami.Video.Cli, the egami and egami-video tools (apps, not libraries): argument parsing, help, response files | CLI design Q3, 2026-10-16; Video CLI design Q2, 2026-10-22 |
| ModelContextProtocol.Core | Apache-2.0 (Model Context Protocol project; brings Microsoft.Extensions.AI.Abstractions, Microsoft.Extensions.DependencyInjection.Abstractions, Microsoft.Extensions.Logging.Abstractions and, from 2.5.0, System.Diagnostics.DiagnosticSource, all MIT) | 2.3.0 | Egami.Cli's `egami mcp` and Egami.Video.Cli's `egami-video mcp` modes: the MCP protocol over standard input and output | MCP design Q1, 2026-10-22; Video CLI design Q10, 2026-10-22 |
| Microsoft.CodeAnalysis.CSharp | MIT (.NET Foundation) | 4.14.0 | Egami.Cli's build-time source generator only; ships nothing | Follows from Q3 and Q15 (no reflection) |
| Vortice.Vulkan | MIT (Amer Koleci and contributors; no dependencies) | 3.4.0 | Egami.Video.Hardware only, internally: the Vulkan bindings (structs, enums, function pointer tables, loader). 3.4.0 is the first version whose `StdVideo*Flags` structs pack their bit-fields as the C headers do | By name, for Egami.Video.Hardware only, 2026-11-22; adopted 2026-11-25 |

Egap's format add-ons follow the same rule and keep their own list in Egap's docs/references.md.

## Egami.Video

Egami.Video is written from specifications. Permissively licensed code may be studied for ideas; where bit-exact output needs
it, code is translated closely from a listed BSD library, with its notice in THIRD-PARTY-NOTICES.md in the same commit. GPL and
LGPL code is never read.

### Specifications (read freely)

| Spec | Used for |
| --- | --- |
| EBML, IETF RFC 8794 | EBML reader and writer |
| Matroska, IETF RFC 9559 | Matroska reader and writer |
| Matroska codec mapping (draft-ietf-cellar-codec) | `V_MJPEG`, `V_MS/VFW/FOURCC`, audio codec ids |
| WebM container guidelines | What WebM allows inside Matroska |
| Microsoft AVI RIFF file reference | AVI reader and writer |
| OpenDML AVI File Format Extensions 1.02 | AVI files over 1 GB |
| ITU-T T.81 (JPEG), Annex K.3 | Standard Huffman tables for frames without DHT |
| VP9 Bitstream and Decoding Process Specification v0.7 | VP9 decoder, superframes, header field names |
| WebM codec mapping: VP9 CodecPrivate feature records | V_VP9 CodecPrivate |
| FFV1, IETF RFC 9043 (code parts Simplified BSD) | FFV1 decoder, the configuration record in Matroska (`V_FFV1`) and AVI, header field names |
| FLAC, IETF RFC 9639 | FLAC decoder, encoder and .flac files |
| Microsoft WAVEFORMATEXTENSIBLE; EBU Tech 3306 (RF64); Sony Wave64 GUIDs | WAV, RF64 and Wave64 |
| ITU-R BS.775 | Downmix levels |
| Audio EQ Cookbook (Robert Bristow-Johnson, W3C Audio Working Group note) | `Biquad`, `ParametricEqualizer` and `Butterworth`'s sections |
| ITU-R BS.1770-5, Annex 2 | True-peak detection in `Limiter` |
| Ogg, IETF RFC 3533; Ogg Opus, IETF RFC 7845 | Ogg pages, the Opus mapping, OpusHead and OpusTags |
| Opus, IETF RFC 6716 and RFC 8251 | Opus decoding and its test vectors |
| Vorbis I specification (Xiph.Org) | The Ogg Vorbis mapping and Vorbis headers |
| ISO/IEC 11172-3 and 13818-3 (MPEG-1 and MPEG-2 audio), with MPEG-2.5's 8 to 12 kHz rates | MPEG audio Layers I, II and III, frame headers and the CRC-16; the ISO/IEC 11172-4 compliance streams test the decoder |
| ID3 tag version 2.2, 2.3 and 2.4 and the ID3v1 layout (id3.org informal standards); APEv2 item layout (wiki.hydrogenaud.io) | Tags, pictures and chapters in .mp3 files |
| Xing VBR header, Fraunhofer VBRI header, and the LAME "Mp3 Info Tag rev 1" specification (Gabriel Bouvigne) | Frame counts, seek tables, and the encoder delay and padding for gapless playback |
| ITU-T H.264 (08/2024) and ISO/IEC 14496-15 (avcC) | Egami.Video.H264: the decoder, raw Annex B streams and avcC records |
| WebVTT, W3C; WHATWG HTML named character references (as data) | WebVTT parsing and writing, cue text entities |
| SubRip (SRT) as players read it; Sub Station Alpha v4.00+ script format | SRT, ASS and SSA files |
| Audio Interchange File Format 1.3 (Apple, 1989); AIFF-C draft (Apple, 1991); Apple Core Audio Format specification (AudioChannelLayout) | AIFF and AIFF-C files, their compression types and the CHAN chunk |
| ITU-T G.711 | μ-law and A-law expansion |
| Apple Core Audio Format Specification 1.0 (CAF) | CAF files: desc, data, pakt, kuki, chan, info, strg, mark and regn chunks |
| Apple ALACMagicCookieDescription.txt (ALACSpecificConfig, ALACChannelLayoutInfo) | The ALAC config in MP4 (`alac` box), QuickTime (`wave` atom), Matroska and CAF, and ALAC's channel layouts |
| ATSC A/52 (Digital Audio Compression, AC-3 and E-AC-3), syncinfo, bsi and Annex E's E-AC-3 bit stream header; ETSI TS 102 366 Annex F | AC-3 and E-AC-3 frame headers in raw streams; the dac3 and dec3 boxes in MP4 |
| ISO/IEC 14496-3:2009 (MPEG-4 Audio): 1.6 (AudioSpecificConfig), 1.A (ADTS) and subpart 4 (General Audio, AAC) | AAC tracks and .aac files; the AAC LC decoder, its tables and syntax checked clause by clause |
| Matroska subtitle codec mapping; WebM WebVTT mapping | `S_TEXT/*` and `D_WEBVTT/*` tracks |
| ISO/IEC 14496-30; 3GPP TS 26.245 | WebVTT (`wvtt`) and timed text (`tx3g`) in MP4 |

### Reference code (ideas only)

| Library | License |
| --- | --- |
| mkvalidator (Matroska foundation-source) | BSD-3 |
| libwebp, libvpx (the VP8 encoder: mode decision, loop filter deltas), dav1d, libaom | BSD |
| libass (how ASS override tags behave), pysubs2 (subtitle edge cases) | ISC, MIT |
| OpenH264 (Cisco), libavc (Android) | BSD-2, Apache-2.0 |
| libxaac (Android, commit 2fbadd5): a second reading of the AAC LC decoder, and its encoder's Huffman tables to check ours | Apache-2.0 |
| go-ffv1, rust-av ffv1 (FFV1 decoders) | ISC, MIT |
| libjpeg-turbo (SIMD kernels for the JPEG DCT, color conversion and upsampling) | IJG, BSD-3, zlib |
| libjxl and Highway (portable SIMD for the JPEG XL DCT, color and filters) | BSD-3, Apache-2.0 |

### Translated code (notice in THIRD-PARTY-NOTICES.md)

| Library | License | Used for |
| --- | --- | --- |
| libvpx 1.14.1 | BSD-3, Google patent grant | The VP9 decoder (`src/Egami.Video/Codecs/Vp9`), so frames equal libvpx's sample for sample |
| libopus 1.5.2 | BSD-3, royalty-free IETF patent licenses | The Opus decoder (`src/Egami.Video/Audio/Codecs/Opus`): RFC 6716 makes this decoder normative, and the RFC 8251 test vectors check it |
| OpenH264 2.4.1 (Cisco) | BSD-2 | Egami.Video.H264's CABAC context initialisation values and CAVLC code tables (`H264Tables.Data.cs`, made by `tools/video/make-h264-tables.py`); the decoder itself is written from ITU-T H.264 |
| Apple ALAC (macosforge/alac, commit c38887c) | Apache-2.0 | The ALAC decoder and encoder (`src/Egami.Video/Audio/Codecs/Alac`), so packets equal Apple's encoder's byte for byte; `tools/video/alacref` builds Apple's code as the reference |
| minimp3 (lieff) | CC0 1.0 | The MPEG audio decoder (`src/Egami.Video/Audio/Codecs/Mp3`): frame decoding, tables, synthesis and frame search; its copies of the ISO compliance streams and references test it |
| oxideav-aac (Karpelès Lab, commit ff39596) | MIT | The AAC LC decoder (`src/Egami.Video/Audio/Codecs/Aac`): syntax parsing, tables, inverse quantization, stereo tools, noise substitution, TNS and the filterbank, rewritten over float buffers; parts of the AAC LC encoder: window switching and grouping, the intensity and noise tests, codebook costs and sections, TNS analysis and the block layout |
| craft-crw (`crates/crw` and `crates/raw/src/{crw,mrw}.rs` of storytold/craft-libs, commit f3256fd) | MIT OR Apache-2.0, taken under MIT | Canon CRW and Minolta MRW in Egami.Formats.Extended (`Raw/CanonCrwDecoder.cs`, `Raw/CrwParser.cs`, `Raw/MrwParser.cs`): the CIFF heap walk and the records read, the frozen Huffman-style code tables, the block, carry and two-chain model, the low-bits plane rules, the white balance slots, and the MRW block layouts. Verified against craft's pinned SHA-256 of every sample's decode and against Adobe DNG Converter's DNGs. | 2.12 |
| craft-raw (`crates/raw` of storytold/craft-libs, commit 2c189086) | MIT OR Apache-2.0, taken under MIT | Sony ARW6 in Egami.Formats.Extended (`Raw/SonyArw6.cs`, `Raw/SonyLlvc.cs`): the strip layout, the departures from SMPTE RDD 34, the colour reconstruction and the companding curve. In-camera lens corrections (`Raw/RawInCameraLens.cs`): the makers' table layouts, fits and limits. Nikon packed NEFs and small raws (`Raw/MakerDecoders.cs`, `NikonPacked` and `NikonSmall`; its `nef.rs` at commit f3256fd): read for the layouts only (LSB-first packing, the row strides, 4:2:2 YCbCr samples), every constant measured again against Adobe DNG Converter's DNGs, no code translated. Epson ERF, Mamiya MEF and Hasselblad 3FR and FFF in Egami.Formats.Extended (`Raw/MakerParser.cs`, `Raw/MakerDecoders.cs`, `Raw/LosslessJpeg.cs`, `Raw/RawWhiteEstimate.cs`): the Epson 16-byte blocks, the maker-note tags and picture origin, Hasselblad's selection value 8 lossless JPEG and the embedded 3FR header of an FFF, the preview-based white balance. Its ORF decoder is not read |
| GoPro gpr (gopro/gpr, commit 446c736) | Apache-2.0 OR MIT, taken under MIT | GoPro GPR raw files in Egami.Formats.Extended (`Raw/Vc5Decoder.cs`, `Raw/Vc5Codebook.cs`): the VC-5 (SMPTE ST 2073) stream's tags, the run-length codebook, the dequantisation, the inverse 2-6 wavelet and the packing to the mosaic, translated closely from `vc5_decoder` and `vc5_common`. `gpr_tools` is built on the maintainer's PC as a black box to check mosaics bit for bit; it is never committed |

### Tools run as black boxes only (never read)

| Tool | License | Use |
| --- | --- | --- |
| ImageMagick (Magick.NET) | ImageMagick License, Apache 2.0 | Compare FITS values, orientation and speed |
| FFmpeg, ffprobe | LGPL/GPL | Make test clips, decode and probe for comparison, in Docker |
| Fraunhofer FDK AAC (libfdk_aac, through FFmpeg) | FDK AAC license | Make AAC LC and HE-AAC test clips, in Docker (`tools/video/make-audio-corpus.py --aac`) |
| ImageMagick (Magick.NET) | ImageMagick License, Apache 2.0 | Make DPX and Cineon test files and compare their code values and speed |
| Adobe DNG SDK's dng_validate (1.7.1, built from Adobe's download outside the repository) | Adobe DNG SDK license | Validate the DNGs Egami writes in egami-compare's DNG writing gates (Lars's decision, 2026-11-01); its source is never read |
| libvpx vpxenc and vpxdec | BSD-3 | Make VP8 and VP9 clips and give the expected frames, and decode the VP8 encoder's streams, in Docker (`tools/vp8ref`, `tools/video/vp9ref`) |
| MKVToolNix (mkvinfo, mkvmerge, mkvextract) | GPL-2.0 | Check our Matroska files and make and check subtitle tracks, in Docker |
| GPAC MP4Box | LGPL-2.1 | Make and check MP4 subtitle tracks (`tools/video/make-subtitle-tracks.py`), in Docker |
| web-platform-tests webvtt suite | BSD-3 | WebVTT parsing tests, fetched as data by `tools/video/fetch-webvtt-tests.py` |
| libopus opus_demo and opus_compare, opus-tools | BSD-3 | Decode the Opus test vectors and make Ogg Opus clips, in Docker (`tools/video/opusref`) |
| flac, SoX | GPL-2.0 | Make FLAC clips, check our FLAC files with flac -t, time resampling, in Docker (`tools/video/audioref`) |
| DjVuLibre 3.5.28 (cjb2, c44, cpaldjvu, djvumake, djvm, djvmcvt, djvused, djvudump, bzz, djvutxt, ddjvu) | GPL-2.0 | Make the DjVu test corpus and give ddjvu's pages, djvutxt's text and djvused's metadata as references, in Docker (`tools/djvuref`); timed against Egami |
| minidjvu 0.8 | GPL-2.0 | Make DjVu documents with shared shape dictionaries for the corpus, in Docker (`tools/djvuref`) |

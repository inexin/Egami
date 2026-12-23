"""Runs the AFL++ fuzz targets in Docker, one container per target, on any machine with Docker.

Each container copies the sources it needs from the repository (mounted read-only), publishes tests/Egami.Fuzz, instruments
Egami.dll with SharpFuzz and runs afl-fuzz on the target's seeds for the given time. Findings go to .cache/afl/<target>;
crashes are in <target>/<instance>/crashes and hangs in <target>/<instance>/hangs, the instance being "default" for one
instance, else "main" and "secondary1" and so on.

Usage, from the repo root:
  docker build -t egami-fuzz -f tests/Egami.Fuzz/Dockerfile tests/Egami.Fuzz
  python tools/fuzz-afl.py 3 jpeg:4 exif      hours, then targets (default: png jpeg exif); ":4" runs four instances
                                              (one main, three secondaries) sharing the target's findings
  docker logs -f egami-afl-jpeg               to follow one
The DOTNET_Enable* instruction-set settings in KNOBS pass into the containers (DOTNET_EnableAVX2=0, for one).
"""
import os
import subprocess
import sys

SEEDS = {"png": "tests/images/pngsuite/*.png tests/images/fuzz/png-seeds/*.png", "jpeg": "tests/images/jpeg/*.jpg", "jpeg-depth": "tests/images/jpeg/depth/*.jpg", "jpeg-write": "tests/images/fuzz/jpeg-write-seeds/*", "jpeg-transform": "tests/images/jpeg/transform/*.jpg tests/images/jpeg/exif-orientation-6.jpg", "exif": "tests/images/fuzz/exif-seeds/*.tiff", "icc": "tests/images/icc/*/*.icc",
         "iptc": "tests/images/fuzz/iptc-seeds/*", "psd": "tests/images/fuzz/psd-seeds/*", "xmp": "tests/images/fuzz/xmp-seeds/*",
         "rawprofile": "tests/images/fuzz/rawprofile-seeds/*",
         "indexed": "tests/images/gif/*.gif tests/images/apng/*.png tests/images/pngsuite/*3p*.png tests/images/bmp/*pal* tests/images/tga/*.tga tests/images/tiff/*pal* tests/images/ico/bmp-[13]*.ico tests/images/ico/magick-16colors.ico tests/images/psd/*indexed* tests/images/fuzz/indexed-seeds/*",
         "gif": "tests/images/gif/*.gif", "apng": "tests/images/apng/*.png", "lzw": "tests/images/fuzz/lzw-seeds/*.bin",
         "bmp": "tests/images/bmp/*", "tga": "tests/images/tga/*", "qoi": "tests/images/qoi/*", "pnm": "tests/images/pnm/*", "pfm": "tests/images/pfm/*.pfm",
         "detect": "tests/images/fuzz/detect-seeds/*",
         "stream": "tests/images/fuzz/stream-seeds/*",
         "tiff": "tests/images/tiff/*.tif", "tiffcodec": "tests/images/fuzz/tiffcodec-seeds/*",
         # Lossless JPEG in TIFF (DNG writing PR A): the tiff target with lossless JPEG seeds, and the writer's own target.
         "tiff-lossless": "tests/images/fuzz/tiff-lossless-seeds/*", "lossless-write": "tests/images/fuzz/jpeg-write-seeds/*",
         "webp": "tests/images/webp/*.webp", "webpcodec": "tests/images/fuzz/webpcodec-seeds/*", "vp8video": "tests/images/fuzz/vp8video-seeds/*",
         "jbig2": "tests/images/jbig2/*", "jbig2codec": "tests/images/fuzz/jbig2codec-seeds/*", "ccitt": "tests/images/fuzz/ccitt-seeds/*", "zstd": "tests/images/zstd/*.zst", "zstd-write": "tests/images/fuzz/zstd-write-seeds/*", "deflate-write": "tests/images/fuzz/zstd-write-seeds/*", "xz": "tests/images/xz/*.xz", "xz-write": "tests/images/fuzz/zstd-write-seeds/*",
         "cube": "tests/images/fuzz/cube-seeds/*", "inktiff": "tests/images/fuzz/inktiff-seeds/*",
         "jpeg2000": "tests/images/fuzz/jpeg2000-seeds/*", "jpeg2000codec": "tests/images/fuzz/jpeg2000codec-seeds/*",
         # HTJ2K (DICOM Build Plan task 23): the jpeg2000 target with the HT corpus as seeds.
         "htj2k": "tests/images/htj2k/*",
         "jpegxr": "tests/images/jpegxr/*",
         "font": "tests/images/fuzz/font-seeds/*", "hinting": "tests/images/fuzz/hinting-seeds/*", "cff": "tests/images/fuzz/cff-seeds/*", "fontdata": "tests/images/fuzz/fontdata-seeds/*", "subset": "tests/images/fuzz/font-seeds/* tests/images/fuzz/gvar-seeds/* tests/fonts/harfbuzz/in-house/fonts/NotoSans-VF.abc.ttf tests/images/fuzz/cff2-seeds/* tests/fonts/derived/SourceSerif4-VF-subset.otf tests/fonts/harfbuzz/in-house/fonts/d23d76ea0909c14972796937ba072b5a40c1e257.ttf",
         "svgpath": "tests/images/fuzz/svgpath-seeds/*",
         "woff2": "tests/images/fuzz/woff2-seeds/*", "eot": "tests/images/fuzz/eot-seeds/*", "webfont-write": "tests/images/fuzz/woff2-seeds/* tests/images/fuzz/font-seeds/noto.ttf tests/images/fuzz/font-seeds/kern.ttf tests/images/fuzz/font-seeds/cjk.otf", "gvar": "tests/images/fuzz/gvar-seeds/*", "cff2": "tests/images/fuzz/cff2-seeds/*", "tfm": "tests/images/fuzz/tfm-seeds/*", "textypeface": "tests/images/fuzz/tfm-seeds/*", "dvi": "tests/images/fuzz/dvi-seeds/*", "vf": "tests/images/fuzz/vf-seeds/*", "pk": "tests/images/fuzz/pk-seeds/*", "gf": "tests/images/fuzz/gf-seeds/*", "type1": "tests/images/fuzz/type1-seeds/*", "texmap": "tests/images/fuzz/texmap-seeds/*",
         "colr": "tests/images/fuzz/colr-seeds/*", "instance": "tests/images/fuzz/instance-seeds/*",
         "ico": "tests/images/ico/bmp[0-9]*.ico tests/images/ico/bmp-[13]*.ico tests/images/ico/cursor.cur tests/images/ico/dir-mismatch.ico tests/images/ico/magick-16colors.ico tests/images/ico/bad/*", "icoentry": "tests/images/fuzz/icoentry-seeds/*",
         "psdfile": "tests/images/psd/*[0-9].psd tests/images/psd/*-r*.psd tests/images/psd/layers.psd tests/images/psd/metadata.psd tests/images/psd/*.psb tests/images/psd/bad/*",
         "psddata": "tests/images/fuzz/psddata-seeds/*",
         "psdlayers": "tests/images/psd/layers.psd tests/images/psd/layered-rgb8.psd tests/images/psd/layered-rgb8.psb tests/images/psd/layered-rgb16.psd tests/images/psd/layered-cmyk8.psd tests/images/psd/layered-gray8.psd tests/images/psd/layered-fill.psd tests/images/fuzz/psdeffects-seeds/*",
         "egdr": "tests/images/fuzz/egdr-seeds/*",
         "shaping": "tests/images/fuzz/shaping-seeds/*", "bidi": "tests/images/fuzz/bidi-seeds/*",
         "radiance": "tests/images/radiance/*.hdr", "exr": "tests/images/exr/*.exr",
         "gainmap": "tests/images/gainmap/*.jpg tests/images/mpf/stereo*.jpg tests/images/mpf/preview.jpg",
         "avif": "tests/images/fuzz/avif-seeds/*", "avifbox": "tests/images/fuzz/avifbox-seeds/*", "av1": "tests/images/fuzz/av1-seeds/*", "av1stream": "tests/images/fuzz/av1stream-seeds/*", "avif-write": "tests/images/fuzz/avif-write-seeds/*", "heic-write": "tests/images/fuzz/heic-write-seeds/*",
         "isobox": "tests/images/fuzz/avif-seeds/* tests/images/fuzz/heicbox-seeds/*",
         "heic": "tests/images/fuzz/heic-seeds/*", "heicbox": "tests/images/fuzz/heicbox-seeds/*", "hevc": "tests/images/fuzz/hevc-seeds/*",
         "hevcstream": "tests/images/fuzz/hevc-seeds/* tests/images/heic/video/*.h265",
         "jxl": "tests/images/fuzz/jxl-seeds/*", "jxlbox": "tests/images/fuzz/jxlbox-seeds/*", "jxlentropy": "tests/images/fuzz/jxlentropy-seeds/*",
         "jxl-write": "tests/images/fuzz/jpeg-write-seeds/*", "jxl-lossy": "tests/images/fuzz/jpeg-write-seeds/*", "jxl-frames": "tests/images/fuzz/jpeg-write-seeds/*", "jxl-partial": "tests/images/fuzz/jxl-seeds/*", "jxl-jpeg": "tests/images/jpeg/duck-q50.jpg tests/images/jpeg/odd-*.jpg tests/images/jpeg/transform/t4*.jpg tests/images/jpeg/transform/tprog.jpg tests/images/jpeg/testorig.jpg",
         "css": "tests/images/fuzz/css-seeds/*", "hocr": "tests/images/ocr/*.hocr", "alto": "tests/images/ocr/*.xml", "paragraph": "tests/images/fuzz/paragraph-seeds/*",
         "svg": "tests/images/fuzz/svg-seeds/*", "svg-timeline": "tests/images/fuzz/svg-timeline-seeds/*", "trace": "tests/images/fuzz/trace-seeds/*", "geotiff": "tests/images/fuzz/geotiff-seeds/*", "cog": "tests/images/fuzz/cog-seeds/*", "c2pa": "tests/images/fuzz/c2pa-seeds/* tests/images/c2pa/*", "c2pa-sign": "tests/images/fuzz/c2pa-sign-seeds/*", "httprange": "tests/images/fuzz/httprange-seeds/*", "dds": "tests/images/fuzz/dds-seeds/*", "ktx": "tests/images/fuzz/ktx-seeds/*", "ktx2": "tests/images/fuzz/ktx2-seeds/*", "jpegls": "tests/images/fuzz/jpegls-seeds/*", "dpx": "tests/images/fuzz/dpx-seeds/*", "cineon": "tests/images/fuzz/cineon-seeds/*", "dicom": "tests/images/fuzz/dicom-seeds/*", "fits": "tests/images/fuzz/fits-seeds/*", "raw": "tests/images/fuzz/raw-seeds/*", "djvu": "tests/images/fuzz/djvu-seeds/*", "sixel": "tests/images/fuzz/sixel-seeds/*", "openraster": "tests/images/fuzz/openraster-seeds/*", "xcf": "tests/images/fuzz/xcf-seeds/*", "krita": "tests/images/fuzz/krita-seeds/*", "paintnet": "tests/images/fuzz/pdn-seeds/*", "pict": "tests/images/pict/*.pict tests/images/pict/golden/*.pict tests/images/pict/limits/*.pict tests/images/pict/written/*.pict",
         # One RAW format family at a time: the raw target with that family's seeds.
         "raw-dng": "tests/images/fuzz/raw-seeds/*.dng", "raw-canon": "tests/images/fuzz/raw-seeds/*.cr2 tests/images/fuzz/raw-seeds/*.cr3",
         "raw-nikon": "tests/images/fuzz/raw-seeds/*.nef", "raw-sony": "tests/images/fuzz/raw-seeds/*.arw", "raw-fuji": "tests/images/fuzz/raw-seeds/*.raf", "raw-samsung": "tests/images/fuzz/raw-seeds/*.srw",
         # DNGs Egami wrote (DNG writing PR B): every compression, preview setting, LinearRaw and float.
         "raw-written": "tests/images/fuzz/raw-written-seeds/*",
         "raw-older": "tests/images/fuzz/raw-seeds/*.3fr tests/images/fuzz/raw-seeds/*.erf tests/images/fuzz/raw-seeds/*.mef",
         "raw-ciff": "tests/images/fuzz/raw-seeds/*.crw tests/images/fuzz/raw-seeds/*.mrw",
         "raw-tiff": "tests/images/fuzz/raw-seeds/*.pef tests/images/fuzz/raw-seeds/*.arw tests/images/fuzz/raw-seeds/*.orf tests/images/fuzz/raw-seeds/*.rw2",
         "eps": "tests/images/fuzz/eps-seeds/*",
         "odg": "tests/images/fuzz/odg-seeds/*", "cdr": "tests/images/fuzz/cdr-seeds/*", "lottie": "tests/images/fuzz/lottie-seeds/* tests/images/lottie/*.json",
         "cgm": "tests/images/fuzz/cgm-seeds/*", "wmf": "tests/images/metafiles/synthetic/*.wmf", "emf": "tests/images/metafiles/synthetic/gdi-*.emf",
         "emfplus": "tests/images/fuzz/emfplus-seeds/*",
         # EMF writing, stage E: what loads is written again with EmfCanvas, which must load and draw.
         "emf-resave": "tests/images/metafiles/synthetic/gdi-*.emf tests/images/metafiles/synthetic/plus-*.emf tests/images/fuzz/emf-resave-seeds/*",
         "sysdrawing": "tests/images/bmp/rgb24.bmp tests/images/gif/loop-3.gif tests/images/ico/set.ico tests/images/pngsuite/basn6a08.png tests/images/pngsuite/basn3p04.png tests/images/metafiles/synthetic/gdi-shapes-basic.emf tests/images/metafiles/synthetic/gdi-shapes-basic.wmf",
         **{f"barcode-{kind}": "tests/images/fuzz/barcode-text-seeds/*" for kind in ("qr", "rmqr", "microqr", "datamatrix", "pdf417", "micropdf417", "aztec", "code128", "code39", "code93", "codabar")},
         "barcode-itf": "tests/images/fuzz/barcode-digit-seeds/*", "barcode-eanupc": "tests/images/fuzz/barcode-digit-seeds/*",
         "barcode-databar": "tests/images/fuzz/barcode-digit-seeds/*", "barcode-databar-limited": "tests/images/fuzz/barcode-digit-seeds/*",
         "barcode-databar-expanded": "tests/images/fuzz/barcode-gs1-seeds/*",
         "barcode-read": "tests/images/fuzz/barcode-read-seeds/*", "barcode-print": "tests/images/fuzz/barcode-print-seeds/*",
         "barcode-rmqr-read": "tests/images/fuzz/barcode-rmqr-seeds/*",
         "barcode-maxicode": "tests/images/fuzz/barcode-text-seeds/*", "barcode-maxicode-read": "tests/images/fuzz/barcode-rmqr-seeds/*",
         "barcode-sequence": "tests/images/fuzz/barcode-text-seeds/*",
         "barcode-micropdf417-read": "tests/images/fuzz/barcode-micropdf417-seeds/*",
         "cli-size": "tests/images/fuzz/cli-size-seeds/*", "cli-template": "tests/images/fuzz/cli-template-seeds/*",
         "cli-workflow": "tests/images/fuzz/cli-workflow-seeds/*", "cli-run": "tests/images/fuzz/cli-run-seeds/*",
         "cli-mcp": "tests/images/fuzz/cli-mcp-seeds/*",
         "st2094": "tests/images/fuzz/st2094-seeds/*",
         "st2094-file": "tests/images/fuzz/st2094-file-seeds/*"}

SCRIPT = """
set -e
mkdir -p /build/tests
cp -r /src/src /build/
cp -r /src/tests/Egami.Fuzz /build/tests/
mkdir -p /build/tests/Egami.Fonts.Tests/TeX && cp /src/tests/Egami.Fonts.Tests/TeX/TfmBuilder.cs /src/tests/Egami.Fonts.Tests/TeX/PkBuilder.cs /build/tests/Egami.Fonts.Tests/TeX/
mkdir -p /build/tests/Egami.Fonts.Tests/Type1 && cp /src/tests/Egami.Fonts.Tests/Type1/Type1Builder.cs /build/tests/Egami.Fonts.Tests/Type1/
mkdir -p /build/tests/fonts/derived && cp /src/tests/fonts/derived/NotoSansCJK-layout-subset.otf /build/tests/fonts/derived/
cp /src/Directory.Build.props /src/Directory.Packages.props /src/global.json /build/
mkdir -p /build/docs && cp -r /src/docs/schemas /src/docs/agents /build/docs/
cp /src/.editorconfig /build/ 2>/dev/null || true
find /build -type d \\( -name bin -o -name obj \\) -prune -exec rm -rf {{}} +
dotnet publish /build/tests/Egami.Fuzz -c Release -o /out -p:TreatWarningsAsErrors=false > /tmp/publish.log
sharpfuzz /out/Egami.dll
[ -f /out/Egami.Fonts.dll ] && sharpfuzz /out/Egami.Fonts.dll
[ -f /out/Egami.Heic.dll ] && sharpfuzz /out/Egami.Heic.dll
if [ -f /out/Egami.Drawing.dll ]; then sharpfuzz /out/Egami.Drawing.dll; fi
if [ -f /out/Egami.Css.dll ]; then sharpfuzz /out/Egami.Css.dll; fi
if [ -f /out/Egami.Metafiles.dll ]; then sharpfuzz /out/Egami.Metafiles.dll; fi
if [ -f /out/Egami.VectorFormats.dll ]; then sharpfuzz /out/Egami.VectorFormats.dll; fi
if [ -f /out/Egami.SystemDrawing.dll ]; then sharpfuzz /out/Egami.SystemDrawing.dll; fi
if [ -f /out/Egami.Barcodes.dll ]; then sharpfuzz /out/Egami.Barcodes.dll; fi
if [ -f /out/Egami.Cli.dll ]; then sharpfuzz /out/Egami.Cli.dll; fi
if [ -f /out/Egami.Formats.Extended.dll ]; then sharpfuzz /out/Egami.Formats.Extended.dll; fi
mkdir -p /seeds && cp {seeds} /seeds/
afl-fuzz -V {seconds} -i /seeds -o /findings/{target} {role} -t 5000 -m none -- /out/Egami.Fuzz {harness}
"""

KNOBS = ["DOTNET_EnableHWIntrinsic", "DOTNET_EnableAVX512", "DOTNET_EnableAVX512F", "DOTNET_EnableAVX2", "DOTNET_EnableAVX",
         "DOTNET_EnableSSE41", "DOTNET_EnableSSE42"]


def main():
    hours = float(sys.argv[1]) if len(sys.argv) > 1 else 3
    targets = sys.argv[2:] or list(SEEDS)
    repo = os.getcwd()
    findings = os.path.join(repo, ".cache", "afl")
    os.makedirs(findings, exist_ok=True)
    for spec in targets:
        target, _, count = spec.partition(":")
        instances = int(count or 1)
        for i in range(instances):
            name = f"egami-afl-{target}" + (f"-{i}" if instances > 1 else "")
            role = "" if instances == 1 else "-M main" if i == 0 else f"-S secondary{i}"
            subprocess.run(["docker", "rm", "-f", name], capture_output=True)
            script = SCRIPT.format(seeds=" ".join("/src/" + pattern for pattern in SEEDS[target].split()), seconds=int(hours * 3600), target=target, role=role,
                                   harness="raw" if target.startswith("raw-") else "tiff" if target == "tiff-lossless" else "jpeg2000" if target == "htj2k" else target)
            # AFL_AUTORESUME carries on from an earlier run's queue in the same findings directory.
            # DOTNET_Enable* settings pass through, so DOTNET_EnableAVX2=0 fuzzes the 128-bit SIMD paths ARM64 takes.
            # Windows hands environment names over in capitals, so they are matched against the runtime's spelling.
            runtime = [arg for knob in KNOBS if (value := os.environ.get(knob)) is not None for arg in ("-e", f"{knob}={value}")]
            subprocess.run(["docker", "run", "-d", "--name", name, "-e", "AFL_AUTORESUME=1", *runtime, "-v", f"{repo}:/src:ro", "-v", f"{findings}:/findings",
                            "egami-fuzz", "bash", "-c", script], check=True)
            print(f"Started {name} for {hours} h.")


if __name__ == "__main__":
    main()

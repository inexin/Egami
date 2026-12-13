"""Writes the JPEG XR benchmark files to .cache/jpegxr with jxrlib's JxrEncApp.

Usage, from anywhere:
  python tools/make-jpegxr-bench-files.py <folder with JXREncApp>

A 2048 x 1536 RGB picture coded three ways: 4:2:0 with one level of overlap, 4:4:4 with two, and 4:2:0 in 4 x 4 tiles.
The scenarios are Egami.Benchmarks' jpegxr-decode-* of --time-image.
"""
import importlib.util
import os
import subprocess
import sys
import tempfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
CASES = {
    "photo-420": "-q 30 -d 1 -l 1",
    "photo-444-overlap2": "-q 30 -d 3 -l 2",
    "photo-420-tiles": "-q 30 -d 1 -l 1 -U 4 4",
}


def main(tools):
    spec = importlib.util.spec_from_file_location("references", os.path.join(ROOT, "tools", "make-jpegxr-references.py"))
    references = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(references)
    encoder = os.path.abspath(os.path.join(tools, "JXREncApp"))
    folder = os.path.join(ROOT, ".cache", "jpegxr")
    os.makedirs(folder, exist_ok=True)
    with tempfile.TemporaryDirectory() as work:
        source = os.path.join(work, "photo.tif")
        references.tiff(source, 2048, 1536, 3, 8, references.samples(2048, 1536, 3, 8, 1))
        for name, options in CASES.items():
            coded = os.path.join(folder, name + ".jxr")
            subprocess.run([encoder, "-i", source, "-o", coded, "-c", "9", "-f", *options.split()], check=True,
                           stdout=subprocess.DEVNULL)
            print(f"{name}: {os.path.getsize(coded)} bytes")


if __name__ == "__main__":
    main(sys.argv[1])

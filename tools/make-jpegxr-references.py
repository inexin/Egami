"""Builds the JPEG XR fixtures in tests/images/jpegxr and their references in tests/reference/jpegxr.

The pictures are generated here, coded with JxrEncApp and decoded with JxrDecApp, the tools of Microsoft's jxrlib 1.1
(BSD-2-Clause), used only as command-line tools. Each reference is JxrDecApp's decode: stored as PNG for the 8 and 16-bit
gray, RGB and RGBA cases, and as the TIFF JxrDecApp wrote for the other pixel formats, which PNG cannot hold.

Usage, from the repo root:
  python tools/make-jpegxr-references.py <folder with JXREncApp and JXRDecApp>
"""
import os
import shutil
import struct
import subprocess
import sys
import tempfile
import zlib

IMAGES = os.path.join("tests", "images", "jpegxr")
REFERENCES = os.path.join("tests", "reference", "jpegxr")

# -c code: (bits per sample, channels of the source TIFF).
FORMATS = {0: (8, 3), 2: (8, 1), 3: (16, 1), 9: (8, 3), 10: (16, 3), 22: (8, 4), 23: (16, 4), 34: (8, 3)}

# -c code: (the input's samples, its TIFF photometric interpretation, channels). These references stay TIFF.
OTHER_FORMATS = {1: ("u1", 1, 1), 4: ("s16", 1, 1), 5: ("f16", 1, 1), 7: ("s32", 1, 1), 8: ("f32", 1, 1),
                 11: ("s16", 2, 3), 12: ("f16", 2, 3), 14: ("s32", 2, 3), 15: ("f32", 2, 3), 16: ("rgbe", 2, 3),
                 24: ("s16", 2, 4), 25: ("f16", 2, 4), 27: ("s32", 2, 4), 28: ("f32", 2, 4), 29: ("u8", 2, 3),
                 30: ("u8", 2, 3), 31: ("u16", 2, 3), 32: ("u8", 5, 5)}

# name, -c, width, height, further JxrEncApp options. -f (spatial order) is added unless the name says frequency. A case whose
# name ends in "legacy" is then marked as an HD Photo 1.0 stream (codec subversion 0), which JxrEncApp cannot write itself.
CASES = [
    ("gray8-lossless", 2, 17, 33, "-l 1"),
    ("gray8-overlap2", 2, 40, 24, "-q 30 -l 2"),
    ("gray16-lossless", 3, 33, 17, "-l 0"),
    ("bgr24-420-overlap2", 0, 49, 35, "-q 30 -d 1 -l 2"),
    ("bgr24-420-overlap0", 0, 35, 18, "-q 4 -d 1 -l 0"),
    ("rgb24-422-overlap1", 9, 35, 49, "-q 10 -d 2 -l 1"),
    ("rgb24-422-overlap2", 9, 48, 40, "-q 40 -d 2 -l 2"),
    ("rgb24-444-tiles", 9, 64, 48, "-d 3 -l 2 -U 2 2"),
    ("rgb24-420-hard-sizes", 9, 80, 48, "-q 20 -d 1 -l 2 -V 2 1 -H 1 1"),
    ("rgb24-gray-internal", 9, 24, 24, "-d 0 -l 1"),
    ("rgb24-1x1", 9, 1, 1, "-l 1"),
    ("rgb24-trim", 9, 33, 31, "-q 2 -d 3 -l 1 -F 4"),
    ("rgb24-no-flexbits", 9, 32, 32, "-q 8 -l 1 -s 1"),
    ("rgb24-no-highpass", 9, 32, 32, "-q 8 -l 1 -s 2"),
    ("rgb24-dc-only", 9, 32, 32, "-q 8 -l 1 -s 3"),
    ("bgr32-lossless", 34, 17, 9, "-l 1"),
    ("bgra32-interleaved-420", 22, 33, 35, "-d 1 -l 1 -a 3"),
    ("bgra32-planar", 22, 20, 20, "-q 12 -l 1 -a 2 -Q 6"),
    ("rgb48-lossless", 10, 24, 20, "-l 1"),
    ("rgb48-lossy", 10, 24, 36, "-q 24 -l 2"),
    ("rgba64-interleaved", 23, 18, 22, "-l 1 -a 3"),
    ("rgb24-frequency", 9, 16, 16, "-l 1"),
    ("rgb24-tiles-frequency", 9, 64, 48, "-q 6 -d 3 -l 2 -U 2 2"),
    ("bgra32-planar-frequency", 22, 40, 36, "-q 12 -l 1 -a 2 -Q 6 -F 2"),
    ("rgb24-444-legacy", 9, 64, 48, "-q 40 -d 3 -l 2"),
    ("rgb24-422-legacy", 9, 48, 40, "-q 40 -d 2 -l 2"),
    ("rgb24-420-legacy", 9, 80, 48, "-q 60 -d 1 -l 2 -U 2 1"),
    ("bw", 1, 40, 24, "-l 1"),
    ("gray16fixed", 4, 24, 20, "-q 6 -l 1"),
    ("gray16half", 5, 24, 20, "-l 1"),
    ("gray32fixed", 7, 24, 20, "-q 6 -l 1"),
    ("gray32float", 8, 24, 20, "-l 1"),
    ("rgb48fixed", 11, 24, 20, "-q 10 -d 3 -l 1"),
    ("rgb48half", 12, 24, 20, "-d 3 -l 1"),
    ("rgb96fixed", 14, 24, 20, "-q 8 -d 3 -l 2"),
    ("rgb128float", 15, 24, 20, "-d 3 -l 1"),
    ("rgbe", 16, 24, 20, "-q 4 -l 1"),
    ("rgba64fixed", 24, 18, 22, "-q 6 -l 1 -a 3"),
    ("rgba64half", 25, 18, 22, "-l 1 -a 2"),
    ("rgba128fixed", 27, 18, 22, "-q 6 -l 1 -a 2"),
    ("rgba128float", 28, 18, 22, "-l 1 -a 3"),
    ("rgb555", 29, 24, 20, "-q 6 -l 1"),
    ("rgb565", 30, 24, 20, "-l 1"),
    ("rgb101010", 31, 24, 20, "-q 6 -d 3 -l 1"),
    ("cmyka32", 32, 18, 22, "-q 6 -l 1 -a 2"),
    ("rgb24-budget", 9, 384, 256, "-q 150 -d 1 -l 1"),
]


def samples(width, height, channels, bits, seed):
    """A gradient with a noisy corner and some hard edges, as little-endian samples."""
    top = (1 << bits) - 1
    state = seed * 2654435761 % (1 << 32) or 1
    out = []
    for y in range(height):
        for x in range(width):
            for c in range(channels):
                state = (state * 1103515245 + 12345) % (1 << 32)
                value = ((x * (1 + c % 3) + y * (1 + (c + 1) % 3)) * top) // max(1, 2 * (width + height))
                if x > width * 2 // 3 and y < height // 2:
                    value = (state >> 8) % (top + 1)
                elif y > height * 2 // 3 and (x // 3 + c) % 2 == 0:
                    value = top - value
                out.append(value % (top + 1))
    return struct.pack(f"<{len(out)}{'B' if bits == 8 else 'H'}", *out)


def tiff(path, width, height, channels, bits, data, model=None, form=1):
    tags = [(256, 4, [width]), (257, 4, [height]), (258, 3, [bits] * channels), (259, 3, [1]),
            (262, 3, [model or (1 if channels == 1 else 2)]), (273, 4, [0]), (277, 3, [channels]), (278, 4, [height]),
            (279, 4, [len(data)]), (284, 3, [1])]
    if channels == 4 and model != 5 or channels == 5:
        tags.append((338, 3, [2]))
    if form != 1:
        tags.append((339, 3, [form] * channels))
    extra_at = 8 + 2 + 12 * len(tags) + 4
    pixels_at = extra_at + sum(2 * len(v) for _, kind, v in tags if kind == 3 and len(v) > 2)
    entries, extra = b"", b""
    for tag, kind, values in tags:
        if tag == 273:
            values = [pixels_at]
        if kind == 4:
            field = struct.pack("<I", values[0])
        elif len(values) <= 2:
            field = struct.pack("<2H", *(values + [0])[:2])
        else:
            field = struct.pack("<I", extra_at + len(extra))
            extra += struct.pack(f"<{len(values)}H", *values)
        entries += struct.pack("<HHI", tag, kind, len(values)) + field
    with open(path, "wb") as f:
        f.write(b"II*\0" + struct.pack("<IH", 8, len(tags)) + entries + struct.pack("<I", 0) + extra + data)


def wide_source(path, width, height, sample, model, channels, seed):
    """The source of one of OTHER_FORMATS: the pattern of samples() in that format's sample type."""
    levels = struct.unpack(f"<{width * height * channels}H", samples(width, height, channels, 16, seed))
    values = [v / 65535 for v in levels]
    if sample == "rgbe":
        pixels = bytearray()
        for i in range(0, len(values), 3):
            pixels += bytes(round(v * 255) for v in values[i:i + 3]) + bytes([120 + round(values[i] * 16)])
        pixels[:4] = bytes((128, 64, 32, 128))  # never mistaken for a run-length marker
        with open(path, "wb") as f:
            f.write(f"#?RADIANCE\nFORMAT=32-bit_rle_rgbe\n\n-Y {height} +X {width}\n".encode() + bytes(pixels))
        return

    # The signed and floating-point types reach below 0 and above 1.
    wide = [v * 2 - 0.5 for v in values]
    bits, form, data = {
        "u1": lambda: (1, 1, b"".join(
            bytes(sum((values[y * width + x + i] > 0.5) << (7 - i) for i in range(min(8, width - x)))
                  for x in range(0, width, 8)) for y in range(height))),
        "u8": lambda: (8, 1, bytes(round(v * 255) for v in values)),
        "u16": lambda: (16, 1, struct.pack(f"<{len(values)}H", *levels)),
        "s16": lambda: (16, 2, struct.pack(f"<{len(values)}h", *(round(v * 8192) for v in wide))),
        "s32": lambda: (32, 2, struct.pack(f"<{len(values)}i", *(round(v * (1 << 24)) for v in wide))),
        "f16": lambda: (16, 3, struct.pack(f"<{len(values)}e", *wide)),
        "f32": lambda: (32, 3, struct.pack(f"<{len(values)}f", *wide)),
    }[sample]()
    tiff(path, width, height, channels, bits, data, model, form)


def read_tiff(path):
    """JxrDecApp's one-strip TIFF: width, height, channels, bits and the samples."""
    with open(path, "rb") as f:
        b = f.read()
    ifd = struct.unpack_from("<I", b, 4)[0]
    tags = {}
    for i in range(struct.unpack_from("<H", b, ifd)[0]):
        tag, kind, count, value = struct.unpack_from("<HHII", b, ifd + 2 + 12 * i)
        if kind == 3 and count <= 2:
            value &= 0xFFFF
        elif kind == 3:
            value = struct.unpack_from("<H", b, value)[0]
        tags[tag] = value
    width, height, channels, bits = tags[256], tags[257], tags[277], tags[258]
    data = b[tags[273]:tags[273] + tags[279]]
    if channels == 3 and bits == 8 and len(data) == width * height * 4:
        # For 32bppBGR it writes blue, green, red and padding but says three samples.
        data = bytes(data[i + c] for i in range(0, len(data), 4) for c in (2, 1, 0))
    assert len(data) == width * height * channels * bits // 8, path
    return width, height, channels, bits, data


def png(path, width, height, channels, bits, data):
    if bits == 16:
        data = struct.pack(f">{len(data) // 2}H", *struct.unpack(f"<{len(data) // 2}H", data))
    stride = width * channels * bits // 8
    rows = b"".join(b"\0" + data[y * stride:(y + 1) * stride] for y in range(height))

    def chunk(kind, body):
        return struct.pack(">I", len(body)) + kind + body + struct.pack(">I", zlib.crc32(kind + body))

    header = struct.pack(">IIBBBBB", width, height, bits, {1: 0, 3: 2, 4: 6}[channels], 0, 0, 0)
    with open(path, "wb") as f:
        f.write(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", header) + chunk(b"IDAT", zlib.compress(rows, 9)) + chunk(b"IEND", b""))


def main(tools):
    encoder = os.path.abspath(os.path.join(tools, "JXREncApp"))
    decoder = os.path.abspath(os.path.join(tools, "JXRDecApp"))
    os.makedirs(IMAGES, exist_ok=True)
    os.makedirs(REFERENCES, exist_ok=True)
    with tempfile.TemporaryDirectory() as work:
        for seed, (name, code, width, height, options) in enumerate(CASES, 1):
            if code in OTHER_FORMATS:
                sample, model, channels = OTHER_FORMATS[code]
                source = os.path.join(work, name + (".hdr" if sample == "rgbe" else ".tif"))
                wide_source(source, width, height, sample, model, channels, seed)
            else:
                bits, channels = FORMATS[code]
                source = os.path.join(work, name + ".tif")
                tiff(source, width, height, channels, bits, samples(width, height, channels, bits, seed))
            coded = os.path.abspath(os.path.join(IMAGES, name + ".jxr"))
            order = [] if "frequency" in name else ["-f"]
            subprocess.run([encoder, "-i", source, "-o", coded, "-c", str(code), *options.split(), *order], check=True,
                           stdout=subprocess.DEVNULL)
            if name.endswith("legacy"):
                with open(coded, "rb") as f:
                    stream = bytearray(f.read())
                at = stream.index(b"WMPHOTO\0") + 8
                stream[at] &= 0xF0
                with open(coded, "wb") as f:
                    f.write(stream)
            decoded = os.path.join(work, name + "-decoded.tif")
            subprocess.run([decoder, "-i", coded, "-o", decoded, "-c", str(code)], check=True, stdout=subprocess.DEVNULL)
            if code in OTHER_FORMATS:
                shutil.copyfile(decoded, os.path.join(REFERENCES, name + ".tif"))
            else:
                png(os.path.join(REFERENCES, name + ".png"), *read_tiff(decoded))
            print(f"{name}: {os.path.getsize(coded)} bytes")


if __name__ == "__main__":
    main(sys.argv[1])

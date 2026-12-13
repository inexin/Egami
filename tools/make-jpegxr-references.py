"""Builds the JPEG XR fixtures in tests/images/jpegxr and their references in tests/reference/jpegxr.

The pictures are generated here, coded with JxrEncApp and decoded with JxrDecApp, the tools of Microsoft's jxrlib 1.1
(BSD-2-Clause), used only as command-line tools. Each reference is JxrDecApp's decode, stored as PNG.

Usage, from the repo root:
  python tools/make-jpegxr-references.py <folder with JXREncApp and JXRDecApp>
"""
import os
import struct
import subprocess
import sys
import tempfile
import zlib

IMAGES = os.path.join("tests", "images", "jpegxr")
REFERENCES = os.path.join("tests", "reference", "jpegxr")

# -c code: (bits per sample, channels of the source TIFF).
FORMATS = {0: (8, 3), 2: (8, 1), 3: (16, 1), 9: (8, 3), 10: (16, 3), 22: (8, 4), 23: (16, 4), 34: (8, 3)}

# name, -c, width, height, further JxrEncApp options. -f (spatial order) is added unless the name says frequency.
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


def tiff(path, width, height, channels, bits, data):
    tags = [(256, 4, [width]), (257, 4, [height]), (258, 3, [bits] * channels), (259, 3, [1]),
            (262, 3, [1 if channels == 1 else 2]), (273, 4, [0]), (277, 3, [channels]), (278, 4, [height]),
            (279, 4, [len(data)]), (284, 3, [1])]
    if channels == 4:
        tags.append((338, 3, [2]))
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
            bits, channels = FORMATS[code]
            source = os.path.join(work, name + ".tif")
            tiff(source, width, height, channels, bits, samples(width, height, channels, bits, seed))
            coded = os.path.abspath(os.path.join(IMAGES, name + ".jxr"))
            order = [] if name.endswith("frequency") else ["-f"]
            subprocess.run([encoder, "-i", source, "-o", coded, "-c", str(code), *options.split(), *order], check=True,
                           stdout=subprocess.DEVNULL)
            decoded = os.path.join(work, name + "-decoded.tif")
            subprocess.run([decoder, "-i", coded, "-o", decoded, "-c", str(code)], check=True, stdout=subprocess.DEVNULL)
            png(os.path.join(REFERENCES, name + ".png"), *read_tiff(decoded))
            print(f"{name}: {os.path.getsize(coded)} bytes")


if __name__ == "__main__":
    main(sys.argv[1])

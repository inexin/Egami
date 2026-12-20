"""Writes the OpenRaster fuzz seeds into tests/images/fuzz/openraster-seeds: small files made from the specification.

Usage, from the repo root: python tools/make-ora-seeds.py
"""
import os
import struct
import zipfile
import zlib

OUT = "tests/images/fuzz/openraster-seeds"


def png(width, height, color, depth=8):
    """A PNG of one RGBA color, or gray for a single value."""
    kind = 6 if isinstance(color, tuple) else 0
    pixel = b"".join(struct.pack(">H" if depth == 16 else "B", v) for v in (color if kind == 6 else (color,)))
    rows = (b"\0" + pixel * width) * height

    def chunk(name, data):
        return struct.pack(">I", len(data)) + name + data + struct.pack(">I", zlib.crc32(name + data))

    header = struct.pack(">IIBBBBB", width, height, depth, kind, 0, 0, 0)
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", header) + chunk(b"IDAT", zlib.compress(rows)) + chunk(b"IEND", b"")


def ora(name, stack, entries, size='w="8" h="8"'):
    xml = f'<?xml version="1.0" encoding="UTF-8"?><image version="0.0.6" {size}><stack>{stack}</stack></image>'
    with zipfile.ZipFile(os.path.join(OUT, name), "w") as file:
        def add(entry, data, method):
            info = zipfile.ZipInfo(entry, date_time=(1980, 1, 1, 0, 0, 0))
            info.compress_type = method
            file.writestr(info, data)

        add("mimetype", b"image/openraster", zipfile.ZIP_STORED)
        add("stack.xml", xml.encode(), zipfile.ZIP_DEFLATED)
        for entry, data in entries:
            add(entry, data, zipfile.ZIP_DEFLATED)


def main():
    os.makedirs(OUT, exist_ok=True)
    red, blue = png(8, 8, (255, 0, 0, 200)), png(4, 4, (0, 0, 255, 255))
    ora("merged.ora", '<layer name="a" src="data/a.png"/>', [("data/a.png", red), ("mergedimage.png", png(8, 8, (1, 2, 3, 255)))])
    ops = ["src-over", "multiply", "screen", "overlay", "darken", "lighten", "color-dodge", "color-burn", "hard-light", "soft-light",
           "difference", "hue", "saturation", "color", "luminosity", "plus", "dst-in", "dst-out", "src-atop", "dst-atop"]
    ora("ops.ora", "".join(f'<layer src="b.png" x="{i % 5}" y="{i % 3 - 1}" opacity="0.7" composite-op="svg:{op}"/>' for i, op in enumerate(ops)),
        [("b.png", blue)])
    ora("nested.ora", '<stack opacity="0.5" composite-op="svg:screen"><stack isolation="auto" opacity="0.5"><layer src="b.png" x="-2" y="6"/>'
        '</stack><layer src="a.png" visibility="hidden"/></stack><layer src="a.png"/>', [("a.png", red), ("b.png", blue)],
        'w="8" h="8" xres="300" yres="300"')
    ora("deep.ora", '<layer src="g.png"/><layer src="d.png"/>', [("g.png", png(4, 4, 90)), ("d.png", png(4, 4, (9000, 1, 65535, 30000), 16))])
    ora("odd.ora", '<layer name="s" src="a.svg"/><text name="t"/><filter name="f"/><other/><layer src="missing.png" composite-op="x:y"/>',
        [("a.svg", b"<svg/>")])


if __name__ == "__main__":
    main()

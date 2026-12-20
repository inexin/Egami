"""Writes the Krita fuzz seeds into tests/images/fuzz/krita-seeds: small files made from the format's descriptions.

Usage, from the repo root: python tools/make-kra-seeds.py
"""
import os
import struct
import zipfile

OUT = "tests/images/fuzz/krita-seeds"


def lzf(data):
    """LZF with literal runs and, for repeats of one byte, references one byte back."""
    out, at = bytearray(), 0
    while at < len(data):
        run = 1
        while at + run < len(data) and run < 265 and data[at + run] == data[at]:
            run += 1
        if run >= 4:
            out += bytes((0, data[at]))
            length = run - 1 - 2
            out += bytes((length << 5, 0)) if length < 7 else bytes((0xE0, length - 7, 0))
            at += run
        else:
            literal = min(32, len(data) - at)
            out.append(literal - 1)
            out += data[at:at + literal]
            at += literal
    return bytes(out)


def tiles(pixel, places=((0, 0),), compress=True):
    """Tile data whose tiles repeat one stored pixel, with a few other pixels so there is something to see."""
    size = len(pixel)
    raw = bytearray(pixel * 4096)
    raw[size * 65:size * 67] = bytes((i * 37) % 256 for i in range(2 * size))
    out = bytearray(f"VERSION 2\nTILEWIDTH 64\nTILEHEIGHT 64\nPIXELSIZE {size}\nDATA {len(places)}\n".encode())
    for x, y in places:
        data = b"\1" + lzf(b"".join(bytes(raw[b::size]) for b in range(size))) if compress else b"\0" + bytes(raw)
        out += f"{x},{y},LZF,{len(data)}\n".encode() + data
    return bytes(out)


def layer(name, kind="paintlayer", attributes="", content=""):
    return f'<layer filename="{name}" name="{name}" nodetype="{kind}" {attributes}>{content}</layer>'


def paint(name, pixel, **options):
    return [(f"i/layers/{name}", tiles(pixel, **options)), (f"i/layers/{name}.defaultpixel", bytes(len(pixel)))]


def kra(name, layers, entries, space="RGBA", size='width="16" height="12"'):
    xml = ('<?xml version="1.0" encoding="UTF-8"?><!DOCTYPE DOC PUBLIC "-//KDE//DTD krita 2.0//EN" "x.dtd">'
           f'<DOC><IMAGE name="i" {size} colorspacename="{space}" x-res="300" y-res="300"><layers>{layers}</layers></IMAGE></DOC>')
    with zipfile.ZipFile(os.path.join(OUT, name), "w") as file:
        def add(entry, data, method):
            info = zipfile.ZipInfo(entry, date_time=(1980, 1, 1, 0, 0, 0))
            info.compress_type = method
            file.writestr(info, data)

        add("mimetype", b"application/x-krita", zipfile.ZIP_STORED)
        add("maindoc.xml", xml.encode(), zipfile.ZIP_DEFLATED)
        for entry, data in entries:
            add(entry, data, zipfile.ZIP_STORED)


def main():
    os.makedirs(OUT, exist_ok=True)
    red, blue = bytes((0, 0, 255, 200)), bytes((255, 0, 0, 255))
    masks = '<masks><mask filename="m" name="m" nodetype="transparencymask"/><mask filename="f" name="f" nodetype="filtermask" filtername="blur"/></masks>'
    kra("two.kra", layer("a", attributes='compositeop="multiply" opacity="128" x="3" y="-2"', content=masks) + layer("b"),
        paint("a", red) + paint("b", blue, compress=False)
        + [("i/layers/m.pixelselection", tiles(b"\x80")), ("i/layers/m.pixelselection.defaultpixel", b"\xff"),
           ("i/layers/f.filterconfig", b'<params version="1"><param name="halfWidth">5</param></params>')])
    ops = ["normal", "screen", "overlay", "dodge", "burn", "soft_light", "soft_light_svg", "allanon", "geometric_mean", "grain_merge",
           "grain_extract", "erase", "copy", "destination-in", "dissolve", "hue", "color", "bumpmap"]
    kra("modes.kra", "".join(layer(f"l{i}", attributes=f'compositeop="{op}" opacity="90" x="{i % 5}" channelflags="{"1110" if i % 4 == 1 else ""}"')
                             for i, op in enumerate(ops)),
        [e for i in range(len(ops)) for e in paint(f"l{i}", blue if i % 2 else red)])
    group = layer("g", "grouplayer", 'passthrough="1" opacity="128"', f'<layers>{layer("c", attributes="keyframes=" + chr(34) + "c.xml" + chr(34))}</layers>')
    kra("groups.kra", group + layer("adjust", "adjustmentlayer", 'filtername="invert"') + layer("fill", "generatorlayer") + layer("b"),
        paint("c", red, places=((-64, 0), (0, 0), (64, 64))) + paint("b", blue)
        + [("i/layers/c.xml", b'<keyframes><channel name="content"><keyframe frame="c" time="0"><offset x="1" y="1"/></keyframe></channel></keyframes>'),
           ("i/annotations/icc", b"icc")])
    for space, pixel in (("RGBA16", struct.pack("<4H", 1, 30000, 65535, 40000)), ("RGBAF32", struct.pack("<4f", 0.5, 2.0, 0.0, 0.75)),
                         ("RGBAF16", struct.pack("<4e", 0.5, 2.0, 0.0, 0.75)), ("GRAYA", b"\x40\xc0")):
        kra(f"{space.lower()}.krz", layer("a", attributes='compositeop="allanon"') + layer("b"), paint("a", pixel) + paint("b", pixel), space)


if __name__ == "__main__":
    main()

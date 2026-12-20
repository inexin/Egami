#!/usr/bin/env python3
"""Writes the small .pdn fuzz seeds in tests/images/fuzz/pdn-seeds, with a writer of our own.

The layout is the one pypdn (MIT) reads: "PDN3", the XML header's length in 3 bytes, the header, 00 01, the document in
[MS-NRBF], then each layer's pixels as a format byte (0 gzip, 1 raw), the chunk size, and each chunk's number, length and
data (big-endian).

Usage: python tools/make-pdn-seeds.py
"""

import gzip
import itertools
import pathlib
import struct

OUT = pathlib.Path(__file__).resolve().parent.parent / "tests" / "images" / "fuzz" / "pdn-seeds"


def text(value):
    data = value.encode()
    length, out = len(data), b""
    while length >= 0x80:
        out += bytes([length & 0x7F | 0x80])
        length >>= 7
    return out + bytes([length]) + data


def integer(value):
    return struct.pack("<i", value)


def obj(ids, kind, /, **members):
    """A class record with its members' records after it; every member is typed as an object."""
    out = b"\x04" + integer(next(ids)) + text(kind) + integer(len(members))
    out += b"".join(text(n.replace("__P__", "+").replace("__V__", "value__")) for n in members)
    return out + b"\x02" * len(members) + b"".join(v() if callable(v) else v for v in members.values())


def int32(value):
    return b"\x08\x08" + integer(value)


def boolean(value):
    return b"\x08\x01" + bytes([value])


def document(width, height, layers, old):
    ids = itertools.count(2)

    def layer(entry):
        def build():
            name, mode, opacity, visible, pixels = entry
            props = {"name": lambda: b"\x06" + integer(next(ids)) + text(name), "visible": boolean(visible),
                     "opacity": b"\x08\x02" + bytes([opacity])}
            if not old:
                props["blendMode"] = lambda: obj(ids, "PaintDotNet.LayerBlendMode", __V__=int32(MODES.index(mode)))
            operation = f"PaintDotNet.UserBlendOps+{mode}BlendOp"
            return obj(ids, "PaintDotNet.BitmapLayer",
                       properties=lambda: obj(ids, "PaintDotNet.BitmapLayer+BitmapLayerProperties",
                                              blendOp=lambda: obj(ids, operation)),
                       surface=lambda: obj(ids, "PaintDotNet.Surface", width=int32(width), height=int32(height),
                                           stride=int32(width * 4),
                                           scan0=lambda: obj(ids, "PaintDotNet.MemoryBlock",
                                                             length64=b"\x08\x09" + struct.pack("<q", len(pixels)),
                                                             hasParent=boolean(False), deferred=boolean(True))),
                       Layer__P__properties=lambda: obj(ids, "PaintDotNet.Layer+LayerProperties", **props))

        return build

    def items():
        out = b"\x10" + integer(next(ids)) + integer(len(layers) + 1)
        return out + b"".join(layer(entry)() for entry in layers) + b"\x0a"

    root = itertools.count(1)
    body = obj(root, "PaintDotNet.Document", width=int32(width), height=int32(height),
               layers=lambda: obj(ids, "PaintDotNet.LayerList", ArrayList__P___items=items,
                                  ArrayList__P___size=int32(len(layers))))
    return b"\x00" + integer(1) + integer(-1) + integer(1) + integer(0) + body + b"\x0b"


MODES = ["Normal", "Multiply", "Additive", "ColorBurn", "ColorDodge", "Reflect", "Glow", "Overlay", "Difference",
         "Negation", "Lighten", "Darken", "Screen", "Xor"]


def write(name, width, height, layers, old=False, chunk=1 << 18, raw=False, reverse=False):
    xml = f'<pdnImage width="{width}" height="{height}" layers="{len(layers)}"></pdnImage>'.encode()
    out = b"PDN3" + struct.pack("<i", len(xml))[:3] + xml + b"\x00\x01" + document(width, height, layers, old)
    for *_, pixels in layers:
        out += bytes([raw]) + struct.pack(">I", chunk)
        numbers = list(range((len(pixels) + chunk - 1) // chunk))
        for number in reversed(numbers) if reverse else numbers:
            part = pixels[number * chunk:(number + 1) * chunk]
            stored = part if raw else gzip.compress(part, mtime=0)
            out += struct.pack(">II", number, len(stored)) + stored
    OUT.mkdir(parents=True, exist_ok=True)
    (OUT / name).write_bytes(out)


def fill(width, height, seed):
    return bytes((seed * 37 + i * 11) % 256 for i in range(width * height * 4))


def main():
    write("two.pdn", 8, 8, [("Background", "Normal", 255, True, fill(8, 8, 1)),
                            ("Over", "Multiply", 160, True, fill(8, 8, 2))])
    write("modes.pdn", 4, 4, [(mode, mode, 200, True, fill(4, 4, i)) for i, mode in enumerate(MODES)], chunk=24)
    write("old.pdn", 6, 3, [("Background", "Normal", 255, True, fill(6, 3, 3)),
                            ("Glow", "Glow", 128, True, fill(6, 3, 4))], old=True)
    write("raw.pdn", 5, 5, [("Hidden", "Xor", 255, False, fill(5, 5, 5)),
                            ("Shown", "Negation", 255, True, fill(5, 5, 6))], chunk=30, raw=True, reverse=True)


if __name__ == "__main__":
    main()

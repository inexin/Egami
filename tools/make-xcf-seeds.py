"""Writes the XCF fuzz seeds into tests/images/fuzz/xcf-seeds: small files made from the XCF specification.

Usage, from the repo root: python tools/make-xcf-seeds.py
"""
import gzip
import lzma
import os
import struct
import zlib

OUT = "tests/images/fuzz/xcf-seeds"


def u32(*values):
    return b"".join(struct.pack(">I", v & 0xFFFFFFFF) for v in values)


def text(value):
    data = value.encode()
    return u32(len(data) + 1) + data + b"\0" if data else u32(0)


def prop(kind, payload=b""):
    return u32(kind, len(payload)) + payload


def rle(tile, stored):
    out = bytearray()
    for stream in range(stored):
        values = tile[stream::stored]
        at = 0
        while at < len(values):
            run = 1
            while at + run < len(values) and values[at + run] == values[at] and run < 127:
                run += 1
            if run >= 3:
                out += bytes((run - 1, values[at]))
                at += run
            else:
                count = min(len(values) - at, 5)
                out.append(256 - count)
                out += values[at:at + count]
                at += count
    return bytes(out)


class Xcf:
    def __init__(self, width, height, base=0, version=11, precision=150, compression=1):
        self.version, self.compression = version, compression
        self.value = 1 if precision < 200 else 2 if precision < 300 else 4
        self.data = bytearray(b"gimp xcf " + (b"file" if version == 0 else b"v%03d" % version) + b"\0" + u32(width, height, base))
        if version >= 4:
            self.data += u32(precision)

    def pointer(self, value=0):
        return struct.pack(">Q" if self.version >= 11 else ">I", value)

    def patch(self, at, value):
        data = self.pointer(value)
        self.data[at:at + len(data)] = data

    def table(self, count):
        at = len(self.data)
        self.data += self.pointer() * count
        return at

    def hierarchy(self, width, height, stored, seed):
        start = len(self.data)
        self.data += u32(width, height, stored)
        levels = self.table(2)
        self.patch(levels, len(self.data))
        self.data += u32(width, height)
        across, down = (width + 63) // 64, (height + 63) // 64
        tiles = self.table(across * down + 1)
        for i in range(across * down):
            w, h = min(64, width - 64 * (i % across)), min(64, height - 64 * (i // across))
            tile = bytes(((seed + x // (stored * 5) * 3) & 255) for x in range(w * h * stored))
            self.patch(tiles + i * len(self.pointer()), len(self.data))
            self.data += tile if self.compression == 0 else zlib.compress(tile) if self.compression == 2 else rle(tile, stored)
        return start

    def build(self, layers, properties=b"", colormap=None):
        self.data += prop(17, bytes((self.compression,)))
        if colormap:
            self.data += u32(1, len(colormap) + 4, len(colormap) // 3) + colormap
        self.data += properties + prop(0)
        table = self.table(len(layers) + 1)
        self.data += self.pointer()
        for index, layer in enumerate(layers):
            self.patch(table + index * len(self.pointer()), self.layer(index, **layer))
        return bytes(self.data)

    def layer(self, index, width=8, height=8, kind=1, name="l", props=b"", mode=28, mask=False, effects=()):
        start = len(self.data)
        self.data += u32(width, height, kind) + text(name) + prop(7, u32(mode)) + props + prop(0)
        pointers = self.table(2)
        lists = self.table(len(effects) + 1) if self.version >= 20 else 0
        channels = (3, 4, 1, 2, 1, 2)[kind]
        stored = channels * (1 if kind >= 4 else self.value)
        self.patch(pointers, self.hierarchy(width, height, stored, 40 * index + 30))
        if mask:
            self.patch(pointers + len(self.pointer()), len(self.data))
            self.data += u32(width, height) + text("m") + prop(0)
            pointer = self.table(1)
            self.patch(pointer, self.hierarchy(width, height, self.value, 90))
        for i, operation in enumerate(effects):
            self.patch(lists + i * len(self.pointer()), len(self.data))
            self.data += text("f") + text("i") + text(operation) + (text("1") if self.version >= 22 else b"")
            self.data += prop(45, text("a") + u32(3) + struct.pack(">f", 1.5)) + prop(45, text("s") + u32(4) + text("x")) + prop(0) + self.pointer()
        return start


def write(name, data):
    with open(os.path.join(OUT, name), "wb") as file:
        file.write(data)


def offsets(x, y):
    return prop(15, u32(x, y))


def main():
    os.makedirs(OUT, exist_ok=True)
    two = [{"mode": 30, "props": offsets(2, -1) + prop(33, struct.pack(">f", 0.6)), "mask": True}, {"mode": 0}]
    plain = Xcf(8, 8).build(two)
    write("two.xcf", plain)
    write("two.xcf.gz", gzip.compress(plain, mtime=0))
    write("two.xcf.xz", lzma.compress(plain))
    write("old.xcf", Xcf(70, 6, version=0, compression=0).build([{"width": 70, "height": 6, "kind": 0, "mode": 0}]))
    write("zlib16.xcf", Xcf(8, 8, precision=250, compression=2).build(two))
    write("float-gray.xcf", Xcf(8, 8, base=1, version=12, precision=600).build([{"kind": 3, "mode": 23}, {"kind": 2, "mode": 28}]))
    write("indexed.xcf", Xcf(8, 8, base=2, version=3).build([{"kind": 5, "mode": 3}, {"kind": 4, "mode": 0}], colormap=bytes(range(96, 120))))
    modes = [{"mode": mode, "props": offsets(mode % 5, mode % 3) + prop(33, struct.pack(">f", 0.5))} for mode in range(1, 61)]
    write("modes.xcf", Xcf(8, 8).build(modes + [{"mode": 0}]))
    path = lambda *p: prop(30, u32(*p))
    groups = [
        {"name": "g", "mode": 61, "props": prop(29) + path(0), "mask": True},
        {"name": "h", "mode": 28, "props": prop(29) + path(0, 0) + prop(35, u32(3)) + prop(36, u32(3)) + prop(37, u32(3))},
        {"name": "c", "mode": 24, "props": path(0, 0, 0)},
        {"name": "f", "props": prop(5, u32(0, 1)) + path(1)},
        {"name": "v", "props": prop(47, u32(0)) + path(2)},
        {"name": "e", "props": path(3), "effects": ("gegl:gaussian-blur", "gegl:invert-gamma")},
    ]
    parasites = text("icc-profile") + u32(1, 4) + b"abcd"
    write("groups.xcf", Xcf(8, 8, version=22).build(groups, properties=prop(19, struct.pack(">ff", 72, 72)) + prop(21, parasites)))


if __name__ == "__main__":
    main()

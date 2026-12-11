"""Builds the Deflate encoder's inputs in tests/images/deflate and libdeflate 1.27's outputs for them in tests/reference/deflate.

The inputs are made here, deterministically: edge cases (empty, one byte, runs of 258 and 259, matches at distances 32768 and
32769), cases from libdeflate's test_litrunlen_overflow and fdeflate's ultrafast tests, Egami's own docs as text, the filtered
rows of two of Egami's test PNGs, float rows through the TIFF floating-point predictor, and a mix of them that makes the
encoders split and rewind blocks. libdeflate (MIT, tools/deflateref/Dockerfile) then compresses every input as raw DEFLATE at
levels 0-12, and the text and the empty input as zlib and gzip too. The outputs (<input>.<level>.<raw|zlib|gzip>, 9 MB) stay
in .cache/deflate-references; tests/reference/deflate/libdeflate-1.27.json records the size and SHA-256 of each, which the
tests compare with Egami's output. Point DeflateCompressorTests at the folder (EGAMI_DEFLATE_REFERENCES) to see where an
output differs.

Usage, from the repo root with Docker running:
  python tools/make-deflate-references.py
  python tools/make-deflate-references.py --native .cache/deflate-bench [--cpu 6]

--native times libdeflate on every file of a folder (and its subfolders) at levels 0-12 on one pinned processor, as
deflatetool bench does (the fastest of at least 3 runs and 0.2 s after one that is checked), and writes native.json there
for `dotnet run -c Release --project benchmarks/Egami.Benchmarks -- --time-deflate FOLDER`.
"""
import hashlib
import json
import os
import struct
import subprocess
import sys
import zlib

IMAGE = "egami-deflateref:1.27"
INPUTS = "tests/images/deflate"
MANIFEST = "tests/reference/deflate/libdeflate-1.27.json"
WORK = ".cache/deflate-references"
WRAPPED = ["empty.bin", "text.txt"]


class Rng:
    """xorshift64*, so the random inputs never change."""

    def __init__(self, seed):
        self.s = seed

    def next(self):
        self.s ^= (self.s >> 12)
        self.s ^= (self.s << 25) & 0xFFFFFFFFFFFFFFFF
        self.s ^= (self.s >> 27)
        return ((self.s * 0x2545F4914F6CDD1D) & 0xFFFFFFFFFFFFFFFF) >> 56

    def bytes(self, n):
        return bytes(self.next() for _ in range(n))


def png_rows(path, cap):
    """The filtered rows of a PNG: its IDAT data, inflated."""
    data = open(path, "rb").read()
    pos, idat = 8, b""
    while pos < len(data):
        length, kind = struct.unpack(">I4s", data[pos:pos + 8])
        if kind == b"IDAT":
            idat += data[pos + 8:pos + 8 + length]
        pos += 12 + length
    return zlib.decompress(idat)[:cap]


def float_rows(width, height):
    """A smooth float32 field through TIFF's floating-point predictor (byte planes, then horizontal differences)."""
    import math
    out = bytearray()
    for y in range(height):
        row = b"".join(struct.pack(">f", 100 * math.sin(x / 9.0) * math.cos(y / 13.0) + x * 0.25 + y * 0.5)
                       for x in range(width))
        planes = bytes(row[i * 4 + p] for p in range(4) for i in range(width))
        out += bytes([planes[0]] + [(planes[i] - planes[i - 1]) & 0xFF for i in range(1, len(planes))])
    return bytes(out)


def docs_text(cap):
    text = b""
    for name in sorted(os.listdir("docs/articles")):
        if name.endswith(".md"):
            text += open(os.path.join("docs/articles", name), "rb").read().replace(b"\r\n", b"\n")
    return text[:cap]


def runs(rng):
    out = bytearray()
    for length in [258, 259, 257, 3, 4, 5, 516, 517, 1000, 258 * 3 + 1]:
        for value in [0, 0xFF, 0x41]:
            out += bytes([value]) * length
            out += rng.bytes(7)
    return bytes(out)


def inputs():
    rng = Rng(0x9E3779B97F4A7C15)
    text = docs_text(200_000)
    photo = png_rows("tests/images/filters/duck.png", 150_000)
    page = png_rows("tests/images/geometry/page+0.45.png", 150_000)
    window = rng.bytes(32768)
    distance = window + window[:1000] + rng.bytes(100)
    distance += distance[-32769:][:1000]
    litrun = bytes((stride * multiple) % 251 for _ in range(2) for stride in range(1, 251) for multiple in range(251))
    floats = float_rows(128, 128)
    mixed = text[:50_000] + rng.bytes(20_000) + photo[:50_000] + bytes(10_000) + page[:40_000] + floats[:30_000] + text[50_000:80_000]
    return {
        "empty.bin": b"",
        "one-byte.bin": b"\x42",
        "hello.txt": b"Hello world!",
        "constant-0.bin": bytes(2048),
        "constant-5.bin": bytes([5]) * 2048,
        "constant-128.bin": bytes([128]) * 2048,
        "constant-254.bin": bytes([254]) * 2048,
        "random-2k.bin": rng.bytes(2048),
        "random-100k.bin": rng.bytes(100_000),
        "zeros-200k.bin": bytes(200_000),
        "runs.bin": runs(rng),
        "distance-32k.bin": distance,
        "litrunlen-overflow.bin": litrun,
        "text.txt": text,
        "png-photo.bin": photo,
        "png-graphics.bin": page,
        "tiff-float.bin": floats,
        "mixed.bin": mixed,
    }


def native(folder, cpu):
    """libdeflate's sizes and best times on one processor for every file under folder, as native.json."""
    root = os.getcwd()
    files = sorted(os.path.relpath(os.path.join(d, f), folder).replace("\\", "/")
                   for d, _, names in os.walk(folder) for f in names if f != "native.json" and f != "list.txt")
    with open(os.path.join(folder, "list.txt"), "w", newline="\n") as f:
        f.write("".join(f"/b/{name}\n" for name in files))
    subprocess.run(["docker", "build", "-q", "-t", IMAGE, "tools/deflateref"], check=True)
    results = {}
    for level in range(13):
        out = subprocess.run(["docker", "run", "--rm", f"--cpuset-cpus={cpu}", "-v", f"{os.path.abspath(folder)}:/b", IMAGE,
                              "deflatetool", "bench", "raw", str(level), "/b/list.txt"], check=True, capture_output=True,
                             text=True, env={**os.environ, "MSYS_NO_PATHCONV": "1"}).stdout
        for line in out.splitlines():
            path, size, ns = line.split("\t")
            results.setdefault(str(level), {})[path[3:]] = {"size": int(size), "ns": int(ns)}
        total = sum(r["size"] for r in results[str(level)].values())
        print(f"level {level}: {total} bytes", flush=True)
    with open(os.path.join(folder, "native.json"), "w", encoding="utf-8", newline="\n") as f:
        json.dump(results, f, indent=1, sort_keys=True)


def main():
    if len(sys.argv) > 2 and sys.argv[1] == "--native":
        cpu = sys.argv[sys.argv.index("--cpu") + 1] if "--cpu" in sys.argv else "6"
        native(sys.argv[2], cpu)
        return
    root = os.getcwd()
    os.makedirs(INPUTS, exist_ok=True)
    os.makedirs(WORK, exist_ok=True)
    made = inputs()
    for name, data in made.items():
        with open(os.path.join(INPUTS, name), "wb") as f:
            f.write(data)
    wrapped = " ".join(WRAPPED)
    script = (f"cd /w/{INPUTS} && for f in *; do for l in 0 1 2 3 4 5 6 7 8 9 10 11 12; do "
              f"deflatetool compress raw $l $f /w/{WORK}/$f.$l.raw; "
              f"case \" {wrapped} \" in *\" $f \"*) for t in zlib gzip; do "
              f"deflatetool compress $t $l $f /w/{WORK}/$f.$l.$t; done;; esac; done; done")
    subprocess.run(["docker", "build", "-q", "-t", IMAGE, "tools/deflateref"], check=True)
    subprocess.run(["docker", "run", "--rm", "-v", f"{root}:/w", IMAGE, "sh", "-c", script], check=True,
                   env={**os.environ, "MSYS_NO_PATHCONV": "1"})
    manifest = {}
    for name in sorted(os.listdir(WORK)):
        data = open(os.path.join(WORK, name), "rb").read()
        manifest[name] = {"size": len(data), "sha256": hashlib.sha256(data).hexdigest()}
    os.makedirs(os.path.dirname(MANIFEST), exist_ok=True)
    with open(MANIFEST, "w", encoding="utf-8", newline="\n") as f:
        json.dump(manifest, f, indent=1, sort_keys=True)
        f.write("\n")
    print(f"{len(made)} inputs, {len(manifest)} references in {MANIFEST}; the outputs themselves are in {WORK}")


if __name__ == "__main__":
    main()

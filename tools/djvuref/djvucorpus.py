"""Builds the DjVu corpus and its references inside the egami-djvuref image; run by tools/make-djvu-references.py.

Sources are drawn here (text set with Pillow's bundled font, tests/images/ops/duck.png dithered, noise at an odd size) and
encoded with DjVuLibre 3.5.28's cjb2 (lossless and lossy), joined with djvm (bundled) and djvmcvt (indirect), and by minidjvu
(multi-page files with shared shape dictionaries, bundled and indirect). The MMR page is a G4 strip Pillow writes, wrapped in
the Smmr header of the DjVu v3 specification (8.3.15) and put in a page by djvumake. Each page is decoded by ddjvu to PBM: the
reference. Two colour pages (c44, cpaldjvu) test the not-yet-read IW44 layers, and a
crafted indirect index whose 4000 entries all name one file tests that the reader keeps no copy per entry. manifest.json records each file's command line, its pages and its references.

Usage (in the container, repo mounted at /w): python3 /w/tools/djvuref/djvucorpus.py
"""
import glob
import gzip
import hashlib
import io
import json
import os
import random
import shutil
import struct
import subprocess

from PIL import Image, ImageDraw, ImageFont

REPO = "/w"
CORPUS = f"{REPO}/tests/images/djvu"
TARGET = f"{REPO}/tests/reference/djvu"
WORK = "/tmp/djvuwork"

WORDS = ("DjVu keeps scanned pages small: the mask is coded by JB2, which matches each mark against a library of shapes "
         "it has seen, and the colours sit in wavelet layers below. Egami reads the bilevel pages first. The quick brown "
         "fox jumps over the lazy dog 0123456789 !?;:() [] {} <> @#%& ").split()

manifest = {}


def run(*args, cwd=WORK):
    result = subprocess.run(args, cwd=cwd, capture_output=True, text=True)
    if result.returncode != 0:
        raise SystemExit(f"{' '.join(args)} failed:\n{result.stdout}\n{result.stderr}")
    return result.stdout


def text_page(width, height, seed, sizes=(14, 18, 24, 36)):
    random.seed(seed)
    image = Image.new("L", (width, height), 255)
    draw = ImageDraw.Draw(image)
    y = 10
    while y < height - 40:
        size = random.choice(sizes)
        font = ImageFont.load_default(size)
        x = 12
        line = []
        while x < width - 60:
            word = random.choice(WORDS)
            line.append(word)
            x += int(font.getlength(word + " "))
        draw.text((12, y), " ".join(line[:-1]), font=font, fill=0)
        y += int(size * 1.4)
    return image.point(lambda v: 0 if v < 140 else 255).convert("1")


def noise(width, height, seed):
    random.seed(seed)
    image = Image.new("1", (width, height), 1)
    for y in range(height):
        for x in range(width):
            if random.random() < 0.3:
                image.putpixel((x, y), 0)
    return image


def save_pbm(image, name):
    path = f"{WORK}/{name}.pbm"
    image.save(path)
    return f"{name}.pbm"


def references(name, path, pages, mode=None):
    """Decodes every page of <path> with ddjvu (its mask alone with mode "mask") into tests/reference/djvu/<name>-p<n>.pbm.gz."""
    refs = []
    for page in range(1, pages + 1):
        ref = f"{name}-p{page}.pbm.gz"
        run("ddjvu", "-format=pbm", f"-page={page}", *([f"-mode={mode}"] if mode else []), path, f"{WORK}/ref.pbm")
        with open(f"{WORK}/ref.pbm", "rb") as source, gzip.GzipFile(f"{TARGET}/{ref}", "wb", mtime=0) as target:
            target.write(source.read())
        refs.append(ref)
    return refs


def record(name, commands, pages, path=None, into=None, mode=None):
    path = path or f"{CORPUS}/{name}.djvu"
    data = open(path, "rb").read()
    (manifest if into is None else into)[name] = {
        "commands": commands,
        "pages": pages,
        "sha256": hashlib.sha256(data).hexdigest(),
        "references": references(name, path, pages, mode) if pages else [],
    }


def main():
    shutil.rmtree(WORK, ignore_errors=True)
    os.makedirs(WORK)
    for folder in (CORPUS, TARGET):
        shutil.rmtree(folder, ignore_errors=True)
        os.makedirs(folder)

    duck = Image.open(f"{REPO}/tests/images/ops/duck.png").convert("L").convert("1")
    sources = {
        "text1": text_page(640, 420, 1),
        "text2": text_page(640, 420, 2),
        "text3": text_page(512, 300, 3, sizes=(12, 16)),
        "duck": duck,
        "noise": noise(37, 23, 4),
    }
    for name, image in sources.items():
        save_pbm(image, name)

    # Single pages by cjb2: lossless (matched shapes are refined) and lossy (shapes are substituted).
    for name in ("text1", "duck", "noise"):
        run("cjb2", "-dpi", "300", f"{name}.pbm", f"{name}.djvu")
        shutil.copy(f"{WORK}/{name}.djvu", f"{CORPUS}/{name}.djvu")
        record(name, [f"cjb2 -dpi 300 {name}.pbm {name}.djvu"], 1)
    run("cjb2", "-dpi", "600", "-lossy", "text2.pbm", "text2-lossy.djvu")
    shutil.copy(f"{WORK}/text2-lossy.djvu", f"{CORPUS}/text2-lossy.djvu")
    record("text2-lossy", ["cjb2 -dpi 600 -lossy text2.pbm text2-lossy.djvu"], 1)

    # A whole US letter page at 300 dpi, lossless and lossy: the benchmark pages (DjVuBenchmarks, tools/djvuref/time-ddjvu.py).
    save_pbm(text_page(2550, 3300, 5, sizes=(30, 36, 42)), "letter")
    for name, flags in (("letter", []), ("letter-lossy", ["-lossy"])):
        run("cjb2", "-dpi", "300", *flags, "letter.pbm", f"{name}.djvu")
        shutil.copy(f"{WORK}/{name}.djvu", f"{CORPUS}/{name}.djvu")
        record(name, [" ".join(["cjb2 -dpi 300", *flags, "letter.pbm", f"{name}.djvu"])], 1)

    # Rotated: the INFO flags byte (offset 33 of a single-page file) set to each rotation; ddjvu shows the page turned.
    for flag, label in ((6, "rotate90ccw"), (2, "rotate180"), (5, "rotate90cw")):
        data = bytearray(open(f"{WORK}/noise.djvu", "rb").read())
        assert data[12:20] == b"DJVUINFO", data[12:20]
        data[33] = (data[33] & 0xF8) | flag
        open(f"{CORPUS}/noise-{label}.djvu", "wb").write(data)
        record(f"noise-{label}", ["cjb2 -dpi 300 noise.pbm noise.djvu", f"byte 33 (INFO flags) set to {flag}"], 1)

    # MMR: a G4 strip from Pillow's TIFF writer in an Smmr chunk (header 'MMR', flags 0, width and height big-endian).
    tiff = io.BytesIO()
    sources["text3"].save(tiff, format="TIFF", compression="group4")
    strip = Image.open(io.BytesIO(tiff.getvalue()))
    offset, count = strip.tag_v2[273][0], strip.tag_v2[279][0]
    g4 = tiff.getvalue()[offset:offset + count]
    width, height = sources["text3"].size
    open(f"{WORK}/text3.mmr", "wb").write(b"MMR\0" + struct.pack(">HH", width, height) + g4)
    run("djvumake", "text3-mmr.djvu", f"INFO={width},{height},300", "Smmr=text3.mmr")
    shutil.copy(f"{WORK}/text3-mmr.djvu", f"{CORPUS}/text3-mmr.djvu")
    record("text3-mmr", ["Pillow: text3 saved as TIFF with compression=group4; its strip after b'MMR\\0' + width + height (>HH)",
                         f"djvumake text3-mmr.djvu INFO={width},{height},300 Smmr=text3.mmr"], 1)

    # Bundled and indirect documents.
    run("cjb2", "-dpi", "300", "text2.pbm", "text2.djvu")
    run("djvm", "-c", "bundled.djvu", "text1.djvu", "duck.djvu", "text2.djvu")
    shutil.copy(f"{WORK}/bundled.djvu", f"{CORPUS}/bundled.djvu")
    record("bundled", ["cjb2 -dpi 300 text2.pbm text2.djvu", "djvm -c bundled.djvu text1.djvu duck.djvu text2.djvu"], 3)
    os.makedirs(f"{CORPUS}/indirect")
    run("djvmcvt", "-i", "bundled.djvu", f"{CORPUS}/indirect", "index.djvu")
    record("indirect", ["djvmcvt -i bundled.djvu indirect index.djvu"], 3, f"{CORPUS}/indirect/index.djvu")

    # Shared shape dictionaries by minidjvu: one dictionary for three pages, bundled and indirect.
    run("minidjvu", "-d", "300", "-p", "3", "text1.pbm", "text2.pbm", "text3.pbm", "shared.djvu")
    shutil.copy(f"{WORK}/shared.djvu", f"{CORPUS}/shared.djvu")
    record("shared", ["minidjvu -d 300 -p 3 text1.pbm text2.pbm text3.pbm shared.djvu"], 3)
    os.makedirs(f"{CORPUS}/shared-indirect")
    for name in ("text1", "text2", "text3"):
        shutil.copy(f"{WORK}/{name}.pbm", f"{CORPUS}/shared-indirect/{name}.pbm")
    run("minidjvu", "-d", "300", "-p", "2", "-i", "text1.pbm", "text2.pbm", "text3.pbm", "index.djvu", cwd=f"{CORPUS}/shared-indirect")
    for pbm in glob.glob(f"{CORPUS}/shared-indirect/*.pbm"):
        os.remove(pbm)
    record("shared-indirect", ["minidjvu -d 300 -p 2 -i text1.pbm text2.pbm text3.pbm index.djvu (in shared-indirect)"], 3,
           f"{CORPUS}/shared-indirect/index.djvu")
    run("minidjvu", "-d", "300", "-m", "-p", "3", "text1.pbm", "text2.pbm", "text3.pbm", "shared-lossy.djvu")
    shutil.copy(f"{WORK}/shared-lossy.djvu", f"{CORPUS}/shared-lossy.djvu")
    record("shared-lossy", ["minidjvu -d 300 -m -p 3 text1.pbm text2.pbm text3.pbm shared-lossy.djvu"], 3)

    # Colour pages, which stage A does not read: an IW44 photo by c44 (no mask) and a compound page by cpaldjvu (a JB2 mask over
    # a colour background), whose mask ddjvu gives with -mode=mask.
    colour = {}
    Image.open(f"{REPO}/tests/images/ops/duck.png").convert("RGB").save(f"{WORK}/duck.ppm")
    run("c44", "-dpi", "100", "duck.ppm", "photo-iw44.djvu")
    shutil.copy(f"{WORK}/photo-iw44.djvu", f"{CORPUS}/photo-iw44.djvu")
    record("photo-iw44", ["c44 -dpi 100 duck.ppm photo-iw44.djvu (duck.png as RGB)"], 0, into=colour)
    poster = Image.new("RGB", (320, 200), (255, 255, 240))
    draw = ImageDraw.Draw(poster)
    draw.rectangle((20, 120, 300, 180), fill=(40, 90, 200))
    draw.text((20, 20), "Colour DjVu", font=ImageFont.load_default(36), fill=(200, 30, 30))
    draw.text((20, 70), "mask over a background", font=ImageFont.load_default(18), fill=(0, 0, 0))
    poster.save(f"{WORK}/poster.ppm")
    run("cpaldjvu", "-dpi", "150", "poster.ppm", "compound.djvu")
    shutil.copy(f"{WORK}/compound.djvu", f"{CORPUS}/compound.djvu")
    record("compound", ["Pillow: 320x200 poster, red and black text, a blue band", "cpaldjvu -dpi 150 poster.ppm compound.djvu"], 1,
           into=colour, mode="mask")

    # Crafted: an indirect index of 4000 pages that all name one file (text1.djvu beside it), its DIRM table written here and
    # BZZ-coded by DjVuLibre's bzz. A reader must not hold a copy of the file per entry.
    crafted = {}
    folder = f"{CORPUS}/many-names"
    os.makedirs(folder)
    shutil.copy(f"{CORPUS}/text1.djvu", f"{folder}/text1.djvu")
    count = 4000
    size = os.path.getsize(f"{folder}/text1.djvu")
    table = b"".join(struct.pack(">I", size)[1:] for _ in range(count)) + bytes([0x80 | 1]) * count
    table += b"".join(f"p{i:04}".encode() + b"\0" + b"text1.djvu\0" for i in range(count))
    open(f"{WORK}/dirm.bin", "wb").write(table)
    run("bzz", "-e", "dirm.bin", "dirm.bzz")
    dirm = bytes([1]) + struct.pack(">H", count) + open(f"{WORK}/dirm.bzz", "rb").read()
    body = b"DJVM" + b"DIRM" + struct.pack(">I", len(dirm)) + dirm + (b"\0" if len(dirm) % 2 else b"")
    open(f"{folder}/index.djvu", "wb").write(b"AT&TFORM" + struct.pack(">I", len(body)) + body)
    data = open(f"{folder}/index.djvu", "rb").read()
    crafted["many-names"] = {"commands": ["DIRM: indirect, 4000 page entries p0000 to p3999, each named text1.djvu", "bzz -e dirm.bin dirm.bzz"],
                             "pages": count, "djvudump": "refused: two records for the same NAME", "sha256": hashlib.sha256(data).hexdigest()}

    dumps = {}
    for path in sorted(glob.glob(f"{CORPUS}/**/*.djvu", recursive=True)):
        if "many-names" in path:
            continue  # djvudump refuses it: "two records for the same NAME"
        dumps[os.path.relpath(path, CORPUS).replace(os.sep, "/")] = run("djvudump", path).splitlines()
    with open(f"{CORPUS}/manifest.json", "w") as f:
        json.dump({"tools": "DjVuLibre 3.5.28 (Debian trixie djvulibre-bin 3.5.28-2.2), minidjvu 0.8 (Debian), Pillow",
                   "files": manifest, "colour": colour, "crafted": crafted, "djvudump": dumps}, f, indent=1)
    print(json.dumps({k: v["references"] for k, v in manifest.items()}, indent=1))


if __name__ == "__main__":
    main()

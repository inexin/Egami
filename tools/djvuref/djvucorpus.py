"""Builds the DjVu corpus and its references inside the egami-djvuref image; run by tools/make-djvu-references.py.

Sources are drawn here (text set with Pillow's bundled font, tests/images/ops/duck.png dithered, noise at an odd size) and
encoded with DjVuLibre 3.5.28's cjb2 (lossless and lossy), joined with djvm (bundled) and djvmcvt (indirect), and by minidjvu
(multi-page files with shared shape dictionaries, bundled and indirect). The MMR page is a G4 strip Pillow writes, wrapped in
the Smmr header of the DjVu v3 specification (8.3.15) and put in a page by djvumake. Each page is decoded by ddjvu to PBM: the
reference. Colour pages (c44 photos, PM44 and BM44 photos, cpaldjvu, djvumake compound pages with IW44, JPEG and JPEG 2000
layers, a bundled document with djvused thumbnails) are rendered by ddjvu to PNG, and their backgrounds with -mode=background. A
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


def png_reference(path, ref, page, mode=None, gray=False):
    """Renders one page of <path> with ddjvu (PPM, or PGM for a gray page) and keeps it as tests/reference/djvu/<ref>, a PNG."""
    out = f"{WORK}/ref.{'pgm' if gray else 'ppm'}"
    run("ddjvu", f"-format={'pgm' if gray else 'ppm'}", f"-page={page}", *([f"-mode={mode}"] if mode else []), path, out)
    Image.open(out).save(f"{TARGET}/{ref}", optimize=True)
    return ref


def iff_chunks(data, start=16, end=None):
    """Lists the chunks of an IFF body from <start>, going into FORM chunks: (id, data) each, a FORM's id its FORM type."""
    end = len(data) if end is None else end
    chunks = []
    at = start
    while at + 8 <= end:
        cid = data[at:at + 4]
        length = struct.unpack(">I", data[at + 4:at + 8])[0]
        if cid == b"FORM":
            chunks.append((data[at + 8:at + 12], b""))
            chunks.extend(iff_chunks(data, at + 12, at + 8 + length))
        else:
            chunks.append((cid, data[at + 8:at + 8 + length]))
        at += 8 + length + (length & 1)
    return chunks


def write_form(path, form, chunks):
    """Writes a single-FORM file: AT&T, FORM:<form>, and the chunks."""
    body = form + b"".join(cid + struct.pack(">I", len(data)) + data + (b"\0" if len(data) & 1 else b"") for cid, data in chunks)
    open(path, "wb").write(b"AT&TFORM" + struct.pack(">I", len(body)) + body)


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

    # Colour pages. The sources are tests/images/ops/duck.png at half size (320 x 240) and a 201 x 147 crop of it (no side a
    # multiple of 32); every page's reference is ddjvu's rendering as PNG (RGB, or gray for a gray page), and each compound page
    # also has ddjvu's -mode=background rendering, the background layer alone. Pages that render the same share a reference.
    duck_rgb = Image.open(f"{REPO}/tests/images/ops/duck.png").convert("RGB").resize((320, 240), Image.LANCZOS)
    duck_rgb.save(f"{WORK}/duck.ppm")
    duck_rgb.convert("L").save(f"{WORK}/duck.pgm")
    duck_rgb.crop((85, 70, 286, 217)).save(f"{WORK}/crop.ppm")
    duck_rgb.convert("1").save(f"{WORK}/duckmask.pbm")
    run("cjb2", "-dpi", "100", "duckmask.pbm", "duckmask.djvu")

    def colour_page(name, commands, background=False, gray=False, same_as=None):
        """Copies <name>.djvu from the work folder to the corpus and records it with PNG references (another page's, if given)."""
        shutil.copy(f"{WORK}/{name}.djvu", f"{CORPUS}/{name}.djvu")
        path = f"{CORPUS}/{name}.djvu"
        manifest[name] = {
            "commands": commands,
            "pages": 1,
            "sha256": hashlib.sha256(open(path, "rb").read()).hexdigest(),
            "references": [f"{same_as}-p1.png" if same_as else png_reference(path, f"{name}-p1.png", 1, gray=gray)],
        }
        if background:
            manifest[name]["backgrounds"] = [png_reference(path, f"{name}-p1-background.png", 1, mode="background")]

    # IW44 photos by c44: colour at its default settings, gray, progressive chunks, full and half chroma, a short chroma delay,
    # an odd size, and gamma corrections ddjvu applies when it renders.
    for name, flags, source in (
            ("photo-iw44", [], "duck.ppm"),
            ("photo-gray", [], "duck.pgm"),
            ("photo-slices", ["-slice", "74+90+100"], "duck.ppm"),
            ("photo-crcbfull", ["-crcbfull"], "duck.ppm"),
            ("photo-crcbhalf", ["-crcbhalf"], "duck.ppm"),
            ("photo-delay2", ["-crcbdelay", "2"], "duck.ppm"),
            ("photo-odd", [], "crop.ppm"),
            ("photo-gamma1", ["-gamma", "1.0"], "crop.ppm"),
            ("photo-gamma3", ["-gamma", "3.0"], "crop.ppm")):
        run("c44", "-dpi", "100", *flags, source, f"{name}.djvu")
        colour_page(name, [" ".join(["c44 -dpi 100", *flags, source, f"{name}.djvu"])], gray=source.endswith(".pgm"))

    # The same IW44 data as FORM:PM44 and FORM:BM44 photos: c44's BG44 chunks renamed (8.3.1.5 and 8.3.1.6).
    for name, source, form in (("pm44", "photo-iw44", b"PM44"), ("bm44", "photo-gray", b"BM44")):
        chunks = [(cid, data) for cid, data in iff_chunks(open(f"{WORK}/{source}.djvu", "rb").read()) if cid == b"BG44"]
        write_form(f"{WORK}/{name}.djvu", form, [(form, data) for _, data in chunks])
        colour_page(name, [f"{source}.djvu's BG44 chunks as {form.decode()} chunks of a FORM:{form.decode()}"], gray=form == b"BM44",
                    same_as=source)

    # Compound pages: cpaldjvu (a JB2 mask coloured by an FGbz palette over an IW44 background, made from a poster), djvumake's
    # PPM= (FG44 and BG44 made from duck.png under its own mask), and backgrounds subsampled 1 to 12.
    poster = Image.new("RGB", (320, 200), (255, 255, 240))
    draw = ImageDraw.Draw(poster)
    draw.rectangle((20, 120, 300, 180), fill=(40, 90, 200))
    draw.text((20, 20), "Colour DjVu", font=ImageFont.load_default(36), fill=(200, 30, 30))
    draw.text((20, 70), "mask over a background", font=ImageFont.load_default(18), fill=(0, 0, 0))
    poster.save(f"{WORK}/poster.ppm")
    run("cpaldjvu", "-dpi", "150", "poster.ppm", "compound.djvu")
    colour_page("compound", ["Pillow: 320x200 poster, red and black text, a blue band", "cpaldjvu -dpi 150 poster.ppm compound.djvu"],
                background=True)
    run("djvumake", "compound-iw44.djvu", "Sjbz=duckmask.djvu", "PPM=duck.ppm")
    colour_page("compound-iw44", ["cjb2 -dpi 100 duckmask.pbm duckmask.djvu (duck.png thresholded)",
                                  "djvumake compound-iw44.djvu Sjbz=duckmask.djvu PPM=duck.ppm"], background=True)
    width, height = duck_rgb.size
    for k in (1, 5, 7, 12):
        small = duck_rgb.resize(((width + k - 1) // k, (height + k - 1) // k), Image.LANCZOS)
        small.save(f"{WORK}/bg{k}.ppm")
        run("c44", f"bg{k}.ppm", f"bg{k}.djvu")
        chunks = [(b"PM44", data) for cid, data in iff_chunks(open(f"{WORK}/bg{k}.djvu", "rb").read()) if cid == b"BG44"]
        write_form(f"{WORK}/bg{k}.pm44", b"PM44", chunks)
        run("djvumake", f"background{k}.djvu", f"INFO={width},{height},100", "Sjbz=duckmask.djvu", f"BG44=bg{k}.pm44")
        colour_page(f"background{k}", [f"Pillow: duck.png resized to 1/{k}", f"c44 bg{k}.ppm bg{k}.djvu, its BG44 chunks as a FORM:PM44",
                                       f"djvumake background{k}.djvu INFO={width},{height},100 Sjbz=duckmask.djvu BG44=bg{k}.pm44"],
                    background=True)

    # JPEG layers: a full-size BGjp, and a compound page with BGjp and FGjp subsampled by 3. JPEG 2000: ddjvu 3.5.28 draws a
    # BG2k layer white, so that page's reference is its source, which the lossless JP2 holds exactly.
    duck_rgb.save(f"{WORK}/duck.jpg", quality=85)
    third = duck_rgb.resize(((width + 2) // 3, (height + 2) // 3), Image.LANCZOS)
    third.save(f"{WORK}/third.jpg", quality=85)
    run("djvumake", "jpeg.djvu", f"INFO={width},{height},100", "BGjp=duck.jpg")
    colour_page("jpeg", ["Pillow: duck.png as JPEG, quality 85", f"djvumake jpeg.djvu INFO={width},{height},100 BGjp=duck.jpg"])
    run("djvumake", "compound-jpeg.djvu", f"INFO={width},{height},100", "Sjbz=duckmask.djvu", "BGjp=third.jpg", "FGjp=third.jpg")
    colour_page("compound-jpeg", ["Pillow: duck.png resized to 1/3 as JPEG, quality 85",
                                  f"djvumake compound-jpeg.djvu INFO={width},{height},100 Sjbz=duckmask.djvu BGjp=third.jpg FGjp=third.jpg"],
                background=True)
    crop = Image.open(f"{WORK}/crop.ppm")
    crop.save(f"{WORK}/crop.jp2", irreversible=False)
    run("djvumake", "jpeg2000.djvu", f"INFO={crop.width},{crop.height},100", "BG2k=crop.jp2")
    shutil.copy(f"{WORK}/jpeg2000.djvu", f"{CORPUS}/jpeg2000.djvu")
    crop.save(f"{TARGET}/jpeg2000-p1.png")
    manifest["jpeg2000"] = {
        "commands": ["Pillow: crop.ppm as lossless JPEG 2000 (irreversible=False)", f"djvumake jpeg2000.djvu INFO={crop.width},{crop.height},100 BG2k=crop.jp2"],
        "pages": 1,
        "sha256": hashlib.sha256(open(f"{CORPUS}/jpeg2000.djvu", "rb").read()).hexdigest(),
        "references": ["jpeg2000-p1.png"],
        "note": "ddjvu 3.5.28 renders BG2k white; the reference is the lossless source",
    }

    # A bundled colour document with thumbnails (djvused set-thumbnails): each thumbnail's reference is ddjvu's rendering of its
    # TH44 chunk as a FORM:PM44 photo.
    run("djvm", "-c", "colour-bundled.djvu", "photo-iw44.djvu", "compound.djvu", "photo-gray.djvu")
    run("djvused", "-e", "set-thumbnails 64", "-s", "colour-bundled.djvu")
    shutil.copy(f"{WORK}/colour-bundled.djvu", f"{CORPUS}/colour-bundled.djvu")
    path = f"{CORPUS}/colour-bundled.djvu"
    manifest["colour-bundled"] = {
        "commands": ["djvm -c colour-bundled.djvu photo-iw44.djvu compound.djvu photo-gray.djvu",
                     "djvused -e 'set-thumbnails 64' -s colour-bundled.djvu"],
        "pages": 3,
        "sha256": hashlib.sha256(open(path, "rb").read()).hexdigest(),
        "references": ["photo-iw44-p1.png", "compound-p1.png", "photo-gray-p1.png"],
        "thumbnails": [],
    }
    for page, ref in enumerate(manifest["colour-bundled"]["references"], 1):
        png_reference(path, "check.png", page, gray=page == 3)
        assert open(f"{TARGET}/check.png", "rb").read() == open(f"{TARGET}/{ref}", "rb").read(), ref
    os.remove(f"{TARGET}/check.png")
    thumbs = [data for cid, data in iff_chunks(open(path, "rb").read()) if cid == b"TH44"]
    for i, chunk in enumerate(thumbs):
        write_form(f"{WORK}/thumb{i}.djvu", b"PM44", [(b"PM44", chunk)])
        manifest["colour-bundled"]["thumbnails"].append(png_reference(f"{WORK}/thumb{i}.djvu", f"colour-bundled-t{i + 1}.png", 1))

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
                   "files": manifest, "crafted": crafted, "djvudump": dumps}, f, indent=1)
    print(json.dumps({k: v["references"] for k, v in manifest.items()}, indent=1))


if __name__ == "__main__":
    main()

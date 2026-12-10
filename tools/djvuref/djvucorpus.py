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


def layer_reference(path, ref, mode):
    """Renders the first page's <mode> layer alone with ddjvu and keeps it as tests/reference/djvu/<ref>, a PNG: gray when
    every pixel is."""
    run("ddjvu", "-format=ppm", f"-mode={mode}", path, f"{WORK}/layer.ppm")
    image = Image.open(f"{WORK}/layer.ppm")
    if all(r == g == b for r, g, b in image.getdata()):
        image = image.convert("L")
    image.save(f"{TARGET}/{ref}", optimize=True)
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

    # Layers alone: ddjvu's -mode=mask, -mode=foreground and -mode=background renderings of compound pages (an FGbz palette,
    # FG44, FGjp at 1/3, a one-colour palette), a bilevel page and a photo, as PNG (gray when every pixel is).
    for name in ("compound", "compound-iw44", "compound-jpeg", "background5", "text1", "photo-odd"):
        path = f"{CORPUS}/{name}.djvu"
        manifest[name]["layers"] = {mode: layer_reference(path, f"{name}-p1-{mode}.png", mode) for mode in ("mask", "foreground", "background")}

    # Hidden text and metadata, set by djvused (set-txt, set-meta, set-xmp, create-shared-ant) on copies of corpus pages. Each
    # page's text reference is djvutxt -detail=word's S-expression; its metadata djvused's print-meta (the shared annotation
    # file's apart) and print-xmp, non-ASCII escaped as octal UTF-8 bytes.
    text = {}

    def zones(width, height, seed):
        """A page's hidden text for djvused: two columns of two regions of two paragraphs of three lines, each of two to five
        words, some words split into characters, one line without words; every box inside its parent, from the bottom left."""
        rng = random.Random(seed)
        vocabulary = WORDS + ["blåbærsyltetøy", "Ærø", "naïve", "日本語", "e=mc²", "\"quoted\"", "back\\slash"]
        out = [f"(page 0 0 {width} {height}"]
        column_width = (width - 30) // 2
        for c in range(2):
            x0 = 10 + c * (column_width + 10)
            out.append(f" (column {x0} 10 {x0 + column_width} {height - 10}")
            region_height = (height - 20) // 2
            for r in range(2):
                top = height - 10 - r * region_height
                out.append(f"  (region {x0} {top - region_height + 2} {x0 + column_width} {top}")
                para_height = region_height // 2
                for p in range(2):
                    ptop = top - p * para_height
                    out.append(f"   (para {x0} {ptop - para_height + 2} {x0 + column_width} {ptop}")
                    line_height = para_height // 3
                    for l in range(3):
                        ltop = ptop - l * line_height
                        lbottom = ltop - line_height + 3
                        if c == 1 and r == 1 and p == 1 and l == 2:
                            out.append(f"    (line {x0} {lbottom} {x0 + 40} {ltop} \"wordless\")")
                            continue
                        out.append(f"    (line {x0} {lbottom} {x0 + column_width - 5} {ltop}")
                        x = x0
                        for w in range(rng.randint(2, 5)):
                            word = rng.choice(vocabulary)
                            span = 4 + 3 * len(word)
                            if x + span > x0 + column_width - 5:
                                break
                            if rng.random() < 0.2 and word.isalpha():
                                chars = []
                                cx = x
                                step = span // len(word)
                                for ch in word:
                                    chars.append(f"(char {cx} {lbottom} {cx + step} {ltop} \"{ch}\")")
                                    cx += step
                                out.append(f"     (word {x} {lbottom} {cx} {ltop} " + " ".join(chars) + ")")
                                x = cx + 3
                            else:
                                quoted = word.replace("\\", "\\\\").replace('"', '\\"')
                                out.append(f"     (word {x} {lbottom} {x + span} {ltop} \"{quoted}\")")
                                x += span + 3
                        out.append("    )")
                    out.append("   )")
                out.append("  )")
            out.append(" )")
        out.append(")")
        return "\n".join(out) + "\n"

    def text_file(name, commands, pages, path=None):
        """Records <name>.djvu (or <path>): djvutxt -detail=word per page, print-meta and print-xmp per page, and the shared
        annotation file's print-meta."""
        path = path or f"{CORPUS}/{name}.djvu"
        entry = {"commands": commands, "pages": pages, "sha256": hashlib.sha256(open(path, "rb").read()).hexdigest(), "text": [], "meta": [], "xmp": []}
        for page in range(1, pages + 1):
            ref = f"{name}-p{page}.txt"
            with open(f"{TARGET}/{ref}", "w", encoding="utf-8", newline="\n") as f:
                f.write(run("djvutxt", "-detail=word", f"-page={page}", path))
            entry["text"].append(ref)
            entry["meta"].append(run("djvused", path, "-e", f"select {page}; print-meta"))
            entry["xmp"].append(run("djvused", path, "-e", f"select {page}; print-xmp"))
        shared = subprocess.run(["djvused", path, "-e", "select-shared-ant; print-meta"], cwd=WORK, capture_output=True, text=True)
        entry["shared_meta"] = shared.stdout if shared.returncode == 0 else ""
        text[name] = entry

    # One page with the whole zone hierarchy and metadata in an ANTz chunk; the same as TXTa and ANTa (their BZZ data decoded
    # by DjVuLibre's bzz, the chunks renamed); text with no zone below the page; and a page turned a quarter (the text in the
    # page as stored).
    shutil.copy(f"{CORPUS}/text1.djvu", f"{WORK}/text-zones.djvu")
    open(f"{WORK}/zones.txt", "w", encoding="utf-8").write(zones(640, 420, 7))
    open(f"{WORK}/meta.txt", "w", encoding="utf-8").write('title\t"Hidden text"\nauthor\t"Øystein Ærø"\nsubject\t"Quote \\" and back \\\\\\\\ slash"\nnote\t"two\\nlines"\nyear\t"2026"\n')
    run("djvused", "text-zones.djvu", "-e", "select 1; set-txt zones.txt; set-meta meta.txt", "-s")
    shutil.copy(f"{WORK}/text-zones.djvu", f"{CORPUS}/text-zones.djvu")
    text_file("text-zones", ["cjb2 -dpi 300 text1.pbm text1.djvu (as text1)", "djvused text-zones.djvu -e 'select 1; set-txt zones.txt; set-meta meta.txt' -s",
                             "zones.txt: tools/djvuref/djvucorpus.py zones(640, 420, 7)"], 1)

    chunks = iff_chunks(open(f"{WORK}/text-zones.djvu", "rb").read())
    plain = []
    for cid, data in chunks:
        if cid in (b"TXTz", b"ANTz"):
            open(f"{WORK}/chunk.bzz", "wb").write(data)
            run("bzz", "-d", "chunk.bzz", "chunk.bin")
            plain.append((cid[:3] + b"a", open(f"{WORK}/chunk.bin", "rb").read()))
        else:
            plain.append((cid, data))
    write_form(f"{CORPUS}/text-plain.djvu", b"DJVU", plain)
    text_file("text-plain", ["text-zones.djvu with its TXTz and ANTz chunks decoded by bzz -d and stored as TXTa and ANTa"], 1)

    shutil.copy(f"{CORPUS}/noise.djvu", f"{WORK}/text-page.djvu")
    open(f"{WORK}/page.txt", "w", encoding="utf-8").write('(page 2 3 35 21 "only the page")\n')
    run("djvused", "text-page.djvu", "-e", "select 1; set-txt page.txt", "-s")
    shutil.copy(f"{WORK}/text-page.djvu", f"{CORPUS}/text-page.djvu")
    text_file("text-page", ["cjb2 noise (as noise)", "djvused text-page.djvu -e 'select 1; set-txt page.txt' -s", "page.txt: (page 2 3 35 21 \"only the page\")"], 1)

    shutil.copy(f"{CORPUS}/noise-rotate90cw.djvu", f"{WORK}/text-rotated.djvu")
    open(f"{WORK}/rotated.txt", "w", encoding="utf-8").write('(page 0 0 37 23 (line 1 12 30 20 (word 1 12 14 20 "turned") (word 16 12 30 20 "page")))\n')
    run("djvused", "text-rotated.djvu", "-e", "select 1; set-txt rotated.txt", "-s")
    shutil.copy(f"{WORK}/text-rotated.djvu", f"{CORPUS}/text-rotated.djvu")
    text_file("text-rotated", ["noise-rotate90cw.djvu", "djvused text-rotated.djvu -e 'select 1; set-txt rotated.txt' -s"], 1)

    # A bundled document of three pages, text on the first and third, shared annotations with metadata that the first page's
    # own metadata partly overrides, and an XMP packet on the third; and the same saved indirect.
    run("djvm", "-c", "text-bundled.djvu", "text-zones.djvu", "text1.djvu", "text-page.djvu")
    open(f"{WORK}/shared-meta.txt", "w", encoding="utf-8").write('title\t"Shared title"\npublisher\t"Egami tests"\n')
    open(f"{WORK}/page1-meta.txt", "w", encoding="utf-8").write('title\t"Page one title"\n')
    open(f"{WORK}/x.xmp", "w", encoding="utf-8").write('<x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#"/></x:xmpmeta>')
    run("djvused", "text-bundled.djvu", "-e", "create-shared-ant; set-meta shared-meta.txt; select 1; set-meta page1-meta.txt; select 3; set-xmp x.xmp", "-s")
    shutil.copy(f"{WORK}/text-bundled.djvu", f"{CORPUS}/text-bundled.djvu")
    text_file("text-bundled", ["djvm -c text-bundled.djvu text-zones.djvu text1.djvu text-page.djvu",
                               "djvused text-bundled.djvu -e 'create-shared-ant; set-meta shared-meta.txt; select 1; set-meta page1-meta.txt; select 3; set-xmp x.xmp' -s"], 3)
    os.makedirs(f"{CORPUS}/text-indirect", exist_ok=True)
    run("djvmcvt", "-i", "text-bundled.djvu", f"{CORPUS}/text-indirect", "index.djvu")
    text_file("text-indirect", ["djvmcvt -i text-bundled.djvu text-indirect index.djvu"], 3, f"{CORPUS}/text-indirect/index.djvu")

    # Hyperlinks, a bookmark outline and page titles, set by djvused (set-ant, set-outline, set-page-title) on a bundled
    # document of three corpus pages; the references are djvused's print-ant per page, print-outline and ls.
    links = {}
    os.makedirs(f"{WORK}/links", exist_ok=True)
    for page in ("text1", "noise", "compound"):
        shutil.copy(f"{CORPUS}/{page}.djvu", f"{WORK}/links/{page}.djvu")
    run("djvm", "-c", "links.djvu", "text1.djvu", "noise.djvu", "compound.djvu", cwd=f"{WORK}/links")
    open(f"{WORK}/links/ant1.txt", "w", encoding="utf-8").write(
        '(maparea "#2" "To page two" (rect 10 20 100 40))\n'
        '(maparea (url "https://example.com/a?b=c" "_blank") "External" (oval 50 60 30 20) (border #ff0000))\n'
        '(maparea "#+2" "" (poly 5 5 60 5 60 50 5 50))\n'
        '(maparea "" "a note" (text 200 100 80 30) (backclr #ffff00))\n'
        '(maparea "#compound.djvu" "by id" (line 1 1 50 50) (arrow))\n'
        '(maparea "https://example.org/blåbær" "Ærø \\"quoted\\"" (rect 300 300 40 40) (xor))\n')
    open(f"{WORK}/links/ant3.txt", "w", encoding="utf-8").write(
        '(maparea "#-2" "Back to the start" (rect 0 0 320 20))\n'
        '(maparea "#Second page" "by title" (rect 0 180 50 20))\n')
    open(f"{WORK}/links/outline.txt", "w", encoding="utf-8").write(
        '(bookmarks\n ("Chapter One" "#1"\n  ("Section 1.1" "#2")\n  ("Section 1.2" "#noise.djvu"\n   ("Deeper" "#3")))\n'
        ' ("Chapter Two" "#3")\n ("Elsewhere" "https://example.com/"))\n')
    run("djvused", "links.djvu", "-e", "select 1; set-ant ant1.txt; set-outline outline.txt; select 2; set-page-title 'Second page'; select 3; set-ant ant3.txt", "-s", cwd=f"{WORK}/links")
    shutil.copy(f"{WORK}/links/links.djvu", f"{CORPUS}/links.djvu")
    path = f"{CORPUS}/links.djvu"
    links["links"] = {"commands": ["djvm -c links.djvu text1.djvu noise.djvu compound.djvu",
                                   "djvused links.djvu -e \"select 1; set-ant ant1.txt; set-outline outline.txt; select 2; set-page-title 'Second page'; select 3; set-ant ant3.txt\" -s",
                                   "ant1.txt, ant3.txt, outline.txt: tools/djvuref/djvucorpus.py"],
                      "pages": 3, "sha256": hashlib.sha256(open(path, "rb").read()).hexdigest(),
                      "ant": [run("djvused", path, "-e", f"select {page}; print-ant") for page in range(1, 4)],
                      "outline": run("djvused", path, "-e", "print-outline"),
                      "ls": run("djvused", path, "-e", "ls")}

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
                   "files": manifest, "text": text, "links": links, "crafted": crafted, "djvudump": dumps}, f, indent=1)
    print(json.dumps({k: v["references"] for k, v in manifest.items()}, indent=1))


if __name__ == "__main__":
    main()

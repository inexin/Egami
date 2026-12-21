"""Makes Egami.Formats.Extended's camera table: the colour matrices of each camera whose RAW files Egami reads.

RAW Build Plan task 6 (decision Q6). For one CC0 sample file per camera from raw.pixls.us, Adobe DNG Converter (free, run as
a black box) writes a DNG, and the script reads the tags Adobe put in it: ColorMatrix1 and 2, ForwardMatrix1 and 2, their
calibration illuminants and BaselineExposure from IFD0, and from the raw IFD the sensor size, ActiveArea, default crop, black
levels and white level (maker formats keep those in maker notes, which have no public specification). Those are measurements of the camera, the same data every RAW converter's
table comes from; no other converter's table is read. The result is src/Egami.Formats.Extended/Raw/RawCameras.txt, embedded
in the package: one line per camera, tab-separated:

  Make  Model  UniqueCameraModel  Illuminant1  ColorMatrix1 (9)  Illuminant2  ColorMatrix2 (9 or -)  ForwardMatrix1 (9 or -)
  ForwardMatrix2 (9 or -)  BaselineExposure  Width Height  ActiveArea (top left bottom right, or -)
  DefaultCrop (x y width height, or -)  BlackRepeat (rows columns)  BlackLevels  WhiteLevel  ExposureBias (or -)
  ReducedWhite (or -)  ReducedExposure (or -)  Bits (or -)

A camera whose files come in several raw sizes (full size, crop modes, M and S sizes) has one line for each size: the colour
columns repeat, the geometry and levels are those of the size's own file. Egami takes the line measured on the raw's size, and
for a size with no line the full-size line's margins. Bits is, for NEF samples only, the BitsPerSample of the measured file
(read from the file itself, since a listing's mode names are not always right): Egami scales the levels of a file of another
depth by powers of two.

ExposureBias is, for RAF samples only, the RawExposureBias the sample's RAF header records (meta tag 0x9650, as ExifTool's
FujiFilm tag page names it, read as a fact): Adobe's BaselineExposure follows the camera's dynamic-range setting, so Egami
moves the table's value by the difference between a file's bias and the measured sample's. Only the RAF's bytes up to its meta
directory are fetched for it.

ReducedWhite is, for Canon bodies with a CC0 sRAW or mRAW sample, the white level of Adobe's LinearRaw DNG of that sample:
Egami's sRAW decode gives the same values Adobe stores, whose saturation is not the sensor's white level. Full-resolution
samples are always the ones measured for the rest of the line. ReducedExposure is the BaselineExposure of that same DNG. Adobe
picks an sRAW file's white level by its ISO and moves the baseline exposure with it, so that the baseline exposure less the
white level's log2 stays the same for a camera; the two measured together give an sRAW develop Adobe's brightness at every ISO.

Make and Model are the IFD0 strings of the DNG, which Adobe copies from the original file, trimmed. Matrices are row-major,
rounded to 4 decimals (Adobe stores them in units of 1/10000).

Usage, from the repo root on a PC with Adobe DNG Converter installed:
  python tools/make-raw-camera-table.py                 every CC0 camera of the maker formats Egami reads
  python tools/make-raw-camera-table.py --formats cr2,nef --limit 5
  python tools/make-raw-camera-table.py --keep          keep the downloads and DNGs in .cache/raw-cameras
  python tools/make-raw-camera-table.py --from <folder> take files already on disk (named "<id> - <name>") before downloading
  python tools/make-raw-camera-table.py --formats raw,rwl   measure only these; the table's other lines are kept
  python tools/make-raw-camera-table.py --formats rw2,raw --cameras "Panasonic DMC-L1,Panasonic DMC-G1"       --non-commercial "Panasonic DMC-L1,Panasonic DMC-G1"   only these cameras, which have only CC BY-NC-SA samples:
                                                        measured for the table, the file deleted once read

Each camera is measured on one file of each raw size its listing has (the listing's megapixel column tells the sizes apart),
the smallest file of each size, never on a reduced-resolution mode (Canon sRAW and mRAW, Nikon's small raw).

The downloads (one file at a time, SHA-256 checked) and the DNGs go to .cache/raw-cameras and are deleted once read unless
--keep is given. Progress is kept in .cache/raw-cameras/progress.json, so a run that stops carries on where it left off.
Lines already in the table whose camera this run did not measure are kept as they are.
"""
import argparse
import hashlib
import json
import os
import re
import shutil
import struct
import subprocess
import sys
import urllib.parse
import urllib.request

REPOSITORY = "https://raw.pixls.us/json/getrepository.php?set=all"
CONVERTER = r"C:\Program Files\Adobe\Adobe DNG Converter\Adobe DNG Converter.exe"
FORMATS = ["cr2", "cr3", "nef", "nrw", "pef", "arw", "sr2", "orf", "rw2", "raw", "rwl", "raf", "srw", "erf", "mef", "3fr", "fff", "gpr", "crw", "mrw"]
# .raw names many unrelated formats; only Panasonic's and Leica's (RW2's layout, RW2 spec section 1) are Egami's.
RAW_MAKES = ("panasonic", "leica")
CACHE = os.path.join(".cache", "raw-cameras")
OUTPUT = os.path.join("src", "Egami.Formats.Extended", "Raw", "RawCameras.txt")

TAG_MAKE, TAG_MODEL, TAG_SUBIFDS = 271, 272, 330
TAG_UNIQUE = 50708
TAG_CM1, TAG_CM2 = 50721, 50722
TAG_ILLUM1, TAG_ILLUM2 = 50778, 50779
TAG_FM1, TAG_FM2 = 50964, 50965
TAG_BASELINE = 50730
TAG_NEWSUBFILE, TAG_WIDTH, TAG_HEIGHT = 254, 256, 257
TAG_BLACK_REPEAT, TAG_BLACK, TAG_WHITE = 50713, 50714, 50717
TAG_LINEARIZATION = 50712
TAG_CROP_ORIGIN, TAG_CROP_SIZE, TAG_ACTIVE = 50719, 50720, 50829
VERSION = 3


def reduced(row):
    """Gets whether a listing row is a reduced-resolution mode (Canon sRAW and mRAW, Nikon's small raw), whose DNG is LinearRaw."""
    return re.search(r"\b(sRAW|mRAW|sNEF)|small raw|\(\(8\)\)", row[2]) is not None


def samples(repository, formats, reduced_only=False, non_commercial=(), extra_ids=()):
    """Returns the smallest full-resolution (or, with reduced_only, reduced) CC0 file of each raw size of each camera in the
    given formats; the listing's megapixels tell the sizes apart (a reduced mode is one file per camera).

    Cameras named in non_commercial ("Make Model", lowercase) with no CC0 file take their smallest CC BY-NC-SA file instead,
    for measurement only: it is deleted once read and never kept or committed."""
    cameras = {}
    for row in repository["data"]:
        cc0 = "zero" in row[5]
        nc = "Non-Commercial" in row[5] and f"{row[0].strip()} {row[1].strip()}".lower() in non_commercial
        if not (cc0 or nc) or reduced(row) != reduced_only:
            continue
        m = re.search(r"href='([^']+)'>([^<]+)</a>.*?sha256 Checksum'>([0-9a-f]+)</span>&nbsp;\(([\d.]+)MB\)", row[7])
        if not m:
            continue
        url, name, sha, mb = m.groups()
        ext = name.rsplit(".", 1)[-1].lower()
        if ext not in formats or (ext == "raw" and not row[0].strip().lower().startswith(RAW_MAKES)):
            continue
        key = (row[0].strip(), row[1].strip(), 0.0 if reduced_only or row[3] in (None, "") else round(float(row[3]), 1))
        if int(re.search(r"getfile.php/(\d+)/", url).group(1)) in extra_ids:
            key += (url,)  # one more sample of a model: what the file names one camera as, Adobe names two ways
        local = int(re.search(r"getfile.php/(\d+)/", url).group(1)) in LOCAL
        if key not in cameras or (cc0, local, -float(mb)) > (cameras[key]["cc0"], cameras[key]["local"], -cameras[key]["mb"]):
            cameras[key] = {"make": key[0], "model": key[1], "megapixels": key[2], "url": url, "name": name, "sha": sha, "mb": float(mb), "ext": ext,
                            "id": int(re.search(r"getfile.php/(\d+)/", url).group(1)), "cc0": cc0, "local": local}
    return sorted(cameras.values(), key=lambda c: (c["make"].lower(), c["model"].lower(), -c["megapixels"]))


LOCAL = {}


def download(sample):
    path = os.path.join(CACHE, "src", f"{sample['id']}.{sample['ext']}")
    if os.path.exists(path) and hashlib.sha256(open(path, "rb").read()).hexdigest() == sample["sha"]:
        return path
    if sample["id"] in LOCAL and hashlib.sha256(open(LOCAL[sample["id"]], "rb").read()).hexdigest() == sample["sha"]:
        os.makedirs(os.path.dirname(path), exist_ok=True)
        shutil.copyfile(LOCAL[sample["id"]], path)
        return path
    base, rest = sample["url"].split("/nice/", 1)
    data = urllib.request.urlopen(base + "/nice/" + urllib.parse.quote(rest), timeout=600).read()
    if hashlib.sha256(data).hexdigest() != sample["sha"]:
        raise ValueError(f"SHA-256 of {sample['name']} does not match the repository's")
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "wb") as f:
        f.write(data)
    return path


def fetch(sample, start, length):
    """Reads bytes [start, start + length) of a sample, streaming from its start (the server ignores range requests)."""
    base, rest = sample["url"].split("/nice/", 1)
    with urllib.request.urlopen(base + "/nice/" + urllib.parse.quote(rest), timeout=120) as response:
        data = bytearray()
        while len(data) < start + length:
            chunk = response.read(min(1 << 20, start + length - len(data)))
            if not chunk:
                return None
            data += chunk
    return bytes(data[start:start + length])


def raf_bias(sample):
    """Reads a RAF's RawExposureBias (meta tag 0x9650: two signed 16-bit values, a ratio) in EV, or None."""
    header = fetch(sample, 0, 108)
    if not header or not header.startswith(b"FUJIFILM"):
        return None
    offset, length = struct.unpack(">II", header[92:100])
    meta = fetch(sample, offset, min(length, 1 << 20)) if 4 <= length else None
    if not meta:
        return None
    at = 4
    for _ in range(struct.unpack(">I", meta[:4])[0]):
        if at + 4 > len(meta):
            break
        tag, n = struct.unpack(">HH", meta[at:at + 4])
        if tag == 0x9650 and n >= 4:
            num, den = struct.unpack(">hh", meta[at + 4:at + 8])
            return round(num / den, 4) if den else None
        at += 4 + n
    return None


def convert(source):
    """Runs Adobe DNG Converter on one file: lossless, no preview, into .cache/raw-cameras/dng. Returns the DNG's path."""
    out = os.path.abspath(os.path.join(CACHE, "dng"))
    os.makedirs(out, exist_ok=True)
    dng = os.path.join(out, os.path.splitext(os.path.basename(source))[0] + ".dng")
    if os.path.exists(dng):
        os.remove(dng)
    subprocess.run([CONVERTER, "-c", "-p0", "-d", out, os.path.abspath(source)], check=True, timeout=600)
    if not os.path.exists(dng):
        raise FileNotFoundError(f"Adobe DNG Converter wrote no DNG for {source}")
    return dng


class Tiff:
    """Just enough TIFF (TIFF 6.0) to read IFD0's tags: byte order, entries, and values of every type DNG uses."""

    SIZES = {1: 1, 2: 1, 3: 2, 4: 4, 5: 8, 6: 1, 7: 1, 8: 2, 9: 4, 10: 8, 11: 4, 12: 8}

    def __init__(self, data):
        self.data = data
        self.e = "<" if data[:2] == b"II" else ">"
        first = struct.unpack(self.e + "I", data[4:8])[0]
        self.ifd0 = self.read_ifd(first)

    def read_ifd(self, at):
        count = struct.unpack(self.e + "H", self.data[at:at + 2])[0]
        entries = {}
        for i in range(count):
            p = at + 2 + i * 12
            tag, typ, n = struct.unpack(self.e + "HHI", self.data[p:p + 8])
            size = self.SIZES.get(typ, 0) * n
            where = p + 8 if size <= 4 else struct.unpack(self.e + "I", self.data[p + 8:p + 12])[0]
            entries[tag] = (typ, n, where)
        return entries

    def raw_ifd(self):
        """Returns the raw IFD: the sub-IFD (or IFD0) whose NewSubFileType is 0."""
        subs = self.values(TAG_SUBIFDS, self.ifd0) or []
        for at in subs:
            ifd = self.read_ifd(at)
            if (self.values(TAG_NEWSUBFILE, ifd) or [0])[0] == 0:
                return ifd
        return self.ifd0

    def values(self, tag, ifd=None):
        ifd = self.ifd0 if ifd is None else ifd
        if tag not in ifd:
            return None
        typ, n, at = ifd[tag]
        out = []
        for i in range(n):
            p = at + i * self.SIZES[typ]
            if typ == 2:
                return self.data[at:at + n].split(b"\0")[0].decode("latin-1").strip()
            if typ in (5, 10):
                a, b = struct.unpack(self.e + ("II" if typ == 5 else "ii"), self.data[p:p + 8])
                out.append(a / b if b else 0.0)
            else:
                fmt = {1: "B", 3: "H", 4: "I", 6: "b", 7: "B", 8: "h", 9: "i", 11: "f", 12: "d"}[typ]
                out.append(struct.unpack(self.e + fmt, self.data[p:p + self.SIZES[typ]])[0])
        return out


def source_bits(path):
    """Reads the BitsPerSample of the raw IFD of a TIFF-based maker file (an NEF), or None."""
    try:
        t = Tiff(open(path, "rb").read())
        v = t.values(258, t.raw_ifd())
        return int(v[0]) if v else None
    except (struct.error, KeyError, IndexError, ValueError, OSError):
        return None


def colour(dng):
    """Reads the camera's colour tags from the DNG's IFD0."""
    t = Tiff(open(dng, "rb").read())

    def matrix(tag):
        v = t.values(tag)
        return [round(x, 4) for x in v] if v and len(v) == 9 else None

    baseline = t.values(TAG_BASELINE)
    raw = t.raw_ifd()

    def ints(tag):
        v = t.values(tag, raw)
        return [int(round(x)) for x in v] if v else None

    black = t.values(TAG_BLACK, raw)
    white = (ints(TAG_WHITE) or [65535])[0]
    curve = t.values(TAG_LINEARIZATION, raw)
    if curve and black:
        # Adobe gives a few bodies' data a LinearizationTable (the EOS 300D's, 4001 points) and states the levels after it. Egami
        # applies none for these bodies, so the table's levels are the codes the file holds: each level is put back through the curve.
        def code(level):
            c = next((i for i, v in enumerate(curve) if v >= level), len(curve) - 1)
            if c == 0 or curve[c] == level:
                return float(c)
            return c - 1 + (level - curve[c - 1]) / (curve[c] - curve[c - 1])
        black = [code(b) for b in black]
        white = int(round(code(white)))
    return {
        "version": VERSION,
        "size": [ints(TAG_WIDTH)[0], ints(TAG_HEIGHT)[0]],
        "active": ints(TAG_ACTIVE),
        "crop": (ints(TAG_CROP_ORIGIN) or []) + (ints(TAG_CROP_SIZE) or []) or None,
        "blackRepeat": ints(TAG_BLACK_REPEAT) or [1, 1],
        "black": [round(x, 2) for x in black] if black else [0],
        "white": white,
        "dngMake": t.values(TAG_MAKE) or "",
        "dngModel": t.values(TAG_MODEL) or "",
        "unique": t.values(TAG_UNIQUE) or "",
        "illuminant1": (t.values(TAG_ILLUM1) or [0])[0],
        "cm1": matrix(TAG_CM1),
        "illuminant2": (t.values(TAG_ILLUM2) or [0])[0],
        "cm2": matrix(TAG_CM2),
        "fm1": matrix(TAG_FM1),
        "fm2": matrix(TAG_FM2),
        "baseline": round(baseline[0], 4) if baseline else 0.0,
    }


def line(entry):
    def m(v):
        return " ".join(f"{x:g}" for x in v) if v else "-"

    fields = [entry["dngMake"], entry["dngModel"], entry["unique"], str(entry["illuminant1"]), m(entry["cm1"]),
              str(entry["illuminant2"]), m(entry["cm2"]), m(entry["fm1"]), m(entry["fm2"]), f"{entry['baseline']:g}",
              m(entry["size"]), m(entry["active"]), m(entry["crop"] if entry["crop"] and len(entry["crop"]) == 4 else None),
              m(entry["blackRepeat"]), m(entry["black"]), str(entry["white"]),
              f"{entry['rafBias']:g}" if entry.get("rafBias") is not None else "-",
              str(entry["reducedWhite"]) if entry.get("reducedWhite") else "-",
              f"{entry['reducedExposure']:g}" if entry.get("reducedWhite") else "-",
              str(entry["bits"]) if entry.get("bits") else "-"]
    return "\t".join(f.replace("\t", " ") for f in fields)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--formats", default=",".join(FORMATS), help="comma-separated extensions")
    parser.add_argument("--limit", type=int, default=0, help="at most this many cameras (for a trial run)")
    parser.add_argument("--keep", action="store_true", help="keep downloads and DNGs")
    parser.add_argument("--non-commercial", default="", help="comma-separated 'Make Model' cameras that may be measured from a "
                        "CC BY-NC-SA sample when they have no CC0 one (deleted once read, even with --keep)")
    parser.add_argument("--extra-ids", default="", help="comma-separated sample file ids to measure besides each camera's chosen "
                        "sample (a model whose files Adobe converts two ways, such as the CFV-50c's)")
    parser.add_argument("--from", dest="source", help="a folder of files already downloaded, named '<id> - <name>' as "
                        "raw.pixls.us's ids go; matched by SHA-256 before anything is downloaded")
    parser.add_argument("--largest", action="store_true", help="measure only the largest raw size of each camera (a size with no "
                        "line of its own takes the full-size line's margins); a file of --from is preferred to a download")
    parser.add_argument("--cameras", default="", help="comma-separated 'Make Model' cameras: measure only these")
    args = parser.parse_args()
    non_commercial = tuple(c.strip().lower() for c in args.non_commercial.split(",") if c.strip())
    only = {c.strip().lower() for c in args.cameras.split(",") if c.strip()}
    if args.source:
        for folder, _, names in os.walk(args.source):
            for name in names:
                if m := re.match(r"(\d+) - ", name):
                    LOCAL.setdefault(int(m.group(1)), os.path.join(folder, name))
    if not os.path.exists(CONVERTER):
        sys.exit(f"Adobe DNG Converter is not at {CONVERTER}; install it (free) from Adobe.")
    os.makedirs(CACHE, exist_ok=True)
    listing = os.path.join(CACHE, "repository.json")
    if not os.path.exists(listing):
        with open(listing, "wb") as f:
            f.write(urllib.request.urlopen(REPOSITORY, timeout=600).read())
    extra_ids = {int(i) for i in args.extra_ids.split(",") if i.strip()}
    todo = samples(json.load(open(listing, encoding="utf-8")), args.formats.split(","), non_commercial=non_commercial, extra_ids=extra_ids)
    if only:
        todo = [t for t in todo if f"{t['make']} {t['model']}".lower() in only]
    if args.largest:
        top = {}
        for t in todo:
            k = (t["make"], t["model"])
            if k not in top or t["megapixels"] > top[k]["megapixels"]:
                top[k] = t
        todo = list(top.values())
    if args.limit:
        todo = todo[:args.limit]
    progress_path = os.path.join(CACHE, "progress.json")
    progress = json.load(open(progress_path, encoding="utf-8")) if os.path.exists(progress_path) else {}
    for i, sample in enumerate(todo):
        key = str(sample["id"])
        if key in progress and progress[key].get("version") == VERSION:
            continue
        print(f"[{i + 1}/{len(todo)}] {sample['make']} {sample['model']} ({sample['ext']}, {sample['mb']} MB)", flush=True)
        source = dng = None
        try:
            source = download(sample)
            dng = convert(source)
            entry = colour(dng)
            if entry["cm1"] is None:
                raise ValueError("the DNG has no ColorMatrix1")
            if sample["ext"] == "nef":
                entry["bits"] = source_bits(source)
            progress[key] = {**entry, "make": sample["make"], "model": sample["model"], "ext": sample["ext"], "sha": sample["sha"]}
        except Exception as e:  # noqa: BLE001 - a camera Adobe cannot convert is noted and skipped
            print(f"   skipped: {e}", flush=True)
            progress[key] = {"error": str(e), "make": sample["make"], "model": sample["model"], "ext": sample["ext"], "version": VERSION}
        finally:
            if not args.keep or not sample["cc0"]:
                for path in (dng, source):
                    if path and os.path.exists(path):
                        os.remove(path)
        with open(progress_path, "w", encoding="utf-8") as f:
            json.dump(progress, f, indent=1)

    # Canon sRAW and mRAW: the white level Adobe gives the reduced-resolution data, which differs from the sensor's.
    for sample in samples(json.load(open(listing, encoding="utf-8")), [f for f in args.formats.split(",") if f == "cr2"], True):
        key = str(sample["id"])
        if only and f"{sample['make']} {sample['model']}".lower() not in only:
            continue
        if key in progress and progress[key].get("version") == VERSION:
            continue
        print(f"[reduced] {sample['make']} {sample['model']} ({sample['mb']} MB)", flush=True)
        source = dng = None
        try:
            source = download(sample)
            dng = convert(source)
            progress[key] = {**colour(dng), "make": sample["make"], "model": sample["model"], "ext": sample["ext"], "sha": sample["sha"]}
        except Exception as e:  # noqa: BLE001 - a sample Adobe cannot convert is noted and skipped
            print(f"   skipped: {e}", flush=True)
            progress[key] = {"error": str(e), "make": sample["make"], "model": sample["model"], "ext": sample["ext"], "version": VERSION}
        finally:
            if not args.keep:
                for path in (dng, source):
                    if path and os.path.exists(path):
                        os.remove(path)
        with open(progress_path, "w", encoding="utf-8") as f:
            json.dump(progress, f, indent=1)

    # RAF samples: the exposure bias of the sample each line was measured on.
    for sample in todo:
        entry = progress.get(str(sample["id"]))
        if sample["ext"] == "raf" and entry and "error" not in entry and "rafBias" not in entry:
            try:
                entry["rafBias"] = raf_bias(sample)
            except Exception as e:  # noqa: BLE001 - a bias that cannot be read leaves the column empty
                print(f"   no exposure bias for {sample['model']}: {e}", flush=True)
                entry["rafBias"] = None
            with open(progress_path, "w", encoding="utf-8") as f:
                json.dump(progress, f, indent=1)

    # Reduced-resolution samples measured by earlier runs do not describe the sensor; they are left out.
    skip = set()
    for row in json.load(open(listing, encoding="utf-8"))["data"]:
        m = re.search(r"getfile.php/(\d+)/", row[7])
        if m and reduced(row):
            skip.add(m.group(1))

    # One line per Make, Model and raw size as the files say them; when two samples give the same, the first in id order wins.
    seen = {}
    reduced_white = {}
    for key in sorted(progress, key=int):
        entry = progress[key]
        if key in skip and "error" not in entry and entry.get("version") == VERSION:
            reduced_white.setdefault((entry["dngMake"].lower(), entry["dngModel"].lower()), (entry["white"], entry["baseline"]))
    for key in sorted(progress, key=int):
        entry = progress[key]
        if "error" in entry or entry.get("version") != VERSION or key in skip:
            continue
        name = (entry["dngMake"].lower(), entry["dngModel"].lower())
        white, exposure = reduced_white.get(name, (None, None))
        seen.setdefault(name + tuple(entry["size"]), {**entry, "reducedWhite": white, "reducedExposure": exposure})
    # A camera this run measured takes all its lines from it; the table's lines of other cameras are kept as they are.
    measured = {}
    for key, entry in seen.items():
        measured.setdefault(key[:2], []).append(entry)
    measured = {name: [line(e) for e in sorted(entries, key=lambda e: -(e["size"][0] * e["size"][1]))] for name, entries in measured.items()}
    if os.path.exists(OUTPUT):
        kept = {}
        for text in open(OUTPUT, encoding="utf-8").read().splitlines():
            f = text.split("\t")
            if text and not text.startswith("#") and len(f) > 2:
                kept.setdefault((f[0].strip().lower(), f[1].strip().lower()), []).append(text)
        for name, texts in kept.items():
            measured.setdefault(name, texts)
    lines = [text for name in sorted(measured, key=lambda n: measured[n][0].lower()) for text in measured[name]]
    with open(OUTPUT, "w", encoding="utf-8", newline="\n") as f:
        f.write("# Egami camera colour table, made by tools/make-raw-camera-table.py from Adobe DNG Converter output on CC0 samples\n")
        f.write("# from raw.pixls.us. Columns: Make, Model, UniqueCameraModel, Illuminant1, ColorMatrix1, Illuminant2,\n")
        f.write("# ColorMatrix2, ForwardMatrix1, ForwardMatrix2, BaselineExposure, Width Height, ActiveArea, DefaultCrop, BlackRepeat,\n")
        f.write("# BlackLevels, WhiteLevel, ExposureBias, ReducedWhite, ReducedExposure, Bits. One line per raw size of a camera, the largest\n# first. Do not edit by hand; run the script.\n")
        for text in lines:
            f.write(text + "\n")
    errors = sum(1 for e in progress.values() if "error" in e)
    print(f"Wrote {len(lines)} cameras to {OUTPUT}; {errors} samples skipped.")


if __name__ == "__main__":
    main()

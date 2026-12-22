"""Makes the picture subtitle fixtures in tests/video/corpus/subtitles/pictures: DVD subpictures as VobSub .idx + .sub pairs,
Blu-ray presentation graphics as .sup files and DVB subtitles in MPEG transport streams, built byte by byte here, and some of each in Matroska too, remuxed by
FFmpeg. Each gets a .json with what every subtitle must decode to: its times, its forced flag, its place on the canvas and
the SHA-256 of its RGBA pixels (straight alpha, fully transparent pixels as 0 0 0 0), all computed here from the same
picture the file was made from. FFmpeg runs only as a black-box program; its source is never read.

Usage, from the repo root, with ffmpeg on the PATH:
  python tools/video/make-picture-subtitle-fixtures.py
"""
import hashlib
import json
import os
import random
import struct
import subprocess
import zlib

OUT = os.path.join("tests", "video", "corpus", "subtitles", "pictures")

# The 16 colours of the disc's palette, as RGB.
PALETTE = [
    0x000000, 0xFFFFFF, 0x808080, 0xFF0000, 0x00FF00, 0x0000FF, 0xFFFF00, 0x00FFFF,
    0xFF00FF, 0x401020, 0x104020, 0x102040, 0xC0C0C0, 0xEB8010, 0x2060E0, 0x101010,
]

FORCED_START, START, STOP, SET_COLOR, SET_CONTR, SET_DAREA, SET_DSPXA, CHG_COLCON, END = 0, 1, 2, 3, 4, 5, 6, 7, 0xFF
TICKS_PER_DELAY = 1024  # A control sequence's date counts 1024 ticks of the 90 kHz clock.


class Nibbles:
    def __init__(self):
        self.values = []

    def put(self, value, count):
        self.values.extend((value >> (4 * i)) & 15 for i in range(count - 1, -1, -1))

    def align(self):
        if len(self.values) % 2:
            self.values.append(0)

    def bytes(self):
        return bytes(self.values[i] << 4 | self.values[i + 1] for i in range(0, len(self.values), 2))


def encode_field(lines):
    """Run-length encodes lines of 2-bit pixel values, each line starting on a byte."""
    nibbles = Nibbles()
    for line in lines:
        x = 0
        while x < len(line):
            code = line[x]
            run = 1
            while x + run < len(line) and line[x + run] == code:
                run += 1
            if x + run == len(line) and run > 3:
                nibbles.put(code, 4)  # Run 0 in the 16-bit form: to the end of the line.
            else:
                run = min(run, 255)
                value = run << 2 | code
                nibbles.put(value, 1 if run < 4 else 2 if run < 16 else 3 if run < 64 else 4)
            x += run
        nibbles.align()
    return nibbles.bytes()


def pairs(values):
    """Four 4-entry values as the two bytes of SET_COLOR and SET_CONTR: emphasis 2 first, background last."""
    background, pattern, emphasis1, emphasis2 = values
    return bytes([emphasis2 << 4 | emphasis1, pattern << 4 | background])


def area(x, y, width, height):
    x2, y2 = x + width - 1, y + height - 1
    return bytes([x >> 4, (x & 15) << 4 | x2 >> 8, x2 & 255, y >> 4, (y & 15) << 4 | y2 >> 8, y2 & 255])


def change_colcon(changes):
    """changes: (first line, last line, [(first column, colours, contrasts)]), in canvas coordinates."""
    body = b""
    for first, last, columns in changes:
        body += struct.pack(">I", first << 16 | len(columns) << 12 | last)
        for column, colors, contrasts in columns:
            body += struct.pack(">H", column) + pairs(colors) + pairs(contrasts)
    body += bytes([0x0F, 0xFF, 0xFF, 0xFF])
    return bytes([CHG_COLCON]) + struct.pack(">H", len(body) + 2) + body


def spu(sub):
    """One subpicture unit: size, offset to the control sequences, the two fields, the control sequences."""
    top = encode_field(sub["pixels"][0::2])
    bottom = encode_field(sub["pixels"][1::2])
    control_start = 4 + len(top) + len(bottom)
    height, width = len(sub["pixels"]), len(sub["pixels"][0])

    setup = (bytes([SET_COLOR]) + pairs(sub["colors"])
             + bytes([SET_CONTR]) + pairs(sub["contrasts"])
             + bytes([SET_DAREA]) + area(sub["x"], sub["y"], width, height)
             + bytes([SET_DSPXA]) + struct.pack(">HH", 4, 4 + len(top)))
    if "changes" in sub:
        setup += change_colcon(sub["changes"])
    show = bytes([FORCED_START if sub.get("forced") else START])
    sequences = [(sub.get("start_delay", 0), setup + show)]
    if "stop_delay" in sub:
        sequences.append((sub["stop_delay"], bytes([STOP])))

    control = b""
    offset = control_start
    for index, (date, commands) in enumerate(sequences):
        size = 4 + len(commands) + 1
        following = offset + size if index + 1 < len(sequences) else offset
        control += struct.pack(">HH", date, following) + commands + bytes([END])
        offset += size

    total = control_start + len(control)
    if total % 2:
        control += b"\xff"
        total += 1
    assert total < 0x10000, "a unit holds at most 64 KiB"
    return struct.pack(">HH", total, control_start) + top + bottom + control


def pts_bytes(pts):
    return bytes([0x21 | (pts >> 29 & 0x0E), pts >> 22 & 255, 0x01 | (pts >> 14 & 0xFE), pts >> 7 & 255, 0x01 | (pts << 1 & 0xFE)])


def program_stream(unit, pts, substream):
    """The unit as MPEG-2 program stream sectors of 2048 bytes: a pack header, private stream 1, padding."""
    sectors = b""
    position = 0
    first = True
    while position < len(unit):
        pack = bytes([0, 0, 1, 0xBA, 0x44, 0x00, 0x04, 0x00, 0x04, 0x01, 0x01, 0x89, 0xC3, 0xF8])
        header = bytes([0x81, 0x80, 5]) + pts_bytes(pts) if first else bytes([0x81, 0x00, 0])
        room = 2048 - len(pack) - 6 - len(header) - 1
        chunk = unit[position:position + room]
        position += len(chunk)
        left = room - len(chunk)
        if left and left < 7:
            # Too small for a padding packet: stuffing bytes in the PES header.
            header = header[:2] + bytes([header[2] + left]) + header[3:] + b"\xff" * left
            left = 0
        payload = header + bytes([substream]) + chunk
        sector = pack + bytes([0, 0, 1, 0xBD]) + struct.pack(">H", len(payload)) + payload
        if left:
            sector += bytes([0, 0, 1, 0xBE]) + struct.pack(">H", left - 6) + b"\xff" * (left - 6)
        assert len(sector) == 2048
        sectors += sector
        first = False
    return sectors


def rgba(sub):
    """The pixels the unit must decode to, with the colour and contrast changes applied."""
    out = bytearray()
    changes = sub.get("changes", [])
    for row, line in enumerate(sub["pixels"]):
        y = sub["y"] + row
        columns = next((c for first, last, c in changes if first <= y <= last), [])
        for column, code in enumerate(line):
            x = sub["x"] + column
            colors, contrasts = sub["colors"], sub["contrasts"]
            for start, new_colors, new_contrasts in columns:
                if x >= start:
                    colors, contrasts = new_colors, new_contrasts
            alpha = contrasts[code] * 17
            color = PALETTE[colors[code]] if alpha else 0
            out += bytes([color >> 16, color >> 8 & 255, color & 255, alpha])
    return bytes(out)


def stamp(milliseconds):
    seconds, ms = divmod(milliseconds, 1000)
    return f"{seconds // 3600:02}:{seconds // 60 % 60:02}:{seconds % 60:02}:{ms:03}"


def write_pair(name, size, streams):
    """streams: (language, [subtitle]); a subtitle's "at" is its packet time in milliseconds."""
    units = sorted((sub["at"], index, number) for index, (_, subs) in enumerate(streams) for number, sub in enumerate(subs))
    data = b""
    positions = {}
    for at, index, number in units:
        positions[index, number] = len(data)
        data += program_stream(spu(streams[index][1][number]), at * 90, 0x20 + index)

    text = "# VobSub index file, v7 (do not modify this line!)\n"
    text += f"size: {size[0]}x{size[1]}\norg: 0, 0\n"
    text += "palette: " + ", ".join(f"{c:06x}" for c in PALETTE) + "\n"
    text += "custom colors: OFF, tridx: 0000, colors: 000000, 000000, 000000, 000000\n"
    text += "forced subs: OFF\nlangidx: 0\n"
    tracks = []
    for index, (language, subs) in enumerate(streams):
        text += f"\nid: {language}, index: {index}\n"
        entries = []
        for number, sub in enumerate(subs):
            text += f"timestamp: {stamp(sub['at'])}, filepos: {positions[index, number]:09x}\n"
            start = sub["at"] * 90 + sub.get("start_delay", 0) * TICKS_PER_DELAY
            entries.append({
                "start": start,  # In 90 kHz ticks.
                "end": sub["at"] * 90 + sub["stop_delay"] * TICKS_PER_DELAY if "stop_delay" in sub else None,
                "forced": bool(sub.get("forced")),
                "x": sub["x"],
                "y": sub["y"],
                "width": len(sub["pixels"][0]),
                "height": len(sub["pixels"]),
                "sha256": hashlib.sha256(rgba(sub)).hexdigest(),
            })
        tracks.append({"language": language, "subtitles": entries})

    with open(os.path.join(OUT, name + ".idx"), "w", newline="\n") as f:
        f.write(text)
    with open(os.path.join(OUT, name + ".sub"), "wb") as f:
        f.write(data)
    with open(os.path.join(OUT, name + ".json"), "w", newline="\n") as f:
        json.dump({"width": size[0], "height": size[1], "tracks": tracks}, f, indent=1)
        f.write("\n")


def box(width, height, border=2):
    """A background-coloured rectangle holding a pattern block with an emphasis 1 edge and an emphasis 2 stripe."""
    lines = []
    for y in range(height):
        line = []
        for x in range(width):
            edge = min(x, y, width - 1 - x, height - 1 - y)
            line.append(0 if edge < border else 2 if edge < 2 * border else 3 if y == height // 2 else 1)
        lines.append(line)
    return lines


def runs(width, lengths):
    """Lines made of runs of the given lengths, so that every size of run-length code is used."""
    lines = []
    for first in range(4):
        line = []
        code = first
        while len(line) < width:
            for length in lengths:
                line += [code] * length
                code = (code + 1) % 4
        lines.append(line[:width])
    return lines


def noise(width, height, seed):
    """Pixels that hardly compress, so the unit spans several sectors."""
    r = random.Random(seed)
    return [[r.randrange(4) for _ in range(width)] for _ in range(height)]


def subtitle(at, x, y, pixels, stop_delay=90, **more):
    sub = {"at": at, "x": x, "y": y, "pixels": pixels, "colors": [0, 1, 15, 2], "contrasts": [0, 15, 15, 8], **more}
    if stop_delay is not None:
        sub["stop_delay"] = stop_delay
    return sub


BASIC = [
    ("en", [
        subtitle(400, 200, 480, box(320, 48)),
        subtitle(2000, 101, 37, box(33, 17), colors=[0, 6, 3, 5]),  # Odd place, width and height.
        subtitle(3600, 40, 500, runs(640, [1, 3, 4, 15, 16, 63, 64, 255, 5]), contrasts=[4, 15, 12, 8]),
        subtitle(5200, 260, 470, box(200, 40), forced=True),
        subtitle(6800, 120, 400, noise(400, 40, 1), contrasts=[0, 15, 10, 5]),
        subtitle(8400, 300, 300, box(120, 24), start_delay=45, stop_delay=130),
        subtitle(10400, 0, 0, box(720, 6, 1), stop_delay=None),  # No stop: ends where the next one starts.
        subtitle(11600, 704, 560, box(16, 16, 1)),  # The bottom right corner.
    ]),
    ("de", [
        subtitle(1000, 210, 470, box(300, 50), colors=[0, 7, 9, 10]),
        subtitle(4400, 220, 60, box(280, 30), colors=[0, 8, 11, 12]),
    ]),
]

# Karaoke-style colour and contrast changes inside a picture, in two bands of lines.
CHANGES = [
    ("en", [
        subtitle(400, 100, 400, box(400, 80, 8), changes=[
            (408, 439, [(100, [0, 3, 15, 2], [0, 15, 15, 8]), (260, [0, 4, 15, 2], [0, 15, 15, 8])]),
            (448, 471, [(180, [5, 6, 7, 8], [8, 15, 4, 15])]),
        ]),
        subtitle(2000, 60, 100, box(64, 20), changes=[
            (100, 119, [(60 + 8 * i, [0, i + 1, 15, 2], [0, 15, 15, 15]) for i in range(8)]),
        ]),
    ]),
]


PDS, ODS, PCS, WDS, END_OF_SET = 0x14, 0x15, 0x16, 0x17, 0x80
EPOCH, ACQUISITION, NORMAL = 0x80, 0x40, 0x00

# Palette entries as Y, Cr, Cb, alpha; entry 0 is never sent, so it is transparent.
COLORS = {1: (235, 128, 128, 255), 2: (16, 128, 128, 255), 3: (81, 240, 90, 255), 4: (145, 34, 54, 255),
          5: (41, 110, 240, 255), 6: (210, 146, 16, 160), 7: (126, 128, 128, 0), 255: (170, 166, 166, 96)}


def faded(alpha_scale):
    return {n: (y, cr, cb, a * alpha_scale // 4) for n, (y, cr, cb, a) in COLORS.items()}


def rle(lines):
    """Run-length encodes lines of palette indices: single bytes, and zero-led runs with 6 or 14 bit lengths."""
    out = bytearray()
    for line in lines:
        x = 0
        while x < len(line):
            color = line[x]
            run = 1
            while x + run < len(line) and line[x + run] == color and run < 16383:
                run += 1
            x += run
            if color and run < 3:
                out += bytes([color]) * run
                continue
            flags = 0x80 if color else 0
            out += bytes([0, flags | run] if run < 64 else [0, flags | 0x40 | run >> 8, run & 255])
            if color:
                out.append(color)
        out += b"\0\0"
    return bytes(out)


def segment(pts, kind, body):
    return b"PG" + struct.pack(">IIBH", pts, 0, kind, len(body)) + body


def object_segments(pts, number, lines, piece):
    data = rle(lines)
    body = struct.pack(">HH", len(lines[0]), len(lines)) + data
    body = len(body).to_bytes(3, "big") + body
    pieces = [body[i:i + piece] for i in range(0, len(body), piece)]
    out = b""
    for i, part in enumerate(pieces):
        flags = (0x80 if i == 0 else 0) | (0x40 if i == len(pieces) - 1 else 0)
        out += segment(pts, ODS, struct.pack(">HBB", number, 0, flags) + part)
    return out


def yuv_to_rgba(entry, hd):
    """Limited-range BT.709 (above 576 lines) or BT.601 to RGB, in 16-bit fixed point."""
    y, cr, cb, a = entry
    if not a:
        return bytes(4)
    luma, cr, cb = (y - 16) * 76309, cr - 128, cb - 128
    if hd:
        r, g, b = luma + 117489 * cr, luma - 13975 * cb - 34925 * cr, luma + 138438 * cb
    else:
        r, g, b = luma + 104597 * cr, luma - 25675 * cb - 53279 * cr, luma + 132201 * cb
    return bytes([min(max((v + 32768) >> 16, 0), 255) for v in (r, g, b)] + [a])


def display_set(at, state=NORMAL, show=(), windows=(), palettes=None, objects=None, palette=0, update=False, piece=65000):
    """show: (object, window, x, y, forced, crop or None); windows: (number, x, y, width, height)."""
    return {"at": at, "state": state, "show": list(show), "windows": list(windows), "palettes": palettes or {},
            "objects": objects or {}, "palette": palette, "update": update, "piece": piece}


def write_sup(name, size, sets):
    data = b""
    palettes, images, windows = {}, {}, {}
    cues, current, last = [], None, 0

    def close(end):
        if current is not None:
            cues.append({"start": current[0], "end": end, "forced": any(p["forced"] for p in current[1]), "pictures": current[1]})

    for number, ds in enumerate(sets):
        pts = ds["at"] * 90
        body = struct.pack(">HHBHBBBB", size[0], size[1], 0x10, number, ds["state"], 0x80 if ds["update"] else 0, ds["palette"], len(ds["show"]))
        for obj, window, x, y, forced, crop in ds["show"]:
            flags = (0x80 if crop else 0) | (0x40 if forced else 0)
            body += struct.pack(">HBBHH", obj, window, flags, x, y) + (struct.pack(">HHHH", *crop) if crop else b"")
        data += segment(pts, PCS, body)
        if ds["windows"]:
            data += segment(pts, WDS, bytes([len(ds["windows"])]) + b"".join(struct.pack(">BHHHH", *w) for w in ds["windows"]))
        for pid, entries in ds["palettes"].items():
            data += segment(pts, PDS, bytes([pid, 0]) + b"".join(bytes([n, *e]) for n, e in entries.items()))
        for obj, lines in ds["objects"].items():
            data += object_segments(pts, obj, lines, ds["piece"])
        data += segment(pts, END_OF_SET, b"")

        if ds["state"] == EPOCH:
            palettes, images, windows = {}, {}, {}
        windows.update({w[0]: w[1:] for w in ds["windows"]})
        for pid, entries in ds["palettes"].items():
            palettes[pid] = {**palettes.get(pid, {}), **entries}
        images.update(ds["objects"])

        pictures = []
        for obj, window, x, y, forced, crop in ds["show"]:
            lines = images[obj]
            cx, cy, cw, ch = crop or (0, 0, len(lines[0]), len(lines))
            wx, wy, ww, wh = windows[window]
            left, top = max(x, wx, 0), max(y, wy, 0)
            right, bottom = min(x + cw, wx + ww, size[0]), min(y + ch, wy + wh, size[1])
            colors = {n: yuv_to_rgba(e, size[1] > 576) for n, e in palettes[ds["palette"]].items()}
            pixels = b"".join(colors.get(lines[cy + row - y][cx + column - x], bytes(4))
                              for row in range(top, bottom) for column in range(left, right))
            pictures.append({"x": left, "y": top, "width": right - left, "height": bottom - top, "forced": forced,
                             "sha256": hashlib.sha256(pixels).hexdigest()})
        if (current[1] if current else []) != pictures:
            close(pts)
            current = (pts, pictures) if pictures else None
        last = pts
    close(last + 10 * 90000)

    with open(os.path.join(OUT, name + ".sup"), "wb") as f:
        f.write(data)
    with open(os.path.join(OUT, name + ".json"), "w", newline="\n") as f:
        json.dump({"width": size[0], "height": size[1], "cues": cues}, f, indent=1)
        f.write("\n")


def panel(width, height, first=1):
    """A border, stripes of several colours, the see-through ones included, and a diagonal."""
    colors = [1, 3, 4, 5, 6, 0, 7, 255]
    lines = []
    for y in range(height):
        line = []
        for x in range(width):
            if min(x, y, width - 1 - x, height - 1 - y) < 3:
                line.append(2)
            elif x == y or x == y + 1:
                line.append(1)
            else:
                line.append(colors[(x // 24 + first - 1) % len(colors)])
        lines.append(line)
    return lines


def long_runs(width):
    """Runs of every code size, in the transparent colour and in others, up to the whole line."""
    lines = [[0] * width, [3] * width]
    for color in (0, 4):
        line = []
        for length in (1, 2, 3, 62, 63, 64, 65, 255, 256, 700):
            line += [color] * length + [1]
        lines.append((line + [5] * width)[:width])
    return lines


def speckle(width, height, seed):
    """Pixels that hardly compress, so the object does not fit one segment."""
    r = random.Random(seed)
    return [[r.randrange(1, 7) for _ in range(width)] for _ in range(height)]


def pgs_sets():
    one = [(0, 600, 860, 720, 140)]
    two = [(0, 600, 860, 720, 140), (1, 100, 60, 600, 100)]
    palettes = {0: COLORS}

    def clear(at, windows=one):
        return display_set(at, windows=windows)

    return [
        display_set(1000, EPOCH, [(0, 0, 760, 900, False, None)], one, palettes, {0: panel(400, 60)}),
        clear(3000),
        # Two objects in two windows, one of them forced.
        display_set(4000, EPOCH, [(0, 0, 601, 861, False, None), (1, 1, 123, 77, True, None)], two, palettes,
                    {0: panel(321, 45), 1: panel(200, 33, 3)}),
        clear(6000, two),
        # Part of an object.
        display_set(7000, EPOCH, [(0, 0, 700, 880, False, (50, 10, 201, 41))], one, palettes, {0: panel(400, 60)}),
        clear(8000),
        # A fade by palette updates alone, then a second palette.
        display_set(9000, EPOCH, [(0, 0, 760, 900, False, None)], one, palettes, {0: panel(400, 60)}),
        display_set(9400, show=[(0, 0, 760, 900, False, None)], windows=one, palettes={0: faded(2)}, update=True),
        display_set(9800, show=[(0, 0, 760, 900, False, None)], windows=one, palettes={0: faded(1)}, update=True),
        display_set(10200, show=[(0, 0, 760, 900, False, None)], windows=one, palettes={1: COLORS}, palette=1, update=True),
        clear(11000),
        # An acquisition point sends what shows again: one subtitle, not two.
        display_set(12000, EPOCH, [(0, 0, 800, 870, False, None)], one, palettes, {0: panel(256, 64, 2)}),
        display_set(13000, ACQUISITION, [(0, 0, 800, 870, False, None)], one, palettes, {0: panel(256, 64, 2)}),
        clear(14000),
        # An object over several segments, then moved without being sent again.
        display_set(15000, EPOCH, [(0, 0, 600, 860, False, None)], one, palettes, {0: speckle(700, 130, 5)}, piece=4000),
        display_set(16000, show=[(0, 0, 610, 865, False, None)], windows=one),
        # Another object replaces it with no clearing between.
        display_set(17000, show=[(1, 0, 640, 880, False, None)], windows=one, objects={1: long_runs(640)}),
        clear(18000),
        # Past its window, and past the frame.
        display_set(19000, EPOCH, [(0, 0, 1850, 1050, False, None)], [(0, 1800, 1040, 120, 40)], palettes, {0: panel(100, 50)}),
        clear(20000, [(0, 1800, 1040, 120, 40)]),
        # Never cleared.
        display_set(21000, EPOCH, [(0, 0, 760, 900, True, None)], one, palettes, {0: panel(400, 60)}),
    ]


# DVB subtitles (ETSI EN 300 743), in MPEG transport streams built here.

PAGE, REGION, CLUT, OBJECT, DISPLAY, EDS = 0x10, 0x11, 0x12, 0x13, 0x14, 0x80
NORMAL_CASE, ACQUIRE, MODE_CHANGE = 0, 1, 2
BITS2, BITS4, BITS8 = 1, 2, 3  # A region's depth, and an object's code size.


class Bits:
    def __init__(self):
        self.text = ""

    def put(self, value, count):
        self.text += format(value, "0%db" % count)

    def bytes(self):
        text = self.text + "0" * (-len(self.text) % 8)
        return bytes(int(text[i:i + 8], 2) for i in range(0, len(text), 8))


def code_string(line, size):
    """One line as a 2, 4 or 8 bit pixel code string, using every form of run."""
    b = Bits()
    x = 0
    while x < len(line):
        c = line[x]
        n = 1
        while x + n < len(line) and line[x + n] == c:
            n += 1
        if size == BITS2:
            if n >= 29:
                n = min(n, 284)
                b.put(0b000011, 6), b.put(n - 29, 8), b.put(c, 2)
            elif n >= 12:
                n = min(n, 27)
                b.put(0b000010, 6), b.put(n - 12, 4), b.put(c, 2)
            elif n >= 3:
                n = min(n, 10)
                b.put(0b001, 3), b.put(n - 3, 3), b.put(c, 2)
            elif c == 0:
                b.put(0b000001, 6) if n == 2 else b.put(0b0001, 4)
            else:
                n = 1
                b.put(c, 2)
        elif size == BITS4:
            if n >= 25:
                n = min(n, 280)
                b.put(0b00001111, 8), b.put(n - 25, 8), b.put(c, 4)
            elif n >= 9 and (c or n > 9):
                n = min(n, 24)
                b.put(0b00001110, 8), b.put(n - 9, 4), b.put(c, 4)
            elif c == 0 and n >= 3:
                b.put(0b00000, 5), b.put(n - 2, 3)
            elif c and n >= 4:
                n = min(n, 7)
                b.put(0b000010, 6), b.put(n - 4, 2), b.put(c, 4)
            elif c == 0:
                b.put(0b00001101 if n == 2 else 0b00001100, 8)
            else:
                n = 1
                b.put(c, 4)
        else:
            n = min(n, 127)
            if c == 0:
                b.put(0, 8), b.put(n, 8)
            elif n >= 3:
                b.put(0, 8), b.put(0x80 | n, 8), b.put(c, 8)
            else:
                n = 1
                b.put(c, 8)
        x += n
    b.put(0, {BITS2: 6, BITS4: 8, BITS8: 16}[size])
    return b.bytes()


def field(lines, size, map_table=b""):
    """Pixel-data sub-blocks: an optional map table, then each line's code string and end of line."""
    return map_table + b"".join(bytes([0x0F + size]) + code_string(line, size) + b"\xf0" for line in lines)


def seg(kind, body, page=1):
    return struct.pack(">BBHH", 0x0F, kind, page, len(body)) + body


def display_definition(width, height, window=None):
    body = bytes([0x08 if window else 0]) + struct.pack(">HH", width - 1, height - 1)
    if window:
        x, y, w, h = window
        body += struct.pack(">HHHH", x, x + w - 1, y, y + h - 1)
    return seg(DISPLAY, body)


def page(state, regions, time_out=10):
    return seg(PAGE, bytes([time_out, state << 2]) + b"".join(struct.pack(">BBHH", i, 0, x, y) for i, x, y in regions))


def region(number, r, fill=True, version=0, objects=()):
    body = struct.pack(">BBHHBBBB", number, version << 4 | (0x08 if fill else 0), r["width"], r["height"],
                       r["depth"] << 5 | r["depth"] << 2, r["clut"], r["fill"] if r["depth"] == BITS8 else 0,
                       (r["fill"] << 4 if r["depth"] == BITS4 else 0) | (r["fill"] << 2 if r["depth"] == BITS2 else 0))
    for obj, x, y in objects:
        body += struct.pack(">HHH", obj, x, y)
    return seg(REGION, body)


def clut(number, entries, page_id=1):
    """entries: (entry, depth, full range, (Y, Cr, Cb, T))."""
    body = bytes([number, 0])
    for entry, depth, full, (y, cr, cb, t) in entries:
        flags = {BITS2: 0x80, BITS4: 0x40, BITS8: 0x20}[depth] | (1 if full else 0)
        body += bytes([entry, flags])
        body += bytes([y, cr, cb, t]) if full else struct.pack(">H", (y >> 2) << 10 | (cr >> 4) << 6 | (cb >> 4) << 2 | t >> 6)
    return seg(CLUT, body, page_id)


def coded_object(number, top, bottom=b"", non_modifying=False, page_id=1):
    body = struct.pack(">HBHH", number, 2 if non_modifying else 0, len(top), len(bottom)) + top + bottom
    if (len(top) + len(bottom)) % 2 == 0:
        body += b"\0"
    return seg(OBJECT, body, page_id)


def progressive_object(number, lines):
    """PNG's filters, one after another down the picture, then zlib."""
    raw = bytearray()
    above = [0] * len(lines[0])
    for y, line in enumerate(lines):
        kind = y % 5
        raw.append(kind)
        for x, value in enumerate(line):
            a, b, c = line[x - 1] if x else 0, above[x], above[x - 1] if x else 0
            p = a + b - c
            paeth = a if abs(p - a) <= abs(p - b) and abs(p - a) <= abs(p - c) else b if abs(p - b) <= abs(p - c) else c
            raw.append((value - (0, a, b, (a + b) // 2, paeth)[kind]) & 255)
        above = line
    packed = zlib.compress(bytes(raw), 9)
    return seg(OBJECT, struct.pack(">HBHHH", number, 2 << 2, len(lines[0]), len(lines), len(packed)) + packed)


def alternative_clut(number, depth, dynamic_range, entries):
    """EN 300 743 7.2.8: (Y, Cb, Cr, T) of entries 0 and up, of 8 or 10 bits; 2 is PQ, 3 is HLG."""
    body = bytes([number, 0]) + struct.pack(">H", (1 if depth == 10 else 0) << 9 | dynamic_range)
    b = Bits()
    for entry in entries:
        for value in entry:
            b.put(value, depth)
    return seg(0x16, body + b.bytes())


def default_colors(depth):
    """EN 300 743 clause 10, as RGBA; b1 is the entry's highest bit."""
    if depth == BITS2:
        return [bytes(4), bytes([255] * 4), bytes([0, 0, 0, 255]), bytes([128, 128, 128, 255])]
    bits = 4 if depth == BITS4 else 8
    colors = []
    for i in range(1 << bits):
        b = [None] + [i >> (bits - k) & 1 for k in range(1, bits + 1)]
        if depth == BITS4:
            level = 255 if b[1] == 0 else 128
            colors.append(bytes(4) if i == 0 else bytes([level * b[4], level * b[3], level * b[2], 255]))
            continue
        if b[1] == 0 and b[5] == 0:
            if not (b[2] or b[3] or b[4]):
                colors.append(bytes(4) if not (b[6] or b[7] or b[8]) else bytes([255 * b[8], 255 * b[7], 255 * b[6], 64]))
                continue
        if b[1] == 0:
            rgb = [85 * b[8] + 170 * b[4], 85 * b[7] + 170 * b[3], 85 * b[6] + 170 * b[2]]
            colors.append(bytes(rgb + [128 if b[5] else 255]))
        else:
            base = 0 if b[5] else 3
            rgb = [((base + b[8] + 2 * b[4]) * 255 + 3) // 6, ((base + b[7] + 2 * b[3]) * 255 + 3) // 6,
                   ((base + b[6] + 2 * b[2]) * 255 + 3) // 6]
            colors.append(bytes(rgb + [255]))
    return colors


def bt601(entry):
    y, cr, cb, t = entry
    return yuv_to_rgba((y, cr, cb, 255 - t), False) if y else bytes(4)


def ts_packets(pid, payload, counter):
    out = b""
    first = True
    while payload:
        take = min(len(payload), 184)
        header = bytes([0x47, (0x40 if first else 0) | pid >> 8, pid & 255])
        if take < 184:
            stuffing = 184 - take
            adaptation = bytes([stuffing - 1]) + (b"\0" + b"\xff" * (stuffing - 2) if stuffing > 1 else b"")
            out += header + bytes([0x30 | counter[0] & 15]) + adaptation + payload[:take]
        else:
            out += header + bytes([0x10 | counter[0] & 15]) + payload[:take]
        counter[0] += 1
        payload = payload[take:]
        first = False
    return out


def crc32_mpeg(data):
    crc = 0xFFFFFFFF
    for byte in data:
        crc ^= byte << 24
        for _ in range(8):
            crc = (crc << 1 ^ (0x04C11DB7 if crc & 0x80000000 else 0)) & 0xFFFFFFFF
    return crc


def section(table, ident, body):
    data = struct.pack(">BHHBBB", table, 0xB000 | len(body) + 9, ident, 0xC1, 0, 0) + body
    return b"\0" + data + struct.pack(">I", crc32_mpeg(data))


def write_dvb(name, size, window, sets, kind):
    """sets: (second, segments, page shown as (time-out, [(region, x, y)]) or None to keep it, regions' pixels after the set)."""
    descriptor = struct.pack(">BB3sBHH", 0x59, 8, b"eng", kind, 1, 2)
    data = ts_packets(0, section(0, 1, struct.pack(">HH", 1, 0xE100)), [0])
    data += ts_packets(0x100, section(2, 1, struct.pack(">HHBHH", 0xE1FF, 0xF000, 0x06, 0xE101, 0xF000 | len(descriptor)) + descriptor), [0])
    counter = [0]
    cues, current, shown, expires = [], None, (10, []), 0

    def close(end):
        if current is not None:
            cues.append({"start": current[0], "end": end, "forced": False, "pictures": current[1]})

    for index, (at, segments, composed, state) in enumerate(sets):
        # A decoder may skip a page composition whose version has not changed.
        segments = [x[:7] + bytes([x[7] | (index & 15) << 4]) + x[8:] if x[1] == PAGE else x for x in segments]
        pts = (at + 1) * 90000  # FFmpeg does not unwrap a first packet whose time is 0.
        payload = b"\x20\x00" + b"".join(segments) + seg(EDS, b"") + b"\xff"
        stamp = bytes([0x21 | pts >> 29 & 0x0E, pts >> 22 & 255, 1 | pts >> 14 & 0xFE, pts >> 7 & 255, 1 | pts << 1 & 0xFE])
        data += ts_packets(0x101, b"\0\0\1\xbd" + struct.pack(">HBBB", len(payload) + 8, 0x84, 0x80, 5) + stamp + payload, counter)

        if current is not None and pts >= expires:
            close(expires)
            current = None
        shown = composed or shown
        pictures = []
        for number, x, y in shown[1]:
            pixels, colors = state[number]
            left, top = (window[0] + x, window[1] + y) if window else (x, y)
            bounds = window or (0, 0, *size)
            width = min(left + len(pixels[0]), bounds[0] + bounds[2], size[0]) - left
            height = min(top + len(pixels), bounds[1] + bounds[3], size[1]) - top
            rgba_bytes = b"".join(colors[pixels[row][column]] for row in range(height) for column in range(width))
            if any(rgba_bytes[3::4]):
                pictures.append({"x": left, "y": top, "width": width, "height": height, "forced": False,
                                 "sha256": hashlib.sha256(rgba_bytes).hexdigest()})
        expires = pts + shown[0] * 90000
        if (current[1] if current else []) != pictures:
            close(pts)
            current = (pts, pictures) if pictures else None
    close(expires)

    with open(os.path.join(OUT, name + ".ts"), "wb") as f:
        f.write(data)
    with open(os.path.join(OUT, name + ".json"), "w", newline="\n") as f:
        json.dump({"width": size[0], "height": size[1], "cues": cues}, f, indent=1)
        f.write("\n")


def split(lines):
    return lines[0::2], lines[1::2]


def draw(pixels, lines, x, y, skip_one=False):
    """What an object leaves in a region: it is clipped, and entry 1 may leave what was there."""
    out = [list(row) for row in pixels]
    for row, line in enumerate(lines):
        for column, value in enumerate(line):
            if y + row < len(out) and x + column < len(out[0]) and not (skip_one and value == 1):
                out[y + row][x + column] = value
    return out


def stripes(width, height, colors):
    """A border, stripes of the colours and a diagonal."""
    return [[2 if min(x, y, width - 1 - x, height - 1 - y) < 2 else 1 if x in (y, y + 1) else colors[x // 20 % len(colors)]
             for x in range(width)] for y in range(height)]


def runs_of(width, colors):
    """Lines with runs of every length that has a code of its own."""
    lines = []
    for color in colors:
        line = []
        for length in (1, 2, 3, 4, 7, 8, 9, 10, 11, 12, 24, 25, 27, 28, 29, 127, 128, 281, 285):
            line += [color] * length + [colors[0] if color != colors[0] else colors[1]]
        lines.append((line + [color] * width)[:width])
        lines.append([color] * width)
    return lines


def filled(r):
    return [[r["fill"]] * r["width"] for _ in range(r["height"])]


def dvb_sd():
    r0 = {"width": 400, "height": 60, "depth": BITS4, "clut": 0, "fill": 0}
    r1 = {"width": 720, "height": 40, "depth": BITS2, "clut": 1, "fill": 2}
    r2 = {"width": 300, "height": 48, "depth": BITS8, "clut": 2, "fill": 0x3F}
    four = [(1, BITS4, True, (235, 128, 128, 0)), (2, BITS4, True, (81, 240, 90, 0)), (3, BITS4, False, (144, 32, 48, 0)),
            (4, BITS4, True, (41, 112, 240, 128)), (5, BITS4, False, (208, 144, 16, 64)), (6, BITS4, True, (0, 0, 0, 0))]
    eight = [(n, BITS8, True, (16 + n, 64 + n % 128, 200 - n % 128, n % 200)) for n in range(200, 232)]
    colors0 = default_colors(BITS4)
    for entry, _, _, value in four:
        colors0[entry] = bt601(value)
    colors1 = default_colors(BITS2)
    colors2 = default_colors(BITS8)
    for entry, _, _, value in eight:
        colors2[entry] = bt601(value)

    picture = stripes(400, 60, [1, 3, 4, 5, 6, 0, 7, 15])
    lines1 = runs_of(720, [1, 0, 3])
    picture8 = [[200 + (x // 9) % 32 if y < 24 else (x + y * 7) % 256 for x in range(280)] for y in range(40)]
    p0, p1, p2 = draw(filled(r0), picture, 0, 0), draw(filled(r1), lines1, 0, 4), draw(filled(r2), picture8, 10, 5)
    state = {0: (p0, colors0), 1: (p1, colors1), 2: (p2, colors2)}

    def first(page_state, time_out=10):
        return [page(page_state, [(0, 160, 480)], time_out), region(0, r0, objects=[(1, 0, 0)]), region(1, r1, objects=[(2, 0, 4)]),
                region(2, r2, objects=[(3, 10, 5)]), clut(0, four), coded_object(1, field(split(picture)[0], BITS4), field(split(picture)[1], BITS4))]

    second = coded_object(2, field(split(lines1)[0], BITS2), field(split(lines1)[1], BITS2))
    third = coded_object(3, field(split(picture8)[0], BITS8), field(split(picture8)[1], BITS8), page_id=2)
    write_dvb("dvb-sd", (720, 576), None, [
        (0, first(MODE_CHANGE) + [second, clut(2, eight, page_id=2), third], (10, [(0, 160, 480)]), state),
        (2, [page(NORMAL_CASE, [(1, 0, 40), (0, 160, 480)])], (10, [(1, 0, 40), (0, 160, 480)]), state),
        (4, [page(NORMAL_CASE, [(2, 200, 300)])], (10, [(2, 200, 300)]), state),
        (6, [page(NORMAL_CASE, [])], (10, []), state),
        # A time-out takes this one away, and two sets that send it again give one subtitle.
        (7, [page(NORMAL_CASE, [(0, 160, 480)], 2)], (2, [(0, 160, 480)]), state),
        (12, first(ACQUIRE), (10, [(0, 160, 480)]), state),
        (13, first(ACQUIRE), (10, [(0, 160, 480)]), state),
    ], 0x10)


def dvb_hd():
    window = (100, 600, 1720, 480)
    r0 = {"width": 800, "height": 50, "depth": BITS4, "clut": 0, "fill": 4}
    r1 = {"width": 600, "height": 40, "depth": BITS8, "clut": 1, "fill": 0}
    r2 = {"width": 256, "height": 48, "depth": BITS8, "clut": 2, "fill": 0}

    # 2-bit codes through a map into the 4-bit table, entry 1 leaving the background, the top field repeated.
    two = [[(x // 30 + y // 4) % 4 for x in range(700)] for y in range(0, 40, 2)]
    map24 = [0, 1, 9, 14]
    mapped = [[map24[v] for v in line] for line in two for _ in range(2)]
    p0 = draw(filled(r0), mapped, 20, 5, skip_one=True)
    first = coded_object(1, field(two, BITS2, b"\x20" + bytes([map24[0] << 4 | map24[1], map24[2] << 4 | map24[3]])), non_modifying=True)

    # Both narrower code sizes through maps into the default 8-bit table, whose blocks all show.
    map28, map48 = [0x00, 0x47, 0x9C, 0xEE], [0, 7, 9, 0x1F, 0x28, 0x3A, 0x45, 0x6B, 0x80, 0x97, 0xA2, 0xB5, 0xC8, 0xDD, 0xE1, 0xFF]
    narrow = [[(x // 25) % 4 for x in range(400)] for _ in range(20)]
    wide = [[(x // 12) % 16 for x in range(192)] for _ in range(20)]
    top, bottom = [[map28[v] for v in line] for line in narrow], [[map48[v] for v in line] for line in wide]
    p1 = filled(r1)
    for i in range(20):
        p1 = draw(p1, [top[i]], 0, 2 * i)
        p1 = draw(p1, [bottom[i]], 0, 2 * i + 1)
    second = coded_object(2, field(narrow, BITS2, b"\x21" + bytes(map28)), field(wide, BITS4, b"\x22" + bytes(map48)))

    # A progressive object with every entry of the default 8-bit table and every PNG filter.
    all_entries = [[(x + 3 * y) % 256 for x in range(256)] for y in range(48)]
    p2 = [list(line) for line in all_entries]
    eight = default_colors(BITS8)
    state = {0: (p0, default_colors(BITS4)), 1: (p1, eight), 2: (p2, eight)}
    head = display_definition(1920, 1080, window)
    write_dvb("dvb-hd", (1920, 1080), window, [
        (0, [head, page(MODE_CHANGE, [(0, 40, 100), (1, 40, 200)]), region(0, r0, objects=[(1, 20, 5)]),
             region(1, r1, objects=[(2, 0, 0)]), region(2, r2, objects=[(3, 0, 0)]), first, second], (10, [(0, 40, 100), (1, 40, 200)]), state),
        (3, [head, page(NORMAL_CASE, [(2, 1600, 440)]), progressive_object(3, all_entries)], (10, [(2, 1600, 440)]), state),
        (5, [head, page(NORMAL_CASE, [])], (10, []), state),
    ], 0x16)


def dvb_uhd():
    """Stripes of entries 1, 2, 3 and 0, with their colours for SDR video and, alternatively, for PQ and HLG video."""
    r = {"width": 64, "height": 32, "depth": BITS8, "clut": 0, "fill": 0}
    picture = [[(x // 16 + 1) % 4 for x in range(64)] for _ in range(32)]
    standard = [(1, BITS8, True, (235, 128, 128, 0)), (2, BITS8, True, (81, 240, 90, 0)), (3, BITS8, True, (145, 34, 54, 128))]
    colors = default_colors(BITS8)
    for entry, _, _, value in standard:
        colors[entry] = bt601(value)
    pq = [(0, 0, 0, 0), (573, 512, 512, 0), (400, 380, 700, 0), (500, 600, 450, 512)]
    hlg = [(0, 0, 0, 0), (180, 128, 128, 0), (100, 100, 200, 0), (120, 150, 110, 128)]
    state = {0: (draw(filled(r), picture, 0, 0), colors)}
    write_dvb("dvb-uhd", (3840, 2160), None, [
        (0, [display_definition(3840, 2160), page(MODE_CHANGE, [(0, 100, 200)]), region(0, r, objects=[(1, 0, 0)]),
             clut(0, standard), alternative_clut(0, 10, 2, pq), alternative_clut(0, 8, 3, hlg), progressive_object(1, picture)],
         (10, [(0, 100, 200)]), state),
        (2, [display_definition(3840, 2160), page(NORMAL_CASE, [])], (10, []), state),
    ], 0x16)


def main():
    os.makedirs(OUT, exist_ok=True)
    write_pair("dvd-pal", (720, 576), BASIC)
    write_pair("dvd-colcon", (720, 576), CHANGES)
    write_pair("dvd-ntsc", (720, 480), [("en", [subtitle(400, 180, 400, box(360, 48))])])
    write_sup("pgs-1080p", (1920, 1080), pgs_sets())
    write_sup("pgs-sd", (720, 576), [
        display_set(1000, EPOCH, [(0, 0, 160, 480, False, None)], [(0, 160, 480, 400, 60)], {0: COLORS}, {0: panel(400, 60)}),
        display_set(3000, windows=[(0, 160, 480, 400, 60)]),
    ])
    dvb_sd()
    dvb_hd()
    dvb_uhd()
    ffmpeg = ["ffmpeg", "-y", "-v", "error", "-fflags", "+bitexact"]
    for name, extension in (("dvd-pal", ".idx"), ("dvd-colcon", ".idx"), ("pgs-1080p", ".sup"), ("dvb-sd", ".ts"), ("dvb-hd", ".ts"), ("dvb-uhd", ".ts")):
        # A .sup file's first subtitle is not at time 0; keep its times.
        subprocess.run(ffmpeg + ["-copyts", "-i", os.path.join(OUT, name + extension), "-map", "0", "-c", "copy", "-flags", "+bitexact",
                                 os.path.join(OUT, name + ".mkv")], check=True)


if __name__ == "__main__":
    main()

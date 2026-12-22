"""Makes the picture subtitle fixtures in tests/video/corpus/subtitles/pictures: DVD subpictures as VobSub .idx + .sub pairs
and Blu-ray presentation graphics as .sup files, built byte by byte here, and some of each in Matroska too, remuxed by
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
    ffmpeg = ["ffmpeg", "-y", "-v", "error", "-fflags", "+bitexact"]
    for name, extension in (("dvd-pal", ".idx"), ("dvd-colcon", ".idx"), ("pgs-1080p", ".sup")):
        # A .sup file's first subtitle is not at time 0; keep its times.
        subprocess.run(ffmpeg + ["-copyts", "-i", os.path.join(OUT, name + extension), "-map", "0", "-c", "copy", "-flags", "+bitexact",
                                 os.path.join(OUT, name + ".mkv")], check=True)


if __name__ == "__main__":
    main()

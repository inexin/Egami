"""Makes the classic QuickTime test fixtures in tests/video/corpus/quicktime: short .mov files from synthetic sources (lavfi
testsrc2 and sine) in each codec and depth FFmpeg can write, each with a JSON file of what FFmpeg decodes from it. FFmpeg
runs only as a black-box tool; its source is never read.

Usage, from the repo root, with ffmpeg and ffprobe on the PATH:
  python tools/video/make-quicktime-fixtures.py              # everything
  python tools/video/make-quicktime-fixtures.py rpza.mov     # only the clips named (the cmov and rmra files are left alone)

clip.mov.json holds, for video, the FourCC, depth and color table id of the sample description, the indices of the sync
frames and a SHA-256 of every decoded frame in pix_fmt: FFmpeg's own output format, or rgb24 where that is pal8. For audio it
holds the sound description version and a SHA-256 of the whole decoded stream as 16-bit little-endian PCM.

FFmpeg cannot write 1 to 4 bit Animation, 2 and 4 bit raw RGB, Planar RGB, MACE or a YVU9 it can read back; the tests build
those by hand. The script itself builds the two container features FFmpeg cannot write, from the QuickTime File Format
specification (2001-03-01), "Movie Atoms":
  cmov.mov           av.mov with its movie atom compressed (cmov, dcom 'zlib', cmvd). FFmpeg decodes it back as a check.
  rmra.mov           a movie atom holding only a reference movie atom with three URL alternatives.
  rmra-fallback.mov  av.mov with a reference movie atom added: one self-contained alternative and one URL.
"""
import hashlib
import json
import os
import shutil
import struct
import subprocess
import sys
import zlib

OUT = os.path.join("tests", "video", "corpus", "quicktime")
COMMON = ["-y", "-v", "error", "-nostdin"]
EXACT = ["-threads", "1", "-flags", "+bitexact", "-fflags", "+bitexact"]
LIMIT = 100_000
# Alpha that varies across the picture, so a lost or constant alpha shows.
ALPHA = ",format=rgba,geq=r='r(X,Y)':g='g(X,Y)':b='b(X,Y)':a='X*4'"


def video(codec, pix_fmt, size="64x48", frames=10, extra=(), source=""):
    return ["-f", "lavfi", "-i", f"testsrc2=size={size}:rate=10{source}", "-frames:v", str(frames),
            "-c:v", codec, "-pix_fmt", pix_fmt, "-g", "5", *extra]


def audio(rate, channels):
    tones = "|".join(f"0.5*sin(2*PI*{440 * (c + 1)}*t)" for c in range(channels))
    return ["-f", "lavfi", "-i", f"aevalsrc={tones}:s={rate}:d=0.25", "-c:a", "adpcm_ima_qt"]


# name: ffmpeg arguments before the output. Raw clips are five frames, to stay under the size limit.
CLIPS = {
    "rle-16.mov": video("qtrle", "rgb555be"),
    "rle-24.mov": video("qtrle", "rgb24"),
    "rle-24-odd.mov": video("qtrle", "rgb24", size="61x45"),
    "rle-32.mov": video("qtrle", "argb", source=ALPHA),
    "rle-gray.mov": video("qtrle", "gray"),
    "rpza.mov": video("rpza", "rgb555le"),
    "rpza-odd.mov": video("rpza", "rgb555le", size="61x45"),
    "smc.mov": video("smc", "pal8"),
    "smc-odd.mov": video("smc", "pal8", size="61x45"),
    "cvid.mov": video("cinepak", "rgb24"),
    "cvid-gray.mov": video("cinepak", "gray"),
    "png-1.mov": video("png", "monob"),
    "png-8.mov": video("png", "pal8"),
    "png-gray.mov": video("png", "gray"),
    "png-24.mov": video("png", "rgb24"),
    "png-32.mov": video("png", "rgba", source=ALPHA),
    "raw-1.mov": video("rawvideo", "monob", size="61x45", frames=5),
    "raw-8.mov": video("rawvideo", "pal8", size="61x45", frames=5),
    "raw-gray.mov": video("rawvideo", "gray", size="61x45", frames=5),
    "raw-16.mov": video("rawvideo", "rgb555be", size="61x45", frames=5),
    "raw-24.mov": video("rawvideo", "rgb24", size="61x45", frames=5),
    "raw-32.mov": video("rawvideo", "argb", frames=5, source=ALPHA),
    "yuv2.mov": video("rawvideo", "yuyv422", frames=5, extra=["-tag:v", "yuv2"]),
    "ima4-mono.mov": audio(22050, 1),
    "ima4-stereo.mov": audio(44100, 2),
    # Video and audio together: the movie the cmov and rmra files are made from.
    "av.mov": ["-f", "lavfi", "-i", "testsrc2=size=64x48:rate=10:duration=1",
               "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=22050:duration=1",
               "-c:v", "qtrle", "-pix_fmt", "rgb24", "-g", "5", "-c:a", "adpcm_ima_qt"],
}

# (url, quality, data rate in bits per second), deliberately not in quality order.
ALTERNATIVES = [("rle-24.mov", 100, 56_000), ("cvid.mov", 500, 1_500_000), ("png-24.mov", 300, 256_000)]


def run(args):
    return subprocess.run(args, check=True, capture_output=True).stdout


def atom(kind, payload):
    return struct.pack(">I4s", 8 + len(payload), kind) + payload


def atoms(data, start=0, end=None):
    """The atoms in data[start:end] as (type, offset, size), 32-bit sizes only (all these small files need)."""
    end = len(data) if end is None else end
    while start + 8 <= end:
        size, kind = struct.unpack_from(">I4s", data, start)
        if size < 8 or start + size > end:
            sys.exit(f"bad atom {kind} at {start}")
        yield kind, start, size
        start += size


def descriptions(data):
    """The first sample description of each track, by handler type."""
    found = {}

    def walk(start, end, handler):
        for kind, at, size in atoms(data, start, end):
            if kind in (b"moov", b"mdia", b"minf", b"stbl"):
                walk(at + 8, at + size, handler)
            elif kind == b"cmov":
                packed = next(data[a + 12:a + n] for k, a, n in atoms(data, at + 8, at + size) if k == b"cmvd")
                found.update(descriptions(zlib.decompress(packed)))
            elif kind == b"trak":
                walk(at + 8, at + size, [None])
            elif kind == b"hdlr" and data[at + 12:at + 16] == b"mhlr":
                handler[0] = data[at + 16:at + 20].decode("latin-1")
            elif kind == b"stsd":
                found[handler[0]] = data[at + 16:at + size]

    walk(0, len(data), [None])
    return found


def frame_size(pix_fmt, width, height):
    if pix_fmt == "monob":
        return (width + 7) // 8 * height
    bytes_per_pixel = {"rgb24": 3, "rgb555le": 2, "rgb555be": 2, "argb": 4, "rgba": 4, "gray": 1, "yuyv422": 2}[pix_fmt]
    return width * height * bytes_per_pixel


def decoded(path):
    """What FFmpeg decodes from path."""
    probe = json.loads(run(["ffprobe", "-v", "error", "-show_streams", "-show_packets", "-of", "json", path]))
    with open(path, "rb") as f:
        entries = descriptions(f.read())
    result = {}
    for stream in probe["streams"]:
        index = stream["index"]
        if stream["codec_type"] == "video":
            entry = entries["vide"]
            depth, clut = struct.unpack_from(">Hh", entry, 82)
            width, height = stream["width"], stream["height"]
            pix_fmt = "rgb24" if stream["pix_fmt"] == "pal8" else stream["pix_fmt"]
            raw = run(["ffmpeg", *COMMON, "-i", path, "-map", f"0:{index}", "-fps_mode", "passthrough",
                       "-f", "rawvideo", "-pix_fmt", pix_fmt, "-"])
            step = frame_size(pix_fmt, width, height)
            packets = [p for p in probe["packets"] if p["stream_index"] == index]
            if len(raw) != step * len(packets):
                sys.exit(f"{path}: {len(raw)} bytes for {len(packets)} frames of {step}")
            result["video"] = {
                "fourcc": entry[4:8].decode("latin-1"), "width": width, "height": height, "depth": depth, "clut": clut,
                "pix_fmt": pix_fmt, "keys": [i for i, p in enumerate(packets) if "K" in p["flags"]],
                "frames": [hashlib.sha256(raw[i:i + step]).hexdigest() for i in range(0, len(raw), step)]}
        else:
            entry = entries["soun"]
            raw = run(["ffmpeg", *COMMON, "-i", path, "-map", f"0:{index}", "-f", "s16le", "-c:a", "pcm_s16le", "-"])
            channels = stream["channels"]
            result["audio"] = {
                "fourcc": entry[4:8].decode("latin-1"), "version": struct.unpack_from(">H", entry, 16)[0],
                "rate": int(stream["sample_rate"]), "channels": channels, "samples": len(raw) // (2 * channels),
                "pcm_sha256": hashlib.sha256(raw).hexdigest()}
    return result


def write_json(name, data):
    version = run(["ffmpeg", "-version"]).decode().splitlines()[0]
    with open(os.path.join(OUT, name + ".json"), "w", encoding="utf-8", newline="\n") as f:
        f.write(json.dumps({"ffmpeg": version, **data}, indent=1) + "\n")


def save(name, data):
    if len(data) >= LIMIT:
        sys.exit(f"{name}: {len(data)} bytes, over the limit of {LIMIT}")
    with open(os.path.join(OUT, name), "wb") as f:
        f.write(data)


def reference(url, quality, rate, self_contained=False):
    location = url.encode("ascii") + b"\0"
    return atom(b"rmda",
                atom(b"rdrf", struct.pack(">I4sI", int(self_contained), b"url ", len(location)) + location)
                + atom(b"rmdr", struct.pack(">II", 0, rate))
                + atom(b"rmqu", struct.pack(">I", quality)))


def container_files():
    with open(os.path.join(OUT, "av.mov"), "rb") as f:
        data = f.read()
    top = {kind: (at, size) for kind, at, size in atoms(data)}
    at, size = top[b"moov"]
    # Sample offsets are file offsets: they stay right only while the movie atom comes after the media.
    if at < top[b"mdat"][0] or at + size != len(data):
        sys.exit("av.mov: expected the movie atom last")
    head, movie = data[:at], data[at:]

    compressed = atom(b"cmov", atom(b"dcom", b"zlib")
                      + atom(b"cmvd", struct.pack(">I", len(movie)) + zlib.compress(movie, 9)))
    save("cmov.mov", head + atom(b"moov", compressed))
    plain, packed = decoded(os.path.join(OUT, "av.mov")), decoded(os.path.join(OUT, "cmov.mov"))
    if plain != packed:
        sys.exit("cmov.mov: FFmpeg decodes it differently from av.mov")
    write_json("cmov.mov", {"same_as": "av.mov"})

    only = atom(b"rmra", b"".join(reference(*a) for a in ALTERNATIVES))
    save("rmra.mov", atom(b"ftyp", b"qt  " + struct.pack(">I", 0x200) + b"qt  ") + atom(b"moov", only))
    best_first = sorted(ALTERNATIVES, key=lambda a: -a[1])
    write_json("rmra.mov", {"alternatives": [{"url": u, "quality": q, "data_rate": r} for u, q, r in best_first]})

    both = atom(b"rmra", reference("av.mov", 500, 1_500_000, self_contained=True) + reference("rle-24.mov", 100, 56_000))
    save("rmra-fallback.mov", head + atom(b"moov", movie[8:] + both))
    write_json("rmra-fallback.mov", {"same_as": "av.mov"})


def main():
    if shutil.which("ffmpeg") is None or shutil.which("ffprobe") is None:
        sys.exit("ffmpeg and ffprobe must be on the PATH")
    os.makedirs(OUT, exist_ok=True)
    named = sys.argv[1:]
    for name in named or list(CLIPS):
        out = os.path.join(OUT, name)
        run(["ffmpeg", *COMMON, *CLIPS[name], *EXACT, out])
        size = os.path.getsize(out)
        if size >= LIMIT:
            sys.exit(f"{name}: {size} bytes, over the limit of {LIMIT}")
        write_json(name, decoded(out))
        print(f"{name}: {size} bytes")
    if not named:
        container_files()


if __name__ == "__main__":
    main()

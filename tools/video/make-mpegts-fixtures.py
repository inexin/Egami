"""Makes the MPEG-TS test fixtures in tests/video/corpus/mpegts: short .ts and .m2ts files from synthetic sources (lavfi
testsrc2 and sine), each with a JSON dump of its packets as ffprobe reports them, and MP4 copies of the same streams for the
decode tests. FFmpeg runs only as a black-box tool; its source is never read.

Usage, from the repo root, with ffmpeg and ffprobe on the PATH:
  python tools/video/make-mpegts-fixtures.py

Each clip.ts gets clip.ts.json: the program's streams (the PID, ffprobe's codec name, the PES stream type) and every packet
of them in file order: the stream index, pts and dts in 90 kHz ticks as the file holds them (before Egami moves them to start
at zero), the keyframe flag and a SHA-256 of the data. For AAC the hash is of the raw frame without its ADTS header, taken
from an MP4 copy of the stream, as Egami gives AAC packets the way MP4 stores them.
"""
import json
import os
import shutil
import subprocess
import sys

OUT = os.path.join("tests", "video", "corpus", "mpegts")
V = "-f lavfi -i testsrc2=size=160x120:rate=25:duration=2"
A = "-f lavfi -i sine=frequency=440:sample_rate=48000:duration=2"
X264 = "-c:v libx264 -preset veryfast -crf 32 -g 25 -pix_fmt yuv420p"
X265 = "-c:v libx265 -preset veryfast -crf 34 -g 25 -pix_fmt yuv420p -x265-params log-level=error"
COMMON = "-y -v error -flags +bitexact -fflags +bitexact"

# name: (ffmpeg arguments after the common ones, the output given as {out}; whether to make an MP4 copy for decode tests)
CLIPS = {
    # H.264 with B-frames and AAC LC, the commonest broadcast pair; Norwegian audio for the language descriptor.
    "h264-aac.ts": (f"{V} {A} {X264} -c:a aac -b:a 64k -ac 2 -metadata:s:a:0 language=nor {{out}}", True),
    # The same in 192-byte M2TS packets (a 4-byte arrival stamp before each).
    "h264-aac.m2ts": (f"{V} {A} {X264} -c:a aac -b:a 64k -ac 2 -mpegts_m2ts_mode 1 {{out}}", False),
    # HEVC and AC-3 as ATSC carries it (stream type 0x81).
    "hevc-ac3.ts": (f"{V} {A} {X265} -c:a ac3 -b:a 96k {{out}}", True),
    # AC-3 as DVB carries it: private PES (stream type 0x06) with the AC-3 descriptor, audio only.
    "ac3-dvb.ts": (f"{A} -c:a ac3 -b:a 96k -mpegts_flags system_b {{out}}", False),
    # MPEG-1 Layer II audio only: no video in the program.
    "mp2.ts": (f"{A} -c:a mp2 -b:a 128k {{out}}", False),
    # PTS near 2^33 ticks, so the timestamps wrap a second in.
    "h264-wrap.ts": (f"{V} {A} {X264} -c:a mp2 -b:a 128k -output_ts_offset 95441.8 {{out}}", False),
    # Two programs: 1 has H.264 and AAC, 2 has HEVC and MP2.
    "two-programs.ts": (f"{V} {A} -f lavfi -i testsrc2=size=160x120:rate=25:duration=2 -f lavfi -i sine=frequency=880:sample_rate=48000:duration=2 "
                        f"-map 0:v -map 1:a -map 2:v -map 3:a -c:v:0 libx264 -preset veryfast -crf 32 -g 25 -pix_fmt yuv420p -c:a:0 aac -b:a:0 64k "
                        f"-c:v:1 libx265 -preset veryfast -crf 34 -g 25 -pix_fmt yuv420p -x265-params log-level=error -c:a:1 mp2 -b:a:1 128k "
                        f"-program program_num=1:title=One:st=0:st=1 -program program_num=2:title=Two:st=2:st=3 {{out}}", False),
}


def run(args):
    return subprocess.run(args, check=True, capture_output=True, text=True).stdout


def probe(path):
    return json.loads(run(["ffprobe", "-v", "error", "-show_programs", "-show_streams", "-show_packets", "-show_data_hash", "sha256",
                           "-of", "json", path]))


def hashes(path, stream):
    data = json.loads(run(["ffprobe", "-v", "error", "-select_streams", str(stream), "-show_packets", "-show_data_hash", "sha256",
                           "-of", "json", path]))
    return [p["data_hash"].split(":", 1)[1].lower() for p in data["packets"]]


def dump(name):
    path = os.path.join(OUT, name)
    data = probe(path)
    streams = [{"index": s["index"], "pid": int(s["id"], 16), "codec": s["codec_name"], "type": s["codec_type"],
                **({"language": s["tags"]["language"]} if "language" in s.get("tags", {}) else {})} for s in data["streams"]]
    programs = [{"number": p["program_id"], "streams": [s["index"] for s in p["streams"]]} for p in data.get("programs", [])]
    packets = [{"s": p["stream_index"], "pts": p.get("pts"), "dts": p.get("dts"), "k": "K" in p["flags"], "size": int(p["size"]),
                "sha256": p["data_hash"].split(":", 1)[1].lower()} for p in data["packets"]]

    # AAC: the raw frames as an MP4 copy holds them, in the same order.
    for s in streams:
        if s["codec"] == "aac":
            copy = os.path.join(OUT, f"_aac{s['index']}.m4a")
            run(["ffmpeg", *COMMON.split(), "-i", path, "-map", f"0:{s['index']}", "-c", "copy", copy])
            raw = hashes(copy, 0)
            os.remove(copy)
            mine = [p for p in packets if p["s"] == s["index"]]
            if len(raw) != len(mine):
                sys.exit(f"{name}: {len(mine)} AAC packets in the TS but {len(raw)} in the MP4 copy")
            for p, h in zip(mine, raw):
                p["sha256"] = h
                p["size"] = None

    with open(path + ".json", "w", encoding="utf-8", newline="\n") as f:
        f.write('{"ffmpeg":' + json.dumps(run(["ffmpeg", "-version"]).splitlines()[0]) + ',\n')
        f.write('"programs":' + json.dumps(programs) + ',\n"streams":[\n')
        f.write(",\n".join(json.dumps(s) for s in streams) + '],\n"packets":[\n')
        f.write(",\n".join(json.dumps(p) for p in packets) + "]}\n")


def main():
    if shutil.which("ffmpeg") is None or shutil.which("ffprobe") is None:
        sys.exit("ffmpeg and ffprobe must be on the PATH")
    os.makedirs(OUT, exist_ok=True)
    for name, (args, mp4) in CLIPS.items():
        out = os.path.join(OUT, name)
        run(["ffmpeg", *COMMON.split(), *[out if a == "{out}" else a for a in args.split()]])
        if mp4:
            run(["ffmpeg", *COMMON.split(), "-i", out, "-map", "0", "-c", "copy", os.path.splitext(out)[0] + ".mp4"])
        dump(name)
        print(f"{name}: {os.path.getsize(out)} bytes")

    # Fuzz seeds: each clip's first packets, which hold the tables, the first headers and a few frames.
    seeds = os.path.join("tests", "video", "fuzz-seeds", "ts")
    os.makedirs(seeds, exist_ok=True)
    for name in CLIPS:
        size = 192 if name.endswith(".m2ts") else 188
        with open(os.path.join(OUT, name), "rb") as f:
            data = f.read(40 * size)
        with open(os.path.join(seeds, name), "wb") as f:
            f.write(data)


if __name__ == "__main__":
    main()

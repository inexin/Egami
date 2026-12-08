"""Makes the HLS test fixtures in tests/video/corpus/hls: short playlists and their segments from synthetic sources (lavfi
testsrc2 and sine), each with a JSON dump of the packets ffprobe reads through FFmpeg's hls demuxer. FFmpeg runs only as a
black-box tool; its source is never read. The packed audio fixture is cut by this script from an ADTS file FFmpeg writes, each
segment given the ID3 PRIV timestamp draft-pantos-hls-rfc8216bis section 3.4 describes.

Usage, from the repo root, with ffmpeg and ffprobe on the PATH:
  python tools/video/make-hls-fixtures.py [fixture ...]

Naming fixtures remakes only those; the fuzz seeds are remade from all of them either way.

Each fixture is a folder holding a playlist the tests open (index.m3u8, or master.m3u8 for the multivariant one) and the
fixture's name.json beside the folders. The JSON has one entry per media playlist read ("lanes"): its streams (ffprobe's codec
name and type) and every packet in file order: the stream index, pts and dts in the stream's time base as the files hold them
(before Egami moves them to start at zero), the time base, the keyframe flag and a SHA-256 of the data. For AAC the hash is of
the raw frame without its ADTS header, taken from an MP4 copy of the stream, as Egami gives AAC packets the way MP4 stores them.
"""
import json
import os
import shutil
import struct
import subprocess
import sys

OUT = os.path.join("tests", "video", "corpus", "hls")
V = "-f lavfi -i testsrc2=size=160x120:rate=25:duration=3"
A = "-f lavfi -i sine=frequency=440:sample_rate=48000:duration=3"
X264 = "-c:v libx264 -preset veryfast -crf 32 -g 25 -pix_fmt yuv420p"
AAC = "-c:a aac -b:a 64k -ac 2"
COMMON = "-y -v error -flags +bitexact -fflags +bitexact"
HLS = "-f hls -hls_time 1 -hls_playlist_type vod"
KEY = bytes(range(16))

# name: (ffmpeg arguments after the common ones, run in the fixture's folder; the playlist the tests open; its lanes)
CLIPS = {
    # H.264 with B-frames and AAC LC in MPEG-TS segments of a second.
    "ts": (f"{V} {A} {X264} {AAC} {HLS} -hls_segment_filename seg%d.ts index.m3u8", "index.m3u8", ["index.m3u8"]),
    # Ten one-second TS segments, which the tests serve over a fake HTTP server as a live playlist whose window slides.
    "live": (V.replace("duration=3", "duration=10") + " " + A.replace("duration=3", "duration=10") + f" {X264} {AAC} {HLS} -hls_segment_filename seg%d.ts index.m3u8",
             "index.m3u8", ["index.m3u8"]),
    # The same in fragmented MP4, with an EXT-X-MAP init section.
    "fmp4": (f"{V} {A} {X264} {AAC} {HLS} -hls_segment_type fmp4 -hls_fmp4_init_filename init.mp4 -hls_segment_filename seg%d.m4s index.m3u8",
             "index.m3u8", ["index.m3u8"]),
    # One TS file, its segments byte ranges of it.
    "single-ts": (f"{V} {A} {X264} {AAC} {HLS} -hls_flags single_file index.m3u8", "index.m3u8", ["index.m3u8"]),
    # One fragmented MP4 file: the init section and the segments byte ranges of it.
    "single-fmp4": (f"{V} {A} {X264} {AAC} {HLS} -hls_segment_type fmp4 -hls_flags single_file index.m3u8", "index.m3u8", ["index.m3u8"]),
    # AES-128 encrypted TS segments, the IV taken from the media sequence number.
    "aes": (f"{V} {A} {X264} {AAC} {HLS} -hls_key_info_file keyinfo.txt -hls_segment_filename seg%d.ts index.m3u8", "index.m3u8", ["index.m3u8"]),
    # MP3 segments from the segment muxer: packed audio without an ID3 timestamp.
    "packed-mp3": (f"{A} -c:a libmp3lame -b:a 64k -f segment -segment_time 1 -segment_list index.m3u8 -segment_list_type m3u8 seg%d.mp3",
                   "index.m3u8", ["index.m3u8"]),
    # Two variant streams, an alternate audio rendition and WebVTT subtitles.
    "master": ("-f lavfi -i testsrc2=size=320x240:rate=25:duration=3 " + A + " -i subs.srt "
               "-filter_complex [0:v]split=2[a][b];[b]scale=160:120[b2] -map [a] -map [b2] -map 1:a -map 2:s "
               "-c:v libx264 -preset veryfast -g 25 -pix_fmt yuv420p -b:v:0 300k -b:v:1 100k -c:a aac -b:a 64k -c:s webvtt "
               f"{HLS} -master_pl_name master.m3u8 "
               "-var_stream_map v:0,s:0,agroup:aud,sgroup:sub,name:hi_v:1,agroup:aud,name:lo_a:0,agroup:aud,default:yes,language:nor,name:audio "
               "-hls_segment_filename %v/seg%d.ts %v/index.m3u8",
               "master.m3u8", ["hi/index.m3u8", "audio/index.m3u8", "hi/index_vtt.m3u8"]),
}

SRT = "1\n00:00:00,500 --> 00:00:01,500\nHello\n\n2\n00:00:01,800 --> 00:00:02,600\nWorld\n"


def run(args, cwd=None):
    return subprocess.run(args, check=True, capture_output=True, text=True, cwd=cwd).stdout


def ffprobe(path, *extra):
    return json.loads(run(["ffprobe", "-v", "error", "-allowed_extensions", "ALL", "-protocol_whitelist", "file,crypto,data",
                           *extra, "-of", "json", path]))


def lane(folder, playlist):
    path = os.path.join(folder, playlist)
    data = ffprobe(path, "-show_streams", "-show_packets", "-show_data_hash", "sha256")
    streams = [{"index": s["index"], "codec": s["codec_name"], "type": s["codec_type"], "time_base": s["time_base"]} for s in data["streams"]]
    packets = [{"s": p["stream_index"], "pts": p.get("pts"), "dts": p.get("dts"), "k": "K" in p["flags"], "size": int(p["size"]),
                "sha256": p["data_hash"].split(":", 1)[1].lower()} for p in data["packets"]]

    # AAC in TS or packed audio: the raw frames as an MP4 copy holds them, in the same order.
    for s in streams:
        mine = [p for p in packets if p["s"] == s["index"]]
        if s["codec"] != "aac" or not mine:
            continue
        copy = os.path.join(folder, f"_aac{s['index']}.m4a")
        run(["ffmpeg", *COMMON.split(), "-allowed_extensions", "ALL", "-protocol_whitelist", "file,crypto,data", "-i", path,
             "-map", f"0:{s['index']}", "-c", "copy", copy])
        raw = ffprobe(copy, "-select_streams", "0", "-show_packets", "-show_data_hash", "sha256")["packets"]
        os.remove(copy)
        if len(raw) != len(mine):
            sys.exit(f"{path}: {len(mine)} AAC packets in the playlist but {len(raw)} in the MP4 copy")
        for p, r in zip(mine, raw):
            p["sha256"] = r["data_hash"].split(":", 1)[1].lower()
            p["size"] = int(r["size"])
    # FFmpeg's hls demuxer (8.1) gives the second AAC frame of an audio-only TS rendition the first one's pts, and runs a frame
    # behind after it, and it reads WebVTT segments as one file, so each segment's last cue ends with the next one's WEBVTT
    # line. ffprobe on the segments themselves does neither: for a stream that repeats a pts, and for subtitles, take theirs.
    for s in streams:
        mine = [p for p in packets if p["s"] == s["index"]]
        if s["type"] != "subtitle" and all(a["pts"] != b["pts"] for a, b in zip(mine, mine[1:])):
            continue
        own = []
        with open(path, encoding="utf-8") as f:
            for line in f:
                line = line.strip()
                if line and not line.startswith("#"):
                    seg = ffprobe(os.path.join(os.path.dirname(path), line), "-show_streams", "-show_packets", "-show_data_hash", "sha256")
                    index = next(x["index"] for x in seg["streams"] if x["codec_type"] == s["type"])
                    own += [x for x in seg["packets"] if x["stream_index"] == index]
        if len(own) != len(mine):
            sys.exit(f"{path}: {len(mine)} packets of stream {s['index']} in the playlist but {len(own)} in its segments")
        for p, x in zip(mine, own):
            p["pts"], p["dts"] = x.get("pts"), x.get("dts")
            if s["type"] == "subtitle":
                p["size"], p["sha256"] = int(x["size"]), x["data_hash"].split(":", 1)[1].lower()
        s["pts_from_segments"] = True
    return {"playlist": playlist, "streams": streams, "packets": packets}


def id3_priv(pts):
    """An ID3v2.4 tag with the PRIV frame com.apple.streaming.transportStreamTimestamp: a 33-bit, 90 kHz time."""
    body = b"com.apple.streaming.transportStreamTimestamp\0" + struct.pack(">Q", pts & ((1 << 33) - 1))
    frame = b"PRIV" + syncsafe(len(body)) + b"\0\0" + body
    return b"ID3\x04\x00\x00" + syncsafe(len(frame)) + frame


def syncsafe(n):
    return bytes([(n >> 21) & 0x7F, (n >> 14) & 0x7F, (n >> 7) & 0x7F, n & 0x7F])


def packed_aac(folder):
    """AAC in ADTS cut into one-second segments, each with its ID3 timestamp; the first sample at 1.4 s as FFmpeg's TS writer starts."""
    adts = os.path.join(folder, "_all.aac")
    run(["ffmpeg", *COMMON.split(), *A.split(), *AAC.split(), adts])
    with open(adts, "rb") as f:
        data = f.read()
    os.remove(adts)
    frames = []
    at = 0
    while at + 7 <= len(data):
        if data[at] != 0xFF or (data[at + 1] & 0xF6) != 0xF0:
            sys.exit("packed-aac: lost ADTS sync")
        length = ((data[at + 3] & 3) << 11) | (data[at + 4] << 3) | (data[at + 5] >> 5)
        frames.append(data[at:at + length])
        at += length
    per = 47  # 47 frames of 1024 samples at 48 kHz: just over a second
    lines = ["#EXTM3U", "#EXT-X-VERSION:3", "#EXT-X-TARGETDURATION:1", "#EXT-X-MEDIA-SEQUENCE:0", "#EXT-X-PLAYLIST-TYPE:VOD"]
    for n, first in enumerate(range(0, len(frames), per)):
        chunk = frames[first:first + per]
        pts = 126000 + first * 1024 * 90000 // 48000
        with open(os.path.join(folder, f"seg{n}.aac"), "wb") as f:
            f.write(id3_priv(pts) + b"".join(chunk))
        lines += [f"#EXTINF:{len(chunk) * 1024 / 48000:.6f},", f"seg{n}.aac"]
    lines.append("#EXT-X-ENDLIST")
    with open(os.path.join(folder, "index.m3u8"), "w", encoding="utf-8", newline="\n") as f:
        f.write("\n".join(lines) + "\n")


def discontinuity(folder):
    """Two TS clips, the second with timestamps 30 s on, in one playlist with EXT-X-DISCONTINUITY between them."""
    parts = []
    for n, offset in enumerate((0, 30)):
        sub = os.path.join(folder, f"p{n}")
        os.makedirs(sub, exist_ok=True)
        run(["ffmpeg", *COMMON.split(), *V.split(), *A.split(), *X264.split(), *AAC.split(), "-output_ts_offset", str(offset),
             *HLS.split(), "-hls_segment_filename", "seg%d.ts", "index.m3u8"], cwd=sub)
        with open(os.path.join(sub, "index.m3u8"), encoding="utf-8") as f:
            lines = [line.rstrip("\n") for line in f]
        parts.append([line if line.startswith("#") or not line else f"p{n}/{line}" for line in lines if line.startswith("#EXTINF") or line.endswith(".ts")])
    lines = ["#EXTM3U", "#EXT-X-VERSION:3", "#EXT-X-TARGETDURATION:1", "#EXT-X-MEDIA-SEQUENCE:0", "#EXT-X-PLAYLIST-TYPE:VOD"]
    lines += parts[0] + ["#EXT-X-DISCONTINUITY"] + parts[1] + ["#EXT-X-ENDLIST"]
    with open(os.path.join(folder, "index.m3u8"), "w", encoding="utf-8", newline="\n") as f:
        f.write("\n".join(lines) + "\n")
    for n in range(2):
        os.remove(os.path.join(folder, f"p{n}", "index.m3u8"))


def write_json(name, entry):
    with open(os.path.join(OUT, name + ".json"), "w", encoding="utf-8", newline="\n") as f:
        f.write('{"ffmpeg":' + json.dumps(run(["ffmpeg", "-version"]).splitlines()[0]) + ',\n"playlist":' + json.dumps(entry["playlist"]) + ',\n"lanes":[\n')
        lanes = []
        for la in entry["lanes"]:
            lanes.append('{"playlist":' + json.dumps(la["playlist"]) + ',\n"streams":' + json.dumps(la["streams"]) + ',\n"packets":[\n'
                         + ",\n".join(json.dumps(p) for p in la["packets"]) + "]}")
        f.write(",\n".join(lanes) + "]}\n")


def main():
    if shutil.which("ffmpeg") is None or shutil.which("ffprobe") is None:
        sys.exit("ffmpeg and ffprobe must be on the PATH")
    os.makedirs(OUT, exist_ok=True)
    fixtures = dict(CLIPS)
    fixtures["packed-aac"] = (None, "index.m3u8", ["index.m3u8"])
    fixtures["discontinuity"] = (None, "index.m3u8", ["index.m3u8"])
    for name, (args, playlist, lanes) in fixtures.items():
        if len(sys.argv) > 1 and name not in sys.argv[1:]:
            continue
        folder = os.path.join(OUT, name)
        if os.path.isdir(folder):
            shutil.rmtree(folder)
        os.makedirs(folder)
        if name == "aes":
            with open(os.path.join(folder, "key.bin"), "wb") as f:
                f.write(KEY)
            with open(os.path.join(folder, "keyinfo.txt"), "w", encoding="utf-8", newline="\n") as f:
                f.write("key.bin\nkey.bin\n")
        if name == "master":
            with open(os.path.join(folder, "subs.srt"), "w", encoding="utf-8", newline="\n") as f:
                f.write(SRT)
        if name == "packed-aac":
            packed_aac(folder)
        elif name == "discontinuity":
            discontinuity(folder)
        else:
            # The variant stream map's groups are separated by spaces, written here as underscores to survive the split.
            parts = [a.replace("_v:", " v:").replace("_a:", " a:") if a.startswith("v:0,") else a for a in args.split()]
            run(["ffmpeg", *COMMON.split(), *parts], cwd=folder)
        for extra in ("keyinfo.txt", "subs.srt"):
            if os.path.exists(os.path.join(folder, extra)):
                os.remove(os.path.join(folder, extra))
        write_json(name, {"playlist": f"{name}/{playlist}", "lanes": [lane(folder, p) for p in lanes]})
        size = sum(os.path.getsize(os.path.join(d, f)) for d, _, fs in os.walk(folder) for f in fs)
        print(f"{name}: {size} bytes")

    # Fuzz seeds for the hls target: the playlist, a zero byte, the media playlist (the first lane's), a zero byte, and the start
    # of the first segment (with the init section of fragmented MP4 before it), which every segment request gets.
    seeds = os.path.join("tests", "video", "fuzz-seeds", "hls")
    if os.path.isdir(seeds):
        shutil.rmtree(seeds)
    os.makedirs(seeds)
    for name, (_, playlist, lanes) in fixtures.items():
        folder = os.path.join(OUT, name)
        with open(os.path.join(folder, playlist), "rb") as f:
            root = f.read()
        with open(os.path.join(folder, lanes[0]), "rb") as f:
            media = f.read()
        segment = next(line for line in media.decode().splitlines() if line and not line.startswith("#"))
        with open(os.path.join(folder, os.path.dirname(lanes[0]), segment), "rb") as f:
            blob = f.read(16384)
        with open(os.path.join(seeds, name), "wb") as f:
            f.write(root + b"\0" + media + b"\0" + blob)

if __name__ == "__main__":
    main()

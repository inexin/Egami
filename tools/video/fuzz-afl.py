"""Runs the AFL++ fuzz targets in Docker, one container per target, on any machine with Docker.

Each container copies the sources it needs from the repository (mounted read-only), publishes tests/Egami.Video.Fuzz,
instruments Egami.Video.dll with SharpFuzz and runs afl-fuzz on the target's seeds for the given time. Findings go to
.cache/video/afl/<target>: crashes in <target>/default/crashes, hangs in <target>/default/hangs. The image is Egami's.

Usage, from the repo root:
  docker build -t egami-fuzz -f tests/Egami.Fuzz/Dockerfile tests/Egami.Fuzz
  python tools/video/fuzz-afl.py 10m ivf webm vp8         run time (10m, 2h) then targets (default: all)
  docker logs -f egami-video-afl-avi              to follow one
The DOTNET_Enable* instruction-set settings in KNOBS pass into the containers (DOTNET_EnableAVX2=0 fuzzes the 128-bit SIMD
paths Arm64 takes).
  dotnet run --project tests/Egami.Video.Fuzz -c Release -- replay avi .cache/video/afl/avi/default/crashes
"""
import os
import subprocess
import sys

SEEDS = {"avi": "tests/video/fuzz-seeds/avi/*", "mkv": "tests/video/fuzz-seeds/mkv/*", "y4m": "tests/video/fuzz-seeds/y4m/*", "mjpeg": "tests/video/fuzz-seeds/mjpeg/*",
         "dvbsub": "tests/video/fuzz-seeds/dvbsub/*", "ivf": "tests/video/fuzz-seeds/ivf/*", "webm": "tests/video/fuzz-seeds/webm/*", "vp8": "tests/video/fuzz-seeds/vp8/*",
         "vp9": "tests/video/fuzz-seeds/vp9/*", "vp9raw": "tests/video/fuzz-seeds/vp9raw/*",
         "h264": "tests/video/fuzz-seeds/h264/*", "h264threads": "tests/video/fuzz-seeds/h264/*", "hevc": "tests/video/fuzz-seeds/hevc/*", "hevcthreads": "tests/video/fuzz-seeds/hevc/*", "vp8threads": "tests/video/fuzz-seeds/vp8/* tests/images/vp8/v0-odd-17x9.ivf tests/images/vp8/v1-odd-33x47.ivf",
         "vp9threads": "tests/video/fuzz-seeds/vp9/*", "av1threads": "tests/video/fuzz-seeds/av1/*",
         "av1": "tests/video/fuzz-seeds/av1/*", "av1raw": "tests/video/fuzz-seeds/av1raw/*", "obu": "tests/video/fuzz-seeds/obu/*",
         "mp4": "tests/video/fuzz-seeds/mp4/*", "mp4mux": "tests/video/fuzz-seeds/mp4/*", "tsmux": "tests/video/fuzz-seeds/ts/*",
         "wav": "tests/video/fuzz-seeds/wav/*", "flac": "tests/video/fuzz-seeds/flac/*",
         "ogg": "tests/video/fuzz-seeds/ogg/*", "aiff": "tests/video/fuzz-seeds/aiff/*", "caf": "tests/video/fuzz-seeds/caf/*",
         "ac3": "tests/video/fuzz-seeds/ac3/*", "adts": "tests/video/fuzz-seeds/adts/*", "ts": "tests/video/fuzz-seeds/ts/*", "demuxasync": "tests/video/fuzz-seeds/avi/* tests/video/fuzz-seeds/mkv/* tests/video/fuzz-seeds/ts/* tests/video/fuzz-seeds/adts/* tests/video/fuzz-seeds/ac3/* tests/video/fuzz-seeds/obu/* tests/video/fuzz-seeds/ivf/* tests/video/fuzz-seeds/y4m/* tests/video/fuzz-seeds/mp4/* tests/video/fuzz-seeds/flac/* tests/video/fuzz-seeds/mp3/*", "muxasync": "tests/video/fuzz-seeds/avi/* tests/video/fuzz-seeds/mkv/* tests/video/fuzz-seeds/adts/* tests/video/fuzz-seeds/ac3/* tests/video/fuzz-seeds/obu/* tests/video/fuzz-seeds/ivf/* tests/video/fuzz-seeds/y4m/* tests/video/fuzz-seeds/mp4/* tests/video/fuzz-seeds/flac/* tests/video/fuzz-seeds/mp3/*", "hls": "tests/video/fuzz-seeds/hls/*", "ac3raw": "tests/video/fuzz-seeds/ac3raw/*", "alac": "tests/video/fuzz-seeds/alac/*", "qtaudio": "tests/video/fuzz-seeds/qtaudio/*",
         "opusraw": "tests/video/fuzz-seeds/opusraw/*",
         "vorbisraw": "tests/video/fuzz-seeds/vorbisraw/*", "vp8enc": "tests/video/fuzz-seeds/vp8enc/*", "mp3": "tests/video/fuzz-seeds/mp3/*",
         "mp3raw": "tests/video/fuzz-seeds/mp3raw/*", "opusenc": "tests/video/fuzz-seeds/opusenc/*",
         "subs": "tests/video/fuzz-seeds/subs/*", "subtrack": "tests/video/fuzz-seeds/subtrack/*",
         "burnin": "tests/video/fuzz-seeds/burnin/* tests/video/fuzz-seeds/subs/*",
         "vobsub": "tests/video/fuzz-seeds/vobsub/*", "pgs": "tests/video/fuzz-seeds/pgs/*",
         "vp9enc": "tests/video/fuzz-seeds/vp9enc/*", "av1enc": "tests/video/fuzz-seeds/av1enc/*", "trim": "tests/video/fuzz-seeds/trim/*",
         "ffv1": "tests/video/fuzz-seeds/ffv1/*", "ffv1raw": "tests/video/fuzz-seeds/ffv1raw/*", "ffv1threads": "tests/video/fuzz-seeds/ffv1/*", "ffv1enc": "tests/video/fuzz-seeds/ffv1enc/*", "h264enc": "tests/video/fuzz-seeds/h264enc/*", "hevcenc": "tests/video/fuzz-seeds/hevcenc/*", "afilters": "tests/video/fuzz-seeds/afilters/*",
         "deinterlace": "tests/video/fuzz-seeds/deinterlace/*",
         "qtraw": "tests/video/fuzz-seeds/qtraw/*"}

# The VP8 decoder itself is in Egami; its own fuzzing (Egami 2.3.5) covers it, and the vp8 target instruments it too.
INSTRUMENT = {"h264": "sharpfuzz /out/Egami.Video.H264.dll", "h264threads": "sharpfuzz /out/Egami.Video.H264.dll", "h264enc": "sharpfuzz /out/Egami.Video.H264.dll", "hevc": "sharpfuzz /out/Egami.Video.Hevc.dll\nsharpfuzz /out/Egami.Heic.dll", "hevcthreads": "sharpfuzz /out/Egami.Video.Hevc.dll\nsharpfuzz /out/Egami.Heic.dll", "hevcenc": "sharpfuzz /out/Egami.Video.Hevc.dll\nsharpfuzz /out/Egami.Heic.dll", "vp8": "sharpfuzz /out/Egami.dll", "vp8threads": "sharpfuzz /out/Egami.dll", "av1": "sharpfuzz /out/Egami.dll", "av1threads": "sharpfuzz /out/Egami.dll",
              "av1raw": "sharpfuzz /out/Egami.dll", "av1enc": "sharpfuzz /out/Egami.dll",
              "trim": "sharpfuzz /out/Egami.dll",
              "burnin": "sharpfuzz /out/Egami.Video.Drawing.dll\nsharpfuzz /out/Egami.Css.dll"}

SCRIPT = """
set -e
mkdir -p /build/tests
cp -r /src/src /build/
cp -r /src/tests/Egami.Video.Fuzz /build/tests/
mkdir -p /build/tests/fonts && cp /src/tests/fonts/*.ttf /build/tests/fonts/
cp /src/Directory.Build.props /src/Directory.Packages.props /src/global.json /build/
cp /src/Directory.Build.targets /build/ 2>/dev/null || true
cp /src/.editorconfig /build/ 2>/dev/null || true
find /build -type d \\( -name bin -o -name obj \\) -prune -exec rm -rf {{}} +
dotnet publish /build/tests/Egami.Video.Fuzz -c Release -o /out -p:TreatWarningsAsErrors=false > /tmp/publish.log
sharpfuzz /out/Egami.Video.dll
{instrument}
mkdir -p /seeds && cp {seeds} /seeds/
afl-fuzz -V {seconds} -i /seeds -o /findings/{target} -t 5000 -m none -- /out/Egami.Video.Fuzz {target}
"""


def seconds(text):
    units = {"s": 1, "m": 60, "h": 3600}
    return int(float(text[:-1]) * units[text[-1]]) if text[-1] in units else int(float(text) * 3600)


KNOBS = ["DOTNET_EnableHWIntrinsic", "DOTNET_EnableAVX512", "DOTNET_EnableAVX512F", "DOTNET_EnableAVX2", "DOTNET_EnableAVX",
         "DOTNET_EnableSSE41", "DOTNET_EnableSSE42"]


def main():
    duration = seconds(sys.argv[1]) if len(sys.argv) > 1 else 600
    targets = sys.argv[2:] or list(SEEDS)
    repo = os.getcwd()
    findings = os.path.join(repo, ".cache", "video", "afl")
    os.makedirs(findings, exist_ok=True)
    for target in targets:
        name = f"egami-video-afl-{target}"
        subprocess.run(["docker", "rm", "-f", name], capture_output=True)
        script = SCRIPT.format(seeds=" ".join("/src/" + p for p in SEEDS[target].split()), seconds=duration, target=target,
                               instrument=INSTRUMENT.get(target, ""))
        runtime = [arg for knob in KNOBS if (value := os.environ.get(knob)) is not None for arg in ("-e", f"{knob}={value}")]
        subprocess.run(["docker", "run", "-d", "--name", name, "-e", "AFL_AUTORESUME=1", *runtime, "-v", f"{repo}:/src:ro",
                        "-v", f"{findings}:/findings", "egami-fuzz", "bash", "-c", script], check=True)
        print(f"Started {name} for {duration} s.")


if __name__ == "__main__":
    main()

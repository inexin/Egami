"""Times DjVuLibre's ddjvu on the DjVu corpus, in the egami-djvuref image, to compare with Egami's one-thread load.

ddjvu runs as a black-box tool (its code is never read). Each file is decoded, every page, 30 times: bilevel files to PBM, colour
and gray ones to PPM, and the CPU time ddjvu takes (user and system, its own and its threads') is measured: its wall-clock time
under Docker includes its decoding threads' waits, which on one CPU are most of it. The CPU time of decoding noise.djvu (a
37 x 23 page) is the process start-up and is taken off. The median per file is printed in ms; DjVuBenchmarks times Egami on the same files.

Usage, from the repo root with Docker running (after python tools/make-djvu-references.py has built the image):
  python tools/djvuref/time-ddjvu.py            # the bilevel benchmark files
  python tools/djvuref/time-ddjvu.py --colour   # every colour and gray file of the corpus
"""
import json
import os
import subprocess
import sys

IMAGE = "egami-djvuref:3.5.28"
INNER = r"""
import json, resource, statistics, subprocess, sys
pages, fmt = json.loads(sys.argv[1]), sys.argv[2]
def cpu():
    usage = resource.getrusage(resource.RUSAGE_CHILDREN)
    return usage.ru_utime + usage.ru_stime
def once(name, count, format):
    start = cpu()
    for page in range(1, count + 1):
        subprocess.run(["ddjvu", f"-format={format}", f"-page={page}", f"/w/tests/images/djvu/{name}", "/tmp/out"], check=True)
    return cpu() - start
startup = statistics.median(once("noise.djvu", 1, "pbm") for _ in range(30))
for name, count in pages.items():
    median = statistics.median(once(name, count, fmt) for _ in range(30))
    print(f"{name}: {(median - startup * count) * 1000:.2f} ms ({count} page(s), start-up {startup * 1000:.2f} ms per page taken off)")
"""


def main():
    root = os.getcwd()
    if "--colour" in sys.argv:
        manifest = json.load(open(os.path.join(root, "tests", "images", "djvu", "manifest.json")))["files"]
        pages = {f"{name}.djvu": entry["pages"] for name, entry in manifest.items()
                 if entry["references"] and entry["references"][0].endswith(".png")}
        fmt = "ppm"
    else:
        pages = {"letter.djvu": 1, "letter-lossy.djvu": 1, "shared.djvu": 3}
        fmt = "pbm"
    subprocess.run(["docker", "run", "--rm", "--cpus=1", "-v", f"{root}:/w:ro", IMAGE, "python3", "-c", INNER, json.dumps(pages), fmt],
                   check=True, env={**os.environ, "MSYS_NO_PATHCONV": "1"})


if __name__ == "__main__":
    sys.exit(main())

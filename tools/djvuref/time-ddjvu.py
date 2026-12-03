"""Times DjVuLibre's ddjvu on the DjVuBenchmarks files, in the egami-djvuref image, to compare with Egami's one-thread load.

ddjvu runs as a black-box tool (its code is never read). Each file is decoded to PBM, every page, 30 times; the time of
decoding noise.djvu (a 37 x 23 page) is the process start-up and is taken off. The median per file is printed in ms.

Usage, from the repo root with Docker running (after python tools/make-djvu-references.py has built the image):
  python tools/djvuref/time-ddjvu.py
"""
import os
import subprocess
import sys

IMAGE = "egami-djvuref:3.5.28"
INNER = r"""
import statistics, subprocess, time
def once(name, pages):
    start = time.perf_counter()
    for page in range(1, pages + 1):
        subprocess.run(["ddjvu", "-format=pbm", f"-page={page}", f"/w/tests/images/djvu/{name}", "/tmp/out.pbm"], check=True)
    return time.perf_counter() - start
pages = {"noise.djvu": 1, "letter.djvu": 1, "letter-lossy.djvu": 1, "shared.djvu": 3}
times = {name: statistics.median(once(name, count) for _ in range(30)) for name, count in pages.items()}
startup = times["noise.djvu"]
for name, count in pages.items():
    if name != "noise.djvu":
        print(f"{name}: {(times[name] - startup * count) * 1000:.2f} ms ({count} page(s), start-up {startup * 1000:.2f} ms per page taken off)")
"""


def main():
    root = os.getcwd()
    subprocess.run(["docker", "run", "--rm", "--cpus=1", "-v", f"{root}:/w:ro", IMAGE, "python3", "-c", INNER],
                   check=True, env={**os.environ, "MSYS_NO_PATHCONV": "1"})


if __name__ == "__main__":
    sys.exit(main())

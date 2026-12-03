"""Builds the DjVu corpus in tests/images/djvu and its references in tests/reference/djvu, in Docker.

The image tools/djvuref/Dockerfile (egami-djvuref:3.5.28) holds DjVuLibre 3.5.28's command-line tools and minidjvu from Debian
trixie; tools/djvuref/djvucorpus.py draws the sources, encodes them and decodes every page with ddjvu (see that script for the
list). DjVuLibre and minidjvu are GPL and only run as tools in the container: their code is never read. tests/images/djvu/
manifest.json records the command lines that made each file, and djvudump's view of it.

Usage, from the repo root with Docker running:
  python tools/make-djvu-references.py
"""
import os
import subprocess

IMAGE = "egami-djvuref:3.5.28"


def main():
    root = os.getcwd()
    subprocess.run(["docker", "build", "-q", "-t", IMAGE, "tools/djvuref"], check=True)
    subprocess.run(["docker", "run", "--rm", "-v", f"{root}:/w", IMAGE, "python3", "/w/tools/djvuref/djvucorpus.py"],
                   check=True, env={**os.environ, "MSYS_NO_PATHCONV": "1"})


if __name__ == "__main__":
    main()

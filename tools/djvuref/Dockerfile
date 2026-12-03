# Reference tools for DjVu (Egami.Formats.Extended): DjVuLibre 3.5.28's encoders (cjb2, c44, cpaldjvu), document tools (djvumake,
# djvm, djvmcvt) and decoder (ddjvu, djvudump), and minidjvu for multi-page files with shared shape dictionaries. Built by
# tools/make-djvu-references.py. DjVuLibre and minidjvu are GPL: they only run here as command-line tools; their code is never read.
FROM debian:trixie-slim
RUN apt-get update \
    && apt-get install -y --no-install-recommends djvulibre-bin=3.5.28-2.2 minidjvu python3 python3-pil \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /work

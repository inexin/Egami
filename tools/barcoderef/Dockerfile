# Reference tools for Egami.Barcodes (Phase 2.11): zint's backend library (BSD-3) makes reference module grids through
# zintdump.c, our own program on zint's public API; zint's GPL frontend and GUI are not built. zxing-cpp (Apache-2.0) reads back
# the PNGs Egami writes; zxseq.cpp, our own program on zxing-cpp's C++ API (same version), reads the structured append fields the
# Python binding does not expose. Built by tools/make-barcode-references.py.
FROM debian@sha256:a29215f6a35e51e22adffa17f89e9d2ef06214e64a2bad10d765c46aea49f11f
RUN apt-get update && apt-get install -y --no-install-recommends ca-certificates curl gcc g++ libc6-dev cmake make python3 python3-pip \
    && rm -rf /var/lib/apt/lists/*
RUN curl -fsSL -o /tmp/zint.tar.gz https://github.com/zint/zint/archive/refs/tags/2.16.0.tar.gz \
    && echo "e1077fd5846bdd0128fef3ab8c3c28e93e450d2efaf1424d0aa96e0c9e514591  /tmp/zint.tar.gz" | sha256sum -c \
    && tar xzf /tmp/zint.tar.gz -C /tmp \
    && cmake -S /tmp/zint-2.16.0 -B /tmp/zint-build -DZINT_FRONTEND=OFF -DZINT_USE_QT=OFF -DZINT_USE_PNG=OFF -DZINT_USE_GS1SE=OFF \
        -DZINT_SHARED=OFF -DZINT_STATIC=ON -DZINT_UNINSTALL=OFF -DCMAKE_BUILD_TYPE=Release \
    && cmake --build /tmp/zint-build -j \
    && cmake --install /tmp/zint-build \
    && rm -rf /tmp/zint.tar.gz /tmp/zint-2.16.0 /tmp/zint-build
RUN pip install --no-cache-dir --break-system-packages zxing-cpp==3.1.1 pillow==12.3.0
RUN curl -fsSL -o /tmp/zxing.tar.gz https://github.com/zxing-cpp/zxing-cpp/archive/refs/tags/v3.1.1.tar.gz     && echo "7286b1e6ade66fe82b7c8208b4595deeb55d6486b410834fdc65702f46650542  /tmp/zxing.tar.gz" | sha256sum -c     && tar xzf /tmp/zxing.tar.gz -C /tmp     && cmake -S /tmp/zxing-cpp-3.1.1 -B /tmp/zxing-build -DBUILD_SHARED_LIBS=OFF -DZXING_EXAMPLES=OFF -DZXING_C_API=OFF         -DZXING_WRITERS=OFF -DCMAKE_BUILD_TYPE=Release     && cmake --build /tmp/zxing-build -j     && cmake --install /tmp/zxing-build     && rm -rf /tmp/zxing.tar.gz /tmp/zxing-cpp-3.1.1 /tmp/zxing-build
COPY zxseq.cpp /src/zxseq.cpp
RUN g++ -O2 -std=c++20 -o /usr/local/bin/zxseq /src/zxseq.cpp $(ls /usr/local/lib/libZXing.a /usr/local/lib/*/libZXing.a 2>/dev/null | head -1)
COPY zintdump.c /src/zintdump.c
RUN gcc -O2 -o /usr/local/bin/zintdump /src/zintdump.c $(ls /usr/local/lib/libzint*.a /usr/local/lib/*/libzint*.a 2>/dev/null | head -1) -lm
WORKDIR /work

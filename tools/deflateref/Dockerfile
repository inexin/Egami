# libdeflate 1.27 (MIT), the oracle of Egami's Deflate encoder: built from its v1.27 tag with its own CMake Release build and
# run as a black box through deflatetool.c, by tools/make-deflate-references.py and the encoder benchmarks.
#   docker build -t egami-deflateref:1.27 tools/deflateref
FROM debian:trixie-slim
RUN apt-get update && apt-get install -y --no-install-recommends gcc libc6-dev cmake make git ca-certificates && rm -rf /var/lib/apt/lists/*
RUN git clone --depth 1 --branch v1.27 https://github.com/ebiggers/libdeflate.git /src/libdeflate \
 && git -C /src/libdeflate rev-parse HEAD | grep -q '^d168ceba9e89e6db03f463dfb0b05e1cf5dd2cf3$' \
 && cmake -S /src/libdeflate -B /src/libdeflate/build -DCMAKE_BUILD_TYPE=Release -DLIBDEFLATE_BUILD_SHARED_LIB=OFF \
 && cmake --build /src/libdeflate/build -j 4 && cmake --install /src/libdeflate/build
COPY deflatetool.c /src/tools/
RUN gcc -O2 -o /usr/local/bin/deflatetool /src/tools/deflatetool.c -ldeflate

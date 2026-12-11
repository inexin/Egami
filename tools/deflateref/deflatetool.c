/*
 * deflatetool: a small driver for libdeflate 1.27 (MIT), the oracle of Egami's Deflate encoder.
 *
 *   deflatetool compress raw|zlib|gzip LEVEL IN OUT   compress one file at LEVEL (0-12)
 *   deflatetool bench raw|zlib LEVEL LIST             time each file named in LIST (one path a line) on one thread
 *
 * bench prints "path<TAB>compressed bytes<TAB>best ns" per file: one warm-up call, then calls until 0.2 s have passed
 * (at least 3, at most 50), keeping the fastest. The first output is decompressed and compared with the input.
 */
#define _POSIX_C_SOURCE 199309L
#include <libdeflate.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>

static unsigned char *read_file(const char *path, size_t *len)
{
	FILE *f = fopen(path, "rb");
	if (!f) { perror(path); exit(2); }
	fseek(f, 0, SEEK_END);
	long n = ftell(f);
	fseek(f, 0, SEEK_SET);
	unsigned char *buf = malloc(n > 0 ? (size_t)n : 1);
	if (n > 0 && fread(buf, 1, (size_t)n, f) != (size_t)n) { perror(path); exit(2); }
	fclose(f);
	*len = (size_t)n;
	return buf;
}

static uint64_t now_ns(void)
{
	struct timespec ts;
	clock_gettime(CLOCK_MONOTONIC, &ts);
	return (uint64_t)ts.tv_sec * 1000000000u + (uint64_t)ts.tv_nsec;
}

static size_t run(struct libdeflate_compressor *c, int fmt, const void *in, size_t n, void *out, size_t cap)
{
	switch (fmt) {
	case 0: return libdeflate_deflate_compress(c, in, n, out, cap);
	case 1: return libdeflate_zlib_compress(c, in, n, out, cap);
	default: return libdeflate_gzip_compress(c, in, n, out, cap);
	}
}

static int format_of(const char *s)
{
	if (!strcmp(s, "raw")) return 0;
	if (!strcmp(s, "zlib")) return 1;
	if (!strcmp(s, "gzip")) return 2;
	fprintf(stderr, "unknown format %s\n", s);
	exit(2);
}

int main(int argc, char **argv)
{
	if (argc == 6 && !strcmp(argv[1], "compress")) {
		int fmt = format_of(argv[2]);
		struct libdeflate_compressor *c = libdeflate_alloc_compressor(atoi(argv[3]));
		if (!c) { fprintf(stderr, "bad level\n"); return 2; }
		size_t n;
		unsigned char *in = read_file(argv[4], &n);
		size_t cap = libdeflate_gzip_compress_bound(c, n) + 64;
		unsigned char *out = malloc(cap);
		size_t m = run(c, fmt, in, n, out, cap);
		if (m == 0) { fprintf(stderr, "compress failed\n"); return 1; }
		FILE *f = fopen(argv[5], "wb");
		fwrite(out, 1, m, f);
		fclose(f);
		return 0;
	}
	if (argc == 5 && !strcmp(argv[1], "bench")) {
		int fmt = format_of(argv[2]);
		struct libdeflate_compressor *c = libdeflate_alloc_compressor(atoi(argv[3]));
		struct libdeflate_decompressor *d = libdeflate_alloc_decompressor();
		if (!c) { fprintf(stderr, "bad level\n"); return 2; }
		FILE *list = fopen(argv[4], "r");
		char path[4096];
		while (fgets(path, sizeof path, list)) {
			path[strcspn(path, "\r\n")] = 0;
			if (!path[0]) continue;
			size_t n;
			unsigned char *in = read_file(path, &n);
			size_t cap = libdeflate_gzip_compress_bound(c, n) + 64;
			unsigned char *out = malloc(cap), *back = malloc(n + 1);
			size_t m = run(c, fmt, in, n, out, cap), got = 0;
			enum libdeflate_result r = fmt == 0 ? libdeflate_deflate_decompress(d, out, m, back, n, &got)
			                                    : libdeflate_zlib_decompress(d, out, m, back, n, &got);
			if (r != LIBDEFLATE_SUCCESS || got != n || memcmp(back, in, n)) { fprintf(stderr, "round trip failed: %s\n", path); return 1; }
			uint64_t best = UINT64_MAX, spent = 0;
			for (int rep = 0; rep < 50 && (rep < 3 || spent < 200000000u); rep++) {
				uint64_t t0 = now_ns();
				run(c, fmt, in, n, out, cap);
				uint64_t t = now_ns() - t0;
				spent += t;
				if (t < best) best = t;
			}
			printf("%s\t%zu\t%llu\n", path, m, (unsigned long long)best);
			fflush(stdout);
			free(in); free(out); free(back);
		}
		return 0;
	}
	fprintf(stderr, "usage: deflatetool compress raw|zlib|gzip LEVEL IN OUT | bench raw|zlib LEVEL LIST\n");
	return 2;
}

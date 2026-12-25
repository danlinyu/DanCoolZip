// Decode unencrypted ZPAQ segments to stdout. Never use archive names as filesystem paths.
#include "libzpaq.h"
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <fcntl.h>
#include <io.h>

void libzpaq::error(const char*) { std::exit(1); }

struct Input final : libzpaq::Reader {
    FILE* file = nullptr;
    int get() override { return std::getc(file); }
    int read(char* data, int count) override { return static_cast<int>(std::fread(data, 1, count, file)); }
    ~Input() { if (file) std::fclose(file); }
};

static void send(const void* data, size_t length) {
    if (length && std::fwrite(data, 1, length, stdout) != length) std::exit(1);
}

int wmain(int argc, wchar_t** argv) {
    Input in;
    if (argc != 2 || _wfopen_s(&in.file, argv[1], L"rb") || _setmode(_fileno(stdout), _O_BINARY) == -1) return 1;
    libzpaq::Decompresser decoder;
    decoder.setInput(&in);
    double memory;
    unsigned segments = 0;
    while (decoder.findBlock(&memory)) {
        if (!(memory >= 0 && memory <= 512 * 1024 * 1024)) return 1;
        for (;;) {
            libzpaq::StringBuffer name, comment, data;
            name.setLimit(65535);
            comment.setLimit(65535);
            data.setLimit(256 * 1024 * 1024);
            if (!decoder.findFilename(&name)) break;
            decoder.readComment(&comment);
            libzpaq::SHA1 hash;
            decoder.setOutput(&data);
            decoder.setSHA1(&hash);
            decoder.decompress();
            char expected[21] = {};
            decoder.readSegmentEnd(expected);
            if (expected[0] && std::memcmp(hash.result(), expected + 1, 20)) return 1;
            unsigned sizes[] = {unsigned(name.size()), unsigned(comment.size()), unsigned(data.size())};
            send(sizes, sizeof sizes);
            send(name.data(), name.size());
            send(comment.data(), comment.size());
            send(data.data(), data.size());
            ++segments;
        }
    }
    if (!segments || std::ferror(in.file)) return 1;
    const unsigned end = 0xffffffff;
    send(&end, sizeof end);
    return std::fflush(stdout) == 0 ? 0 : 1;
}

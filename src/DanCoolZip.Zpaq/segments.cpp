// Decode unencrypted ZPAQ segments to stdout. Never use archive names as filesystem paths.
#include "libzpaq.h"
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <fcntl.h>
#include <io.h>
#include <windows.h>
#include <memory>
#include <vector>

void libzpaq::error(const char*) { std::exit(1); }

struct Input final : libzpaq::Reader {
    FILE* file = nullptr;
    std::unique_ptr<libzpaq::AES_CTR> aes;
    libzpaq::U64 offset = 0;
    int get() override { char c; return read(&c, 1) == 1 ? static_cast<unsigned char>(c) : -1; }
    int read(char* data, int count) override {
        int n = static_cast<int>(std::fread(data, 1, count, file));
        if (aes && n) aes->encrypt(data, n, offset);
        offset += n;
        return n;
    }
    ~Input() { if (file) std::fclose(file); }
};

static void send(const void* data, size_t length) {
    if (length && std::fwrite(data, 1, length, stdout) != length) std::exit(1);
}

int wmain(int argc, wchar_t** argv) {
    Input in;
    if (argc != 2 || _wfopen_s(&in.file, argv[1], L"rb") || _setmode(_fileno(stdout), _O_BINARY) == -1) return 1;
    if (_setmode(_fileno(stdin), _O_BINARY) == -1) return 1;
    unsigned passwordSize = 0;
    if (std::fread(&passwordSize, sizeof passwordSize, 1, stdin) != 1 || passwordSize > 65535) return 1;
    if (passwordSize) {
        std::vector<char> password(passwordSize);
        if (std::fread(password.data(), 1, passwordSize, stdin) != passwordSize) return 1;
        libzpaq::SHA256 hash;
        for (char c : password) hash.put(static_cast<unsigned char>(c));
        SecureZeroMemory(password.data(), password.size());
        char salt[32], key[32];
        if (std::fread(salt, 1, 32, in.file) != 32) return 1;
        libzpaq::stretchKey(key, hash.result(), salt);
        in.aes = std::make_unique<libzpaq::AES_CTR>(key, 32, salt);
        SecureZeroMemory(key, sizeof key);
        in.offset = 32;
    }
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

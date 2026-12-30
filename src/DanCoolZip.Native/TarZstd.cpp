#include "Engine.h"
#include <zstd.h>
#include <array>
#include <cstring>
#include <limits>
#include <memory>

namespace dcz {
namespace {
constexpr size_t Block = 512;
constexpr size_t Chunk = 8u << 20;
constexpr uint64_t Epoch = 116444736000000000ULL;
constexpr uint64_t Ticks = 10000000ULL;

uint64_t TimeValue(const FILETIME& t) {
    return (uint64_t(t.dwHighDateTime) << 32) | t.dwLowDateTime;
}
FILETIME FileTime(uint64_t value) {
    FILETIME t{};
    t.dwLowDateTime = static_cast<DWORD>(value);
    t.dwHighDateTime = static_cast<DWORD>(value >> 32);
    return t;
}
void Octal(char* p, size_t n, uint64_t value) {
    std::memset(p, '0', n);
    p[n - 1] = '\0';
    for (size_t i = n - 1; i > 0 && value; ) {
        p[--i] = char('0' + (value & 7));
        value >>= 3;
    }
    Require(value == 0);
}
uint64_t ParseOctal(const char* p, size_t n) {
    size_t i = 0;
    while (i < n && (p[i] == ' ' || p[i] == '\0')) ++i;
    uint64_t value = 0;
    while (i < n && p[i] >= '0' && p[i] <= '7') {
        Require(value <= (std::numeric_limits<uint64_t>::max() - 7) / 8);
        value = value * 8 + unsigned(p[i++] - '0');
    }
    while (i < n) { Require(p[i] == ' ' || p[i] == '\0'); ++i; }
    return value;
}
std::string Field(const char* p, size_t n) {
    size_t len = 0;
    while (len < n && p[len]) ++len;
    return std::string(p, len);
}
void Append(Bytes& out, const void* data, size_t n) {
    Require(n <= Limit - out.size());
    if (!n) return;
    const auto* p = static_cast<const uint8_t*>(data);
    out.insert(out.end(), p, p + n);
}
void Pad(Bytes& out) {
    const size_t n = (Block - out.size() % Block) % Block;
    Require(n <= Limit - out.size());
    out.insert(out.end(), n, 0);
}
void Header(Bytes& out, const std::string& path, char type, size_t size, uint64_t seconds) {
    std::array<char, Block> h{};
    std::string name = path, prefix;
    if (name.size() > 100) {
        const size_t pos = name.rfind('/', std::min<size_t>(155, name.size() - 2));
        Require(pos != std::string::npos && pos > 0 && name.size() - pos - 1 <= 100);
        prefix = name.substr(0, pos);
        name.erase(0, pos + 1);
    }
    Require(!name.empty() && name.size() <= 100 && prefix.size() <= 155);
    std::memcpy(h.data(), name.data(), name.size());
    Octal(h.data() + 100, 8, type == '5' ? 0755 : 0644);
    Octal(h.data() + 108, 8, 0);
    Octal(h.data() + 116, 8, 0);
    Octal(h.data() + 124, 12, size);
    Octal(h.data() + 136, 12, seconds);
    std::memset(h.data() + 148, ' ', 8);
    h[156] = type;
    std::memcpy(h.data() + 257, "ustar", 5);
    std::memcpy(h.data() + 263, "00", 2);
    std::memcpy(h.data() + 345, prefix.data(), prefix.size());
    unsigned sum = 0;
    for (char c : h) sum += static_cast<unsigned char>(c);
    Octal(h.data() + 148, 8, sum);
    Append(out, h.data(), h.size());
}
std::string PaxTime(uint64_t seconds, uint64_t fraction) {
    std::string value = std::to_string(seconds) + ".";
    uint64_t divisor = 1000000;
    for (unsigned i = 0; i < 7; ++i, divisor /= 10) value += char('0' + (fraction / divisor) % 10);
    std::string body = "mtime=" + value + "\n";
    size_t len = body.size() + 2;
    for (;;) {
        const size_t next = body.size() + std::to_string(len).size() + 1;
        if (next == len) break;
        len = next;
    }
    return std::to_string(len) + " " + body;
}
uint64_t ParsePaxTime(const uint8_t* data, size_t size) {
    std::string record(reinterpret_cast<const char*>(data), size);
    const size_t space = record.find(' ');
    Require(space != std::string::npos && space > 0);
    size_t len = 0;
    for (size_t i = 0; i < space; ++i) {
        Require(record[i] >= '0' && record[i] <= '9' && len <= (std::numeric_limits<size_t>::max() - 9) / 10);
        len = len * 10 + size_t(record[i] - '0');
    }
    Require(len == size && record.compare(space + 1, 6, "mtime=") == 0 && record.back() == '\n');
    size_t i = space + 7;
    uint64_t sec = 0, fraction = 0;
    size_t digits = 0;
    while (i < size && record[i] >= '0' && record[i] <= '9') {
        Require(sec <= (std::numeric_limits<uint64_t>::max() - 9) / 10);
        sec = sec * 10 + unsigned(record[i++] - '0');
        ++digits;
    }
    Require(digits != 0);
    if (i < size && record[i] == '.') {
        ++i;
        digits = 0;
        while (i < size && record[i] >= '0' && record[i] <= '9') {
            Require(digits < 7);
            fraction = fraction * 10 + unsigned(record[i++] - '0');
            ++digits;
        }
        Require(digits != 0);
        while (digits++ < 7) fraction *= 10;
    }
    Require(i == size - 1 && sec <= (std::numeric_limits<uint64_t>::max() - Epoch - fraction) / Ticks);
    return Epoch + sec * Ticks + fraction;
}
struct Frame { size_t source, packed, target, unpacked; };
struct CctxDelete { void operator()(ZSTD_CCtx* p) const { ZSTD_freeCCtx(p); } };
}

// Some structured text compresses better with Zstandard's fast parser.
// Compare a bounded sample, then encode each full frame only once.
static int ChooseLevel(const uint8_t* data, size_t n) {
    size_t length = std::min<size_t>(n, 256u << 10);
    Bytes scratch(ZSTD_compressBound(length));
    size_t fast = ZSTD_compress(scratch.data(), scratch.size(), data, length, 1);
    Require(!ZSTD_isError(fast));
    if (fast * 100 > length * 98) return 3;
    size_t dense = ZSTD_compress(scratch.data(), scratch.size(), data, length, 5);
    Require(!ZSTD_isError(dense));
    return fast < dense ? 1 : 5;
}

void CreateTarZstd(const Items& files, HANDLE output, const Context& ctx) {
    Bytes tar;
    size_t estimate = 2 * Block;
    for (const auto& file : files) estimate += file.size + Block * 4;
    tar.reserve(std::min(estimate, Limit));
    std::vector<size_t> offsets;
    for (const auto& file : files) {
        ctx.check();
        std::string name = Utf8(file.name);
        Require(!name.empty() && name.find('\0') == std::string::npos);
        if (file.directory) name += '/';
        const uint64_t timestamp = TimeValue(file.modified);
        Require(timestamp >= Epoch);
        const uint64_t seconds = (timestamp - Epoch) / Ticks;
        const uint64_t fraction = (timestamp - Epoch) % Ticks;
        if (fraction) {
            const std::string pax = PaxTime(seconds, fraction);
            Header(tar, "PaxHeader", 'x', pax.size(), seconds);
            Append(tar, pax.data(), pax.size());
            Pad(tar);
        }
        Header(tar, name, file.directory ? '5' : '0', file.directory ? 0 : file.size, seconds);
        offsets.push_back(tar.size());
        if (!file.directory) {
            Require(file.size <= Limit - tar.size());
            tar.resize(tar.size() + file.size);
            Pad(tar);
        }
    }
    Require(tar.size() <= Limit - 2 * Block);
    tar.insert(tar.end(), 2 * Block, 0);
    Parallel(ctx.workers, files.size(), [&](size_t i) {
        ctx.check();
        if (!files[i].directory) ReadInto(files[i], tar.data() + offsets[i]);
    });
    const size_t count = (tar.size() + Chunk - 1) / Chunk;
    std::vector<Bytes> compressed(count);
    Parallel(ctx.workers, count, [&](size_t i) {
        ctx.check();
        const size_t offset = i * Chunk;
        const size_t n = std::min(Chunk, tar.size() - offset);
        const int level = ChooseLevel(tar.data() + offset, n);
        std::unique_ptr<ZSTD_CCtx, CctxDelete> c(ZSTD_createCCtx());
        Require(bool(c));
        Require(!ZSTD_isError(ZSTD_CCtx_setParameter(c.get(), ZSTD_c_compressionLevel, level)));
        Require(!ZSTD_isError(ZSTD_CCtx_setParameter(c.get(), ZSTD_c_checksumFlag, 1)));
        Require(!ZSTD_isError(ZSTD_CCtx_setParameter(c.get(), ZSTD_c_contentSizeFlag, 1)));
        compressed[i].resize(ZSTD_compressBound(n));
        size_t result = ZSTD_compress2(c.get(), compressed[i].data(), compressed[i].size(), tar.data() + offset, n);
        Require(!ZSTD_isError(result));
        compressed[i].resize(result);
    });
    for (size_t i = 0; i < count; ++i) {
        ctx.check();
        Write(output, compressed[i].data(), compressed[i].size());
        ctx.progress(static_cast<unsigned>((i + 1) * 100 / count));
    }
}

Items IndexTarZstd(const uint8_t* data, size_t size, Bytes& tar, const Context& ctx) {
    std::vector<Frame> frames;
    size_t source = 0, target = 0;
    while (source < size) {
        Require(frames.size() < 256 && size - source >= 5 && (data[source + 4] & 4));
        ctx.check();
        size_t packed = ZSTD_findFrameCompressedSize(data + source, size - source);
        Require(!ZSTD_isError(packed) && packed > 0 && packed <= size - source);
        const unsigned long long unpacked = ZSTD_getFrameContentSize(data + source, packed);
        Require(unpacked != ZSTD_CONTENTSIZE_ERROR && unpacked != ZSTD_CONTENTSIZE_UNKNOWN && unpacked > 0 && unpacked <= Limit - target);
        frames.push_back({source, packed, target, static_cast<size_t>(unpacked)});
        source += packed;
        target += static_cast<size_t>(unpacked);
    }
    Require(!frames.empty() && target % Block == 0);
    tar.resize(target);
    Parallel(ctx.workers, frames.size(), [&](size_t i) {
        ctx.check();
        const Frame& f = frames[i];
        size_t result = ZSTD_decompress(tar.data() + f.target, f.unpacked, data + f.source, f.packed);
        Require(!ZSTD_isError(result) && result == f.unpacked);
    });
    Items files;
    size_t pos = 0;
    bool pending = false;
    uint64_t paxTime = 0;
    while (pos < tar.size()) {
        ctx.check();
        Require(tar.size() - pos >= Block);
        const char* h = reinterpret_cast<const char*>(tar.data() + pos);
        bool zero = true;
        for (size_t i = 0; i < Block; ++i) if (h[i]) { zero = false; break; }
        if (zero) {
            Require(!pending && tar.size() - pos >= 2 * Block);
            for (size_t i = pos; i < tar.size(); ++i) Require(tar[i] == 0);
            return files;
        }
        Require(std::memcmp(h + 257, "ustar\0", 6) == 0 && std::memcmp(h + 263, "00", 2) == 0);
        unsigned sum = 0;
        for (size_t i = 0; i < Block; ++i) sum += i >= 148 && i < 156 ? 32 : static_cast<unsigned char>(h[i]);
        Require(ParseOctal(h + 148, 8) == sum);
        const uint64_t fileSize = ParseOctal(h + 124, 12);
        const uint64_t sec = ParseOctal(h + 136, 12);
        Require(sec <= (std::numeric_limits<uint64_t>::max() - Epoch) / Ticks);
        const char type = h[156];
        Require(type == '0' || type == '\0' || type == '5' || type == 'x');
        pos += Block;
        Require(fileSize <= tar.size() - pos);
        const size_t n = static_cast<size_t>(fileSize);
        Require(n <= std::numeric_limits<size_t>::max() - (Block - 1));
        const size_t padded = (n + Block - 1) / Block * Block;
        Require(padded <= tar.size() - pos);
        if (type == 'x') {
            Require(!pending && n > 0 && n <= 128);
            paxTime = ParsePaxTime(tar.data() + pos, n);
            pending = true;
        } else {
            std::string name = Field(h, 100), prefix = Field(h + 345, 155);
            if (!prefix.empty()) name = prefix + '/' + name;
            Require(!name.empty());
            const bool directory = type == '5';
            if (directory && name.back() == '/') name.pop_back();
            Require(!name.empty() && (!directory || n == 0));
            Item item{};
            item.name = Wide(name);
            item.directory = directory;
            item.modified = FileTime(pending ? paxTime : Epoch + sec * Ticks);
            item.size = n;
            item.offset = pos;
            Require(files.size() < 16000);
            files.push_back(std::move(item));
            pending = false;
        }
        for (size_t i = n; i < padded; ++i) Require(tar[pos + i] == 0);
        pos += padded;
    }
    throw Fallback{};
}
}

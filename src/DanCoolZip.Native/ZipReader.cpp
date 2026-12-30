#include "Engine.h"
#include "libdeflate.h"
#include <cstring>
#include <memory>
#include <utility>

namespace dcz {
namespace {
uint16_t U16(const uint8_t* p) { return static_cast<uint16_t>(p[0] | (static_cast<unsigned>(p[1]) << 8)); }
uint32_t U32(const uint8_t* p) { return static_cast<uint32_t>(U16(p)) | (static_cast<uint32_t>(U16(p + 2)) << 16); }
uint64_t U64(const uint8_t* p) { return U32(p) | (static_cast<uint64_t>(U32(p + 4)) << 32); }
bool Fits(size_t start, size_t length, size_t limit) { return start <= limit && length <= limit - start; }

FILETIME FileTime(uint64_t value) {
    FILETIME t{};
    t.dwLowDateTime = static_cast<DWORD>(value);
    t.dwHighDateTime = static_cast<DWORD>(value >> 32);
    return t;
}
FILETIME DosTime(uint16_t date, uint16_t time) {
    WORD d = date, t = time;
    if (d == 0) { d = 0x21; t = 0; }
    FILETIME local{}, utc{};
    Require(DosDateTimeToFileTime(d, t, &local) != 0);
    SYSTEMTIME fields{}, instant{};
    Require(FileTimeToSystemTime(&local, &fields) && TzSpecificLocalTimeToSystemTimeEx(nullptr, &fields, &instant) &&
        SystemTimeToFileTime(&instant, &utc));
    return utc;
}
struct ExtraTime { bool ntfs = false, unixTime = false; FILETIME ntfsValue{}, unixValue{}; };
ExtraTime Extras(const uint8_t* p, size_t length) {
    ExtraTime result;
    while (length) {
        Require(length >= 4);
        unsigned id = U16(p), n = U16(p + 2);
        p += 4; length -= 4;
        Require(n <= length);
        Require(id != 0x0001 && id != 0x7075 && id != 0x9901 && id != 0x0017 && id != 0x0018 && id != 0x0008 && id != 0x000d && id != 0x756e);
        if (id == 0x000a) {
            Require(n >= 4 && !result.ntfs);
            size_t at = 4;
            while (at < n) {
                Require(Fits(at, 4, n));
                unsigned tag = U16(p + at), count = U16(p + at + 2);
                at += 4;
                Require(Fits(at, count, n));
                if (tag == 1) {
                    Require(count == 24 && !result.ntfs);
                    result.ntfsValue = FileTime(U64(p + at));
                    result.ntfs = true;
                }
                at += count;
            }
        } else if (id == 0x5455) {
            Require(n >= 1 && !result.unixTime);
            if (p[0] & 1) {
                Require(n >= 5);
                result.unixValue = FileTime((static_cast<uint64_t>(U32(p + 1)) + 11644473600ULL) * 10000000ULL);
                result.unixTime = true;
            }
        }
        p += n; length -= n;
    }
    return result;
}
}

Items IndexZip(const uint8_t* data, size_t size) {
    Require(data != nullptr && size >= 22);
    size_t begin = size > 65557 ? size - 65557 : 0;
    size_t end = size - 22;
    bool found = false;
    for (size_t pos = end;; --pos) {
        if (U32(data + pos) == 0x06054b50 && Fits(pos, 22, size) && U16(data + pos + 20) == size - pos - 22) {
            end = pos; found = true; break;
        }
        if (pos == begin) break;
    }
    Require(found);
    const uint8_t* e = data + end;
    Require(U16(e + 4) == 0 && U16(e + 6) == 0 && U16(e + 8) == U16(e + 10));
    unsigned count = U16(e + 10);
    size_t centralSize = U32(e + 12), central = U32(e + 16);
    Require(count < 0xffff && count <= 16000 && centralSize != 0xffffffffu && central != 0xffffffffu);
    Require(Fits(central, centralSize, end) && central + centralSize == end);
    Items items;
    items.reserve(count);
    std::vector<std::pair<size_t, size_t>> ranges;
    ranges.reserve(count);
    size_t pos = central, total = 0;
    for (unsigned i = 0; i < count; ++i) {
        Require(Fits(pos, 46, end) && U32(data + pos) == 0x02014b50);
        const uint8_t* c = data + pos;
        unsigned made = U16(c + 4), flags = U16(c + 8), method = U16(c + 10);
        uint32_t crc = U32(c + 16), packed = U32(c + 20), unpacked = U32(c + 24);
        unsigned nameLen = U16(c + 28), extraLen = U16(c + 30), commentLen = U16(c + 32);
        size_t local = U32(c + 42);
        Require((flags & ~0x080eu) == 0 && (method == 0 || method == 8));
        Require(method == 8 || (flags & 6) == 0);
        Require(packed != 0xffffffffu && unpacked != 0xffffffffu && local != 0xffffffffu && U16(c + 34) == 0);
        Require(nameLen && nameLen <= 4096 && Fits(pos + 46, static_cast<size_t>(nameLen) + extraLen + commentLen, end));
        Require(unpacked <= Limit - total);
        total += unpacked;
        const uint8_t* name = c + 46;
        for (unsigned j = 0; j < nameLen; ++j) {
            Require(name[j] != 0 && ((flags & 0x800) || name[j] < 0x80));
        }
        std::string encoded(reinterpret_cast<const char*>(name), nameLen);
        std::wstring wide;
        try { wide = Wide(encoded); } catch (...) { throw Fallback{}; }
        Require(!wide.empty() && Utf8(wide) == encoded);
        bool directory = wide.back() == L'/';
        if (directory) wide.pop_back();
        Require(!wide.empty());
        uint32_t attrs = U32(c + 38);
        if ((made >> 8) == 3 || (made >> 8) == 19) {
            unsigned type = (attrs >> 16) & 0170000;
            Require(type == 0 || type == (directory ? 0040000u : 0100000u));
        }
        Require((attrs & 0x400u) == 0 && ((attrs & 0x10u) == 0 || directory));
        Require(!directory || (unpacked == 0 && packed == 0 && crc == 0 && method == 0));
        Require(method != 0 || packed == unpacked);
        ExtraTime extra = Extras(name + nameLen, extraLen);
        Require(Fits(local, 30, central) && U32(data + local) == 0x04034b50);
        const uint8_t* l = data + local;
        unsigned localName = U16(l + 26), localExtra = U16(l + 28);
        Require(U16(l + 6) == flags && U16(l + 8) == method && U16(l + 10) == U16(c + 12) && U16(l + 12) == U16(c + 14));
        Require(localName == nameLen && Fits(local + 30, static_cast<size_t>(localName) + localExtra, central));
        Require(std::memcmp(l + 30, name, nameLen) == 0);
        Extras(l + 30 + localName, localExtra);
        if (flags & 8) {
            Require((U32(l + 14) == 0 || U32(l + 14) == crc) && (U32(l + 18) == 0 || U32(l + 18) == packed) && (U32(l + 22) == 0 || U32(l + 22) == unpacked));
        } else {
            Require(U32(l + 14) == crc && U32(l + 18) == packed && U32(l + 22) == unpacked);
        }
        size_t offset = local + 30 + localName + localExtra;
        Require(Fits(offset, packed, central));
        size_t after = offset + packed;
        if (flags & 8) {
            Require(Fits(after, 12, central));
            if (U32(data + after) == 0x08074b50) { Require(Fits(after, 16, central)); after += 4; }
            Require(U32(data + after) == crc && U32(data + after + 4) == packed && U32(data + after + 8) == unpacked);
            after += 12;
        }
        ranges.emplace_back(local, after);
        Item item;
        item.name = std::move(wide); item.directory = directory; item.size = unpacked;
        item.offset = offset; item.packed = packed; item.crc = crc; item.method = method;
        item.modified = extra.ntfs ? extra.ntfsValue : extra.unixTime ? extra.unixValue : DosTime(U16(c + 14), U16(c + 12));
        items.push_back(std::move(item));
        pos += 46 + static_cast<size_t>(nameLen) + extraLen + commentLen;
    }
    Require(pos == end);
    std::sort(ranges.begin(), ranges.end());
    Require(!ranges.empty() && ranges.front().first == 0 && ranges.back().second == central);
    for (size_t i = 1; i < ranges.size(); ++i) Require(ranges[i - 1].second == ranges[i].first);
    return items;
}

void UnpackZip(const uint8_t* data, const Item& file, HANDLE output, const Context& ctx) {
    ctx.check();
    if (file.method == 0) {
        Require(file.packed == file.size && libdeflate_crc32(0, data + file.offset, file.size) == file.crc);
        Write(output, data + file.offset, file.size);
    } else {
        Require(file.method == 8);
        std::unique_ptr<uint8_t[]> bytes(new uint8_t[std::max<size_t>(file.size, 1)]);
        std::unique_ptr<libdeflate_decompressor, decltype(&libdeflate_free_decompressor)> decoder(libdeflate_alloc_decompressor(), &libdeflate_free_decompressor);
        if (!decoder) throw std::bad_alloc();
        size_t consumed = 0, produced = 0;
        auto result = libdeflate_deflate_decompress_ex(decoder.get(), data + file.offset, file.packed, bytes.get(), file.size, &consumed, &produced);
        Require(result == LIBDEFLATE_SUCCESS && consumed == file.packed && produced == file.size);
        Require(libdeflate_crc32(0, bytes.get(), file.size) == file.crc);
        ctx.check();
        Write(output, bytes.get(), file.size);
    }
}
}

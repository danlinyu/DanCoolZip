#pragma once
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <algorithm>
#include <cstdint>
#include <functional>
#include <stdexcept>
#include <string>
#include <vector>

namespace dcz {
using Bytes = std::vector<uint8_t>;
struct Fallback {};
struct Changed {};
inline void Require(bool ok) { if (!ok) throw Fallback{}; }
constexpr size_t Limit = 512u << 20;
struct Item {
    std::wstring name; // relative, / separators, no final slash
    std::wstring source; // absolute path for creation only
    bool directory = false;
    FILETIME modified{}; // UTC
    size_t size = 0, offset = 0, packed = 0;
    uint32_t crc = 0;
    unsigned method = 0;
};
using Items = std::vector<Item>;
struct Context {
    unsigned workers;
    std::function<void()> check; // cancellation
    std::function<void(unsigned)> progress;
};
std::string Utf8(const std::wstring& name);
std::wstring Wide(const std::string& utf8);
Bytes Read(const Item& item); // exact, checks timestamps and size
void ReadInto(const Item& item, uint8_t* target);
void Write(HANDLE file, const void* data, size_t size);
void Parallel(unsigned workers, size_t count, const std::function<void(size_t)>& action);
void CreateZip(const Items& files, HANDLE output, const Context& ctx);
Items IndexZip(const uint8_t* data, size_t size);
void UnpackZip(const uint8_t* data, const Item& file, HANDLE output, const Context& ctx);
void CreateTarZstd(const Items& files, HANDLE output, const Context& ctx);
Items IndexTarZstd(const uint8_t* data, size_t size, Bytes& tar, const Context& ctx);
}

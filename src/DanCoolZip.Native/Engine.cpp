#include "Engine.h"
#include "Api.h"
#include <atomic>
#include <filesystem>
#include <map>
#include <memory>
#include <mutex>
#include <set>
#include <thread>
#include <zlib.h>
#include <objbase.h>

namespace dcz {
namespace fs = std::filesystem;
using Path = fs::path;
using Text = std::wstring;

class Handle {
    HANDLE h;
public:
    explicit Handle(HANDLE value) : h(value) { Require(h && h != INVALID_HANDLE_VALUE); }
    Handle(const Handle&) = delete;
    ~Handle() { CloseHandle(h); }
    operator HANDLE() const { return h; }
};

std::string Utf8(const Text& value) {
    int n = WideCharToMultiByte(CP_UTF8, WC_ERR_INVALID_CHARS, value.c_str(), -1, nullptr, 0, nullptr, nullptr);
    Require(n > 0);
    std::string bytes(n, 0);
    Require(WideCharToMultiByte(CP_UTF8, WC_ERR_INVALID_CHARS, value.c_str(), -1, bytes.data(), n, nullptr, nullptr) == n);
    bytes.pop_back();
    return bytes;
}

Text Wide(const std::string& value) {
    Require(value.size() <= 65535 && value.find('\0') == std::string::npos);
    int n = MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, value.c_str(), -1, nullptr, 0);
    Require(n > 0);
    Text text(n, 0);
    Require(MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, value.c_str(), -1, text.data(), n) == n);
    text.pop_back();
    return text;
}

void Parallel(unsigned workers, size_t count, const std::function<void(size_t)>& action) {
    if (workers < 2 || count < 2) {
        for (size_t i = 0; i < count; ++i) action(i);
        return;
    }
    std::atomic_size_t next{};
    std::exception_ptr error;
    std::mutex mutex;
    auto run = [&] {
        try {
            for (;;) {
                size_t i = next.fetch_add(1);
                if (i >= count) break;
                action(i);
            }
        } catch (...) {
            next.store(count);
            std::lock_guard<std::mutex> lock(mutex);
            if (!error) error = std::current_exception();
        }
    };
    std::vector<std::thread> pool;
    pool.reserve(workers - 1);
    try {
        for (size_t i = 1; i < workers && i < count; ++i) pool.emplace_back(run);
    } catch (const std::system_error&) { /* Finish with the available workers. */ }
    run();
    for (auto& worker : pool) worker.join();
    if (error) std::rethrow_exception(error);
}

static Handle Open(const Path& path) {
    return Handle(CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING,
        FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_SEQUENTIAL_SCAN, nullptr));
}

static BY_HANDLE_FILE_INFORMATION Info(HANDLE file) {
    BY_HANDLE_FILE_INFORMATION info{};
    Require(GetFileInformationByHandle(file, &info) && !info.nFileSizeHigh &&
        !(info.dwFileAttributes & (FILE_ATTRIBUTE_DIRECTORY | FILE_ATTRIBUTE_REPARSE_POINT)) &&
        info.nFileSizeLow <= Limit);
    return info;
}

void ReadInto(const Item& item, uint8_t* target) {
    auto handle = Open(item.source);
    auto info = Info(handle);
    if (item.size != info.nFileSizeLow || CompareFileTime(&item.modified, &info.ftLastWriteTime)) throw Changed{};
    DWORD read = 0;
    if (item.size) Require(ReadFile(handle, target, info.nFileSizeLow, &read, nullptr) && read == item.size);
}

Bytes Read(const Item& item) {
    Bytes data(item.size);
    ReadInto(item, data.data());
    return data;
}

void Write(HANDLE file, const void* data, size_t size) {
    DWORD written = 0;
    if (size) Require(size <= Limit && WriteFile(file, data, static_cast<DWORD>(size), &written, nullptr) && written == size);
}

static bool Equal(const Text& a, const Text& b) {
    return CompareStringOrdinal(a.c_str(), -1, b.c_str(), -1, TRUE) == CSTR_EQUAL;
}

static void Segment(const Text& name) {
    Require(!name.empty() && name.size() <= 255 && name.back() != L'.' && name.back() != L' ' &&
        name.find_first_of(L"\\/:<>\"|?*") == Text::npos);
    for (wchar_t c : name) Require(c >= 32);
    Text stem = name.substr(0, name.find(L'.'));
    while (!stem.empty() && stem.back() <= L' ') stem.pop_back();
    for (auto device : { L"CON", L"PRN", L"AUX", L"NUL", L"CONIN$", L"CONOUT$" }) Require(!Equal(stem, device));
    if (stem.size() == 4 && (Equal(stem.substr(0, 3), L"COM") || Equal(stem.substr(0, 3), L"LPT")))
        Require(!wcschr(L"0123456789\u00b9\u00b2\u00b3", stem[3]));
}

// Validate the entire manifest, including file/folder conflicts, before creating output.
static void Validate(const Items& files) {
    auto before = [](const Text& a, const Text& b) {
        return CompareStringOrdinal(a.c_str(), -1, b.c_str(), -1, TRUE) == CSTR_LESS_THAN;
    };
    std::map<Text, bool, decltype(before)> names(before);
    size_t total = 0;
    Require(!files.empty() && files.size() <= 16000);
    for (const auto& file : files) {
        Require(file.name.size() < 1024 && file.size <= Limit - total);
        total += file.size;
        size_t start = 0;
        for (unsigned depth = 0; ; ++depth) {
            Require(depth < 256);
            size_t slash = file.name.find(L'/', start);
            Segment(file.name.substr(start, slash - start));
            if (slash == Text::npos) break;
            start = slash + 1;
        }
        Require(names.emplace(file.name, file.directory).second);
    }
    for (const auto& file : files) {
        for (auto n = file.name.find(L'/'); n != Text::npos; n = file.name.find(L'/', n + 1)) {
            auto it = names.find(file.name.substr(0, n));
            Require(it == names.end() || it->second);
        }
    }
}

static void Collect(Items& files, const Path& path, const Text& name, const Context& ctx) {
    ctx.check();
    Require(files.size() < 16000 && name.size() < 1024);
    WIN32_FILE_ATTRIBUTE_DATA info{};
    Require(GetFileAttributesExW(path.c_str(), GetFileExInfoStandard, &info) &&
        !(info.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) && !info.nFileSizeHigh);
    bool folder = (info.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0;
    files.push_back({ name, path.native(), folder, info.ftLastWriteTime, folder ? 0u : info.nFileSizeLow });
    if (folder) {
        for (const auto& child : fs::directory_iterator(path))
            Collect(files, child.path(), name + L"/" + child.path().filename().native(), ctx);
    }
}

static bool BenefitsFromZstd(const Items& files) {
    Bytes sample;
    size_t count = 0, sampled = 0, total = 0;
    for (const auto& item : files) {
        if (++count > 128 || sampled == 16) break;
        if (!item.size) continue;
        ++sampled;
        DWORD size = static_cast<DWORD>((std::min)(item.size, size_t(32768))), got = 0;
        auto handle = Open(item.source);
        LARGE_INTEGER offset{};
        offset.QuadPart = (item.size - size) / 2;
        Require(SetFilePointerEx(handle, offset, nullptr, FILE_BEGIN) != 0);
        size_t pos = sample.size();
        sample.resize(pos + size);
        Require(ReadFile(handle, sample.data() + pos, size, &got, nullptr) && got == size);
        total += item.size;
    }
    if (sample.empty() || (total < 1048576 && sampled < 8)) return false;
    uLong length = static_cast<uLong>(sample.size());
    uLongf packed = compressBound(length);
    Bytes compressed(packed);
    Require(compress2(compressed.data(), &packed, sample.data(), length, 1) == Z_OK);
    return packed * 10 <= length * 9;
}

static Path Temporary(const Path& folder) {
    GUID id{};
    wchar_t text[40]{};
    Require(CoCreateGuid(&id) == S_OK && StringFromGUID2(id, text, 40));
    return folder / (Text(L".dancoolzip-") + text);
}

static Path Full(const wchar_t* input) {
    Require(input && *input);
    Path path = fs::absolute(input).lexically_normal();
    if (path.filename().empty()) path = path.parent_path();
    Require(path.native().size() < 240 && path.root_name().native().size() == 2 && path.root_name().native().back() == L':');
    return path;
}

static Path Create(unsigned mode, unsigned count, const wchar_t** paths, Path target, const Context& ctx) {
    Items files;
    Require(count > 0 && count <= 16000);
    for (unsigned i = 0; i < count; ++i) {
        auto path = Full(paths[i]);
        Collect(files, path, path.filename().native(), ctx);
    }
    Validate(files);
    bool tar = mode == Balanced || (mode == Smart && BenefitsFromZstd(files));
    Text suffix = tar ? L".tar.zst" : L".zip";
    auto name = target.filename().native();
    Segment(name);
    if (!target.has_extension()) target += suffix;
    else Require(name.size() > suffix.size() && Equal(name.substr(name.size() - suffix.size()), suffix));
    Require(!fs::exists(target));
    auto temp = Temporary(target.parent_path());
    bool created = false;
    try {
        {
            Handle file(CreateFileW(temp.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_NEW, FILE_ATTRIBUTE_NORMAL, nullptr));
            created = true;
            if (tar) CreateTarZstd(files, file, ctx);
            else CreateZip(files, file, ctx);
            // A writer could change a source after its read handle closed.
            for (const auto& item : files) {
                if (item.directory) continue;
                WIN32_FILE_ATTRIBUTE_DATA info{};
                if (!GetFileAttributesExW(item.source.c_str(), GetFileExInfoStandard, &info) ||
                    (info.dwFileAttributes & (FILE_ATTRIBUTE_REPARSE_POINT | FILE_ATTRIBUTE_DIRECTORY)) ||
                    info.nFileSizeHigh || info.nFileSizeLow != item.size ||
                    CompareFileTime(&item.modified, &info.ftLastWriteTime)) throw Changed{};
            }
            ctx.check();
        }
        Require(MoveFileW(temp.c_str(), target.c_str()) != 0);
    } catch (...) {
        if (created) DeleteFileW(temp.c_str());
        throw;
    }
    return target;
}

static Path Extract(const Path& path, const Path& dest, const Context& ctx, Verify verify) {
    bool zip = Equal(path.extension(), L".zip");
    Require(zip || Equal(path.extension(), L".tzst") ||
        (Equal(path.extension(), L".zst") && Equal(path.stem().extension(), L".tar")));
    auto input = Open(path);
    auto info = Info(input);
    // The general reader propagates downloaded files' Zone.Identifier to every member.
    HANDLE zone = CreateFileW((path.native() + L":Zone.Identifier").c_str(), GENERIC_READ,
        FILE_SHARE_READ, nullptr, OPEN_EXISTING, 0, nullptr);
    if (zone != INVALID_HANDLE_VALUE) { CloseHandle(zone); throw Fallback{}; }
    Require(GetLastError() == ERROR_FILE_NOT_FOUND);
    // ReadFile fills this entire buffer. Avoid clearing it before the read.
    std::unique_ptr<uint8_t[]> archive(new uint8_t[info.nFileSizeLow]);
    Bytes tar;
    DWORD read = 0;
    Require(ReadFile(input, archive.get(), info.nFileSizeLow, &read, nullptr) && read == info.nFileSizeLow);
    Items files = zip ? IndexZip(archive.get(), read) : IndexTarZstd(archive.get(), read, tar, ctx);
    Validate(files);
    Text root = files.front().name.substr(0, files.front().name.find(L'/'));
    bool shared = true;
    for (size_t i = 0; i < files.size(); ++i) {
        const auto& item = files[i];
        if (verify) Require(verify(static_cast<unsigned>(i), item.name.c_str(), item.directory,
            static_cast<unsigned>(item.size), item.crc) != 0);
        auto slash = item.name.find(L'/');
        if (!Equal(item.name.substr(0, slash), root) || (slash == Text::npos && !item.directory)) shared = false;
    }
    if (verify) Require(verify(static_cast<unsigned>(files.size()), nullptr, 0, 0, 0) != 0);
    if (!shared) root = Equal(path.extension(), L".zst") ? path.stem().stem().native() : path.stem().native();
    Segment(root);
    auto stage = Temporary(dest);
    Require(CreateDirectoryW(stage.c_str(), nullptr) != 0);
    try {
        std::vector<Path> targets;
        targets.reserve(files.size());
        std::set<Path> created{stage};
        for (const auto& item : files) {
            ctx.check();
            Text relative = shared ? item.name.substr(std::min(item.name.size(), root.size() + 1)) : item.name;
            Path target = relative.empty() ? stage : stage / relative;
            Require(target.native().size() < MAX_PATH);
            auto folder = item.directory ? target : target.parent_path();
            if (created.insert(folder).second) {
                fs::create_directories(folder);
                Require(!(GetFileAttributesW(folder.c_str()) & FILE_ATTRIBUTE_REPARSE_POINT));
            }
            targets.push_back(std::move(target));
        }
        std::mutex mutex;
        size_t completed = 0;
        Parallel(ctx.workers, files.size(), [&](size_t i) {
            ctx.check();
            const auto& item = files[i];
            if (!item.directory) {
                Handle file(CreateFileW(targets[i].c_str(), GENERIC_WRITE, 0, nullptr, CREATE_NEW, FILE_ATTRIBUTE_NORMAL, nullptr));
                if (zip) UnpackZip(archive.get(), item, file, ctx);
                else Write(file, tar.data() + item.offset, item.size);
                Require(SetFileTime(file, nullptr, nullptr, &item.modified) != 0);
            }
            std::lock_guard<std::mutex> lock(mutex);
            ctx.progress(static_cast<unsigned>(++completed * 100 / files.size()));
        });
        for (size_t i = files.size(); i-- > 0;) {
            if (files[i].directory) {
                Handle folder(CreateFileW(targets[i].c_str(), FILE_WRITE_ATTRIBUTES, FILE_SHARE_READ, nullptr,
                    OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, nullptr));
                Require(SetFileTime(folder, nullptr, nullptr, &files[i].modified) != 0);
            }
        }
        for (int i = 0; i < 10000; ++i) {
            ctx.check();
            Path output = dest / (i ? root + L" (" + std::to_wstring(i) + L")" : root);
            if (MoveFileW(stage.c_str(), output.c_str())) return output;
            Require(fs::exists(output));
        }
        throw Fallback{};
    } catch (...) {
        std::error_code ignored;
        fs::remove_all(stage, ignored);
        throw;
    }
}
}

extern "C" __declspec(dllexport) int __cdecl DczRun(unsigned mode, unsigned count, const wchar_t** paths,
    const wchar_t* destination, unsigned workers, Check check, Verify verify, wchar_t* result, unsigned capacity) noexcept {
    using namespace dcz;
    try {
        Require(mode >= Fast && mode <= ExtractAll && count > 0 && paths && result && capacity >= 1024);
        MEMORYSTATUSEX memory{};
        memory.dwLength = sizeof(memory);
        Require(GlobalMemoryStatusEx(&memory) && memory.ullAvailPhys >= 4ULL * Limit);
        if (!workers) workers = std::thread::hardware_concurrency();
        Context ctx{std::clamp(workers, 1u, 32u),
            [=] { if (check) Require(check(-1) != 0); },
            [=](unsigned n) { if (check) Require(check(static_cast<int>(n)) != 0); }};
        ctx.check();
        if (mode != ExtractAll) {
            Require(destination && *destination);
            Segment(Path(destination).filename().native());
        }
        auto dest = Full(destination);
        auto output = mode == ExtractAll ? Extract(Full(paths[0]), dest, ctx, verify) : Create(mode, count, paths, dest, ctx);
        // All output paths are bounded by Full and Segment before the final rename.
        std::copy_n(output.c_str(), output.native().size() + 1, result);
        return 1;
    } catch (const Changed&) {
        return -1;
    } catch (...) {
        // Never propagate a native exception through the managed interface.
        return 0;
    }
}

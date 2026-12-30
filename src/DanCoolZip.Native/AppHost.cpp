#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <cstring>
#include <string>
#include <string_view>
#include "Api.h"

using Main = int(__cdecl*)(int, const wchar_t**, const wchar_t*, const wchar_t*, const wchar_t*);

template<class Func>
static Func Load(const std::wstring& library, const char* name) {
    HMODULE module = LoadLibraryExW(library.c_str(), nullptr, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
    auto address = module ? GetProcAddress(module, name) : nullptr;
    Func result{};
    static_assert(sizeof(address) == sizeof(result));
    std::memcpy(&result, &address, sizeof(result));
    return result;
}

static void Print(DWORD stream, const wchar_t* line) {
    HANDLE handle = GetStdHandle(stream);
    if (!handle || handle == INVALID_HANDLE_VALUE) {
        if (!AttachConsole(ATTACH_PARENT_PROCESS)) return;
        handle = GetStdHandle(stream);
    }
    DWORD mode = 0, written = 0;
    if (GetConsoleMode(handle, &mode)) {
        WriteConsoleW(handle, line, static_cast<DWORD>(wcslen(line)), &written, nullptr);
        WriteConsoleW(handle, L"\r\n", 2, &written, nullptr);
    } else {
        char bytes[4096];
        int count = WideCharToMultiByte(CP_UTF8, 0, line, -1, bytes, sizeof(bytes) - 2, nullptr, nullptr);
        if (count > 0) {
            bytes[count - 1] = '\r';
            bytes[count] = '\n';
            WriteFile(handle, bytes, count + 1, &written, nullptr);
        }
    }
}

static int TryCommand(const std::wstring& dir, int argc, const wchar_t** argv) {
    using namespace std::literals;
    if (argc < 5 || argv[1] != L"--cli"sv) return 0;
    unsigned mode = 0;
    if (argc == 5 && argv[2] == L"extract"sv) mode = ExtractAll;
    if (argc >= 7 && argv[2] == L"create"sv && argv[3] == L"--preset"sv) {
        if (!_wcsicmp(argv[4], L"fast")) mode = Fast;
        if (!_wcsicmp(argv[4], L"balanced")) mode = Balanced;
        if (!_wcsicmp(argv[4], L"smart")) mode = Smart;
    }
    if (argc >= 7 && argv[2] == L"create"sv && argv[3] == L"--level"sv && !_wcsicmp(argv[4], L"fast")) {
        auto suffix = wcsrchr(argv[5], L'.');
        if (suffix && !_wcsicmp(suffix, L".zip")) mode = Fast;
    }
    if (!mode) return 0;
    auto run = Load<Run>(dir + L"DanCoolZip.Native.dll", "DczRun");
    if (!run) return 0;
    wchar_t output[1024]{};
    bool extract = mode == ExtractAll;
    int status = run(mode, extract ? 1 : argc - 6, argv + (extract ? 3 : 6), argv[extract ? 4 : 5],
        0, nullptr, nullptr, output, 1024);
    if (status < 0) Print(STD_ERROR_HANDLE, L"An input changed while creating the archive.");
    if (status <= 0) return status;
    Print(STD_OUTPUT_HANDLE, output);
    if (GetEnvironmentVariableW(L"DCZ_TRACE", nullptr, 0)) Print(STD_ERROR_HANDLE, L"DanCoolZip native");
    return 1;
}

// Keep the desktop process identity and command line intact when starting .NET.
int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR, int) {
    wchar_t module[32768]{};
    DWORD length = GetModuleFileNameW(nullptr, module, 32768);
    if (!length || length == 32768) return 1;
    std::wstring dir(module, length);
    dir.resize(dir.rfind(L'\\') + 1);
    auto args = const_cast<const wchar_t**>(__wargv);
    int status = TryCommand(dir, __argc, args);
    if (status) return status > 0 ? 0 : 1;
    auto start = Load<Main>(dir + L"hostfxr.dll", "hostfxr_main_startupinfo");
    if (!start) {
        Print(STD_ERROR_HANDLE, L"DanCoolZip cannot load its .NET runtime. Reinstall the complete application.");
        return 1;
    }
    return start(__argc, args, module, dir.c_str(), (dir + L"DanCoolZip.dll").c_str());
}

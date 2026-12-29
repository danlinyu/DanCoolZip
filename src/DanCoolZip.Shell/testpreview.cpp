#define UNICODE
#include "Listing.h"
#include <cstdio>
#include <propsys.h>
#include <shlwapi.h>
#include <shobjidl.h>
#include <wrl/client.h>

#pragma comment(lib, "ole32.lib")
#pragma comment(lib, "oleaut32.lib")
#pragma comment(lib, "shlwapi.lib")

using Microsoft::WRL::ComPtr;

// Check the stream-only COM contract without opening a window or changing the registry.
static bool checkHandler(HMODULE dll, IStream *stream)
{
    const CLSID id = {0xe5dc09b0, 0xfb3d, 0x4c96, {0xaf, 0x4d, 0x13, 0x90, 0x8a, 0xc1, 0x37, 0x61}};
    auto get = reinterpret_cast<decltype(&DllGetClassObject)>(GetProcAddress(dll, "DllGetClassObject"));
    auto unload = reinterpret_cast<decltype(&DllCanUnloadNow)>(GetProcAddress(dll, "DllCanUnloadNow"));
    ComPtr<IClassFactory> factory;
    ComPtr<IPreviewHandler> handler;
    ComPtr<IInitializeWithStream> init;
    if (!get || !unload || unload() != S_OK || FAILED(get(id, IID_PPV_ARGS(&factory))) ||
        FAILED(factory->CreateInstance(nullptr, IID_PPV_ARGS(&handler))) || FAILED(handler.As(&init)))
        return false;
    factory.Reset();
    if (unload() != S_FALSE || SUCCEEDED(handler->DoPreview()) ||
        FAILED(init->Initialize(stream, STGM_READ)) || SUCCEEDED(init->Initialize(stream, STGM_READ)) ||
        FAILED(handler->Unload()) || FAILED(init->Initialize(stream, STGM_READ)))
        return false;
    handler.Reset();
    init.Reset();
    return unload() == S_OK;
}

int wmain(int argc, wchar_t **argv)
{
    if (argc != 2 || FAILED(CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED)))
        return 1;
    HMODULE dll = LoadLibraryW(argv[1]);
    if (!dll)
        return 2;
    // A synthetic BH directory with a declared payload span. No extraction is needed.
    unsigned char record[42] = {'B', 'H', 5, 7, 39};
    record[10] = 8;
    record[15] = 3;
    record[19] = 99;
    record[33] = 2;
    record[37] = 'a';
    record[38] = '1';
    std::vector<unsigned char> bytes;
    for (int i = 0; i < 201; ++i)
        bytes.insert(bytes.end(), std::begin(record), std::end(record));
    ComPtr<IStream> stream;
    stream.Attach(SHCreateMemStream(bytes.data(), static_cast<UINT>(bytes.size())));
    if (!stream || !checkHandler(dll, stream.Get()))
        return 3;
    auto listing = ReadListing(stream.Get(), nullptr);
    if (listing.format != L"BH" || listing.count != 201 || listing.entries.size() != 200 ||
        listing.entries.back().path != L"a1" || listing.entries[0].size != 99 || !listing.message.empty())
        return 4;
    stream.Attach(SHCreateMemStream(bytes.data(), static_cast<UINT>(bytes.size() - 1)));
    listing = ReadListing(stream.Get(), nullptr);
    if (listing.count || !listing.entries.empty() || listing.message.empty())
        return 5;
    stream.Reset();
    FreeLibrary(dll);
    CoUninitialize();
    std::puts("PASS preview COM lifetime, reuse, bounded listing and truncated archive");
    return 0;
}

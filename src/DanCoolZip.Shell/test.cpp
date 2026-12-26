#define UNICODE
#include <windows.h>
#include <shobjidl.h>
#include <shlobj.h>
#include <cstdio>
#pragma comment(lib, "ole32.lib")
#pragma comment(lib, "shell32.lib")
static const CLSID cls = {0x42dbe024, 0xab21, 0x44ec, {0x97, 0xa0, 0x38, 0xa8, 0xb4, 0x49, 0xe9, 0x05}};
int wmain(int argc, wchar_t **argv)
{
    if (argc != 2)
        return 1;
    CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
    auto h = LoadLibraryW(argv[1]);
    if (!h)
        return 2;
    auto get = (HRESULT(WINAPI *)(REFCLSID, REFIID, void **))GetProcAddress(h, "DllGetClassObject");
    auto unload = (HRESULT(WINAPI *)())GetProcAddress(h, "DllCanUnloadNow");
    if (!get || !unload)
        return 3;
    IClassFactory *f = nullptr;
    if (FAILED(get(cls, IID_PPV_ARGS(&f))))
        return 4;
    IExplorerCommand *c = nullptr;
    if (FAILED(f->CreateInstance(nullptr, IID_PPV_ARGS(&c))))
        return 5;
    f->Release();
    EXPCMDFLAGS flags;
    if (FAILED(c->GetFlags(&flags)) || !(flags & ECF_HASSUBCOMMANDS))
        return 6;
    IEnumExplorerCommand *e = nullptr;
    if (FAILED(c->EnumSubCommands(&e)))
        return 7;
    wchar_t dir[MAX_PATH], name[MAX_PATH];
    GetTempPathW(MAX_PATH, dir);
    GetTempFileNameW(dir, L"dcz", 0, name);
    IShellItem *item = nullptr;
    IShellItemArray *arr = nullptr;
    if (FAILED(SHCreateItemFromParsingName(name, nullptr, IID_PPV_ARGS(&item))) ||
        FAILED(SHCreateShellItemArrayFromShellItem(item, IID_PPV_ARGS(&arr))))
        return 8;
    item->Release();
    IExplorerCommand *child = nullptr;
    ULONG n = 0;
    int count = 0, visible = 0;
    while (e->Next(1, &child, &n) == S_OK)
    {
        EXPCMDSTATE state;
        if (child->GetState(arr, FALSE, &state) != E_PENDING)
            return 9;
        if (FAILED(child->GetState(arr, TRUE, &state)))
            return 10;
        if (state == ECS_ENABLED)
            visible++;
        child->Release();
        count++;
    }
    arr->Release();
    DeleteFileW(name);
    e->Release();
    c->Release();
    if (unload() != S_OK)
        return 11;
    FreeLibrary(h);
    CoUninitialize();
    wprintf(L"children=%d visible_for_single_file=%d unload=ok\n", count, visible);
    return count == 18 && visible == 5 ? 0 : 12;
}

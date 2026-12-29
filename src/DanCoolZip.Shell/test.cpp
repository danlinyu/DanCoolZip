#define UNICODE
#include <windows.h>
#include <shobjidl.h>
#include <shlobj.h>
#include <cstdio>
#pragma comment(lib, "ole32.lib")
#pragma comment(lib, "shell32.lib")
#pragma comment(lib, "user32.lib")
#include <string>
static const CLSID cls = {0x42dbe024, 0xab21, 0x44ec, {0x97, 0xa0, 0x38, 0xa8, 0xb4, 0x49, 0xe9, 0x05}};
static const CLSID classicCls = {
    0xb6634c9a, 0x51f3, 0x41c4, {0xa8, 0x29, 0x9e, 0x35, 0x38, 0xed, 0xf7, 0x63}};
static bool classicTest(HRESULT(WINAPI *get)(REFCLSID, REFIID, void **), const wchar_t *one,
                        const wchar_t *two, bool single)
{
    PIDLIST_ABSOLUTE ids[2]{};
    if (FAILED(SHParseDisplayName(one, nullptr, &ids[0], 0, nullptr)) ||
        FAILED(SHParseDisplayName(two, nullptr, &ids[1], 0, nullptr)))
        return false;
    IDataObject *data = nullptr;
    IShellItemArray *array = nullptr;
    HRESULT hr =
        SHCreateShellItemArrayFromIDLists(single ? 1 : 2, const_cast<PCIDLIST_ABSOLUTE_ARRAY>(ids), &array);
    if (SUCCEEDED(hr))
    {
        hr = array->BindToHandler(nullptr, BHID_DataObject, IID_PPV_ARGS(&data));
        array->Release();
    }
    CoTaskMemFree(ids[0]);
    CoTaskMemFree(ids[1]);
    if (FAILED(hr))
    {
        wprintf(L"data object failure %08lx\n", hr);
        return false;
    }
    IClassFactory *factory = nullptr;
    IShellExtInit *init = nullptr;
    IContextMenu *context = nullptr;
    bool ok = SUCCEEDED(get(classicCls, IID_PPV_ARGS(&factory))) &&
              SUCCEEDED(factory->CreateInstance(nullptr, IID_PPV_ARGS(&init))) &&
              SUCCEEDED(init->QueryInterface(IID_PPV_ARGS(&context))) &&
              SUCCEEDED(init->Initialize(nullptr, data, nullptr));
    data->Release();
    if (!ok)
    {
        wprintf(L"initialize failure\n");
        return false;
    }
    HMENU menu = CreatePopupMenu();
    hr = context->QueryContextMenu(menu, 0, 100, 114, CMF_DEFAULTONLY);
    ok = SUCCEEDED(hr) && HRESULT_CODE(hr) == 0 && GetMenuItemCount(menu) == 0;
    hr = context->QueryContextMenu(menu, 0, 100, 114, 0);
    ok = ok && SUCCEEDED(hr) && HRESULT_CODE(hr) == (single ? 11 : 6) && GetMenuItemCount(menu) == 1;
    wchar_t title[128]{};
    GetMenuStringW(menu, 0, title, 128, MF_BYPOSITION);
    MENUITEMINFOW root{};
    root.cbSize = sizeof(root);
    root.fMask = MIIM_BITMAP;
    ok = ok && GetMenuItemInfoW(menu, 0, TRUE, &root) && root.hbmpItem && wcscmp(title, L"DanCoolZip") == 0;
    HMENU sub = GetSubMenu(menu, 0);
    const wchar_t *batchTitles[] = {L"Extract archives",       L"Test archives",
                                    L"Scan archives",          L"Convert to ZIP archives",
                                    L"Convert to 7z archives", L"Compress with DanCoolZip"};
    const wchar_t *batchVerbs[] = {L"--batch-extract", L"--batch-test", L"--batch-scan",
                                   L"--batch-zip",     L"--batch-7z",   L"--compress"};
    const wchar_t *singleTitles[] = {L"Create ZIP here",
                                     L"Create 7z here",
                                     L"Compress with custom name",
                                     L"Open archive",
                                     L"Extract archive",
                                     L"Extract here (smart)",
                                     L"Test archive",
                                     L"Scan archive",
                                     L"Repair ZIP archive",
                                     L"Split file",
                                     L"Compress with DanCoolZip"};
    const wchar_t *singleVerbs[] = {L"--quick-zip", L"--quick-7z",   L"--quick-custom", L"--open",
                                    L"--extract",   L"--smart",      L"--test",         L"--scan",
                                    L"--repair",    L"--split-file", L"--compress"};
    const auto expected = single ? singleTitles : batchTitles;
    const auto verbs = single ? singleVerbs : batchVerbs;
    UINT expectedCount = single ? 11 : 6;
    ok = ok && sub && GetMenuItemCount(sub) == static_cast<int>(expectedCount);
    for (UINT i = 0; i < expectedCount && ok; ++i)
    {
        wchar_t verb[128]{};
        GetMenuStringW(sub, i, title, 128, MF_BYPOSITION);
        ok =
            wcscmp(title, expected[i]) == 0 && GetMenuItemID(sub, i) == 100 + i &&
            SUCCEEDED(context->GetCommandString(i, GCS_VERBW, nullptr, reinterpret_cast<LPSTR>(verb), 128)) &&
            wcscmp(verb, verbs[i]) == 0;
    }
    CMINVOKECOMMANDINFO invoke{};
    invoke.cbSize = sizeof(invoke);
    invoke.lpVerb = MAKEINTRESOURCEA(expectedCount);
    ok = ok && context->InvokeCommand(&invoke) == E_INVALIDARG;
    DestroyMenu(menu);
    menu = CreatePopupMenu();
    hr = context->QueryContextMenu(menu, 0, 100, 101, 0);
    ok = ok && SUCCEEDED(hr) && HRESULT_CODE(hr) == 2 && GetMenuItemCount(GetSubMenu(menu, 0)) == 2;
    DestroyMenu(menu);
    ok = ok && FAILED(init->Initialize(nullptr, nullptr, nullptr));
    menu = CreatePopupMenu();
    hr = context->QueryContextMenu(menu, 0, 100, 114, 0);
    ok = ok && SUCCEEDED(hr) && HRESULT_CODE(hr) == 0;
    DestroyMenu(menu);
    context->Release();
    init->Release();
    factory->Release();
    return ok;
}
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
    std::wstring zip1 = std::wstring(name) + L".zip";
    std::wstring zip2 = std::wstring(name) + L"-second.zip";
    if (!MoveFileW(name, zip1.c_str()))
        return 13;
    HANDLE zip = CreateFileW(zip2.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, 0, nullptr);
    if (zip == INVALID_HANDLE_VALUE)
        return 14;
    CloseHandle(zip);
    bool classicOk = classicTest(get, zip1.c_str(), zip2.c_str(), true) &&
                     classicTest(get, zip1.c_str(), zip2.c_str(), false);
    DeleteFileW(zip1.c_str());
    DeleteFileW(zip2.c_str());
    if (!classicOk)
        return 15;
    e->Release();
    c->Release();
    if (unload() != S_OK)
        return 11;
    FreeLibrary(h);
    CoUninitialize();
    wprintf(L"children=%d visible_for_single_file=%d unload=ok\n", count, visible);
    return count == 15 && visible == 5 ? 0 : 12;
}

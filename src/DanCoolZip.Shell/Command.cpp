#define UNICODE
#define _UNICODE
#include <windows.h>
#include <appmodel.h>
#include <wrl/client.h>
#include <shobjidl.h>
#include <shlwapi.h>
#include <shlobj.h>
#include <shellapi.h>
#include <string>
#include <memory>
#include <vector>
#include <atomic>
#include <new>
#include <strsafe.h>
#pragma comment(lib, "shlwapi.lib")
#pragma comment(lib, "ole32.lib")
#pragma comment(lib, "advapi32.lib")
#pragma comment(lib, "shell32.lib")
#pragma comment(lib, "user32.lib")
#pragma comment(lib, "gdi32.lib")
static const CLSID CLSID_Command = {
    0x42dbe024, 0xab21, 0x44ec, {0x97, 0xa0, 0x38, 0xa8, 0xb4, 0x49, 0xe9, 0x05}};
static const CLSID CLSID_Classic = {
    0xb6634c9a, 0x51f3, 0x41c4, {0xa8, 0x29, 0x9e, 0x35, 0x38, 0xed, 0xf7, 0x63}};
static HMODULE moduleHandle;
static std::atomic<long> objects{0}, locks{0};
struct Entry
{
    const wchar_t *title;
    const wchar_t *verb;
    enum class Mode
    {
        Any,
        Archive,
        Archives,
        Zip,
        Bh,
        Multiple,
        File,
        FirstPart
    } mode;
    const wchar_t *batchTitle = nullptr;
    const wchar_t *batchVerb = nullptr;

    const wchar_t *label(size_t count) const
    {
        return count > 1 && batchTitle ? batchTitle : title;
    }
    const wchar_t *action(size_t count) const
    {
        return count > 1 && batchVerb ? batchVerb : verb;
    }
};
using Mode = Entry::Mode;
// Share three verbs between single and batch selections. Some Windows
// shells limit how many subcommands they enumerate and show the last
// command unconditionally, so the last action applies to every selection.
static const Entry entries[] = {
    {L"Create ZIP here", L"--quick-zip", Mode::Any},
    {L"Create 7z here", L"--quick-7z", Mode::Any},
    {L"Compress with custom name", L"--quick-custom", Mode::Any},
    {L"Open archive", L"--open", Mode::Archive},
    {L"Extract archive", L"--extract", Mode::Archives, L"Extract archives", L"--batch-extract"},
    {L"Extract here (smart)", L"--smart", Mode::Archive},
    {L"Test archive", L"--test", Mode::Archives, L"Test archives", L"--batch-test"},
    {L"Scan archive", L"--scan", Mode::Archives, L"Scan archives", L"--batch-scan"},
    {L"Repair ZIP archive", L"--repair", Mode::Zip},
    {L"Recover BH files to ZIP", L"--repair", Mode::Bh},
    {L"Convert to ZIP archives", L"--batch-zip", Mode::Multiple},
    {L"Convert to 7z archives", L"--batch-7z", Mode::Multiple},
    {L"Split file", L"--split-file", Mode::File},
    {L"Join parts", L"--join-file", Mode::FirstPart},
    {L"Compress with DanCoolZip", L"--compress", Mode::Any}};
static std::wstring exePath()
{
    wchar_t b[32768];
    DWORD n = GetModuleFileNameW(moduleHandle, b, 32768);
    if (!n || n >= 32768)
        return {};
    std::wstring p(b, n);
    auto i = p.find_last_of(L"\\/");
    if (i == p.npos)
        return {};
    return p.substr(0, i + 1) + L"DanCoolZip.exe";
}
static std::wstring quote(const std::wstring &s)
{
    std::wstring o = L"\"";
    size_t n = 0;
    for (auto c : s)
    {
        if (c == L'\\')
        {
            ++n;
            continue;
        }
        if (c == L'"')
        {
            o.append(n * 2 + 1, L'\\');
            o += c;
        }
        else
        {
            o.append(n, L'\\');
            o += c;
        }
        n = 0;
    }
    o.append(n * 2, L'\\');
    return o + L"\"";
}
static bool archive(const std::wstring &p)
{
    auto ext = PathFindExtensionW(p.c_str());
    const wchar_t *exts[] = {
#include "Extensions.inc"
    };
    for (auto e : exts)
        if (!_wcsicmp(ext, e))
            return true;
    return false;
}
static bool paths(IShellItemArray *a, std::vector<std::wstring> &out)
{
    if (!a)
        return false;
    DWORD count = 0;
    if (FAILED(a->GetCount(&count)) || !count)
        return false;
    for (DWORD i = 0; i < count; i++)
    {
        IShellItem *item = nullptr;
        PWSTR p = nullptr;
        if (FAILED(a->GetItemAt(i, &item)))
            return false;
        HRESULT hr = item->GetDisplayName(SIGDN_FILESYSPATH, &p);
        item->Release();
        if (FAILED(hr) || !p)
            return false;
        try
        {
            out.emplace_back(p);
        }
        catch (...)
        {
            CoTaskMemFree(p);
            return false;
        }
        CoTaskMemFree(p);
    }
    return true;
}
static bool file(const std::wstring &p)
{
    auto attributes = GetFileAttributesW(p.c_str());
    return attributes != INVALID_FILE_ATTRIBUTES && !(attributes & FILE_ATTRIBUTE_DIRECTORY);
}
// A folder can have an archive extension. Check attributes once per selection,
// after ruling out mixed extensions without opening network paths.
struct Selection
{
    size_t count;
    bool regularFile = false;
    bool archives = false;
    bool numberedZip = false;
    const wchar_t *ext = L"";

    explicit Selection(const std::vector<std::wstring> &paths) : count(paths.size())
    {
        if (count == 1)
        {
            regularFile = file(paths[0]);
            archives = regularFile && archive(paths[0]);
            if (regularFile)
            {
                ext = PathFindExtensionW(paths[0].c_str());
                numberedZip = PathMatchSpecW(paths[0].c_str(), L"*.zip.001") != FALSE;
            }
            return;
        }
        for (const auto &path : paths)
            if (!archive(path))
                return;
        for (const auto &path : paths)
            if (!file(path))
                return;
        archives = count > 0;
    }

    bool allows(Mode mode) const
    {
        switch (mode)
        {
        case Mode::Any:
            return count > 0;
        case Mode::Archive:
            return count == 1 && archives;
        case Mode::Archives:
            return archives;
        case Mode::Multiple:
            return count > 1 && archives;
        case Mode::File:
            return regularFile;
        case Mode::Zip:
            return numberedZip || !_wcsicmp(ext, L".zip") || !_wcsicmp(ext, L".zipx") || !_wcsicmp(ext, L".z01");
        case Mode::Bh:
            return !_wcsicmp(ext, L".bh");
        case Mode::FirstPart:
            return !_wcsicmp(ext, L".001");
        }
        return false;
    }
};
// Read the account preference at query time so restoring the modern menu takes effect.
static bool useClassic()
{
    wchar_t value[256]{};
    DWORD size = sizeof(value);
    auto status = RegGetValueW(
        HKEY_CURRENT_USER, LR"(Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32)",
        nullptr, RRF_RT_REG_SZ, nullptr, value, &size);
    return status == ERROR_SUCCESS && value[0] == 0;
}

static bool hasPackagedMenu()
{
    UINT32 count = 0, size = 0;
    auto result = GetPackagesByPackageFamily(L"DanCoolZip.Explorer_dvq171z2xy49g", &count, nullptr,
                                             &size, nullptr);
    return result == ERROR_INSUFFICIENT_BUFFER && count != 0;
}

// CreateProcess limits the command line to 32,767 characters. Build a private
// Unicode environment for longer selections, leaving the caller's block alone.
static HRESULT longSelection(const std::vector<std::wstring> &paths, std::wstring &block,
                             std::wstring &cmd)
{
    if (paths.size() > 100000)
        return HRESULT_FROM_WIN32(ERROR_BUFFER_OVERFLOW);
    constexpr wchar_t prefix[] = L"DANCOOLZIP_SELECTED_";
    std::unique_ptr<wchar_t, decltype(&FreeEnvironmentStringsW)> parent(GetEnvironmentStringsW(),
                                                                       FreeEnvironmentStringsW);
    if (!parent)
        return HRESULT_FROM_WIN32(GetLastError());
    std::wstring tail;
    for (auto p = parent.get(); *p; p += wcslen(p) + 1)
    {
        int order = _wcsnicmp(p, prefix, _countof(prefix) - 1);
        if (order == 0)
        {
            auto suffix = p + _countof(prefix) - 1;
            if (wcsspn(suffix, L"0123456789") == 4 && suffix[4] == L'=')
                continue;
            order = wcsncmp(suffix, L"0000=", 5);
        }
        (order < 0 ? block : tail).append(p, wcslen(p) + 1);
    }
    unsigned chunks = 0;
    size_t used = 0;
    for (const auto &path : paths)
    {
        // A vertical bar cannot occur in a Windows file name.
        if (path.empty() || path.size() > 32766 || path.find(L'|') != path.npos)
            return HRESULT_FROM_WIN32(ERROR_INVALID_NAME);
        if (!used || used + 1 + path.size() > 30000)
        {
            if (chunks == 1024)
                return HRESULT_FROM_WIN32(ERROR_BUFFER_OVERFLOW);
            if (used)
                block.push_back(L'\0');
            wchar_t number[8];
            StringCchPrintfW(number, _countof(number), L"%04u=", chunks++);
            block += prefix;
            block += number;
            used = 0;
        }
        else
        {
            block.push_back(L'|');
            ++used;
        }
        block += path;
        used += path.size();
    }
    block.push_back(L'\0');
    block += tail; // std::wstring contributes the final extra null.
    cmd += L" --shell-selection " + std::to_wstring(paths.size()) + L" " + std::to_wstring(chunks);
    return S_OK;
}

static HRESULT launch(int index, const std::vector<std::wstring> &p)
{
    if (index < 0 || index >= static_cast<int>(_countof(entries)) ||
        !Selection(p).allows(entries[index].mode))
        return E_INVALIDARG;
    try
    {
        auto exe = exePath();
        if (exe.empty())
            return E_FAIL;
        const auto &entry = entries[index];
        const auto verb = entry.action(p.size());
        std::wstring cmd = quote(exe) + L" " + verb;
        size_t header = cmd.size();
        std::wstring environment;
        for (const auto &s : p)
        {
            cmd += L" " + quote(s);
            if (cmd.size() >= 32767)
            {
                if (p.size() == 1)
                    return HRESULT_FROM_WIN32(ERROR_FILENAME_EXCED_RANGE);
                cmd.resize(header);
                HRESULT hr = longSelection(p, environment, cmd);
                if (FAILED(hr))
                    return hr;
                break;
            }
        }
        STARTUPINFOW si{};
        si.cb = sizeof(si);
        PROCESS_INFORMATION pi{};
        if (!CreateProcessW(exe.c_str(), cmd.data(), nullptr, nullptr, FALSE, CREATE_UNICODE_ENVIRONMENT,
                            environment.empty() ? nullptr : environment.data(), nullptr, &si, &pi))
            return HRESULT_FROM_WIN32(GetLastError());
        CloseHandle(pi.hThread);
        CloseHandle(pi.hProcess);
        return S_OK;
    }
    catch (...)
    {
        return E_OUTOFMEMORY;
    }
}

class Command;
class Enumerator : public IEnumExplorerCommand
{
    std::atomic<ULONG> refs{1};
    ULONG pos = 0;

  public:
    Enumerator()
    {
        ++objects;
    }
    ~Enumerator()
    {
        --objects;
    }
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID id, void **v) override
    {
        if (!v)
            return E_POINTER;
        *v = nullptr;
        if (id == IID_IUnknown || id == IID_IEnumExplorerCommand)
        {
            *v = static_cast<IEnumExplorerCommand *>(this);
            AddRef();
            return S_OK;
        }
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override
    {
        return ++refs;
    }
    ULONG STDMETHODCALLTYPE Release() override
    {
        auto n = --refs;
        if (!n)
            delete this;
        return n;
    }
    HRESULT STDMETHODCALLTYPE Next(ULONG, IExplorerCommand **, ULONG *) override;
    HRESULT STDMETHODCALLTYPE Skip(ULONG n) override
    {
        auto remain = (ULONG)_countof(entries) - pos;
        pos += min(n, remain);
        return n <= remain ? S_OK : S_FALSE;
    }
    HRESULT STDMETHODCALLTYPE Reset() override
    {
        pos = 0;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE Clone(IEnumExplorerCommand **out) override
    {
        if (!out)
            return E_POINTER;
        auto p = new (std::nothrow) Enumerator;
        if (!p)
            return E_OUTOFMEMORY;
        p->pos = pos;
        *out = p;
        return S_OK;
    }
};
class Command : public IExplorerCommand
{
    std::atomic<ULONG> refs{1};
    int index;

  public:
    explicit Command(int i) : index(i)
    {
        ++objects;
    }
    ~Command()
    {
        --objects;
    }
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID id, void **v) override
    {
        if (!v)
            return E_POINTER;
        *v = nullptr;
        if (id == IID_IUnknown || id == IID_IExplorerCommand)
        {
            *v = static_cast<IExplorerCommand *>(this);
            AddRef();
            return S_OK;
        }
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override
    {
        return ++refs;
    }
    ULONG STDMETHODCALLTYPE Release() override
    {
        auto n = --refs;
        if (!n)
            delete this;
        return n;
    }
    HRESULT STDMETHODCALLTYPE GetTitle(IShellItemArray *selection, LPWSTR *out) override
    {
        if (!out)
            return E_POINTER;
        if (index < 0)
            return SHStrDupW(L"DanCoolZip", out);
        const auto &entry = entries[index];
        DWORD count = 0;
        if (selection)
            selection->GetCount(&count);
        return SHStrDupW(entry.label(count), out);
    }
    HRESULT STDMETHODCALLTYPE GetIcon(IShellItemArray *, LPWSTR *out) override
    {
        if (!out)
            return E_POINTER;
        try
        {
            auto p = exePath();
            return p.empty() ? E_FAIL : SHStrDupW((p + L",0").c_str(), out);
        }
        catch (...)
        {
            return E_OUTOFMEMORY;
        }
    }
    HRESULT STDMETHODCALLTYPE GetToolTip(IShellItemArray *, LPWSTR *out) override
    {
        if (!out)
            return E_POINTER;
        *out = nullptr;
        return E_NOTIMPL;
    }
    HRESULT STDMETHODCALLTYPE GetCanonicalName(GUID *out) override
    {
        if (!out)
            return E_POINTER;
        *out = CLSID_Command;
        if (index >= 0)
            out->Data1 += index + 1;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetState(IShellItemArray *a, BOOL slow, EXPCMDSTATE *s) override
    {
        if (!s)
            return E_POINTER;
        if (index < 0)
        {
            DWORD count = 0;
            *s = a && SUCCEEDED(a->GetCount(&count)) && count && useClassic() ? ECS_HIDDEN : ECS_ENABLED;
            return S_OK;
        }
        if (!slow)
            return E_PENDING;
        try
        {
            std::vector<std::wstring> p;
            *s = paths(a, p) && Selection(p).allows(entries[index].mode) ? ECS_ENABLED : ECS_HIDDEN;
            return S_OK;
        }
        catch (...)
        {
            return E_OUTOFMEMORY;
        }
    }
    HRESULT STDMETHODCALLTYPE Invoke(IShellItemArray *a, IBindCtx *) override
    {
        if (index < 0)
            return E_NOTIMPL;
        try
        {
            std::vector<std::wstring> p;
            return paths(a, p) ? launch(index, p) : E_INVALIDARG;
        }
        catch (...)
        {
            return E_OUTOFMEMORY;
        }
    }
    HRESULT STDMETHODCALLTYPE GetFlags(EXPCMDFLAGS *out) override
    {
        if (!out)
            return E_POINTER;
        *out = index < 0 ? ECF_HASSUBCOMMANDS : ECF_DEFAULT;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE EnumSubCommands(IEnumExplorerCommand **out) override
    {
        if (!out)
            return E_POINTER;
        *out = nullptr;
        if (index >= 0)
            return E_NOTIMPL;
        *out = new (std::nothrow) Enumerator;
        return *out ? S_OK : E_OUTOFMEMORY;
    }
};
HRESULT Enumerator::Next(ULONG n, IExplorerCommand **out, ULONG *fetched)
{
    if (!out || (!fetched && n != 1))
        return E_POINTER;
    ULONG i = 0;
    for (; i < n && pos < _countof(entries); i++, pos++)
    {
        out[i] = new (std::nothrow) Command(pos);
        if (!out[i])
            break;
    }
    if (fetched)
        *fetched = i;
    return i == n ? S_OK : S_FALSE;
}
class Classic : public IShellExtInit, public IContextMenu, public IObjectWithSite
{
    std::atomic<ULONG> refs{1};
    Microsoft::WRL::ComPtr<IUnknown> site;
    std::vector<std::wstring> selection;
    std::vector<int> shown;
    HBITMAP bitmap = nullptr;

    HBITMAP menuIcon()
    {
        if (bitmap)
            return bitmap;
        auto icon =
            static_cast<HICON>(LoadImageW(moduleHandle, MAKEINTRESOURCEW(101), IMAGE_ICON,
                                          GetSystemMetrics(SM_CXSMICON), GetSystemMetrics(SM_CYSMICON), 0));
        if (!icon)
            return nullptr;
        ICONINFO info{};
        if (GetIconInfo(icon, &info))
        {
            DeleteObject(info.hbmMask);
            bitmap = info.hbmColor;
        }
        DestroyIcon(icon);
        return bitmap;
    }

  public:
    Classic()
    {
        ++objects;
    }
    ~Classic()
    {
        if (bitmap)
            DeleteObject(bitmap);
        --objects;
    }
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID id, void **out) override
    {
        if (!out)
            return E_POINTER;
        *out = nullptr;
        if (id == IID_IUnknown || id == IID_IShellExtInit)
            *out = static_cast<IShellExtInit *>(this);
        else if (id == IID_IContextMenu)
            *out = static_cast<IContextMenu *>(this);
        else if (id == IID_IObjectWithSite)
            *out = static_cast<IObjectWithSite *>(this);
        else
            return E_NOINTERFACE;
        AddRef();
        return S_OK;
    }
    ULONG STDMETHODCALLTYPE AddRef() override
    {
        return ++refs;
    }
    ULONG STDMETHODCALLTYPE Release() override
    {
        auto n = --refs;
        if (!n)
            delete this;
        return n;
    }
    HRESULT STDMETHODCALLTYPE SetSite(IUnknown *owner) override
    {
        site = owner;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetSite(REFIID id, void **out) override
    {
        if (!out)
            return E_POINTER;
        *out = nullptr;
        return site ? site->QueryInterface(id, out) : E_FAIL;
    }
    HRESULT STDMETHODCALLTYPE Initialize(PCIDLIST_ABSOLUTE, IDataObject *data, HKEY) override
    {
        selection.clear();
        shown.clear();
        if (!data)
            return E_INVALIDARG;
        FORMATETC format{CF_HDROP, nullptr, DVASPECT_CONTENT, -1, TYMED_HGLOBAL};
        STGMEDIUM medium{};
        HRESULT hr = data->GetData(&format, &medium);
        if (FAILED(hr))
            return hr;
        try
        {
            HDROP drop = medium.tymed == TYMED_HGLOBAL ? static_cast<HDROP>(medium.hGlobal) : nullptr;
            if (!drop)
            {
                ReleaseStgMedium(&medium);
                return E_INVALIDARG;
            }
            UINT count = DragQueryFileW(drop, 0xFFFFFFFF, nullptr, 0);
            for (UINT i = 0; i < count; ++i)
            {
                UINT length = DragQueryFileW(drop, i, nullptr, 0);
                if (!length)
                {
                    selection.clear();
                    break;
                }
                std::wstring path(static_cast<size_t>(length) + 1, L'\0');
                if (DragQueryFileW(drop, i, path.data(), length + 1) != length)
                {
                    selection.clear();
                    break;
                }
                path.resize(length);
                selection.push_back(std::move(path));
            }
            ReleaseStgMedium(&medium);
            return selection.empty() ? E_INVALIDARG : S_OK;
        }
        catch (...)
        {
            ReleaseStgMedium(&medium);
            selection.clear();
            return E_OUTOFMEMORY;
        }
    }
    HRESULT STDMETHODCALLTYPE QueryContextMenu(HMENU menu, UINT pos, UINT first, UINT last,
                                               UINT flags) override
    {
        shown.clear();
        if ((flags & CMF_DEFAULTONLY) || selection.empty() || first > last)
            return MAKE_HRESULT(SEVERITY_SUCCESS, 0, 0);
        // Windows builds its combined menu in stages and adds packaged commands later.
        // Everypane's quick menu supplies a standalone site and relies on this handler.
        Microsoft::WRL::ComPtr<IObjectWithSite> combined;
        if (site && SUCCEEDED(site.As(&combined)) && !useClassic() && hasPackagedMenu())
            return MAKE_HRESULT(SEVERITY_SUCCESS, 0, 0);
        try
        {
            Selection items(selection);
            for (int i = 0; i < static_cast<int>(_countof(entries)); ++i)
                if (items.allows(entries[i].mode))
                    shown.push_back(i);
            size_t capacity = static_cast<size_t>(last) - first + 1;
            if (shown.size() > capacity)
                shown.resize(capacity);
            if (shown.empty())
                return MAKE_HRESULT(SEVERITY_SUCCESS, 0, 0);
            HMENU sub = CreatePopupMenu();
            if (!sub)
            {
                shown.clear();
                return E_OUTOFMEMORY;
            }
            for (size_t i = 0; i < shown.size(); ++i)
            {
                const auto &entry = entries[shown[i]];
                auto title = entry.label(selection.size());
                if (!AppendMenuW(sub, MF_STRING, first + static_cast<UINT>(i), title))
                {
                    DestroyMenu(sub);
                    shown.clear();
                    return E_FAIL;
                }
            }
            MENUITEMINFOW root{};
            root.cbSize = sizeof(root);
            root.fMask = MIIM_SUBMENU | MIIM_STRING;
            root.hSubMenu = sub;
            wchar_t text[] = L"DanCoolZip";
            root.dwTypeData = text;
            root.hbmpItem = menuIcon();
            if (root.hbmpItem)
                root.fMask |= MIIM_BITMAP;
            if (!InsertMenuItemW(menu, pos, TRUE, &root))
            {
                DestroyMenu(sub);
                shown.clear();
                return E_FAIL;
            }
            return MAKE_HRESULT(SEVERITY_SUCCESS, 0, static_cast<USHORT>(shown.size()));
        }
        catch (...)
        {
            shown.clear();
            return E_OUTOFMEMORY;
        }
    }
    HRESULT STDMETHODCALLTYPE InvokeCommand(CMINVOKECOMMANDINFO *info) override
    {
        if (!info || info->cbSize < sizeof(CMINVOKECOMMANDINFO))
            return E_INVALIDARG;
        try
        {
            int index = -1;
            if (IS_INTRESOURCE(info->lpVerb))
            {
                auto offset = LOWORD(info->lpVerb);
                if (offset >= shown.size())
                    return E_INVALIDARG;
                index = shown[offset];
            }
            else
            {
                const bool unicode =
                    info->cbSize >= sizeof(CMINVOKECOMMANDINFOEX) && (info->fMask & CMIC_MASK_UNICODE);
                wchar_t ansiVerb[128]{};
                if (!unicode &&
                    !MultiByteToWideChar(CP_ACP, 0, info->lpVerb, -1, ansiVerb, _countof(ansiVerb)))
                    return E_INVALIDARG;
                auto verb = unicode ? reinterpret_cast<CMINVOKECOMMANDINFOEX *>(info)->lpVerbW : ansiVerb;
                if (IS_INTRESOURCE(verb))
                    return E_INVALIDARG;
                for (auto i : shown)
                    if (!_wcsicmp(verb, entries[i].action(selection.size())))
                    {
                        index = i;
                        break;
                    }
            }
            return launch(index, selection);
        }
        catch (...)
        {
            return E_OUTOFMEMORY;
        }
    }
    HRESULT STDMETHODCALLTYPE GetCommandString(UINT_PTR id, UINT flags, UINT *, LPSTR out, UINT size) override
    {
        if (id >= shown.size() || !out || !size)
            return E_INVALIDARG;
        const auto &entry = entries[shown[id]];
        const auto verb = entry.action(selection.size());
        if (flags == GCS_VERBW)
            return StringCchCopyW(reinterpret_cast<LPWSTR>(out), size, verb);
        if (flags == GCS_VERBA)
        {
            int n = WideCharToMultiByte(CP_ACP, 0, verb, -1, out, size, nullptr, nullptr);
            return n ? S_OK : HRESULT_FROM_WIN32(GetLastError());
        }
        return E_NOTIMPL;
    }
};
class Factory : public IClassFactory
{
    std::atomic<ULONG> refs{1};
    bool classic;

  public:
    explicit Factory(bool isClassic) : classic(isClassic)
    {
        ++objects;
    }
    ~Factory()
    {
        --objects;
    }
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID id, void **v) override
    {
        if (!v)
            return E_POINTER;
        *v = nullptr;
        if (id == IID_IUnknown || id == IID_IClassFactory)
        {
            *v = static_cast<IClassFactory *>(this);
            AddRef();
            return S_OK;
        }
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override
    {
        return ++refs;
    }
    ULONG STDMETHODCALLTYPE Release() override
    {
        auto n = --refs;
        if (!n)
            delete this;
        return n;
    }
    HRESULT STDMETHODCALLTYPE CreateInstance(IUnknown *outer, REFIID id, void **out) override
    {
        if (outer)
            return CLASS_E_NOAGGREGATION;
        if (!out)
            return E_POINTER;
        *out = nullptr;
        if (classic)
        {
            auto c = new (std::nothrow) Classic;
            if (!c)
                return E_OUTOFMEMORY;
            auto hr = c->QueryInterface(id, out);
            c->Release();
            return hr;
        }
        auto c = new (std::nothrow) Command(-1);
        if (!c)
            return E_OUTOFMEMORY;
        auto hr = c->QueryInterface(id, out);
        c->Release();
        return hr;
    }
    HRESULT STDMETHODCALLTYPE LockServer(BOOL b) override
    {
        if (b)
            ++locks;
        else
            --locks;
        return S_OK;
    }
};
extern "C" HRESULT __stdcall ShellGetClassObject(REFCLSID cls, REFIID id, void **out)
{
    if (!out)
        return E_POINTER;
    *out = nullptr;
    if (cls != CLSID_Command && cls != CLSID_Classic)
        return CLASS_E_CLASSNOTAVAILABLE;
    auto f = new (std::nothrow) Factory(cls == CLSID_Classic);
    if (!f)
        return E_OUTOFMEMORY;
    auto hr = f->QueryInterface(id, out);
    f->Release();
    return hr;
}
extern "C" HRESULT __stdcall ShellCanUnloadNow()
{
    return !objects && !locks ? S_OK : S_FALSE;
}
BOOL WINAPI DllMain(HINSTANCE h, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH)
    {
        moduleHandle = h;
        DisableThreadLibraryCalls(h);
    }
    return TRUE;
}

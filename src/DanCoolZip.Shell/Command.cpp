#define UNICODE
#define _UNICODE
#include <windows.h>
#include <shobjidl.h>
#include <shlwapi.h>
#include <string>
#include <vector>
#include <atomic>
#include <new>
#pragma comment(lib, "shlwapi.lib")
#pragma comment(lib, "ole32.lib")
static const CLSID CLSID_Command = {
    0x42dbe024, 0xab21, 0x44ec, {0x97, 0xa0, 0x38, 0xa8, 0xb4, 0x49, 0xe9, 0x05}};
static HMODULE moduleHandle;
static std::atomic<long> objects{0}, locks{0};
struct Entry
{
    const wchar_t *title;
    const wchar_t *verb;
    enum class Mode
    {
        Any,
        Single,
        Archive,
        Zip,
        Bh,
        Multiple,
        File,
        FirstPart
    } mode;
};
using Mode = Entry::Mode;
static const Entry entries[] = {{L"Compress with DanCoolZip", L"--compress", Mode::Any},
                                {L"Create ZIP here", L"--quick-zip", Mode::Single},
                                {L"Create 7z here", L"--quick-7z", Mode::Single},
                                {L"Compress with custom name", L"--quick-custom", Mode::Single},
                                {L"Open archive", L"--open", Mode::Archive},
                                {L"Extract archive", L"--extract", Mode::Archive},
                                {L"Extract here (smart)", L"--smart", Mode::Archive},
                                {L"Test archive", L"--test", Mode::Archive},
                                {L"Scan archive", L"--scan", Mode::Archive},
                                {L"Repair ZIP archive", L"--repair", Mode::Zip},
                                {L"Recover BH files to ZIP", L"--repair", Mode::Bh},
                                {L"Extract archives", L"--batch-extract", Mode::Multiple},
                                {L"Test archives", L"--batch-test", Mode::Multiple},
                                {L"Scan archives", L"--batch-scan", Mode::Multiple},
                                {L"Convert to ZIP archives", L"--batch-zip", Mode::Multiple},
                                {L"Convert to 7z archives", L"--batch-7z", Mode::Multiple},
                                {L"Split file", L"--split-file", Mode::File},
                                {L"Join files", L"--join-file", Mode::FirstPart}};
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
        if (FAILED(hr))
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
static bool allowed(Mode mode, const std::vector<std::wstring> &p)
{
    if (p.empty())
        return false;
    if (mode == Mode::Any)
        return true;
    if (mode == Mode::Multiple)
    {
        if (p.size() < 2)
            return false;
        for (auto &s : p)
            if (!archive(s) || !file(s))
                return false;
        return true;
    }
    if (p.size() != 1)
        return false;
    if (mode == Mode::Single)
        return true;
    if (!file(p[0]))
        return false;
    auto ext = PathFindExtensionW(p[0].c_str());
    switch (mode)
    {
    case Mode::Zip:
        return !_wcsicmp(ext, L".zip") || !_wcsicmp(ext, L".zipx") || !_wcsicmp(ext, L".z01");
    case Mode::Bh:
        return !_wcsicmp(ext, L".bh");
    case Mode::Archive:
        return archive(p[0]);
    case Mode::File:
        return true;
    case Mode::FirstPart:
        return !_wcsicmp(ext, L".001");
    default:
        return false;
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
    HRESULT STDMETHODCALLTYPE GetTitle(IShellItemArray *, LPWSTR *out) override
    {
        return SHStrDupW(index < 0 ? L"DanCoolZip" : entries[index].title, out);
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
        catch (const std::bad_alloc &)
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
            *s = ECS_ENABLED;
            return S_OK;
        }
        if (!slow)
            return E_PENDING;
        std::vector<std::wstring> p;
        *s = paths(a, p) && allowed(entries[index].mode, p) ? ECS_ENABLED : ECS_HIDDEN;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE Invoke(IShellItemArray *a, IBindCtx *) override
    {
        if (index < 0)
            return E_NOTIMPL;
        std::vector<std::wstring> p;
        if (!paths(a, p) || !allowed(entries[index].mode, p))
            return E_INVALIDARG;
        try
        {
            auto exe = exePath();
            if (exe.empty())
                return E_FAIL;
            std::wstring cmd = quote(exe) + L" " + entries[index].verb;
            for (const auto &s : p)
            {
                cmd += L" " + quote(s);
                if (cmd.size() >= 32767)
                    return HRESULT_FROM_WIN32(ERROR_FILENAME_EXCED_RANGE);
            }
            STARTUPINFOW si{};
            si.cb = sizeof(si);
            PROCESS_INFORMATION pi{};
            if (!CreateProcessW(exe.c_str(), cmd.data(), nullptr, nullptr, FALSE, 0, nullptr, nullptr, &si, &pi))
                return HRESULT_FROM_WIN32(GetLastError());
            CloseHandle(pi.hThread);
            CloseHandle(pi.hProcess);
            return S_OK;
        }
        catch (const std::bad_alloc &)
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
class Factory : public IClassFactory
{
    std::atomic<ULONG> refs{1};

  public:
    Factory()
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
    if (cls != CLSID_Command)
        return CLASS_E_CLASSNOTAVAILABLE;
    auto f = new (std::nothrow) Factory;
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

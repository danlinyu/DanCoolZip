#define UNICODE
#define _UNICODE
#define NOMINMAX
#include "Listing.h"
#include <algorithm>
#include <atomic>
#include <commctrl.h>
#include <new>
#include <propsys.h>
#include <shobjidl.h>
#include <shlwapi.h>
#include <wrl/client.h>

#pragma comment(lib, "comctl32.lib")
#pragma comment(lib, "gdi32.lib")
#pragma comment(lib, "ole32.lib")
#pragma comment(lib, "oleaut32.lib")
#pragma comment(lib, "shlwapi.lib")
#pragma comment(lib, "user32.lib")

namespace
{
using Microsoft::WRL::ComPtr;
constexpr CLSID previewId = {0xe5dc09b0, 0xfb3d, 0x4c96, {0xaf, 0x4d, 0x13, 0x90, 0x8a, 0xc1, 0x37, 0x61}};
HMODULE instance;
std::atomic<long> references{0};

std::wstring sizeText(const PreviewEntry &entry)
{
    if (entry.directory)
        return L"Folder";
    if (!entry.sizeKnown || entry.size > INT64_MAX)
        return L"\u2014";
    if (entry.size == 1)
        return L"1 byte";
    wchar_t text[64]{};
    StrFormatByteSizeW(static_cast<LONGLONG>(entry.size), text, ARRAYSIZE(text));
    return text;
}

class Preview final : public IPreviewHandler,
                      public IInitializeWithStream,
                      public IObjectWithSite,
                      public IOleWindow,
                      public IPreviewHandlerVisuals
{
    ULONG refs = 1;
    ComPtr<IStream> stream;
    ComPtr<IUnknown> site;
    ComPtr<IPreviewHandlerFrame> frame;
    HWND parent = nullptr, panel = nullptr, heading = nullptr, list = nullptr;
    RECT area{};
    COLORREF background = GetSysColor(COLOR_WINDOW), foreground = GetSysColor(COLOR_WINDOWTEXT);
    HFONT font = nullptr, titleFont = nullptr;
    HBRUSH brush = nullptr;

    void layout() const
    {
        if (!heading)
            return;
        const int unit = MulDiv(8, GetDpiForWindow(panel), 96);
        RECT rc{};
        GetClientRect(panel, &rc);
        int width = std::max(0, static_cast<int>(rc.right) - unit * 2);
        int height = std::max(0, static_cast<int>(rc.bottom) - unit * 2);
        int top = list ? 4 * unit : height;
        if (list && width > 0)
        {
            wchar_t title[128]{};
            GetWindowTextW(heading, title, ARRAYSIZE(title));
            RECT label{0, 0, width, 0};
            HDC dc = GetDC(heading);
            if (dc)
            {
                auto old = SelectObject(dc, reinterpret_cast<HFONT>(SendMessageW(heading, WM_GETFONT, 0, 0)));
                DrawTextW(dc, title, -1, &label, DT_CALCRECT | DT_WORDBREAK | DT_NOPREFIX);
                SelectObject(dc, old);
                ReleaseDC(heading, dc);
                top = std::max(top, static_cast<int>(label.bottom) + unit);
            }
        }
        MoveWindow(heading, unit, unit, width, top, TRUE);
        if (list)
        {
            MoveWindow(list, unit, unit + top, width, std::max(0, height - top), TRUE);
            GetClientRect(list, &rc);
            int sizeWidth = rc.right > 24 * unit ? 11 * unit : 0;
            ListView_SetColumnWidth(list, 1, sizeWidth);
            ListView_SetColumnWidth(list, 0, std::max(0, static_cast<int>(rc.right) - sizeWidth));
        }
    }

    static LRESULT CALLBACK windowProc(HWND window, UINT msg, WPARAM w, LPARAM l, UINT_PTR id, DWORD_PTR data)
    {
        auto self = reinterpret_cast<Preview *>(data);
        switch (msg)
        {
        case WM_CTLCOLORSTATIC:
            ::SetTextColor(reinterpret_cast<HDC>(w), self->foreground);
            SetBkColor(reinterpret_cast<HDC>(w), self->background);
            return reinterpret_cast<LRESULT>(self->brush);
        case WM_ERASEBKGND: {
            RECT rc{};
            GetClientRect(window, &rc);
            FillRect(reinterpret_cast<HDC>(w), &rc, self->brush);
            return 1;
        }
        case WM_SIZE:
            self->layout();
            break;
        case WM_NCDESTROY:
            RemoveWindowSubclass(window, windowProc, id);
            self->panel = self->heading = self->list = nullptr;
            break;
        }
        return DefSubclassProc(window, msg, w, l);
    }

    void applyStyle() const
    {
        if (!panel)
            return;
        WPARAM face = reinterpret_cast<WPARAM>(font ? font : GetStockObject(DEFAULT_GUI_FONT));
        SendMessageW(heading, WM_SETFONT, titleFont ? reinterpret_cast<WPARAM>(titleFont) : face, TRUE);
        if (list)
        {
            SendMessageW(list, WM_SETFONT, face, TRUE);
            ListView_SetBkColor(list, background);
            ListView_SetTextBkColor(list, background);
            ListView_SetTextColor(list, foreground);
        }
        RedrawWindow(panel, nullptr, nullptr, RDW_INVALIDATE | RDW_ERASE | RDW_ALLCHILDREN);
    }

    HRESULT show(PreviewListing &contents)
    {
        std::wstring title = contents.message;
        if (title.empty())
        {
            title = contents.format + L"  \u00b7  ";
            if (contents.entries.size() < contents.count)
                title += L"First " + std::to_wstring(contents.entries.size()) + L" of ";
            title += std::to_wstring(contents.count) + (contents.count == 1 ? L" item" : L" items");
            if (contents.containsEncrypted)
                title += L"  \u00b7  Encrypted files";
        }
        INITCOMMONCONTROLSEX controls{sizeof(controls), ICC_LISTVIEW_CLASSES};
        if (!InitCommonControlsEx(&controls))
            return E_FAIL;
        if (!brush)
            brush = CreateSolidBrush(background);
        panel = CreateWindowExW(0, WC_STATIC, L"", WS_CHILD | WS_CLIPCHILDREN, area.left, area.top,
                                area.right - area.left, area.bottom - area.top, parent, nullptr, instance,
                                nullptr);
        if (!panel || !brush || !SetWindowSubclass(panel, windowProc, 1, reinterpret_cast<DWORD_PTR>(this)))
            return E_FAIL;
        heading = CreateWindowExW(0, WC_STATIC, title.c_str(), WS_VISIBLE | WS_CHILD | SS_NOPREFIX, 0, 0, 0,
                                  0, panel, nullptr, instance, nullptr);
        if (!heading)
            return E_FAIL;
        if (!contents.entries.empty())
        {
            list = CreateWindowExW(0, WC_LISTVIEW, L"",
                                   WS_VISIBLE | WS_CHILD | WS_TABSTOP | LVS_REPORT | LVS_SINGLESEL |
                                       LVS_NOSORTHEADER | LVS_SHOWSELALWAYS,
                                   0, 0, 0, 0, panel, nullptr, instance, nullptr);
            if (!list)
                return E_FAIL;
            ListView_SetExtendedListViewStyle(list,
                                              LVS_EX_FULLROWSELECT | LVS_EX_LABELTIP | LVS_EX_DOUBLEBUFFER);
            LVCOLUMNW col{};
            col.mask = LVCF_TEXT | LVCF_FMT;
            wchar_t pathLabel[] = L"Name", sizeLabel[] = L"Size";
            col.pszText = pathLabel;
            if (ListView_InsertColumn(list, 0, &col) < 0)
                return E_FAIL;
            col.pszText = sizeLabel;
            col.fmt = LVCFMT_RIGHT;
            if (ListView_InsertColumn(list, 1, &col) < 0)
                return E_FAIL;
            LVITEMW row{};
            row.mask = LVIF_TEXT;
            for (auto &entry : contents.entries)
            {
                // Keep one row per entry. Do not let directional overrides hide the real suffix.
                for (auto &ch : entry.path)
                    if (ch < L' ' || (ch >= 0x202a && ch <= 0x202e) || (ch >= 0x2066 && ch <= 0x2069))
                        ch = 0xfffd;
                row.pszText = entry.path.data();
                if (ListView_InsertItem(list, &row) < 0)
                    return E_FAIL;
                auto size = sizeText(entry);
                ListView_SetItemText(list, row.iItem, 1, size.data());
                ++row.iItem;
            }
        }
        applyStyle();
        layout();
        ShowWindow(panel, SW_SHOWNOACTIVATE);
        return S_OK;
    }

  public:
    Preview()
    {
        ++references;
    }
    ~Preview()
    {
        Unload();
        if (font)
            DeleteObject(font);
        if (titleFont)
            DeleteObject(titleFont);
        if (brush)
            DeleteObject(brush);
        --references;
    }
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void **out) override
    {
        if (!out)
            return E_POINTER;
        *out = nullptr;
        if (iid == IID_IUnknown || iid == IID_IPreviewHandler)
            *out = static_cast<IPreviewHandler *>(this);
        else if (iid == IID_IInitializeWithStream)
            *out = static_cast<IInitializeWithStream *>(this);
        else if (iid == IID_IObjectWithSite)
            *out = static_cast<IObjectWithSite *>(this);
        else if (iid == IID_IOleWindow)
            *out = static_cast<IOleWindow *>(this);
        else if (iid == IID_IPreviewHandlerVisuals)
            *out = static_cast<IPreviewHandlerVisuals *>(this);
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
    HRESULT STDMETHODCALLTYPE Initialize(IStream *source, DWORD) override
    {
        if (!source)
            return E_INVALIDARG;
        if (stream || panel)
            return HRESULT_FROM_WIN32(ERROR_ALREADY_INITIALIZED);
        stream = source;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE SetWindow(HWND host, const RECT *bounds) override
    {
        if (!host || !bounds)
            return E_INVALIDARG;
        if (panel && host != parent && !SetParent(panel, host))
            return E_FAIL;
        parent = host;
        return SetRect(bounds);
    }
    HRESULT STDMETHODCALLTYPE SetRect(const RECT *bounds) override
    {
        if (!bounds)
            return E_POINTER;
        area = *bounds;
        if (panel)
            MoveWindow(panel, area.left, area.top, area.right - area.left, area.bottom - area.top, TRUE);
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE DoPreview() override
    {
        if (!stream || !parent || panel)
            return E_UNEXPECTED;
        HRESULT hr = E_FAIL;
        try
        {
            auto data = ReadListing(stream.Get(), instance);
            stream.Reset();
            hr = show(data);
        }
        catch (const std::bad_alloc &)
        {
            hr = E_OUTOFMEMORY;
        }
        catch (...)
        {
            hr = E_FAIL;
        }
        if (FAILED(hr))
            Unload();
        return hr;
    }
    HRESULT STDMETHODCALLTYPE Unload() override
    {
        if (panel)
            DestroyWindow(panel);
        panel = heading = list = nullptr;
        stream.Reset();
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE SetFocus() override
    {
        if (!panel)
            return E_FAIL;
        ::SetFocus(list ? list : panel);
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE QueryFocus(HWND *window) override
    {
        if (!window)
            return E_POINTER;
        *window = GetFocus();
        return *window ? S_OK : E_FAIL;
    }
    HRESULT STDMETHODCALLTYPE TranslateAccelerator(MSG *message) override
    {
        return frame ? frame->TranslateAccelerator(message) : S_FALSE;
    }
    HRESULT STDMETHODCALLTYPE SetSite(IUnknown *owner) override
    {
        site = owner;
        frame.Reset();
        if (site)
            site.As(&frame);
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetSite(REFIID iid, void **out) override
    {
        if (!out)
            return E_POINTER;
        *out = nullptr;
        return site ? site->QueryInterface(iid, out) : E_FAIL;
    }
    HRESULT STDMETHODCALLTYPE GetWindow(HWND *window) override
    {
        if (!window)
            return E_POINTER;
        *window = panel;
        return panel ? S_OK : E_FAIL;
    }
    HRESULT STDMETHODCALLTYPE ContextSensitiveHelp(BOOL) override
    {
        return E_NOTIMPL;
    }
    HRESULT STDMETHODCALLTYPE SetBackgroundColor(COLORREF color) override
    {
        HBRUSH next = CreateSolidBrush(color);
        if (!next)
            return E_OUTOFMEMORY;
        if (brush)
            DeleteObject(brush);
        brush = next;
        background = color;
        applyStyle();
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE SetTextColor(COLORREF color) override
    {
        foreground = color;
        applyStyle();
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE SetFont(const LOGFONTW *value) override
    {
        if (!value)
            return E_POINTER;
        HFONT next = CreateFontIndirectW(value);
        if (!next)
            return E_OUTOFMEMORY;
        auto title = *value;
        title.lfWeight = FW_SEMIBOLD;
        title.lfHeight = MulDiv(title.lfHeight, 5, 4);
        HFONT old = font, oldTitle = titleFont;
        font = next;
        titleFont = CreateFontIndirectW(&title);
        applyStyle();
        layout();
        if (old)
            DeleteObject(old);
        if (oldTitle)
            DeleteObject(oldTitle);
        return S_OK;
    }
};

class Factory final : public IClassFactory
{
    std::atomic<ULONG> refs{1};

  public:
    Factory()
    {
        ++references;
    }
    ~Factory()
    {
        --references;
    }
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void **out) override
    {
        if (!out)
            return E_POINTER;
        *out = nullptr;
        if (iid != IID_IUnknown && iid != IID_IClassFactory)
            return E_NOINTERFACE;
        *out = static_cast<IClassFactory *>(this);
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
    HRESULT STDMETHODCALLTYPE CreateInstance(IUnknown *outer, REFIID iid, void **out) override
    {
        if (!out)
            return E_POINTER;
        *out = nullptr;
        if (outer)
            return CLASS_E_NOAGGREGATION;
        auto item = new (std::nothrow) Preview;
        if (!item)
            return E_OUTOFMEMORY;
        HRESULT hr = item->QueryInterface(iid, out);
        item->Release();
        return hr;
    }
    HRESULT STDMETHODCALLTYPE LockServer(BOOL lock) override
    {
        references += lock ? 1 : -1;
        return S_OK;
    }
};
} // namespace

STDAPI DllGetClassObject(REFCLSID id, REFIID iid, void **out)
{
    if (!out)
        return E_POINTER;
    *out = nullptr;
    if (id != previewId)
        return CLASS_E_CLASSNOTAVAILABLE;
    auto factory = new (std::nothrow) Factory;
    if (!factory)
        return E_OUTOFMEMORY;
    HRESULT hr = factory->QueryInterface(iid, out);
    factory->Release();
    return hr;
}

STDAPI DllCanUnloadNow()
{
    return references ? S_FALSE : S_OK;
}

BOOL WINAPI DllMain(HINSTANCE dll, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH)
        instance = dll;
    return TRUE;
}

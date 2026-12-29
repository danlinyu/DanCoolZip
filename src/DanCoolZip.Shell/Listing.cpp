#include "Listing.h"

#include <algorithm>
#include <cstring>
#include <new>
#include <propidl.h>
#include <oleauto.h>

namespace
{
using UInt32 = uint32_t;
using Int32 = int32_t;
using UInt64 = uint64_t;
using Int64 = int64_t;
constexpr UInt32 kPreviewLimit = 200;
// The interface IDs and vtable order follow the public 7-Zip SDK ABI.
const GUID kInStreamId = {0x23170F69, 0x40C1, 0x278A, {0, 0, 0, 3, 0, 3, 0, 0}};
const GUID kSequentialInStreamId = {0x23170F69, 0x40C1, 0x278A, {0, 0, 0, 3, 0, 1, 0, 0}};
const GUID kInArchiveId = {0x23170F69, 0x40C1, 0x278A, {0, 0, 0, 6, 0, 0x60, 0, 0}};

struct SevenStream : IUnknown
{
    virtual HRESULT STDMETHODCALLTYPE Read(void *, UInt32, UInt32 *) = 0;
    virtual HRESULT STDMETHODCALLTYPE Seek(Int64, UInt32, UInt64 *) = 0;
};
struct SevenArchive : IUnknown
{
    virtual HRESULT STDMETHODCALLTYPE Open(SevenStream *, const UInt64 *, IUnknown *) = 0;
    virtual HRESULT STDMETHODCALLTYPE Close() = 0;
    virtual HRESULT STDMETHODCALLTYPE GetNumberOfItems(UInt32 *) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetProperty(UInt32, PROPID, PROPVARIANT *) = 0;
    virtual HRESULT STDMETHODCALLTYPE Extract(const UInt32 *, UInt32, Int32, IUnknown *) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetArchiveProperty(PROPID, PROPVARIANT *) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetNumberOfProperties(UInt32 *) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetPropertyInfo(UInt32, BSTR *, PROPID *, VARTYPE *) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetNumberOfArchiveProperties(UInt32 *) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetArchivePropertyInfo(UInt32, BSTR *, PROPID *, VARTYPE *) = 0;
};
using CreateObjectFn = HRESULT(WINAPI *)(const GUID *, const GUID *, void **);
using GetNumberOfFormatsFn = HRESULT(WINAPI *)(UInt32 *);
using GetHandlerPropertyFn = HRESULT(WINAPI *)(UInt32, PROPID, PROPVARIANT *);

class Input final : public SevenStream
{
  public:
    explicit Input(IStream *stream) : stream_(stream), started_(GetTickCount64())
    {
        stream_->AddRef();
    }
    ~Input()
    {
        stream_->Release();
    }
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void **result) override
    {
        if (!result)
            return E_POINTER;
        *result = nullptr;
        if (iid == IID_IUnknown || iid == kInStreamId || iid == kSequentialInStreamId)
        {
            *result = static_cast<SevenStream *>(this);
            AddRef();
            return S_OK;
        }
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override
    {
        return static_cast<ULONG>(InterlockedIncrement(&refs_));
    }
    ULONG STDMETHODCALLTYPE Release() override
    {
        LONG refs = InterlockedDecrement(&refs_);
        if (!refs)
            delete this;
        return static_cast<ULONG>(refs);
    }
    HRESULT STDMETHODCALLTYPE Read(void *data, UInt32 size, UInt32 *processed) override
    {
        if (processed)
            *processed = 0;
        if (limited())
            return E_ABORT;
        if (size > kMaxBytes - bytes_)
        {
            exhausted_ = true;
            return E_ABORT;
        }
        ULONG done = 0;
        HRESULT hr = stream_->Read(data, size, &done);
        bytes_ += done;
        if (processed)
            *processed = done;
        return hr == S_FALSE ? S_OK : hr;
    }
    HRESULT STDMETHODCALLTYPE Seek(Int64 offset, UInt32 origin, UInt64 *position) override
    {
        if (limited() || origin > STREAM_SEEK_END)
            return E_ABORT;
        LARGE_INTEGER move;
        move.QuadPart = offset;
        ULARGE_INTEGER actual = {};
        HRESULT hr = stream_->Seek(move, origin, &actual);
        if (SUCCEEDED(hr) && position)
            *position = actual.QuadPart;
        return hr;
    }
    bool exhausted() const
    {
        return exhausted_;
    }

  private:
    bool limited()
    {
        if (++operations_ > 200000 || GetTickCount64() - started_ > 5000)
            exhausted_ = true;
        return exhausted_;
    }
    static constexpr UInt64 kMaxBytes = 64ull * 1024 * 1024;
    IStream *stream_;
    LONG refs_ = 1;
    UInt64 bytes_ = 0;
    unsigned operations_ = 0;
    ULONGLONG started_;
    bool exhausted_ = false;
};

struct Variant
{
    PROPVARIANT value;
    Variant()
    {
        PropVariantInit(&value);
    }
    ~Variant()
    {
        PropVariantClear(&value);
    }
};
struct Library
{
    HMODULE handle;
    ~Library()
    {
        if (handle)
            FreeLibrary(handle);
    }
};
struct Archive
{
    SevenArchive *handle = nullptr;
    bool opened = false;
    ~Archive()
    {
        if (handle)
        {
            if (opened)
                handle->Close();
            handle->Release();
        }
    }
};
struct InputRef
{
    Input *handle;
    ~InputRef()
    {
        if (handle)
            handle->Release();
    }
};

HMODULE LoadEngine(HMODULE module)
{
    if (!module)
        return nullptr;
    wchar_t path[32768];
    DWORD length = GetModuleFileNameW(module, path, static_cast<DWORD>(_countof(path)));
    if (!length || length >= _countof(path))
        return nullptr;
    std::wstring filename(path, length);
    size_t slash = filename.find_last_of(L"\\/");
    if (slash == std::wstring::npos)
        return nullptr;
    filename.resize(slash + 1);
    filename += L"x64\\7z.dll";
    return LoadLibraryExW(filename.c_str(), nullptr,
                          LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
}

struct Format
{
    std::wstring name;
    GUID clsid;
};

std::vector<Format> Formats(GetNumberOfFormatsFn countFn, GetHandlerPropertyFn propFn)
{
    std::vector<Format> formats;
    UInt32 count = 0;
    if (!countFn || !propFn || FAILED(countFn(&count)) || count > 256)
        return formats;
    static const wchar_t *wanted[] = {L"7z",  L"ZIP",  L"RAR", L"RAR5", L"CAB", L"TAR", L"ARJ",
                                      L"LZH", L"CPIO", L"AR",  L"WIM",  L"UDF", L"ISO"};
    // Keep the probe order stable. Hybrid discs should prefer UDF to ISO.
    formats.resize(std::size(wanted));
    for (UInt32 i = 0; i < count; ++i)
    {
        Variant label;
        if (FAILED(propFn(i, 0, &label.value)) || label.value.vt != VT_BSTR || !label.value.bstrVal)
            continue;
        for (size_t slot = 0; slot < std::size(wanted); ++slot)
        {
            if (_wcsicmp(label.value.bstrVal, wanted[slot]) != 0)
                continue;
            Variant id;
            if (FAILED(propFn(i, 1, &id.value)) || id.value.vt != VT_BSTR || !id.value.bstrVal ||
                SysStringByteLen(id.value.bstrVal) != sizeof(GUID))
                continue;
            auto &format = formats[slot];
            format.name = wanted[slot];
            std::memcpy(&format.clsid, id.value.bstrVal, sizeof(GUID));
            break;
        }
    }
    formats.erase(
        std::remove_if(formats.begin(), formats.end(), [](const auto &f) { return f.name.empty(); }),
        formats.end());
    return formats;
}

uint16_t Little16(const unsigned char *p)
{
    return static_cast<uint16_t>(p[0] | (static_cast<uint16_t>(p[1]) << 8));
}
uint32_t Little32(const unsigned char *p)
{
    return static_cast<uint32_t>(p[0]) | (static_cast<uint32_t>(p[1]) << 8) |
           (static_cast<uint32_t>(p[2]) << 16) | (static_cast<uint32_t>(p[3]) << 24);
}
bool ReadExact(Input *input, void *buffer, UInt32 length)
{
    auto *p = static_cast<unsigned char *>(buffer);
    while (length)
    {
        UInt32 got = 0;
        if (FAILED(input->Read(p, length, &got)) || !got)
            return false;
        p += got;
        length -= got;
    }
    return true;
}
std::wstring BhName(const char *bytes, int length)
{
    UINT codepage = CP_UTF8;
    int chars = MultiByteToWideChar(codepage, MB_ERR_INVALID_CHARS, bytes, length, nullptr, 0);
    if (!chars)
    {
        codepage = 437;
        chars = MultiByteToWideChar(codepage, 0, bytes, length, nullptr, 0);
    }
    if (!chars)
        return L"(unnamed)";
    std::wstring name(static_cast<size_t>(chars), L'\0');
    if (!MultiByteToWideChar(codepage, 0, bytes, length, &name[0], chars))
        return L"(unnamed)";
    std::replace(name.begin(), name.end(), L'\\', L'/');
    return name;
}
// Returns false only when the stream does not start with the BH signature.
bool ReadBh(Input *input, PreviewListing &listing)
{
    unsigned char first[4];
    if (FAILED(input->Seek(0, STREAM_SEEK_SET, nullptr)) || !ReadExact(input, first, sizeof(first)) ||
        std::memcmp(first, "BH\x05\x07", sizeof(first)) != 0)
        return false;
    listing.format = L"BH";
    UInt64 length = 0;
    if (FAILED(input->Seek(0, STREAM_SEEK_END, &length)) || FAILED(input->Seek(0, STREAM_SEEK_SET, nullptr)))
    {
        listing.message = L"Archive metadata could not be read.";
        return true;
    }
    UInt64 position = 0;
    while (position < length)
    {
        unsigned char header[37];
        if (length - position < sizeof(header) || !ReadExact(input, header, sizeof(header)) ||
            std::memcmp(header, "BH\x05\x07", 4) != 0)
            break;
        const uint16_t nameLength = Little16(header + 33);
        const uint16_t extraLength = Little16(header + 35);
        const uint32_t packed = Little32(header + 15);
        const uint32_t size = Little32(header + 19);
        const UInt64 span = sizeof(header) + static_cast<UInt64>(nameLength) + extraLength + packed;
        if (!nameLength || nameLength > 258 ||
            Little16(header + 4) != sizeof(header) + nameLength + extraLength || span > length - position ||
            listing.count == UINT32_MAX)
            break;
        char name[258];
        if (!ReadExact(input, name, nameLength))
            break;
        // Match the plain FilZip 3.06 exception in BhReader.
        const bool filZip = std::memcmp(header + 6, "\x25\xd5\x00\x01\x08", 5) == 0 &&
                            Little32(header + 23) == 0 && size && !extraLength && Little16(header + 27) == 32;
        if (!filZip && (header[9] & 1))
            listing.containsEncrypted = true;
        if (listing.entries.size() < kPreviewLimit)
        {
            PreviewEntry entry;
            entry.path = BhName(name, nameLength);
            entry.directory = (Little16(header + 27) & FILE_ATTRIBUTE_DIRECTORY) != 0 ||
                              (header[10] == 0 && size == 0 && packed == 0 &&
                               (name[nameLength - 1] == '/' || name[nameLength - 1] == '\\'));
            entry.size = size;
            entry.sizeKnown = true;
            listing.entries.push_back(std::move(entry));
        }
        ++listing.count;
        position += span;
        if (FAILED(input->Seek(static_cast<Int64>(position), STREAM_SEEK_SET, nullptr)))
            break;
    }
    if (position != length)
    {
        listing.entries.clear();
        listing.count = 0;
        listing.message = input->exhausted() ? L"Archive preview exceeded its read limit."
                                             : L"Archive metadata is invalid or incomplete.";
    }
    return true;
}

bool FillListing(SevenArchive *archive, PreviewListing &listing)
{
    UInt32 count = 0;
    if (FAILED(archive->GetNumberOfItems(&count)))
        return false;
    listing.count = count;
    for (UInt32 i = 0; i < (std::min)(count, kPreviewLimit); ++i)
    {
        PreviewEntry entry;
        Variant path;
        if (FAILED(archive->GetProperty(i, 3, &path.value)))
            return false;
        if (path.value.vt == VT_BSTR && path.value.bstrVal)
        {
            UINT length = SysStringLen(path.value.bstrVal);
            if (length > 32768)
                return false;
            entry.path.assign(path.value.bstrVal, length);
        }
        if (entry.path.empty())
            entry.path = L"(unnamed)";
        Variant dir;
        if (FAILED(archive->GetProperty(i, 6, &dir.value)))
            return false;
        entry.directory = dir.value.vt == VT_BOOL && dir.value.boolVal != VARIANT_FALSE;
        Variant encrypted;
        if (SUCCEEDED(archive->GetProperty(i, 15, &encrypted.value)) && encrypted.value.vt == VT_BOOL &&
            encrypted.value.boolVal != VARIANT_FALSE)
            listing.containsEncrypted = true;
        Variant size;
        if (FAILED(archive->GetProperty(i, 7, &size.value)))
            return false;
        if (size.value.vt == VT_UI8)
        {
            entry.size = size.value.uhVal.QuadPart;
            entry.sizeKnown = true;
        }
        else if (size.value.vt == VT_UI4)
        {
            entry.size = size.value.ulVal;
            entry.sizeKnown = true;
        }
        listing.entries.push_back(std::move(entry));
    }
    return true;
}
} // namespace

PreviewListing ReadListing(IStream *source, HMODULE module)
{
    PreviewListing listing;
    if (!source)
    {
        listing.message = L"Archive stream is unavailable.";
        return listing;
    }
    try
    {
        InputRef input{new Input(source)};
        if (ReadBh(input.handle, listing))
            return listing;
        Library engine{LoadEngine(module)};
        if (!engine.handle)
        {
            listing.message = L"Archive engine is unavailable.";
            return listing;
        }
        auto create = reinterpret_cast<CreateObjectFn>(GetProcAddress(engine.handle, "CreateObject"));
        auto count =
            reinterpret_cast<GetNumberOfFormatsFn>(GetProcAddress(engine.handle, "GetNumberOfFormats"));
        auto property =
            reinterpret_cast<GetHandlerPropertyFn>(GetProcAddress(engine.handle, "GetHandlerProperty2"));
        if (!create || !count || !property)
        {
            listing.message = L"Archive engine is incompatible.";
            return listing;
        }
        auto formats = Formats(count, property);
        const UInt64 maxStart = 0;
        for (const auto &format : formats)
        {
            if (FAILED(input.handle->Seek(0, STREAM_SEEK_SET, nullptr)))
                break;
            Archive archive;
            if (FAILED(create(&format.clsid, &kInArchiveId, reinterpret_cast<void **>(&archive.handle))) ||
                !archive.handle)
                continue;
            if (archive.handle->Open(input.handle, &maxStart, nullptr) != S_OK)
                continue;
            archive.opened = true;
            listing.format = format.name;
            if (!FillListing(archive.handle, listing))
            {
                listing.entries.clear();
                listing.count = 0;
                listing.message = L"Archive metadata could not be read.";
            }
            return listing;
        }
        listing.message = input.handle->exhausted()
                              ? L"Archive preview exceeded its read limit."
                              : L"Archive is invalid, unsupported, or requires a password.";
    }
    catch (const std::bad_alloc &)
    {
        listing.entries.clear();
        listing.count = 0;
        listing.message = L"Archive preview is too large.";
    }
    catch (...)
    {
        listing.entries.clear();
        listing.count = 0;
        listing.message = L"Archive metadata could not be read.";
    }
    return listing;
}

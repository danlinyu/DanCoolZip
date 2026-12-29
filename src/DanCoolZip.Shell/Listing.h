#pragma once

#include <windows.h>
#include <objidl.h>
#include <cstdint>
#include <string>
#include <vector>

struct PreviewEntry
{
    std::wstring path;
    bool directory = false;
    uint64_t size = 0;
    bool sizeKnown = false;
};

struct PreviewListing
{
    std::vector<PreviewEntry> entries;
    std::wstring format;
    uint32_t count = 0;
    bool containsEncrypted = false;
    std::wstring message;
};

PreviewListing ReadListing(IStream *source, HMODULE module);

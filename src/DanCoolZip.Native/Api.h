#pragma once
// A return value of 1 commits the output, 0 asks the caller to use the general
// engine, and -1 aborts because a source changed. Never retry committed work.
using Check = int(__cdecl*)(int progress);
using Verify = int(__cdecl*)(unsigned index, const wchar_t* name, int directory, unsigned size, unsigned crc);
using Run = int(__cdecl*)(unsigned mode, unsigned count, const wchar_t** paths, const wchar_t* destination,
    unsigned workers, Check check, Verify verify, wchar_t* result, unsigned capacity);
enum Operation : unsigned { Fast = 1, Balanced, Smart, ExtractAll };

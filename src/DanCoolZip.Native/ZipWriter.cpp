#include "Engine.h"
#include <zlib.h>
#include <limits>

namespace dcz {
namespace {
constexpr size_t BlockSize = 512u << 10;

struct Block {
    size_t file, offset, size;
    Bytes compressed;
    uint32_t crc = 0;
};

struct Entry {
    std::string name;
    Bytes input;
    size_t first = 0, count = 0;
    uint32_t crc = 0, packed = 0, offset = 0;
    uint16_t time = 0, date = 0, method = 0;
};

void U16(Bytes& out, uint16_t value) {
    out.push_back(static_cast<uint8_t>(value));
    out.push_back(static_cast<uint8_t>(value >> 8));
}

void U32(Bytes& out, uint32_t value) {
    U16(out, static_cast<uint16_t>(value));
    U16(out, static_cast<uint16_t>(value >> 16));
}

void Timestamp(const FILETIME& utc, uint16_t& date, uint16_t& time) {
    SYSTEMTIME instant{}, t{};
    // DOS timestamps use the offset on the file date, including daylight saving.
    if (!FileTimeToSystemTime(&utc, &instant) || !SystemTimeToTzSpecificLocalTimeEx(nullptr, &instant, &t)) {
        date = 0x21;
        time = 0;
        return;
    }
    if (t.wYear < 1980) { date = 0x21; time = 0; return; }
    if (t.wYear > 2107) { date = 0xff9f; time = 0xbf7d; return; }
    date = static_cast<uint16_t>(((t.wYear - 1980) << 9) | (t.wMonth << 5) | t.wDay);
    time = static_cast<uint16_t>((t.wHour << 11) | (t.wMinute << 5) | (t.wSecond / 2));
}

void Compress(Block& block, const Entry& entry, bool last) {
    const auto* source = entry.input.data() + block.offset;
    block.crc = static_cast<uint32_t>(crc32(0, source, static_cast<uInt>(block.size)));
    z_stream stream{};
    Require(deflateInit2(&stream, 6, Z_DEFLATED, -MAX_WBITS, 8, Z_DEFAULT_STRATEGY) == Z_OK);
    try {
        // The preceding 32 KiB are already in the decoder's window after Z_SYNC_FLUSH.
        if (block.offset) Require(deflateSetDictionary(&stream, source - 32768, 32768) == Z_OK);
        const uLong bound = deflateBound(&stream, static_cast<uLong>(block.size));
        block.compressed.resize(static_cast<size_t>(bound) + 16);
        stream.next_in = const_cast<Bytef*>(source);
        stream.avail_in = static_cast<uInt>(block.size);
        stream.next_out = block.compressed.data();
        stream.avail_out = static_cast<uInt>(block.compressed.size());
        const int result = deflate(&stream, last ? Z_FINISH : Z_SYNC_FLUSH);
        Require(result == (last ? Z_STREAM_END : Z_OK));
        Require(stream.avail_in == 0 && stream.avail_out != 0);
        block.compressed.resize(static_cast<size_t>(stream.total_out));
    } catch (...) {
        deflateEnd(&stream);
        throw;
    }
    deflateEnd(&stream);
}

void Header(Bytes& out, const Entry& entry) {
    U16(out, 20); U16(out, 0x800); U16(out, entry.method);
    U16(out, entry.time); U16(out, entry.date);
    U32(out, entry.crc); U32(out, entry.packed);
    U32(out, static_cast<uint32_t>(entry.input.size()));
    U16(out, static_cast<uint16_t>(entry.name.size()));
}
}

void CreateZip(const Items& files, HANDLE output, const Context& ctx) {
    Require(files.size() <= 16000);
    size_t total = 0;
    std::vector<Entry> entries(files.size());
    for (size_t i = 0; i < files.size(); ++i) {
        const Item& file = files[i];
        Require(file.size <= Limit - total);
        total += file.size;
        Entry& entry = entries[i];
        entry.name = Utf8(file.name);
        if (file.directory) entry.name.push_back('/');
        Require(!entry.name.empty() && entry.name.size() <= 65535);
        Require(!file.directory || file.size == 0);
        Timestamp(file.modified, entry.date, entry.time);
    }
    ctx.check();
    Parallel(ctx.workers, files.size(), [&](size_t i) {
        if (!files[i].directory) entries[i].input = Read(files[i]);
    });
    ctx.check();
    std::vector<Block> blocks;
    for (size_t i = 0; i < files.size(); ++i) {
        Entry& entry = entries[i];
        Require(entry.input.size() == files[i].size);
        entry.first = blocks.size();
        for (size_t pos = 0; pos < entry.input.size(); pos += BlockSize) {
            Block block{};
            block.file = i;
            block.offset = pos;
            block.size = (std::min)(BlockSize, entry.input.size() - pos);
            blocks.push_back(std::move(block));
        }
        entry.count = blocks.size() - entry.first;
    }
    Parallel(ctx.workers, blocks.size(), [&](size_t i) {
        Block& block = blocks[i];
        const Entry& entry = entries[block.file];
        Compress(block, entry, i + 1 == entry.first + entry.count);
    });
    ctx.check();
    for (Entry& entry : entries) {
        size_t packed = 0;
        uLong crc = crc32(0, Z_NULL, 0);
        for (size_t j = 0; j < entry.count; ++j) {
            const Block& block = blocks[entry.first + j];
            packed += block.compressed.size();
            crc = crc32_combine(crc, block.crc, static_cast<z_off_t>(block.size));
        }
        entry.crc = static_cast<uint32_t>(crc);
        if (entry.count && packed < entry.input.size()) {
            entry.method = 8;
            entry.packed = static_cast<uint32_t>(packed);
        } else {
            entry.packed = static_cast<uint32_t>(entry.input.size());
        }
    }
    uint64_t offset = 0;
    for (size_t i = 0; i < entries.size(); ++i) {
        ctx.check();
        Entry& entry = entries[i];
        Require(offset <= (std::numeric_limits<uint32_t>::max)());
        entry.offset = static_cast<uint32_t>(offset);
        Bytes header;
        U32(header, 0x04034b50); Header(header, entry); U16(header, 0);
        header.insert(header.end(), entry.name.begin(), entry.name.end());
        Write(output, header.data(), header.size());
        if (entry.method == 8) {
            for (size_t j = 0; j < entry.count; ++j) {
                const Bytes& data = blocks[entry.first + j].compressed;
                Write(output, data.data(), data.size());
            }
        } else if (!entry.input.empty()) {
            Write(output, entry.input.data(), entry.input.size());
        }
        offset += header.size() + entry.packed;
        ctx.progress(static_cast<unsigned>((i + 1) * 100 / entries.size()));
    }
    Require(offset <= (std::numeric_limits<uint32_t>::max)());
    const uint32_t centralOffset = static_cast<uint32_t>(offset);
    for (size_t i = 0; i < entries.size(); ++i) {
        const Entry& entry = entries[i];
        Bytes header;
        U32(header, 0x02014b50); U16(header, 20); Header(header, entry);
        U16(header, 0); U16(header, 0); U16(header, 0); U16(header, 0);
        U32(header, files[i].directory ? 0x10 : 0); U32(header, entry.offset);
        header.insert(header.end(), entry.name.begin(), entry.name.end());
        Write(output, header.data(), header.size());
        offset += header.size();
    }
    Require(offset <= (std::numeric_limits<uint32_t>::max)());
    Bytes end;
    U32(end, 0x06054b50); U16(end, 0); U16(end, 0);
    U16(end, static_cast<uint16_t>(entries.size())); U16(end, static_cast<uint16_t>(entries.size()));
    U32(end, static_cast<uint32_t>(offset - centralOffset)); U32(end, centralOffset); U16(end, 0);
    Write(output, end.data(), end.size());
}
}

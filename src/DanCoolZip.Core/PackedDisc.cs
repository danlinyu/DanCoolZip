using System.Buffers.Binary;
using System.IO.Compression;
using System.IO.Hashing;
using SharpCompress.Compressors.BZip2;

namespace DanCoolZip.Core;

public static partial class ArchiveEngine
{
    // Expand one ordinary, unencrypted disc image. All member names still pass through the ISO reader.
    private static void ExpandDisc(string source, string path, bool daa, CancellationToken token)
    {
        using var input = File.OpenRead(source);
        byte[] header = new byte[daa ? 76 : 48];
        input.ReadExactly(header);
        int Field(int offset) => BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(offset));
        long size;
        int block, count, data, width, table;

        if (daa)
        {
            if (!header.AsSpan(0, 4).SequenceEqual("DAA\0"u8) || Field(20) != 0x100 || Field(16) != 76)
                throw new NotSupportedException("Choose a single unencrypted DAA 1.0 image without extra descriptors.");
            if (Crc32.HashToUInt32(header.AsSpan(0, 72)) != unchecked((uint)Field(72)) ||
                BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(48)) != input.Length)
                throw new InvalidDataException("Invalid DAA header checksum or size.");
            size = BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(40));
            block = Field(36);
            data = Field(24);
            width = 3;
            table = 76;
            count = (data - table) / width;
        }
        else
        {
            if (!header.AsSpan(0, 4).SequenceEqual("IsZ!"u8) || header[4] < 48 || header[16] != 0 ||
                Field(17) != 0 || Field(21) != 0 || header[34] != 0 || Field(39) != 0)
                throw new NotSupportedException("Choose a single unencrypted ISZ image.");
            if (BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(10)) != 2048)
                throw new NotSupportedException("This ISZ image does not use 2048-byte sectors.");
            size = 2048L * Field(12);
            block = Field(29);
            count = Field(25);
            width = header[33];
            table = Field(35);
            data = Field(43);
            if (table < header[4]) throw new NotSupportedException("Missing ISZ chunk table.");
        }
        if (size < 17 * 2048 || size % 2048 != 0 || block is < 2048 or > 16 * 1024 * 1024 ||
            block % 2048 != 0 || width is < 1 or > 4 || count is < 1 or > 4194304 ||
            (size - 1) / block + 1 != count || table + (long)count * width != data || data > input.Length)
            throw new InvalidDataException("Invalid disc image dimensions.");
        input.Position = table;
        byte[] pointers = new byte[count * width];
        input.ReadExactly(pointers);
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        var packed = new byte[block + 65536];
        var bytes = new byte[block];
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            int expected = (int)Math.Min(block, size - output.Position);
            int n, type;
            if (daa)
            {
                int pos = i * 3;
                n = (pointers[pos] << 16) | pointers[pos + 1] | (pointers[pos + 2] << 8);
                type = 2;
            }
            else
            {
                // ISZ stores the little-endian chunk table in a fixed, signature-relative byte representation.
                uint entry = 0;
                for (int j = 0; j < width; j++)
                {
                    int pos = i * width + j;
                    entry |= (uint)(pointers[pos] ^ (255 - header[pos % 4])) << (8 * j);
                }
                int bits = width * 8 - 2;
                type = (int)(entry >> bits);
                n = (int)(entry & ((1u << bits) - 1));
            }
            if (type == 0)
            {
                if (n != 0 && n != expected) throw new InvalidDataException("Invalid empty ISZ block.");
                output.Position += expected;
                continue;
            }
            if (n <= 0 || n > packed.Length || (!daa && n > block)) throw new InvalidDataException("Invalid disc chunk size.");
            input.ReadExactly(packed, 0, n);
            if (type == 1)
            {
                if (n != expected) throw new InvalidDataException("Wrong ISZ data size.");
                output.Write(packed, 0, n);
                continue;
            }
            if (type == 3 && n >= 4) "BZh"u8.CopyTo(packed);
            using var part = new MemoryStream(packed, 0, n, false);
            using Stream decoded = daa ? new DeflateStream(part, CompressionMode.Decompress) :
                type == 2 ? new ZLibStream(part, CompressionMode.Decompress) :
                BZip2Stream.Create(part, SharpCompress.Compressors.CompressionMode.Decompress, false);
            decoded.ReadExactly(bytes, 0, expected);
            if (decoded.ReadByte() != -1) throw new InvalidDataException("Oversized disc image chunk.");
            output.Write(bytes, 0, expected);
        }
        if (output.Position != size) throw new InvalidDataException("Incomplete disc image.");
        output.SetLength(size);
    }
}

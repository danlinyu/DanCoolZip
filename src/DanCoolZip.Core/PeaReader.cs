using System.Buffers.Binary;
using System.IO.Compression;
using System.IO.Hashing;
using System.Security.Cryptography;
using System.Text;

namespace DanCoolZip.Core;

public static partial class ArchiveEngine
{
    // Single-volume PEA 1.x. Never restore a drive or a filesystem root from a stored path.
    private static void ReadPea(Stream input, ZipArchive zip, CancellationToken token)
    {
        byte[] header = new byte[20];
        input.ReadExactly(header);
        if (header[0] != 0xEA || header[1] != 1 || header[2] > 6 || header[4] != 0 ||
            header[7] > 1 || header[8] >= 128 || !header.AsSpan(10, 6).SequenceEqual("\0\0POD\0"u8) ||
            header[16] > 3 || header[17] != 0)
            throw new NotSupportedException("Expected a single little-endian PEA 1.x archive using stored data or PCOMPRESS.");
        using var volume = new PeaChecksum(header[3]);
        using var stream = new PeaChecksum(header[18]);
        using var item = new PeaChecksum(header[19]);
        stream.Add(header);
        volume.Add(header);

        void Read(Span<byte> buffer, bool member = false)
        {
            token.ThrowIfCancellationRequested();
            input.ReadExactly(buffer);
            stream.Add(buffer);
            volume.Add(buffer);
            if (member) item.Add(buffer);
        }

        Span<byte> field = stackalloc byte[8];
        int block = 131072;
        bool compressed = header[16] != 0;
        if (compressed)
        {
            Read(field[..4]);
            block = BinaryPrimitives.ReadInt32LittleEndian(field);
            if (block is < 1 or > 16777216) throw new InvalidDataException("Invalid PEA block size.");
        }
        byte[] raw = new byte[block], packed = new byte[block];
        var utf8 = new UTF8Encoding(false, true);
        while (true)
        {
            Read(field[..2]);
            int length = BinaryPrimitives.ReadUInt16LittleEndian(field);
            if (length == 0)
            {
                Read(field[..4]);
                if (!field[..4].SequenceEqual("EOA\0"u8)) throw new InvalidDataException("Invalid PEA end marker.");
                break;
            }

            item.Add(field[..2]);
            var encoded = new byte[length];
            Read(encoded, true);
            var path = utf8.GetString(encoded).Replace('\\', '/');
            bool directory = path.EndsWith('/');
            if (path.Length > 2 && char.IsAsciiLetter(path[0]) && path[1..3] == ":/") path = path[3..];
            else if (path.StartsWith('/')) path = path[1..];
            var name = SafeName(path);
            Read(field, true);
            uint attributes = BinaryPrimitives.ReadUInt32LittleEndian(field[4..]);
            if ((attributes & (uint)FileAttributes.ReparsePoint) != 0 || ((attributes & 16) != 0) != directory)
                throw new InvalidDataException("Unsupported PEA attributes.");
            var entry = zip.CreateEntry(name + (directory ? "/" : ""), CompressionLevel.NoCompression);
            if (!directory)
            {
                Read(field, true);
                long size = BinaryPrimitives.ReadInt64LittleEndian(field);
                if (size < 0) throw new InvalidDataException("Invalid PEA file size.");
                using var target = entry.Open();
                int last = 0;
                while (size > 0)
                {
                    last = (int)Math.Min(size, block);
                    if (compressed)
                    {
                        Read(field[..4], true);
                        int count = BinaryPrimitives.ReadInt32LittleEndian(field);
                        if (count <= 0 || count > last) throw new InvalidDataException("Invalid PCOMPRESS size.");
                        if (count == last) Read(raw.AsSpan(0, last));
                        else
                        {
                            Read(packed.AsSpan(0, count));
                            using var part = new MemoryStream(packed, 0, count, false);
                            using var data = new ZLibStream(part, CompressionMode.Decompress);
                            data.ReadExactly(raw, 0, last);
                            if (data.ReadByte() != -1) throw new InvalidDataException("PEA block exceeds the declared size.");
                        }
                    }
                    else Read(raw.AsSpan(0, last));
                    item.Add(raw.AsSpan(0, last));
                    target.Write(raw, 0, last);
                    size -= last;
                }
                if (compressed && last != 0)
                {
                    Read(field[..4], true);
                    if (BinaryPrimitives.ReadInt32LittleEndian(field) != last)
                        throw new InvalidDataException("Incorrect PEA final block length.");
                }
            }
            byte[] tag = item.Verify(input);
            stream.Add(tag);
            volume.Add(tag);
        }
        volume.Add(stream.Verify(input));
        volume.Verify(input);
        if (input.Position != input.Length) throw new InvalidDataException("Unexpected PEA volume data.");
    }

    private sealed class PeaChecksum : IDisposable
    {
        private readonly Crc32? crc;
        private readonly IncrementalHash? hash;

        public PeaChecksum(byte algorithm)
        {
            switch (algorithm)
            {
                case 0: break;
                case 2: crc = new Crc32(); break;
                case 19: hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256); break;
                case 20: hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA512); break;
                default: throw new NotSupportedException("Encrypted PEA streams and other checksum schemes are unsupported.");
            }
        }

        public void Add(ReadOnlySpan<byte> data)
        {
            crc?.Append(data);
            hash?.AppendData(data);
        }

        public byte[] Verify(Stream source)
        {
            byte[] tag = crc?.GetHashAndReset() ?? hash?.GetHashAndReset() ?? [];
            Span<byte> expected = stackalloc byte[tag.Length];
            source.ReadExactly(expected);
            if (!expected.SequenceEqual(tag)) throw new InvalidDataException("PEA checksum mismatch.");
            return tag;
        }

        public void Dispose() => hash?.Dispose();
    }
}

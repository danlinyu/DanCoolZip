using System.Buffers.Binary;
using System.IO.Compression;
using System.IO.Hashing;
using System.Security.Cryptography;
using System.Text;
using SharpCompress.Compressors.BZip2;

namespace DanCoolZip.Core;

public static partial class ArchiveEngine
{
    private static void ExpandDisc(string source, string path, bool daa, CancellationToken token)
    {
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        if (daa && NeedsExtendedDiscReader(source))
            ReadExtendedDisc(source, output, null, token);
        else ExpandDiscToStream(source, output, daa, null, token);
    }

    private static void ExpandDiscToStream(string source, Stream output, bool daa, string? password, CancellationToken token)
    {
        using var input = File.OpenRead(source);
        byte[] header = new byte[daa ? 76 : 48];
        input.ReadExactly(header);
        int Field(int offset) => BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(offset));
        long size;
        int block, count, data, width, table;
        int volumes = 1;
        int segmentTable = 0;

        if (daa)
        {
            if (!header.AsSpan(0, 4).SequenceEqual("DAA\0"u8) || Field(20) != 0x100 || Field(16) < 76)
                throw new NotSupportedException("Choose an unencrypted DAA 1.0 image.");
            if (Crc32.HashToUInt32(header.AsSpan(0, 72)) != unchecked((uint)Field(72)))
                throw new InvalidDataException("Invalid DAA header checksum or size.");
            size = BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(40));
            block = Field(36);
            data = Field(24);
            width = 3;
            table = Field(16);
            if (table > input.Length || table > Field(24)) throw new InvalidDataException("Invalid DAA table offset.");
            while (input.Position < table)
            {
                if (table - input.Position < 8) throw new InvalidDataException("Invalid DAA descriptor.");
                byte[] record = new byte[8];
                input.ReadExactly(record);
                int type = BinaryPrimitives.ReadInt32LittleEndian(record);
                int length = BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(4));
                if (length < 8 || length - 8 > table - input.Position) throw new InvalidDataException("Invalid DAA descriptor size.");
                if (type == 1)
                {
                    if (volumes != 1 || length < 12) throw new InvalidDataException("Invalid DAA volume descriptor.");
                    byte[] value = new byte[4];
                    input.ReadExactly(value);
                    volumes = BinaryPrimitives.ReadInt32LittleEndian(value);
                    if (volumes is < 2 or > 99) throw new InvalidDataException("Invalid DAA volume count.");
                    input.Position += length - 12;
                }
                else if (type == 2) input.Position += length - 8;
                else if (type == 3) throw new PasswordRequiredException("Enter the DAA image password.");
                else throw new NotSupportedException("Unsupported DAA descriptor.");
            }
            count = (data - table) / width;
        }
        else
        {
            if (!header.AsSpan(0, 4).SequenceEqual("IsZ!"u8) || header[4] < 48 ||
                header[34] != 0)
                throw new NotSupportedException("Choose a supported ISZ image.");
            if (header[16] is 1 or > 4) throw new NotSupportedException("Unsupported ISZ encryption mode.");
            if (header[16] != 0 && string.IsNullOrEmpty(password))
                throw new PasswordRequiredException("This ISZ image requires a password.");
            if (BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(10)) != 2048)
                throw new NotSupportedException("This ISZ image does not use 2048-byte sectors.");
            size = 2048L * Field(12);
            block = Field(29);
            count = Field(25);
            width = header[33];
            table = Field(35);
            data = Field(43);
            segmentTable = Field(39);
            if (segmentTable == 0 && BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(17)) != 0)
                throw new InvalidDataException("Missing ISZ segment table.");
            if (table < header[4]) throw new NotSupportedException("Missing ISZ chunk table.");
        }
        if (size < 17 * 2048 || size % 2048 != 0 || block is < 2048 or > 16 * 1024 * 1024 ||
            block % 2048 != 0 || width is < 1 or > 4 || count is < 1 or > 4194304 ||
            (size - 1) / block + 1 != count || table + (long)count * width > data || (daa && table + (long)count * width != data) || data > input.Length)
            throw new InvalidDataException("Invalid disc image dimensions.");
        input.Position = table;
        byte[] pointers = new byte[count * width];
        input.ReadExactly(pointers);
        input.Position = data;
        using var discInput = daa ? OpenDaaVolumes(source, input, volumes, data, pointers, BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(48))) :
            segmentTable != 0 ? OpenIszVolumes(source, input, header, segmentTable, table, data, count, width, pointers) : null;
        using var aes = header[16] >= 2 && !daa ? Aes.Create() : null;
        if (aes != null)
        {
            aes.Mode = CipherMode.ECB;
            aes.Padding = PaddingMode.None;
            byte[] key = new byte[16 + (header[16] - 2) * 8];
            byte[] encoded = Encoding.UTF8.GetBytes(password!);
            try { encoded.AsSpan(0, Math.Min(encoded.Length, key.Length)).CopyTo(key); aes.Key = key; }
            finally { CryptographicOperations.ZeroMemory(encoded); CryptographicOperations.ZeroMemory(key); }
        }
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
            (discInput ?? input).ReadExactly(packed, 0, n);
            if (aes != null)
            {
                int encryptedLength = n & ~15;
                aes.DecryptEcb(packed.AsSpan(0, encryptedLength), packed.AsSpan(0, encryptedLength), PaddingMode.None);
            }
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
            try
            {
                decoded.ReadExactly(bytes, 0, expected);
                if (decoded.ReadByte() != -1) throw new InvalidDataException("Oversized disc image chunk.");
            }
            catch (Exception ex) when (aes != null && ex is InvalidDataException or EndOfStreamException)
            { throw new PasswordRequiredException("The password is incorrect or the image is damaged.", ex); }
            output.Write(bytes, 0, expected);
        }
        if (output.Position != size) throw new InvalidDataException("Incomplete disc image.");
        if (output.Length != size) output.SetLength(size);
    }
    private static Stream OpenIszVolumes(string source, FileStream first, byte[] header, int segmentTable,
        int table, int data, int count, int width, byte[] pointers)
    {
        if (segmentTable < header[4] || segmentTable >= table) throw new InvalidDataException("Invalid ISZ segment table offset.");
        first.Position = segmentTable;
        var entries = new List<(long Size, int Count, int First, int Offset, int Left)>();
        for (int i = 0; i < 100; i++)
        {
            if (first.Position + 24 > table) throw new InvalidDataException("Truncated ISZ segment table.");
            byte[] entry = new byte[24];
            first.ReadExactly(entry);
            for (int j = 0; j < entry.Length; j++) entry[j] ^= (byte)(255 - header[j % 4]);
            long size = BinaryPrimitives.ReadInt64LittleEndian(entry);
            if (size == 0) break;
            if (size < 0 || i == 99) throw new InvalidDataException("Invalid ISZ segment count or size.");
            entries.Add((size, BinaryPrimitives.ReadInt32LittleEndian(entry.AsSpan(8)),
                BinaryPrimitives.ReadInt32LittleEndian(entry.AsSpan(12)), BinaryPrimitives.ReadInt32LittleEndian(entry.AsSpan(16)),
                BinaryPrimitives.ReadInt32LittleEndian(entry.AsSpan(20))));
        }
        if (entries.Count < 2 || !source.EndsWith(".isz", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Invalid ISZ segment set.");
        var opened = new List<FileStream>();
        var regions = new List<(Stream Stream, long Remaining)>();
        try
        {
            int expectedFirst = 0, previousLeft = 0;
            long total = 0;
            for (int i = 0; i < entries.Count; i++)
            {
                var item = entries[i];
                if (item.First != expectedFirst || item.Count < 0 || item.Count > count - expectedFirst || item.Left < 0)
                    throw new InvalidDataException("Inconsistent ISZ segment chunk ranges.");
                expectedFirst += item.Count;
                FileStream stream;
                if (i == 0) stream = first;
                else { stream = File.OpenRead(source[..^4] + $".i{i:00}"); opened.Add(stream); }
                byte[] partHeader = new byte[48];
                stream.Position = 0;
                stream.ReadExactly(partHeader);
                if (!partHeader.AsSpan(0, 34).SequenceEqual(header.AsSpan(0, 34)) || partHeader[34] != i ||
                    !partHeader.AsSpan(35, 8).SequenceEqual(header.AsSpan(35, 8)))
                    throw new InvalidDataException("Invalid or out-of-order ISZ segment.");
                long start = i == 0 ? (item.Offset == 0 ? data : item.Offset) : (long)item.Offset - previousLeft;
                if (item.Size > stream.Length || start < (i == 0 ? data : header[4]) || start > item.Size ||
                    (i == 0 && start != data))
                    throw new InvalidDataException("Invalid ISZ segment bounds.");
                stream.Position = start;
                long length = item.Size - start;
                regions.Add((stream, length)); total = checked(total + length);
                previousLeft = item.Left;
            }
            if (expectedFirst != count || previousLeft != 0) throw new InvalidDataException("Incomplete ISZ chunk ranges.");
            long packed = 0;
            for (int i = 0; i < count; i++)
            {
                uint entry = 0;
                for (int j = 0; j < width; j++) { int p = i * width + j; entry |= (uint)(pointers[p] ^ (255 - header[p % 4])) << (8 * j); }
                int bits = width * 8 - 2;
                if (entry >> bits != 0) packed += entry & ((1u << bits) - 1);
            }
            if (packed != total) throw new InvalidDataException("ISZ segment lengths do not match the chunk table.");
            return new IszSegmentStream(regions, opened);
        }
        catch { foreach (var stream in opened) stream.Dispose(); throw; }
    }

    private sealed class IszSegmentStream(List<(Stream Stream, long Remaining)> regions, List<FileStream> opened) : Stream
    {
        private int index;
        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = 0;
            while (count > 0 && index < regions.Count)
            {
                var (stream, remaining) = regions[index];
                if (remaining == 0) { index++; continue; }
                int n = stream.Read(buffer, offset, (int)Math.Min(count, remaining));
                if (n == 0) throw new EndOfStreamException();
                regions[index] = (stream, remaining - n);
                read += n; offset += n; count -= n;
            }
            return read;
        }
        protected override void Dispose(bool disposing) { if (disposing) foreach (var stream in opened) stream.Dispose(); base.Dispose(disposing); }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static Stream OpenDaaVolumes(string source, FileStream first, int count, int data, byte[] pointers, long declaredSize)
    {
        long packedSize = 0;
        for (int i = 0; i < pointers.Length; i += 3)
            packedSize += (pointers[i] << 16) | pointers[i + 1] | (pointers[i + 2] << 8);
        var streams = new List<FileStream>();
        try
        {
            long size = first.Length;
            long payload = first.Length - data;
            if (count > 1 && !source.EndsWith(".part01.daa", StringComparison.OrdinalIgnoreCase))
                throw new NotSupportedException("Open the first DAA volume named .part01.daa.");
            string prefix = count > 1 ? source[..^11] : "";
            for (int i = 2; i <= count; i++)
            {
                string part = prefix + $".part{i:00}.daa";
                var stream = File.OpenRead(part);
                streams.Add(stream);
                byte[] header = new byte[100];
                stream.ReadExactly(header);
                int Field(int offset) => BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(offset));
                if (!header.AsSpan(0, 8).SequenceEqual("DAA VOL\0"u8) || Field(16) != 100 ||
                    Crc32.HashToUInt32(header.AsSpan(0, 36)) != unchecked((uint)Field(36)) ||
                    Field(40) != 1 || Field(44) != 60 || Field(48) != i || Field(52) != i - 1)
                    throw new InvalidDataException("Invalid or out-of-order DAA continuation volume.");
                size = checked(size + stream.Length);
                payload = checked(payload + stream.Length - 100);
            }
            if (size != declaredSize || payload != packedSize)
                throw new InvalidDataException("DAA volume set is incomplete or has trailing data.");
            return new DaaVolumeStream(first, streams);
        }
        catch
        {
            foreach (var stream in streams) stream.Dispose();
            throw;
        }
    }

    private sealed class DaaVolumeStream(FileStream first, List<FileStream> rest) : Stream
    {
        private int index;
        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = 0;
            while (count > 0 && index <= rest.Count)
            {
                var stream = index == 0 ? first : rest[index - 1];
                int n = stream.Read(buffer, offset, count);
                if (n == 0) { index++; continue; }
                read += n; offset += n; count -= n;
            }
            return read;
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) foreach (var stream in rest) stream.Dispose();
            base.Dispose(disposing);
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

}

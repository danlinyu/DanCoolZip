using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Hst.Compression.Lha;
using SharpCompress.Readers;
using SharpCompress.Readers.Zip;

namespace DanCoolZip.Core;

public static partial class ArchiveEngine
{
    internal const string MissingBhCrc = "FilZip supplied no checksum for this entry.";

    public static IReadOnlyDictionary<int, int> InspectBhMethods(string path, CancellationToken token = default)
    {
        using var input = File.OpenRead(path);
        var counts = new SortedDictionary<int, int>();
        ReadBh(input, null, token, null, methods: counts);
        return counts;
    }

    // BlakHole is a sequence of little-endian file records. There is no ZIP central directory.
    private static (int Recovered, int Skipped) ReadBh(Stream input, ZipArchive? zip, CancellationToken token, int? codePage, string? password = null,
        SortedDictionary<int, int>? methods = null, bool recover = false, IProgress<ArchiveProgress>? progress = null)
    {
        int recovered = 0, skipped = 0;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var encoding = ZipNames.EncodingFor(codePage);
        var utf8 = new UTF8Encoding(false, true);
        Span<byte> header = stackalloc byte[37];
        Span<byte> nameBytes = stackalloc byte[258];
        long previous = -1;
        do
        {
            token.ThrowIfCancellationRequested();
            long start = input.Position;
            if (recover && input.Length - input.Position < header.Length) { skipped++; break; }
            input.ReadExactly(header);
            int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(header[33..]);
            int extraLength = BinaryPrimitives.ReadUInt16LittleEndian(header[35..]);
            if (!header[..4].SequenceEqual("BH\x05\x07"u8) || nameLength is 0 or > 258 ||
                BinaryPrimitives.ReadUInt16LittleEndian(header[4..]) != header.Length + nameLength + extraLength ||
                input.Length - input.Position < nameLength + extraLength)
            {
                if (recover) { skipped++; break; }
                throw new InvalidDataException("Invalid BH header.");
            }

            int method = header[10];
            bool supported = method is 0 or 1 or 2 or 3 or 8 or 12;
            uint packed = BinaryPrimitives.ReadUInt32LittleEndian(header[15..]);
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(header[19..]);
            uint crc = BinaryPrimitives.ReadUInt32LittleEndian(header[23..]);
            // FilZip 3.06 writes this exact header for plain Deflate with no CRC at every level.
            bool plainFilZip = header[6..11] is [0x25, 0xd5, 0, 1, 8] &&
                crc == 0 && size > 0 && extraLength == 0 && BinaryPrimitives.ReadUInt16LittleEndian(header[27..]) == 32;
            bool encrypted = !plainFilZip && (header[9] & 1) != 0;
            var attributes = (FileAttributes)BinaryPrimitives.ReadUInt16LittleEndian(header[27..]);
            bool directory = attributes.HasFlag(FileAttributes.Directory);
            if (packed > input.Length - input.Position - nameLength - extraLength)
            {
                if (recover) { skipped++; break; }
                throw new InvalidDataException("Truncated BH file.");
            }
            if (recover && (encrypted || !supported || plainFilZip))
            {
                input.Position += nameLength + extraLength + (long)packed;
                skipped++;
                continue;
            }
            if (zip != null && !supported) throw new NotSupportedException($"Unsupported BH compression method {method}.");
            if (attributes.HasFlag(FileAttributes.ReparsePoint) || directory && (packed != 0 || size != 0 || method != 0) ||
                encrypted && packed < 12 || method == 0 && packed != (long)size + (encrypted ? 12 : 0) ||
                method != 0 && packed == 0)
                throw new InvalidDataException("Invalid BH file attributes or size.");

            if (methods != null)
            {
                // Header inspection also works for unknown codecs and protected files.
                input.ReadExactly(nameBytes[..nameLength]);
                if (method == 0 && size == 0 && nameBytes[nameLength - 1] is (byte)'/' or (byte)'\\') directory = true;
                if (!directory) methods[method] = methods.GetValueOrDefault(method) + 1;
                input.Position += extraLength + (long)packed;
                continue;
            }

            var bytes = nameBytes[..nameLength];
            input.ReadExactly(bytes);
            input.Position += extraLength;
            string name;
            try { name = (encoding ?? utf8).GetString(bytes); }
            catch (DecoderFallbackException) when (encoding == null) { name = ZipNames.EncodingFor(437)!.GetString(bytes); }
            name = name.Replace('\\', '/');
            if (name.EndsWith('/') && size == 0 && packed == 0 && method == 0) directory = true;
            if (directory) name = name.TrimEnd('/');
            if (SafeName(name) != name) throw new InvalidDataException("Unsafe BH filename.");
            if (!names.Add(name))
            {
                // PACL 2.0 sometimes repeats the entire preceding record, including the header.
                long length = input.Position + packed - start;
                if (previous < 0 || start - previous != length || !SameBhRecord(input, previous, start, length, token))
                    throw new InvalidDataException("Conflicting or nonconsecutive duplicate BH filename.");
                previous = start;
                skipped++;
                continue;
            }
            previous = -1;
            if (!directory) files.Add(name);
            if (!directory && header[6..11] is [0x25, 3, 0x32, 2 or 4, 8]) previous = start;

            if (recover)
            {
                // The source is locked for reading. Check each record before committing it to the new ZIP.
                long data = input.Position;
                progress?.Report(new(name, (int)(100.0 * data / input.Length)));
                try
                {
                    using var check = new LegacyBoundedStream(input, packed);
                    DecodeBh(check, Stream.Null, method, size, packed, crc, token);
                }
                catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or SharpCompress.Common.SharpCompressException)
                {
                    previous = -1;
                    skipped++;
                    input.Position = data + packed;
                    continue;
                }
                if (!directory) recovered++;
                if (zip == null)
                {
                    input.Position = data + packed;
                    continue;
                }
                input.Position = data;
            }

            var entry = zip!.CreateEntry(name + (directory ? "/" : ""), recover ? CompressionLevel.Optimal : CompressionLevel.NoCompression);
            if (DosTimestamp(BinaryPrimitives.ReadUInt16LittleEndian(header[13..]), BinaryPrimitives.ReadUInt16LittleEndian(header[11..])) is { } modified)
                entry.LastWriteTime = modified;
            if (plainFilZip) entry.Comment = MissingBhCrc;
            using var target = entry.Open();
            using var payload = new LegacyBoundedStream(input, packed) { RequireEndMarker = plainFilZip };
            if (encrypted)
            {
                if (string.IsNullOrEmpty(password)) throw new PasswordRequiredException("Enter the BH password.");
                ReadProtectedBh(payload, target, header, packed, size, crc, password, token);
                continue;
            }
            DecodeBh(payload, target, method, size, packed, plainFilZip ? null : crc, token);
        }
        while (input.Position < input.Length);
        RejectFileParents(names, files);
        return (recovered, skipped);
    }

    private static bool SameBhRecord(Stream input, long first, long second, long length, CancellationToken token)
    {
        Span<byte> a = stackalloc byte[8192], b = stackalloc byte[8192];
        for (long offset = 0; offset < length; offset += a.Length)
        {
            token.ThrowIfCancellationRequested();
            int count = (int)Math.Min(a.Length, length - offset);
            input.Position = first + offset;
            input.ReadExactly(a[..count]);
            input.Position = second + offset;
            input.ReadExactly(b[..count]);
            if (!a[..count].SequenceEqual(b[..count])) return false;
        }
        return true;
    }

    private static void DecodeBh(LegacyBoundedStream payload, Stream target, int method, uint size,
        uint packed, uint? crc, CancellationToken token)
    {
        try
        {
            using Stream decoded = method switch
            {
                0 => payload,
                1 or 3 => new LhaEntryStream(payload, new LhaEntry
                {
                    Method = method == 1 ? "-lh5-" : "-lh6-",
                    PackedSize = packed,
                    UnpackedSize = size,
                    HasCrc = false
                }),
                12 => CreateEggDecoder(2, payload, size),
                _ => new DeflateStream(payload, CompressionMode.Decompress, true)
            };
            CopyLegacyBlock(decoded, payload, target, size, crc, $"BH method {method}", token);
        }
        catch (IOException ex) when (method is 1 or 3)
        {
            throw new InvalidDataException("Invalid BH compressed data.", ex);
        }
    }

    private static void ReadProtectedBh(LegacyBoundedStream payload, Stream output, ReadOnlySpan<byte> header,
        uint packed, uint size, uint crc, string password, CancellationToken token)
    {
        if (header[10] is not (0 or 2 or 8 or 12))
            throw new NotSupportedException("Protected BH requires stored, Deflate or BZip2 entries.");
        if (packed > 128 * 1024 * 1024 || size > 128 * 1024 * 1024)
            throw new NotSupportedException("Protected BH entries must fit in 128 MiB.");

        // PACL uses traditional ZIP encryption. Supply the equivalent ZIP metadata to SharpCompress.
        using var record = new MemoryStream(checked((int)packed + 31));
        using var writer = new BinaryWriter(record);
        writer.Write(0x04034b50);
        writer.Write((ushort)(header[10] == 12 ? 46 : 20));
        writer.Write((ushort)1);
        writer.Write((ushort)(header[10] == 2 ? 8 : header[10]));
        writer.Write(header[11..15]);
        writer.Write(crc);
        writer.Write(packed);
        writer.Write(size);
        writer.Write((ushort)1);
        writer.Write((ushort)0);
        writer.Write((byte)'f');
        payload.CopyTo(record);
        token.ThrowIfCancellationRequested();
        record.Position = 0;
        try
        {
            using var reader = ZipReader.OpenReader(record, new ReaderOptions { Password = password });
            if (!reader.MoveToNextEntry()) throw new InvalidDataException("Incomplete protected BH entry.");
            using var decoded = reader.OpenEntryStream();
            CopyLegacyBlock(decoded, payload, output, size, crc, "BH", token);
        }
        catch (SharpCompress.Common.CryptographicException ex)
        {
            throw new PasswordRequiredException("Check the BH password.", ex);
        }
    }
}

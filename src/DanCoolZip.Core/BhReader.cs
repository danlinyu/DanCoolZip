using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace DanCoolZip.Core;

public static partial class ArchiveEngine
{
    // BlakHole is a sequence of little-endian file records. There is no ZIP central directory.
    private static void ReadBh(Stream input, ZipArchive zip, CancellationToken token, int? codePage)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var encoding = ZipNames.EncodingFor(codePage);
        var utf8 = new UTF8Encoding(false, true);
        Span<byte> header = stackalloc byte[37];
        Span<byte> nameBytes = stackalloc byte[258];
        do
        {
            token.ThrowIfCancellationRequested();
            input.ReadExactly(header);
            int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(header[33..]);
            int extraLength = BinaryPrimitives.ReadUInt16LittleEndian(header[35..]);
            if (!header[..4].SequenceEqual("BH\x05\x07"u8) || nameLength is 0 or > 258 ||
                BinaryPrimitives.ReadUInt16LittleEndian(header[4..]) != header.Length + nameLength + extraLength ||
                input.Length - input.Position < nameLength + extraLength)
                throw new InvalidDataException("Invalid BH header.");

            if ((header[9] & 1) != 0) throw new NotSupportedException("Encrypted BH entries are unsupported.");
            int method = header[10];
            if (method is not (0 or 2 or 8)) throw new NotSupportedException($"Unsupported BH compression method {method}.");
            uint packed = BinaryPrimitives.ReadUInt32LittleEndian(header[15..]);
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(header[19..]);
            uint crc = BinaryPrimitives.ReadUInt32LittleEndian(header[23..]);
            var attributes = (FileAttributes)BinaryPrimitives.ReadUInt16LittleEndian(header[27..]);
            bool directory = attributes.HasFlag(FileAttributes.Directory);
            if (attributes.HasFlag(FileAttributes.ReparsePoint) || directory && (packed != 0 || size != 0 || method != 0) ||
                method == 0 && packed != size || method != 0 && packed == 0)
                throw new InvalidDataException("Invalid BH file attributes or size.");

            var bytes = nameBytes[..nameLength];
            input.ReadExactly(bytes);
            input.Position += extraLength;
            string name;
            try { name = (encoding ?? utf8).GetString(bytes); }
            catch (DecoderFallbackException) when (encoding == null) { name = ZipNames.EncodingFor(437)!.GetString(bytes); }
            name = name.Replace('\\', '/');
            if (directory) name = name.TrimEnd('/');
            if (SafeName(name) != name || !names.Add(name)) throw new InvalidDataException("Unsafe or duplicate BH filename.");
            if (!directory) files.Add(name);

            var entry = zip.CreateEntry(name + (directory ? "/" : ""), CompressionLevel.NoCompression);
            if (DosTimestamp(BinaryPrimitives.ReadUInt16LittleEndian(header[13..]), BinaryPrimitives.ReadUInt16LittleEndian(header[11..])) is { } modified)
                entry.LastWriteTime = modified;
            using var target = entry.Open();
            using var payload = new LegacyBoundedStream(input, packed);
            using Stream decoded = method == 0 ? payload : new DeflateStream(payload, CompressionMode.Decompress, true);
            CopyLegacyBlock(decoded, payload, target, size, crc, "BH", token);
        }
        while (input.Position < input.Length);
        RejectFileParents(names, files);
    }
}

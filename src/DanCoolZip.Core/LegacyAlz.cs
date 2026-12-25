using System.IO.Compression;
using System.Text;

namespace DanCoolZip.Core;

public static partial class ArchiveEngine
{
    private static void ReadAlz(BinaryReader reader, ZipArchive zip, CancellationToken token, int? codePage)
    {
        if (reader.ReadUInt32() != 0x015a4c41) throw new InvalidDataException("Invalid ALZ signature.");
        _ = reader.ReadUInt32();
        var input = reader.BaseStream;
        if (input.Length >= 24)
        {
            input.Position = input.Length - 4;
            if (reader.ReadUInt32() == 0x035a4c43)
                throw new NotSupportedException("Split ALZ archives require all parts and the ALZ reader.");
            input.Position = 8;
        }
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            uint signature = reader.ReadUInt32();
            if (signature == 0x015a4c43)
            {
                _ = reader.ReadUInt32(); _ = reader.ReadUInt32();
                if (reader.ReadUInt32() != 0x025a4c43 || reader.BaseStream.Position != reader.BaseStream.Length) throw new InvalidDataException("Invalid ALZ footer.");
                RejectFileParents(names, files);
                return;
            }
            if (signature != 0x015a4c42) throw new InvalidDataException("Invalid ALZ entry signature.");
            int nameLength = reader.ReadUInt16();
            byte attributes = reader.ReadByte();
            _ = reader.ReadUInt32();
            byte descriptor = reader.ReadByte(); _ = reader.ReadByte();
            int sizeBytes = descriptor >> 4;
            if ((descriptor & 15) != 0 || sizeBytes is not (0 or 1 or 2 or 4 or 8)) throw new NotSupportedException("Encrypted or unsupported ALZ entry.");
            byte method = 0;
            uint crc = 0;
            ulong packed = 0, unpacked = 0;
            if (sizeBytes != 0)
            {
                method = reader.ReadByte(); _ = reader.ReadByte(); crc = reader.ReadUInt32();
                packed = ReadAlzSize(reader, sizeBytes); unpacked = ReadAlzSize(reader, sizeBytes);
            }
            if (method is not (0 or 2)) throw new NotSupportedException("Unsupported ALZ compression method.");
            byte[] nameBytes = reader.ReadBytes(nameLength);
            if (nameLength == 0 || nameBytes.Length != nameLength) throw new InvalidDataException("Invalid ALZ filename.");
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            string name = Encoding.GetEncoding(codePage ?? 949, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback).GetString(nameBytes).Replace('\\', '/');
            string normalized = SafeName(name);
            if (normalized != name.TrimEnd('/') || !names.Add(normalized)) throw new InvalidDataException("Unsafe or duplicate ALZ filename.");
            bool directory = (attributes & 0x10) != 0;
            if (directory && (packed != 0 || unpacked != 0)) throw new InvalidDataException("Invalid ALZ directory.");
            if (!directory) files.Add(normalized);
            using var target = zip.CreateEntry(normalized + (directory ? "/" : "")).Open();
            if (packed > long.MaxValue) throw new InvalidDataException("Invalid ALZ size.");
            using var compressed = new LegacyBoundedStream(reader.BaseStream, (long)packed);
            using Stream decoded = method == 0 ? compressed : new DeflateStream(compressed, CompressionMode.Decompress, true);
            CopyLegacyBlock(decoded, compressed, target, unpacked, crc, "ALZ", token);
        }
    }

    private static ulong ReadAlzSize(BinaryReader reader, int bytes)
    {
        ulong value = 0;
        for (int i = 0; i < bytes; i++) value |= (ulong)reader.ReadByte() << (8 * i);
        return value;
    }
}

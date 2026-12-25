using System.IO.Compression;
using System.Text;
using Hst.Compression.Lha;

namespace DanCoolZip.Core;

public static partial class ArchiveEngine
{
    internal static void ConvertUncommon(string source, string destination, CancellationToken token)
    {
        if (!Path.GetExtension(source).Equals(".pma", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("Unsupported archive format.");
        bool created = false;
        try
        {
            using var input = File.OpenRead(source);
            using var reader = new BinaryReader(input);
            using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write);
            created = true;
            using var zip = new ZipArchive(output, ZipArchiveMode.Create);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (true)
            {
                token.ThrowIfCancellationRequested();
                int length = input.ReadByte();
                if (length < 0) throw new EndOfStreamException();
                if (length == 0)
                {
                    long padding = input.Length - input.Position;
                    if (padding > 127 || (padding != 0 && input.Length % 128 != 0))
                        throw new InvalidDataException("Unexpected PMA trailing data.");
                    while (input.Position < input.Length)
                    {
                        int b = input.ReadByte();
                        if (b != 0 && b != 0x1a) throw new InvalidDataException("Unexpected PMA trailing data.");
                    }
                    RejectFileParents(names, names);
                    return;
                }
                int checksum = input.ReadByte();
                if (checksum < 0) throw new EndOfStreamException();
                byte[] header = reader.ReadBytes(length);
                if (header.Length != length) throw new EndOfStreamException();
                if ((header.Sum(x => (int)x) & 255) != checksum) throw new InvalidDataException("PMA header checksum mismatch.");
                if (length < 23 || header[18] != 0) throw new NotSupportedException("Only PMA level 0 headers are supported.");
                string method = Encoding.ASCII.GetString(header, 0, 5);
                bool compressed = method is "-pm1-" or "-pm2-";
                if (!compressed && method != "-pm0-") throw new NotSupportedException("Unsupported PMA compression method.");
                int nameLength = header[19];
                if (nameLength == 0 || length != 22 + nameLength) throw new NotSupportedException("Unsupported PMA header extensions.");
                if ((header[17] & ~0x27) != 0) throw new NotSupportedException("Unsupported PMA attributes.");
                var nameBytes = header.AsSpan(20, nameLength);
                foreach (byte b in nameBytes) if (b < 32 || b > 126) throw new NotSupportedException("Only ASCII PMA names are supported.");
                string name = Encoding.ASCII.GetString(nameBytes).Replace('\\', '/');
                // CP/M writers can emit the extension separator even when the extension is empty.
                if (name.EndsWith('.') && name.IndexOf('.') == name.Length - 1 && name.Length is >= 2 and <= 9)
                    name = name[..^1];
                if (SafeName(name) != name || !names.Add(name)) throw new InvalidDataException("Unsafe or duplicate PMA name.");
                uint packed = BitConverter.ToUInt32(header, 5), size = BitConverter.ToUInt32(header, 9);
                if ((!compressed && packed != size) || packed > input.Length - input.Position) throw new InvalidDataException("Invalid PMA size.");
                ushort expected = BitConverter.ToUInt16(header, 20 + nameLength), crc = 0;
                long dataEnd = input.Position + packed;
                using var decoded = compressed ? new LhaEntryStream(input, new LhaEntry
                {
                    HeaderOffset = input.Position,
                    HeaderSize = 0,
                    Method = method,
                    PackedSize = packed,
                    UnpackedSize = size,
                    HasCrc = false
                }) : null;
                using var target = zip.CreateEntry(name).Open();
                byte[] buffer = new byte[65536];
                uint remaining = size;
                while (remaining != 0)
                {
                    token.ThrowIfCancellationRequested();
                    int count = (decoded is null ? input : (Stream)decoded).Read(buffer, 0, (int)Math.Min((uint)buffer.Length, remaining));
                    if (count == 0) throw new EndOfStreamException();
                    for (int i = 0; i < count; i++)
                    {
                        crc ^= buffer[i];
                        for (int j = 0; j < 8; j++) crc = (ushort)((crc >> 1) ^ ((crc & 1) != 0 ? 0xA001 : 0));
                    }
                    target.Write(buffer, 0, count);
                    remaining -= (uint)count;
                }
                if (crc != expected) throw new InvalidDataException("PMA data checksum mismatch.");
                input.Position = dataEnd;
            }
        }
        catch
        {
            if (created) File.Delete(destination);
            throw;
        }
    }
}

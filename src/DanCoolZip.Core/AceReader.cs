using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace DanCoolZip.Core;

public static partial class ArchiveEngine
{
    internal static void ConvertAce(string source, string destination, CancellationToken token)
    {
        bool created = false;
        try
        {
            using var input = File.OpenRead(source);
            using var reader = new BinaryReader(input);
            using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write);
            created = true;
            using var zip = new ZipArchive(output, ZipArchiveMode.Create);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool main = false;
            while (input.Position < input.Length)
            {
                token.ThrowIfCancellationRequested();
                ushort expected = reader.ReadUInt16();
                int length = reader.ReadUInt16();
                byte[] h = reader.ReadBytes(length);
                if (h.Length != length || length < 3) throw new InvalidDataException("Truncated ACE header.");
                if ((ushort)AceCrc(0xffffffff, h) != expected) throw new InvalidDataException("ACE header checksum mismatch.");
                ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(h.AsSpan(1));
                if (!main)
                {
                    if (h[0] != 0 || length < 26 || !h.AsSpan(3, 7).SequenceEqual("**ACE**"u8) || (flags & 1) != 0)
                        throw new InvalidDataException("Invalid ACE main header.");
                    if ((flags & 0x800) != 0 || h[13] != 0) throw new NotSupportedException("Multi-volume ACE archives are not supported.");
                    main = true;
                    continue;
                }
                if (h[0] != 1) throw new NotSupportedException("Unsupported ACE header type.");
                if ((flags & 0x7000) != 0) throw new NotSupportedException("Encrypted or split ACE entries are not supported.");
                if ((flags & 1) == 0 || length < 31) throw new InvalidDataException("Invalid ACE file header.");
                uint packed = BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(3));
                uint size = BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(7));
                uint attr = BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(15));
                uint crcExpected = BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(19));
                if (h[23] != 0) throw new NotSupportedException("Only stored ACE entries are supported.");
                int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(h.AsSpan(29));
                if (nameLength == 0 || nameLength > length - 31) throw new InvalidDataException("Invalid ACE filename.");
                var rawName = h.AsSpan(31, nameLength);
                foreach (byte b in rawName) if (b < 32 || b > 126) throw new NotSupportedException("Only ASCII ACE names are supported.");
                string name = Encoding.ASCII.GetString(rawName).Replace('\\', '/');
                bool directory = (attr & 0x10) != 0;
                name = directory ? name.TrimEnd('/') : name;
                if (SafeName(name) != name || !names.Add(name)) throw new InvalidDataException("Unsafe or duplicate ACE name.");
                if (!directory) files.Add(name);
                if (packed != size || packed > input.Length - input.Position || (directory && size != 0)) throw new InvalidDataException("Invalid ACE entry size.");
                using var target = zip.CreateEntry(directory ? name + "/" : name).Open();
                byte[] buffer = new byte[65536];
                uint remaining = size, crc = 0xffffffff;
                while (remaining != 0)
                {
                    token.ThrowIfCancellationRequested();
                    int count = input.Read(buffer, 0, (int)Math.Min(remaining, (uint)buffer.Length));
                    if (count == 0) throw new EndOfStreamException();
                    crc = AceCrc(crc, buffer.AsSpan(0, count));
                    target.Write(buffer, 0, count);
                    remaining -= (uint)count;
                }
                if (crc != crcExpected) throw new InvalidDataException("ACE data checksum mismatch.");
            }
            if (!main) throw new InvalidDataException("Missing ACE main header.");
            RejectFileParents(names, files);
        }
        catch
        {
            if (created) File.Delete(destination);
            throw;
        }
    }

    private static uint AceCrc(uint crc, ReadOnlySpan<byte> bytes)
    {
        foreach (byte value in bytes)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0u : 0xedb88320u);
        }
        return crc;
    }
}

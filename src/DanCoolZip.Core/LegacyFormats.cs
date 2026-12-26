using System.IO.Compression;
using System.Text;

namespace DanCoolZip.Core;

public static partial class ArchiveEngine
{
    private static MemoryStream UnlockLegacy(string path, string password, CancellationToken token, int? codePage, string? peaKeyFile)
    {
        // Avoid plaintext files on disk while browsing a protected legacy archive.
        var memory = new MemoryStream();
        try
        {
            using var limited = new LimitedStream(memory, 128 * 1024 * 1024, token);
            using (var zip = new ZipArchive(limited, ZipArchiveMode.Create, true))
            {
                if (Path.GetExtension(path).Equals(".bh", StringComparison.OrdinalIgnoreCase))
                {
                    using var input = File.OpenRead(path);
                    ReadBh(input, zip, token, codePage, password);
                }
                else if (Path.GetExtension(path).Equals(".ace", StringComparison.OrdinalIgnoreCase))
                    ReadProtectedAce(path, zip, token, codePage, password);
                else if (Path.GetExtension(path).Equals(".pea", StringComparison.OrdinalIgnoreCase))
                {
                    using var input = new VolumeStream(DiscoverParts(path));
                    ReadPea(input, zip, token, password, peaKeyFile);
                }
                else if (Path.GetExtension(path).Equals(".zpaq", StringComparison.OrdinalIgnoreCase))
                    ReadZpaq(path, zip, token, password: password);
                else ReadEggHelper(path, zip, token, password);
            }
            return memory;
        }
        catch
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(memory.GetBuffer());
            memory.Dispose();
            throw;
        }
    }

    internal static void ConvertLegacy(string source, string destination, CancellationToken token, int? codePage = null)
    {
        string extension = Path.GetExtension(source).ToLowerInvariant();
        bool enhanced = extension is ".egg" or ".alz" && File.Exists(EggDecoder);
        try
        {
            ConvertRecords(source, destination, token, codePage, false);
        }
        catch (NotSupportedException) when (enhanced)
        {
            // Restart in a new container. A method change can occur after ordinary entries.
            ConvertRecords(source, destination, token, codePage, true);
        }
    }

    private static void ConvertRecords(string source, string destination, CancellationToken token, int? codePage, bool useHelper)
    {
        bool created = false;
        try
        {
            using var input = File.OpenRead(source);
            using var reader = new BinaryReader(input, new UTF8Encoding(false, true));
            using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write);
            created = true;
            using var zip = new ZipArchive(output, ZipArchiveMode.Create);
            if (useHelper) { ReadEggHelper(source, zip, token); return; }
            switch (Path.GetExtension(source).ToLowerInvariant())
            {
                case ".zpaq": ReadZpaq(source, zip, token); break;
                case ".deb": ReadDebian(input, zip, token); break;
                case ".egg": ReadEgg(reader, zip, token); break;
                case ".bh": ReadBh(input, zip, token, codePage); break;
                case ".alz": ReadAlz(reader, zip, token, codePage); break;
                case ".asar": ReadAsar(reader, source, zip, token); break;
                case ".uu": case ".uue": case ".xxe": ReadTextArchive(input, zip, Path.GetExtension(source).Equals(".xxe", StringComparison.OrdinalIgnoreCase), token); break;
                default: throw new NotSupportedException("This legacy archive format is not supported.");
            }
        }
        catch
        {
            if (created) File.Delete(destination);
            throw;
        }
    }

    // The native DEB reader hides debian-binary. Keep every ar member, including the version.
    private static void ReadDebian(Stream input, ZipArchive zip, CancellationToken token)
    {
        Span<byte> header = stackalloc byte[60];
        input.ReadExactly(header[..8]);
        if (!header[..8].SequenceEqual("!<arch>\n"u8)) throw new InvalidDataException("Invalid DEB signature.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        byte[] buffer = new byte[81920];
        while (input.Position < input.Length)
        {
            token.ThrowIfCancellationRequested();
            input.ReadExactly(header);
            if (!header[58..].SequenceEqual("`\n"u8) || header[..16].ContainsAnyInRange((byte)128, byte.MaxValue) ||
                !long.TryParse(Encoding.ASCII.GetString(header[48..58]).TrimEnd(), System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var size) || size > input.Length - input.Position)
                throw new InvalidDataException("Invalid DEB member header.");
            string name = Encoding.ASCII.GetString(header[..16]).TrimEnd();
            if (name.EndsWith('/')) name = name[..^1];
            if (names.Count == 0 && name != "debian-binary" || name.Contains('/') || SafeName(name) != name || !names.Add(name))
                throw new InvalidDataException("Invalid or duplicate DEB member.");
            using var target = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
            for (long left = size; left > 0;)
            {
                token.ThrowIfCancellationRequested();
                int n = (int)Math.Min(left, buffer.Length);
                input.ReadExactly(buffer, 0, n);
                target.Write(buffer, 0, n);
                left -= n;
            }
            if ((size & 1) != 0 && input.ReadByte() != '\n') throw new InvalidDataException("Invalid DEB member padding.");
        }
        if (names.Count == 0) throw new InvalidDataException("Empty DEB package.");
    }

    private static void ReadEgg(BinaryReader r, ZipArchive zip, CancellationToken token)
    {
        const uint end = 0x08E28222, file = 0x0A8590E3, block = 0x02B50C13;
        if (r.ReadUInt32() != 0x41474745) throw new InvalidDataException("Invalid EGG signature.");
        _ = r.ReadUInt16(); _ = r.ReadUInt32(); _ = r.ReadUInt32();
        if (r.ReadUInt32() != end) throw new NotSupportedException("Split, solid, or encrypted EGG archives are not supported.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            uint tag = r.ReadUInt32();
            if (tag == end)
            {
                if (r.BaseStream.Position != r.BaseStream.Length) throw new InvalidDataException("Trailing EGG data.");
                RejectFileParents(names, files);
                return;
            }
            if (tag != file) throw new NotSupportedException("Unsupported EGG record.");
            _ = r.ReadUInt32();
            ulong expected = r.ReadUInt64();
            string? name = null;
            bool directory = false;
            while ((tag = r.ReadUInt32()) != end)
            {
                byte flags = r.ReadByte();
                uint length = (flags & 1) == 0 ? r.ReadUInt16() : r.ReadUInt32();
                if (length > 1024 * 1024) throw new InvalidDataException("EGG metadata is too large.");
                byte[] data = r.ReadBytes((int)length);
                if (data.Length != length) throw new EndOfStreamException();
                switch (tag)
                {
                    case 0x0A8591AC:
                        if (name != null || (flags & ~1) != 0) throw new NotSupportedException("Unsupported EGG filename encoding.");
                        name = new UTF8Encoding(false, true).GetString(data).Replace('\\', '/');
                        break;
                    case 0x2C86950B:
                        if (flags != 0 || data.Length != 9 || (data[8] & 0x08) != 0) throw new NotSupportedException("Unsupported EGG file attributes.");
                        directory = (data[8] & 0x80) != 0;
                        break;
                    case 0x04C63672:
                        if ((flags & 4) != 0) throw new NotSupportedException("Encrypted EGG comment.");
                        break;
                    default: throw new NotSupportedException("Unsupported EGG metadata or encryption.");
                }
            }
            if (name == null || name.Length == 0) throw new InvalidDataException("Missing EGG filename.");
            string normalized = SafeName(name);
            if (normalized != name.TrimEnd('/') || !names.Add(normalized)) throw new InvalidDataException("Unsafe or duplicate EGG filename.");
            if (directory && expected != 0) throw new InvalidDataException("Invalid EGG directory size.");
            if (!directory) files.Add(normalized);
            var entry = zip.CreateEntry(normalized + (directory ? "/" : ""));
            using var target = entry.Open();
            ulong written = 0;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                long pos = r.BaseStream.Position;
                tag = r.ReadUInt32();
                if (tag != block) { r.BaseStream.Position = pos; break; }
                if (directory) throw new InvalidDataException("EGG directory contains data.");
                byte method = r.ReadByte(); _ = r.ReadByte();
                uint unpacked = r.ReadUInt32(), packed = r.ReadUInt32(), crc = r.ReadUInt32();
                if (r.ReadUInt32() != end) throw new InvalidDataException("Invalid EGG block marker.");
                if (method is not (0 or 1 or 2 or 4)) throw new NotSupportedException("Unsupported EGG compression method.");
                if (unpacked > expected - written) throw new InvalidDataException("EGG file exceeds declared size.");
                using var compressed = new LegacyBoundedStream(r.BaseStream, packed);
                using Stream decoded = CreateEggDecoder(method, compressed, unpacked);
                CopyLegacyBlock(decoded, compressed, target, unpacked, crc, "EGG", token);
                written += unpacked;
            }
            if (written != expected) throw new InvalidDataException("EGG file size mismatch.");
        }
    }
}

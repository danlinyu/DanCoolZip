using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DanCoolZip.Core;

public static partial class ArchiveEngine
{
    private static void ReadTextArchive(Stream input, ZipArchive zip, bool xx, CancellationToken token)
    {
        using var reader = new StreamReader(input, new UTF8Encoding(false, true), false, 4096, true);
        string? line;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while ((line = reader.ReadLine()) != null)
        {
            token.ThrowIfCancellationRequested();
            if (line.Length > 4096) throw new InvalidDataException("Text archive line is too long.");
            if (!line.StartsWith("begin ", StringComparison.Ordinal)) continue;
            int split = line.IndexOf(' ', 6);
            if (split < 0 || split == 6 || line[6..split].Any(c => c < '0' || c > '7')) throw new InvalidDataException("Invalid encoded file header.");
            string name = line[(split + 1)..].Replace('\\', '/');
            if (SafeName(name) != name || !names.Add(name)) throw new InvalidDataException("Unsafe or duplicate encoded filename.");
            files.Add(name);
            using var target = zip.CreateEntry(name).Open();
            while (true)
            {
                token.ThrowIfCancellationRequested();
                line = reader.ReadLine() ?? throw new InvalidDataException("Missing encoded file terminator.");
                if (line.Length == 0 || line.Length > 85) throw new InvalidDataException("Invalid encoded data line.");
                int count = DecodeSix(line[0], xx);
                if (count == 0)
                {
                    if (line.Length != 1 || reader.ReadLine() != "end") throw new InvalidDataException("Invalid encoded file terminator.");
                    break;
                }
                if (line.Length != 1 + ((count + 2) / 3) * 4) throw new InvalidDataException("Invalid encoded data length.");
                int remaining = count;
                for (int i = 1; i < line.Length; i += 4)
                {
                    int a = DecodeSix(line[i], xx), b = DecodeSix(line[i + 1], xx), c = DecodeSix(line[i + 2], xx), d = DecodeSix(line[i + 3], xx);
                    target.WriteByte((byte)((a << 2) | (b >> 4))); remaining--;
                    if (remaining > 0) { target.WriteByte((byte)((b << 4) | (c >> 2))); remaining--; }
                    if (remaining > 0) { target.WriteByte((byte)((c << 6) | d)); remaining--; }
                }
            }
        }
        if (names.Count == 0) throw new InvalidDataException("No encoded files found.");
        RejectFileParents(names, files);
    }

    private static int DecodeSix(char value, bool xx)
    {
        const string alphabet = "+-0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
        int result = xx ? alphabet.IndexOf(value) : value == '`' ? 0 : value >= ' ' && value <= '_' ? value - ' ' : -1;
        if (result < 0) throw new InvalidDataException("Invalid encoded character.");
        return result;
    }

    private static void ReadAsar(BinaryReader reader, string source, ZipArchive zip, CancellationToken token)
    {
        if (reader.ReadUInt32() != 4) throw new InvalidDataException("Invalid ASAR header.");
        uint headerSize = reader.ReadUInt32();
        if (headerSize < 8 || headerSize > 64 * 1024 * 1024 || headerSize > reader.BaseStream.Length - 8 || (headerSize & 3) != 0) throw new InvalidDataException("Invalid ASAR header size.");
        uint payload = reader.ReadUInt32(), jsonSize = reader.ReadUInt32();
        if (payload != headerSize - 4 || jsonSize > headerSize - 8) throw new InvalidDataException("Invalid ASAR header framing.");
        byte[] json = reader.ReadBytes((int)jsonSize);
        if (json.Length != jsonSize) throw new EndOfStreamException();
        long dataStart = 8L + headerSize;
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 256 });
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        WalkAsar(doc.RootElement, "", reader.BaseStream, dataStart, source + ".unpacked", false, zip, names, files, token);
        RejectFileParents(names, files);
    }

    private static void WalkAsar(JsonElement node, string path, Stream input, long dataStart, string unpackedRoot, bool parentUnpacked, ZipArchive zip, HashSet<string> names, HashSet<string> files, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (node.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Invalid ASAR node.");
        var properties = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in node.EnumerateObject()) if (!properties.Add(property.Name)) throw new InvalidDataException("Duplicate ASAR property.");
        if (node.TryGetProperty("link", out _)) throw new NotSupportedException("ASAR links are not supported.");
        bool isUnpacked = parentUnpacked;
        if (node.TryGetProperty("unpacked", out var unpacked))
        {
            if (unpacked.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw new InvalidDataException("Invalid ASAR unpacked flag.");
            isUnpacked |= unpacked.GetBoolean();
        }
        if (node.TryGetProperty("files", out var children))
        {
            if (node.TryGetProperty("size", out _) || node.TryGetProperty("offset", out _) || children.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Invalid ASAR directory.");
            if (path.Length > 0) zip.CreateEntry(path + "/");
            foreach (var child in children.EnumerateObject())
            {
                string name = path.Length == 0 ? child.Name : path + "/" + child.Name;
                if (child.Name.Contains('/') || child.Name.Contains('\\') || SafeName(name) != name || !names.Add(name)) throw new InvalidDataException("Unsafe or duplicate ASAR filename.");
                WalkAsar(child.Value, name, input, dataStart, unpackedRoot, isUnpacked, zip, names, files, token);
            }
            return;
        }
        if (path.Length == 0 || !node.TryGetProperty("size", out var sizeValue) || !sizeValue.TryGetInt64(out long size) || size < 0) throw new InvalidDataException("Invalid ASAR file size.");
        files.Add(path);
        using var external = isUnpacked ? OpenAsarUnpacked(unpackedRoot, path) : null;
        Stream content = external ?? input;
        if (isUnpacked)
        {
            if (node.TryGetProperty("offset", out _) || content.Length != size) throw new InvalidDataException("Invalid ASAR unpacked file size or offset.");
        }
        else
        {
            if (!node.TryGetProperty("offset", out var offsetValue) || offsetValue.ValueKind != JsonValueKind.String || !long.TryParse(offsetValue.GetString(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long offset) || offset < 0 || offset > input.Length - dataStart || size > input.Length - dataStart - offset) throw new InvalidDataException("Invalid ASAR file range.");
            input.Position = dataStart + offset;
        }
        using var target = zip.CreateEntry(path).Open();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        JsonElement integrity = default;
        bool hasIntegrity = node.TryGetProperty("integrity", out integrity);
        if (hasIntegrity && (integrity.ValueKind != JsonValueKind.Object || !integrity.TryGetProperty("algorithm", out var alg) || alg.GetString() != "SHA256" || !integrity.TryGetProperty("hash", out _))) throw new NotSupportedException("Unsupported ASAR integrity metadata.");
        JsonElement blocks = default;
        int blockSize = 0, blockIndex = 0, inBlock = 0;
        bool hasBlocks = hasIntegrity && integrity.TryGetProperty("blocks", out blocks);
        if (hasBlocks)
        {
            if (blocks.ValueKind != JsonValueKind.Array || !integrity.TryGetProperty("blockSize", out var blockValue) ||
                blockValue.ValueKind != JsonValueKind.Number || !blockValue.TryGetInt32(out blockSize) || blockSize <= 0)
                throw new InvalidDataException("Invalid ASAR block integrity metadata.");
            // Electron also emits a single hash of the empty block for a zero-byte file.
            long expected = size == 0 ? 0 : 1 + (size - 1) / blockSize;
            if (blocks.GetArrayLength() != expected && !(size == 0 && blocks.GetArrayLength() == 1))
                throw new InvalidDataException("Invalid ASAR block count.");
        }
        using var blockHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long remaining = size;
        byte[] buffer = new byte[65536];
        while (remaining > 0)
        {
            token.ThrowIfCancellationRequested();
            int limit = (int)Math.Min(remaining, buffer.Length);
            if (hasBlocks) limit = Math.Min(limit, blockSize - inBlock);
            int n = content.Read(buffer, 0, limit);
            if (n == 0) throw new EndOfStreamException();
            target.Write(buffer, 0, n); hash.AppendData(buffer, 0, n); remaining -= n;
            if (hasBlocks)
            {
                blockHash.AppendData(buffer, 0, n); inBlock += n;
                if (inBlock == blockSize || remaining == 0)
                {
                    if (blocks[blockIndex].ValueKind != JsonValueKind.String || !string.Equals(Convert.ToHexString(blockHash.GetHashAndReset()), blocks[blockIndex].GetString(), StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("ASAR block hash mismatch.");
                    blockIndex++; inBlock = 0;
                }
            }
        }
        string actual = Convert.ToHexString(hash.GetHashAndReset());
        if (hasIntegrity && (integrity.GetProperty("hash").ValueKind != JsonValueKind.String ||
            !string.Equals(actual, integrity.GetProperty("hash").GetString(), StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("ASAR file hash mismatch.");
        if (hasBlocks && size == 0 && blocks.GetArrayLength() == 1 &&
            (blocks[0].ValueKind != JsonValueKind.String || !string.Equals(actual, blocks[0].GetString(), StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("ASAR block hash mismatch.");
    }
}

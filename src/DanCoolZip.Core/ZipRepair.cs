using System.Buffers.Binary;
using System.IO.Compression;
using System.IO.Hashing;
using System.Text;
using System.Text.RegularExpressions;

namespace DanCoolZip.Core;

public sealed record ZipRepairResult(string FilePath, int Recovered, int Skipped);

public static partial class ArchiveEngine
{
    public static ZipRepairResult RepairZip(string source, string destination,
        IProgress<ArchiveProgress>? progress = null, CancellationToken token = default) =>
        RepairToZip(source, destination, progress, token);

    public static ZipRepairResult RepairToZip(string source, string destination,
        IProgress<ArchiveProgress>? progress = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        source = Path.GetFullPath(source);
        destination = Path.GetFullPath(destination);
        if (source.Equals(destination, StringComparison.OrdinalIgnoreCase) || File.Exists(destination) || Directory.Exists(destination))
            throw new IOException("Choose a new file for the recovered ZIP.");
        CheckRepairDestination(destination);
        string folder = Path.GetDirectoryName(destination)!;
        string stage = Path.Combine(folder, ".dancoolzip-" + Guid.NewGuid().ToString("N") + ".tmp");
        string payload = stage + ".data";
        var parts = RepairParts(source);
        using var input = new VolumeStream(parts);
        try
        {
            int recovered, skipped;
            using (var output = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create))
                (recovered, skipped) = RecoverFiles(input, source, zip, payload, progress, token);
            if (recovered == 0) throw new InvalidDataException("No intact, supported, unencrypted files were found.");
            progress?.Report(new("Checking the recovered ZIP"));
            using var check = Open(stage, token: token);
            Test(check, token: token);
            var zone = parts.Select(p => ReadInternetZone(p.FullName)).FirstOrDefault(mark => mark != null);
            if (zone != null) File.WriteAllBytes(stage + ":Zone.Identifier", zone);
            token.ThrowIfCancellationRequested();
            CheckRepairDestination(destination);
            File.Move(stage, destination, false);
            return new ZipRepairResult(destination, recovered, skipped);
        }
        finally { if (File.Exists(stage)) File.Delete(stage); }
    }

    public static (int Recoverable, int Skipped) TestRepair(string source,
        IProgress<ArchiveProgress>? progress = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        source = Path.GetFullPath(source);
        using var input = new VolumeStream(RepairParts(source));
        return RecoverFiles(input, source, null, null, progress, token);
    }

    // A preview performs the same decoding, path checks and CRC checks without creating any files.
    private static (int Recovered, int Skipped) RecoverFiles(Stream input, string source, ZipArchive? zip,
        string? payload, IProgress<ArchiveProgress>? progress, CancellationToken token)
    {
        if (Path.GetExtension(source).Equals(".bh", StringComparison.OrdinalIgnoreCase))
            return ReadBh(input, zip, token, null, recover: true, progress: progress);

        using var reader = new BinaryReader(input, Encoding.UTF8, true);
        int recovered = 0, skipped = 0;
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var explicitFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var buffer = new byte[131072];
        while (FindRecord(input, buffer, false, token) == LocalHeader && input.Length - input.Position >= 30)
        {
            long start = input.Position;
            token.ThrowIfCancellationRequested();
            var entry = ReadLocalEntry(reader, buffer, token);
            if (entry == null)
            {
                skipped++;
                input.Position = start + 4;
                continue;
            }
            var (name, directory, method, date, crc, compressed, size, dataStart, next) = entry;
            input.Position = next;
            if (name == null || files.Contains(name) || explicitFolders.Contains(name) ||
                !directory && folders.Contains(name) || Parents(name).Any(files.Contains))
            {
                skipped++;
                continue;
            }
            if (directory)
            {
                if (size != 0 || crc != 0) { skipped++; continue; }
                if (zip != null)
                {
                    var dir = zip.CreateEntry(name + "/");
                    if (date.HasValue) dir.LastWriteTime = date.Value;
                }
                explicitFolders.Add(name);
                folders.Add(name);
                foreach (var parent in Parents(name)) folders.Add(parent);
                continue;
            }

            progress?.Report(new(name, (int)(100.0 * start / input.Length)));
            using var temp = payload == null ? null : new FileStream(payload, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                81920, FileOptions.DeleteOnClose);
            try
            {
                // The old ZIP codecs need the flags in the local header, especially Implode.
                bool legacy = method is >= 1 and <= 6;
                input.Position = legacy ? start : dataStart;
                using var bounded = new RepairInput(input, dataStart + compressed - input.Position);
                using var record = legacy ? SharpCompress.Readers.Zip.ZipReader.OpenReader(bounded) : null;
                using Stream decoded = method switch
                {
                    0 => bounded,
                    >= 1 and <= 6 when record!.MoveToNextEntry() => record.OpenEntryStream(),
                    8 => new DeflateStream(bounded, CompressionMode.Decompress),
                    9 => new SharpCompress.Providers.Default.Deflate64CompressionProvider().CreateDecompressStream(bounded),
                    12 => SharpCompress.Compressors.BZip2.BZip2Stream.Create(bounded, SharpCompress.Compressors.CompressionMode.Decompress, true),
                    14 => ZipLzma(bounded, size),
                    93 => new ZstdSharp.DecompressionStream(bounded, checkEndOfStream: true),
                    95 => new SharpCompress.Compressors.Xz.XZStream(bounded),
                    _ => throw new InvalidDataException()
                };
                var checksum = new Crc32();
                long written = 0;
                int n;
                while ((n = decoded.Read(buffer)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    if (n > size - written) throw new InvalidDataException();
                    checksum.Append(buffer.AsSpan(0, n));
                    written += n;
                    temp?.Write(buffer, 0, n);
                }
                if (written != size || checksum.GetCurrentHashAsUInt32() != crc)
                    throw new InvalidDataException();
            }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or ZstdSharp.ZstdException
                or SharpCompress.Common.SharpCompressException)
            {
                skipped++;
                // A damaged compressed length may span the next local header.
                input.Position = dataStart;
                continue;
            }

            input.Position = next;
            if (zip != null && temp != null)
            {
                var restored = zip.CreateEntry(name, CompressionLevel.Optimal);
                if (date.HasValue) restored.LastWriteTime = date.Value;
                temp.Position = 0;
                using var target = restored.Open();
                int read;
                while ((read = temp.Read(buffer)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    target.Write(buffer, 0, read);
                }
            }
            files.Add(name);
            foreach (var parent in Parents(name)) folders.Add(parent);
            recovered++;
        }
        return (recovered, skipped);
    }

    private static readonly Regex NumberedZip = new(@"^(.*\.zip)\.[0-9]{3,}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ZipDisk = new(@"^(.*)\.z([0-9]{2,})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static IEnumerable<(string Path, int Number)> RepairDisks(string prefix)
    {
        foreach (var path in Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(prefix)!))
        {
            var disk = ZipDisk.Match(path);
            if (disk.Success && disk.Groups[1].Value.Equals(prefix, StringComparison.OrdinalIgnoreCase))
                yield return (path, int.TryParse(disk.Groups[2].Value, out int n) ? n : 0);
        }
    }

    private static FileInfo[] RepairParts(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("Source archive not found.", path);
        if (NumberedZip.IsMatch(path)) return DiscoverParts(path);
        var disk = ZipDisk.Match(path);
        if (!disk.Success && !path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) return [new(path)];
        string prefix = disk.Success ? disk.Groups[1].Value : path[..^4];
        var parts = RepairDisks(prefix).OrderBy(x => x.Number).ToArray();
        string last = disk.Success ? prefix + ".zip" : path;
        if (!File.Exists(last)) throw new InvalidDataException("Missing the final ZIP volume.");

        // An ordinary ZIP can share a basename with an unrelated set of parts.
        using var tail = File.OpenRead(last);
        var end = ZipNames.EndRecord(tail);
        if (!end.IsEmpty)
        {
            int expected = BinaryPrimitives.ReadUInt16LittleEndian(end[4..]);
            if (expected == 0 && !disk.Success) return [new(path)];
            if (expected != ushort.MaxValue && expected != parts.Length)
                throw new InvalidDataException("ZIP volume count does not match the final directory.");
        }
        if (parts.Length == 0 && !disk.Success) return [new(path)];
        if (parts.Length == 0 || parts.Where((x, i) => x.Number != i + 1).Any())
            throw new InvalidDataException("ZIP volumes are missing or incorrectly numbered.");
        var files = parts.Select(x => new FileInfo(x.Path)).Append(new FileInfo(last)).ToArray();
        if (files.Any(file => !file.Exists || file.Length == 0))
            throw new InvalidDataException("ZIP volumes are missing or empty.");
        return files;
    }

    private static void CheckRepairDestination(string destination)
    {
        var numbered = NumberedZip.Match(destination);
        var disk = ZipDisk.Match(destination);
        bool split = numbered.Success ? NumberedFiles(numbered.Groups[1].Value).Count != 0 || Path.Exists(numbered.Groups[1].Value) :
            disk.Success ? RepairDisks(disk.Groups[1].Value).Any() || Path.Exists(disk.Groups[1].Value + ".zip") :
            destination.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
            (RepairDisks(destination[..^4]).Any() || NumberedFiles(destination).Count != 0);
        if (split) throw new IOException("Destination belongs to an existing split archive.");
    }

    private static Stream ZipLzma(RepairInput input, long size)
    {
        // ZIP method 14 starts with the SDK version and the length of its property block.
        Span<byte> header = stackalloc byte[4];
        input.ReadExactly(header);
        if (BinaryPrimitives.ReadUInt16LittleEndian(header[2..]) != 5) throw new InvalidDataException();
        byte[] properties = new byte[5];
        input.ReadExactly(properties);
        if (properties[0] >= 225 || BinaryPrimitives.ReadUInt32LittleEndian(properties.AsSpan(1)) > 512 * 1024 * 1024)
            throw new InvalidDataException("Unsupported LZMA properties.");
        return SharpCompress.Compressors.LZMA.LzmaStream.Create(properties, input, input.Length - input.Position, size, false);
    }

    private static IEnumerable<string> Parents(string path)
    {
        for (int i = path.IndexOf('/'); i >= 0; i = path.IndexOf('/', i + 1))
            yield return path[..i];
    }

    private const uint LocalHeader = 0x04034b50, Descriptor = 0x08074b50, CentralHeader = 0x02014b50;

    private static uint FindRecord(Stream input, byte[] buffer, bool includeEnd, CancellationToken token)
    {
        while (input.Length - input.Position >= 4)
        {
            token.ThrowIfCancellationRequested();
            long start = input.Position;
            int read = input.ReadAtLeast(buffer, 4, false);
            var span = buffer.AsSpan(0, read);
            int offset = 0;
            while (offset <= read - 4)
            {
                int found = span[offset..].IndexOf("PK"u8);
                if (found < 0 || offset + found > read - 4) break;
                offset += found;
                uint signature = BinaryPrimitives.ReadUInt32LittleEndian(span[offset..]);
                if (signature == LocalHeader || includeEnd && signature is Descriptor or CentralHeader)
                {
                    input.Position = start + offset;
                    return signature;
                }
                offset += 2;
            }
            input.Position = start + read - 3;
        }
        input.Position = input.Length;
        return 0;
    }

    private sealed record LocalEntry(string? Name, bool Directory, ushort Method, DateTimeOffset? Date,
        uint Crc, long Compressed, long Size, long DataStart, long Next);

    private static LocalEntry? ReadLocalEntry(BinaryReader reader, byte[] buffer, CancellationToken token)
    {
        var input = reader.BaseStream;
        input.Position += 6;
        ushort flags = reader.ReadUInt16(), method = reader.ReadUInt16();
        ushort clock = reader.ReadUInt16(), date = reader.ReadUInt16();
        uint crc = reader.ReadUInt32();
        long compressed = reader.ReadUInt32(), size = reader.ReadUInt32();
        ushort nameLength = reader.ReadUInt16(), extraLength = reader.ReadUInt16();
        if (nameLength == 0 || nameLength + extraLength > input.Length - input.Position) return null;
        var raw = reader.ReadBytes(nameLength);
        var extra = reader.ReadBytes(extraLength);
        long dataStart = input.Position;
        long next;
        if ((flags & 8) != 0)
        {
            // Streaming writers put the CRC and sizes in a descriptor after the payload.
            bool wide = size == uint.MaxValue || compressed == uint.MaxValue;
            int length = wide ? 20 : 12;
            while (true)
            {
                uint signature = FindRecord(input, buffer, true, token);
                long boundary = input.Position;
                bool signed = signature == Descriptor;
                long descriptor = signed ? boundary + 4 : boundary - length;
                if (descriptor < dataStart || descriptor + length > input.Length) return null;
                input.Position = descriptor;
                crc = reader.ReadUInt32();
                compressed = wide ? reader.ReadInt64() : reader.ReadUInt32();
                size = wide ? reader.ReadInt64() : reader.ReadUInt32();
                next = input.Position;
                if (compressed == (signed ? boundary : descriptor) - dataStart) break;
                if (!signed) return null;
                input.Position = boundary + 4;
            }
        }
        else
        {
            if (size == uint.MaxValue || compressed == uint.MaxValue)
            {
                if (!ReadZip64(extra, ref size, ref compressed)) return null;
            }
            if (compressed < 0 || compressed > input.Length - dataStart) return null;
            next = dataStart + compressed;
        }

        string? name = null;
        bool directory = false;
        // Shrink buffers both streams. Old codecs require sizes in the header.
        bool legacy = method is >= 1 and <= 6 && (flags & 8) == 0 &&
            (method != 1 || Math.Max(size, compressed) <= 64 * 1024 * 1024);
        if ((flags & 1) == 0 && (legacy || method is 0 or 8 or 9 or 12 or 14 or 93 or 95) && size >= 0)
        {
            try
            {
                var encoding = (flags & 0x800) != 0 ? new UTF8Encoding(false, true) : CodePagesEncodingProvider.Instance.GetEncoding(437)!;
                string original = encoding.GetString(raw);
                directory = original.EndsWith('/') || original.EndsWith('\\');
                name = SafeName(original);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidDataException) { }
        }
        return new(name, directory, method, DosTimestamp(date, clock), crc, compressed, size, dataStart, next);
    }

    private static DateTimeOffset? DosTimestamp(ushort date, ushort clock)
    {
        try
        {
            return new DateTime(1980 + (date >> 9), (date >> 5) & 15, date & 31,
                clock >> 11, (clock >> 5) & 63, (clock & 31) * 2, DateTimeKind.Local);
        }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    private static bool ReadZip64(ReadOnlySpan<byte> extra, ref long size, ref long compressed)
    {
        while (extra.Length >= 4)
        {
            int tag = BinaryPrimitives.ReadUInt16LittleEndian(extra);
            int length = BinaryPrimitives.ReadUInt16LittleEndian(extra[2..]);
            if (extra.Length < length + 4) return false;
            if (tag == 1)
            {
                var field = extra.Slice(4, length);
                if (size == uint.MaxValue)
                {
                    if (field.Length < 8) return false;
                    size = BinaryPrimitives.ReadInt64LittleEndian(field);
                    field = field[8..];
                }
                if (compressed == uint.MaxValue)
                {
                    if (field.Length < 8) return false;
                    compressed = BinaryPrimitives.ReadInt64LittleEndian(field);
                }
                return true;
            }
            extra = extra[(4 + length)..];
        }
        return false;
    }

    private sealed class RepairInput(Stream input, long length) : Stream
    {
        private long consumed;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => consumed; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = input.Read(buffer, offset, (int)Math.Min(count, length - consumed));
            consumed += read;
            return read;
        }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

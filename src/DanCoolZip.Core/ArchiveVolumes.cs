using SharpSevenZip;
using System.Text.RegularExpressions;

namespace DanCoolZip.Core;

public static partial class ArchiveEngine
{
    internal static bool IsNumbered(string path) =>
        path.EndsWith(".zip.001", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".7z.001", StringComparison.OrdinalIgnoreCase);

    private static FileInfo[] DiscoverParts(string path)
    {
        path = Path.GetFullPath(path);
        if (Regex.IsMatch(path, @"\.c[0-9]{2}$", RegexOptions.IgnoreCase) && File.Exists(Path.ChangeExtension(path, ".ace")))
            path = Path.ChangeExtension(path, ".ace");
        if (path.EndsWith(".ace", StringComparison.OrdinalIgnoreCase))
        {
            using var input = File.OpenRead(path);
            Span<byte> header = stackalloc byte[7];
            input.ReadExactly(header);
            if (header[4] == 0 && (header[6] & 8) != 0)
            {
                var set = new List<FileInfo> { new(path) };
                for (int i = 0; i < 99; i++)
                {
                    var part = new FileInfo(Path.ChangeExtension(path, $"c{i:00}"));
                    if (!part.Exists) break;
                    set.Add(part);
                }
                if (set.Count == 1) throw new InvalidDataException("Missing the first .c00 part of this ACE archive.");
                return set.ToArray();
            }
        }
        if (Regex.IsMatch(path, @"\.i[0-9]{2}$", RegexOptions.IgnoreCase) && File.Exists(Path.ChangeExtension(path, ".isz")))
            path = Path.ChangeExtension(path, ".isz");
        if (path.EndsWith(".isz", StringComparison.OrdinalIgnoreCase))
        {
            using var input = File.OpenRead(path);
            Span<byte> header = stackalloc byte[48];
            input.ReadExactly(header);
            if (System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(header[39..]) > 0)
            {
                var set = new List<FileInfo> { new(path) };
                for (int i = 1; i <= 99; i++)
                {
                    var part = new FileInfo(Path.ChangeExtension(path, $"i{i:00}"));
                    if (!part.Exists) break;
                    set.Add(part);
                }
                return set.ToArray();
            }
        }
        if (path.EndsWith(".pea", StringComparison.OrdinalIgnoreCase))
        {
            var matchPea = Regex.Match(Path.GetFileName(path), @"^(.+)\.[0-9]{6}\.pea$", RegexOptions.IgnoreCase);
            if (!matchPea.Success) return [new(path)];
            var prefixPea = matchPea.Groups[1].Value + ".";
            var set = new DirectoryInfo(Path.GetDirectoryName(path)!).EnumerateFiles("*.pea")
                .Where(f => f.Name.StartsWith(prefixPea, StringComparison.OrdinalIgnoreCase) &&
                    f.Name.Length == prefixPea.Length + 10 && f.Name.Substring(prefixPea.Length, 6).All(char.IsAsciiDigit))
                .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToArray();
            if (set.Length == 0 || set.Where((f, i) => f.Length == 0 ||
                !f.Name.Equals($"{prefixPea}{i + 1:D6}.pea", StringComparison.OrdinalIgnoreCase)).Any())
                throw new InvalidDataException("PEA volumes are missing, empty or incorrectly numbered.");
            return set;
        }
        var daa = Regex.Match(path, @"^(.*\.part)([0-9]{2})(\.daa|\.gbi)$", RegexOptions.IgnoreCase);
        if (daa.Success && File.Exists(daa.Groups[1].Value + "01" + daa.Groups[3].Value))
        {
            var set = new List<FileInfo>();
            for (int i = 1; i <= 99; i++)
            {
                var part = new FileInfo(daa.Groups[1].Value + $"{i:00}" + daa.Groups[3].Value);
                if (!part.Exists) break;
                set.Add(part);
            }
            if (set.All(p => !p.FullName.Equals(path, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Disc image volumes are missing.");
            return set.ToArray();
        }
        if (Regex.IsMatch(path, @"\.z0*1$", RegexOptions.IgnoreCase) && File.Exists(Path.ChangeExtension(path, ".zip")))
            path = Path.ChangeExtension(path, ".zip");
        if (path.EndsWith(".alz", StringComparison.OrdinalIgnoreCase))
        {
            using (var input = File.OpenRead(path))
            {
                if (input.Length < 24) return [new FileInfo(path)];
                input.Position = input.Length - 4;
                Span<byte> marker = stackalloc byte[4];
                input.ReadExactly(marker);
                if (!marker.SequenceEqual("CLZ\x03"u8)) return [new FileInfo(path)];
            }
            var legacyParts = new List<FileInfo> { new(path) };
            for (int i = 0; i < 2600; i++)
            {
                var part = new FileInfo(Path.ChangeExtension(path, $"{(char)('a' + i / 100)}{i % 100:D2}"));
                if (!part.Exists) break;
                legacyParts.Add(part);
            }
            if (legacyParts.Count < 2) throw new InvalidDataException("Missing the first .a00 part of this ALZ archive.");
            return legacyParts.ToArray();
        }
        var egg = Regex.Match(path, @"^(.*\.vol)[1-9][0-9]*\.egg$", RegexOptions.IgnoreCase);
        if (egg.Success)
        {
            var legacyParts = new List<FileInfo>();
            for (int i = 1; ; i++)
            {
                var part = new FileInfo(egg.Groups[1].Value + i + ".egg");
                if (!part.Exists) break;
                legacyParts.Add(part);
            }
            if (!legacyParts.Any(p => p.FullName.Equals(path, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("EGG volumes are missing.");
            return legacyParts.ToArray();
        }
        var match = Regex.Match(path, @"^(.*\.(?:zip|7z))\.(\d{3,})$", RegexOptions.IgnoreCase);
        if (!match.Success) return [new FileInfo(path)];
        string prefix = match.Groups[1].Value;
        var found = Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(path)!, Path.GetFileName(prefix) + ".*")
            .Select(p => (Path: p, Suffix: p[(prefix.Length + 1)..]))
            .Where(x => x.Suffix.Length >= 3 && x.Suffix.All(char.IsAsciiDigit))
            .Select(x => (x.Path, Number: int.TryParse(x.Suffix, out int n) ? n : 0))
            .OrderBy(x => x.Number).ToArray();
        if (found.Length == 0 || found.Where((x, i) => x.Number != i + 1 || !string.Equals(x.Path, prefix + "." + (i + 1).ToString("D3"), StringComparison.OrdinalIgnoreCase)).Any())
            throw new InvalidDataException("Archive volumes are missing or incorrectly numbered.");
        var parts = found.Select(x => new FileInfo(x.Path)).ToArray();
        if (parts.Any(x => !x.Exists || x.Length == 0) || parts.SkipLast(1).Any(x => x.Length != parts[0].Length) || parts[^1].Length > parts[0].Length)
            throw new InvalidDataException("Archive volumes are incomplete.");
        return parts;
    }

    private static ZipNames? ReadZipNames(FileInfo file, Stream original, int? codePage)
    {
        return ZipNames.Read(original, codePage, readDisks: ReadDisks);

        ZipNames? ReadDisks(int disk)
        {
            if (!file.Extension.Equals(".zip", StringComparison.OrdinalIgnoreCase) || disk == ushort.MaxValue) return null;
            var parts = new FileInfo[disk + 1];
            for (int i = 0; i < disk; i++)
            {
                parts[i] = new FileInfo(DiskName(file.FullName, i + 1));
                if (!parts[i].Exists || parts[i].Length == 0)
                    throw new InvalidDataException($"Missing or empty ZIP volume: {parts[i].Name}");
            }
            parts[disk] = file;
            using var input = new VolumeStream(parts);
            return ZipNames.Read(input, codePage, input.Offsets);
        }
    }

    private static SharpSevenZipExtractor? Reader(ArchiveIndex archive, string? password) =>
        archive.IsStream ? null : archive.Image != null ? ImageReader(archive.Image) :
        archive.ProtectedContainer != null ? ProtectedReader(archive.ProtectedContainer) :
        archive.Container != null ? ContainerReader(archive.Container) :
        archive.Numbered ? VolumeReader(archive.Parts, password) : Reader(archive.FilePath, password);

    private static SharpSevenZipExtractor ProtectedReader(MemoryStream data) =>
        new(new MemoryStream(data.GetBuffer(), 0, checked((int)data.Length), false), false, InArchiveFormat.Zip);

    private static SharpSevenZipExtractor VolumeReader(FileInfo[] parts, string? password)
    {
        var stream = new VolumeStream(parts);
        try { return string.IsNullOrEmpty(password) ? new(stream) : new(stream, password); }
        catch { stream.Dispose(); throw; }
    }

    public static string CreateSplit(string destination, IReadOnlyList<string> inputs, ArchiveKind kind,
        PackingLevel level, long volumeBytes, string? password = null, IProgress<ArchiveProgress>? progress = null,
        CancellationToken token = default, int? threads = null, bool? solid = null)
    {
        if (kind is not (ArchiveKind.Zip or ArchiveKind.SevenZip)) throw new ArgumentException("Split archives require ZIP or 7z.");
        string extension = kind == ArchiveKind.Zip ? ".zip" : ".7z";
        if (!destination.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Choose a destination ending in {extension}.", nameof(destination));
        if (volumeBytes <= 0) throw new ArgumentOutOfRangeException(nameof(volumeBytes));
        destination = Path.GetFullPath(destination);
        string parent = Path.GetDirectoryName(destination)!;
        if (!Directory.Exists(parent)) throw new DirectoryNotFoundException(parent);
        CheckSplitDestination(destination);
        string whole = Path.Combine(parent, ".dancoolzip-volumes-" + Guid.NewGuid().ToString("N") + ".archive");
        try
        {
            Create(whole, inputs, kind, level, password, progress, token, threads, solid);
            progress?.Report(new("Writing split volumes", 0));
            return WriteFileParts(whole, destination, volumeBytes, false, progress, token);
        }
        finally { File.Delete(whole); }
    }

    private sealed class VolumeStream : Stream
    {
        private readonly FileStream[] streams;
        private readonly long[] offsets;
        private long position;
        public VolumeStream(FileInfo[] parts)
        {
            var opened = new List<FileStream>();
            try { foreach (var part in parts) opened.Add(part.OpenRead()); }
            catch { foreach (var stream in opened) stream.Dispose(); throw; }
            streams = opened.ToArray();
            offsets = new long[streams.Length + 1];
            for (int i = 0; i < streams.Length; i++) offsets[i + 1] = checked(offsets[i] + streams[i].Length);
        }
        internal long[] Offsets => offsets;
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => offsets[^1];
        public override long Position { get => position; set { if (value < 0) throw new IOException(); position = value; } }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int total = 0;
            while (count > 0 && position < Length)
            {
                int i = Array.BinarySearch(offsets, position);
                if (i < 0) i = ~i - 1;
                streams[i].Position = position - offsets[i];
                int n = streams[i].Read(buffer, offset, (int)Math.Min(count, offsets[i + 1] - position));
                if (n == 0) throw new EndOfStreamException();
                position += n; offset += n; count -= n; total += n;
            }
            return total;
        }
        public override long Seek(long offset, SeekOrigin origin) { Position = checked((origin == SeekOrigin.Begin ? 0 : origin == SeekOrigin.Current ? Position : Length) + offset); return Position; }
        protected override void Dispose(bool disposing) { if (disposing) foreach (var stream in streams) stream.Dispose(); base.Dispose(disposing); }
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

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
        if (Regex.IsMatch(path, @"\.z0*1$", RegexOptions.IgnoreCase) && File.Exists(Path.ChangeExtension(path, ".zip")))
            path = Path.ChangeExtension(path, ".zip");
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

    private static SharpSevenZipExtractor? Reader(ArchiveIndex archive, string? password) =>
        archive.IsStream ? null : archive.Container != null ? ContainerReader(archive.Container) :
        archive.Numbered ? VolumeReader(archive.Parts, password) : Reader(archive.FilePath, password);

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
        void CheckCollisions()
        {
            if (File.Exists(destination) || Directory.Exists(destination) || Directory.EnumerateFileSystemEntries(parent, Path.GetFileName(destination) + ".*")
                .Any(p => { var suffix = p[(destination.Length + 1)..]; return suffix.Length >= 3 && suffix.All(char.IsAsciiDigit); }))
                throw new IOException("A destination archive or volume already exists.");
        }
        CheckCollisions();
        string stage = Path.Combine(parent, ".dancoolzip-volumes-" + Guid.NewGuid().ToString("N"));
        var published = new List<string>();
        string whole = stage + ".archive";
        try
        {
            Create(whole, inputs, kind, level, password, progress, token, threads, solid);
            progress?.Report(new("Writing split volumes", 0));
            Directory.CreateDirectory(stage);
            using (var input = File.OpenRead(whole))
            {
                byte[] buffer = new byte[131072];
                for (int part = 1; input.Position < input.Length; part++)
                {
                    token.ThrowIfCancellationRequested();
                    progress?.Report(new($"Writing part {part}", (int)(100.0 * input.Position / input.Length)));
                    using var output = File.Create(Path.Combine(stage, part.ToString("D3")));
                    long remaining = volumeBytes;
                    while (remaining > 0 && input.Position < input.Length)
                    {
                        token.ThrowIfCancellationRequested();
                        int n = input.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                        if (n == 0) throw new EndOfStreamException();
                        output.Write(buffer, 0, n);
                        remaining -= n;
                    }
                }
            }
            CheckCollisions();
            foreach (string part in Directory.EnumerateFiles(stage).OrderByDescending(p => p, StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                string target = destination + "." + Path.GetFileName(part);
                File.Move(part, target, false);
                published.Add(target);
            }
            token.ThrowIfCancellationRequested();
            return destination + ".001";
        }
        catch { foreach (string path in published) File.Delete(path); throw; }
        finally { if (File.Exists(whole)) File.Delete(whole); if (Directory.Exists(stage)) Directory.Delete(stage, true); }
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

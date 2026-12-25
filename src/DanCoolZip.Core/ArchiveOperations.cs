using SharpSevenZip;
using SharpSevenZip.Exceptions;

namespace DanCoolZip.Core;

public static partial class ArchiveEngine
{
    public const int PreviewLimit = 16 * 1024 * 1024;

    private static SharpSevenZipExtractor Reader(string path, string? password) =>
        string.IsNullOrEmpty(password) ? new(path) : new(path, password);

    private static bool IsRootMarker(string path, bool directory) =>
        directory && path.TrimEnd('/', '\\') == ".";

    private static string SafeName(string value)
    {
        string path = value.Replace('\\', '/').TrimEnd('/');
        while (path.StartsWith("./", StringComparison.Ordinal)) path = path[2..];
        var segments = path.Split('/');
        if (segments.Length > 256 || segments.Any(segment =>
            segment is "" or "." or ".." || segment.EndsWith(' ') || segment.EndsWith('.') ||
            segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || IsDevice(segment)))
            throw new InvalidDataException($"Cannot extract this Windows path: {value}");
        return path;
    }

    private static bool IsDevice(string segment)
    {
        string stem = segment.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            (stem.Length == 4 && stem[..3] is "COM" or "LPT" && "0123456789¹²³".Contains(stem[3]));
    }

    private static void RejectFileParents(IEnumerable<string> names, HashSet<string> files)
    {
        foreach (var path in names)
            for (int i = path.IndexOf('/'); i >= 0; i = path.IndexOf('/', i + 1))
                if (files.Contains(path[..i]))
                    throw new InvalidDataException($"A file and folder share the name {path[..i]}.");
    }

    private static void CheckHeader(SharpSevenZipExtractor reader)
    {
        if (reader.ErrorFlags != ArchiveErrorFlags.None)
            throw new InvalidDataException($"Archive cannot be read in full ({reader.ErrorFlags}).");
    }

    public static ArchiveIndex Open(string path, string? password = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var file = new FileInfo(path);
        var parts = DiscoverParts(file.FullName);
        file = parts[0];
        using var guard = new VolumeStream(parts);
        try
        {
            using var reader = IsNumbered(file.FullName) ? VolumeReader(parts, password) : Reader(file.FullName, password);
            var items = new List<ArchiveItem>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in reader.ArchiveFileData)
            {
                token.ThrowIfCancellationRequested();
                if (IsRootMarker(entry.FileName, entry.IsDirectory)) continue;
                var name = SafeName(entry.FileName);
                if (!names.Add(name)) throw new InvalidDataException($"Duplicate archive path: {name}");
                if ((entry.Attributes & (uint)FileAttributes.ReparsePoint) != 0 ||
                    ((entry.Attributes >> 16) & 0xF000) == 0xA000)
                    throw new InvalidDataException($"Archive links are not supported: {name}");
                if (!entry.IsDirectory) files.Add(name);
                items.Add(new(entry.Index, name, entry.IsDirectory, checked((long)entry.Size),
                    entry.LastWriteTime, entry.Encrypted));
            }
            CheckHeader(reader);
            RejectFileParents(names, files);
            string format = reader.Format == InArchiveFormat.SevenZip ? "7Z" : reader.Format.ToString().ToUpperInvariant();
            if (!IsNumbered(file.FullName))
            {
                var volumes = reader.VolumeFileNames.Where(path => !path.Equals(file.FullName, StringComparison.OrdinalIgnoreCase))
                    .Distinct(StringComparer.OrdinalIgnoreCase).Select(path => new FileInfo(path));
                parts = [file, .. volumes];
            }
            return new ArchiveIndex(file, format, items, parts);
        }
        catch (SharpSevenZipException ex) when (ex.Message.Contains("password", StringComparison.OrdinalIgnoreCase))
        {
            throw new PasswordRequiredException("The archive may be encrypted or damaged.", ex);
        }
    }

    internal static void EnsureUnchanged(ArchiveIndex archive)
    {
        var current = archive.Numbered ? DiscoverParts(archive.FilePath) :
            archive.Parts.Select(p => new FileInfo(p.FullName)).ToArray();
        if (current.Length != archive.Parts.Length || current.Where((part, i) => part.FullName != archive.Parts[i].FullName || part.Length != archive.Parts[i].Length || part.LastWriteTimeUtc != archive.Parts[i].LastWriteTimeUtc).Any())
            throw new IOException("The archive changed. Open it again before continuing.");
    }

    private static void ReadEntry(SharpSevenZipExtractor reader, ArchiveItem item, Stream output, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var stream = new LimitedStream(output, item.Size, token);
        try { reader.ExtractFile(item.Id, stream); }
        catch (SharpSevenZipException) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
        catch (SharpSevenZipException ex) when (item.Encrypted && ex.Message.Contains("password", StringComparison.OrdinalIgnoreCase))
        {
            throw new PasswordRequiredException("Check the archive password.", ex);
        }
        if (stream.Length != item.Size) throw new InvalidDataException($"Incomplete data for {item.Path}.");
    }

    public static byte[] Preview(ArchiveIndex archive, int id, string? password = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var guard = File.OpenRead(archive.FilePath);
        EnsureUnchanged(archive);
        var item = archive.Items.Single(x => x.Id == id);
        if (item.IsFolder || item.Size > PreviewLimit) throw new InvalidOperationException("Preview files up to 16 MB.");
        using var reader = Reader(archive, password);
        using var buffer = new MemoryStream((int)item.Size);
        ReadEntry(reader, item, buffer, token);
        return buffer.ToArray();
    }

    public static void Test(ArchiveIndex archive, string? password = null, IProgress<ArchiveProgress>? progress = null,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var guard = File.OpenRead(archive.FilePath);
        EnsureUnchanged(archive);
        using var reader = Reader(archive, password);
        reader.Extracting += (_, e) => progress?.Report(new("Checking files", e.PercentDone));
        CheckHeader(reader);
        if (!reader.Check())
        {
            if (archive.Items.Any(x => x.Encrypted))
                throw new PasswordRequiredException("Check the password. The archive could also be damaged.");
            throw new InvalidDataException("Archive integrity check failed.");
        }
        token.ThrowIfCancellationRequested();
        progress?.Report(new("Test complete", 100));
    }

    public static string Extract(ArchiveIndex archive, IReadOnlyCollection<int>? ids, string destination,
        string? password = null, IProgress<ArchiveProgress>? progress = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var guard = File.OpenRead(archive.FilePath);
        EnsureUnchanged(archive);
        destination = Path.GetFullPath(destination);
        if (!Directory.Exists(destination)) throw new DirectoryNotFoundException(destination);
        var wanted = ids?.ToHashSet();
        var selected = wanted == null ? archive.Items : archive.Items.Where(x => wanted.Contains(x.Id)).ToArray();
        if (selected.Count == 0 || (wanted != null && selected.Count != wanted.Count))
            throw new ArgumentException("No valid files selected.");

        string root = selected[0].Path.Split('/')[0];
        bool shared = selected.All(x => x.Path.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase) ||
            x.IsFolder && x.Path.Equals(root, StringComparison.OrdinalIgnoreCase));
        string stem = Path.GetFileNameWithoutExtension(archive.FilePath);
        if (archive.Numbered) stem = Path.GetFileNameWithoutExtension(stem);
        string name = shared ? root : SafeName(string.IsNullOrWhiteSpace(stem) ? "Extracted" : stem);
        string stage = Path.Combine(destination, ".dancoolzip-" + Guid.NewGuid().ToString("N"));
        var zone = archive.Parts.Select(part => ReadInternetZone(part.FullName)).FirstOrDefault(value => value != null);
        Directory.CreateDirectory(stage);
        try
        {
            using var reader = Reader(archive, password);
            CheckHeader(reader);
            var directoryTimes = new List<(string Path, DateTime Modified)>();
            int last = -1;
            for (int i = 0; i < selected.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                ArchiveItem item = selected[i];
                string relative = shared ? item.Path[root.Length..].TrimStart('/') : item.Path;
                string target = Path.Combine(stage, relative.Replace('/', Path.DirectorySeparatorChar));
                if (item.IsFolder)
                {
                    Directory.CreateDirectory(target);
                    if (item.Modified.Year > 1601) directoryTimes.Add((target, item.Modified));
                }
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    using (var file = new FileStream(target, FileMode.CreateNew, FileAccess.Write))
                        ReadEntry(reader, item, file, token);
                    if (zone != null) File.WriteAllBytes(target + ":Zone.Identifier", zone);
                    if (item.Modified.Year > 1601) File.SetLastWriteTime(target, item.Modified);
                }
                int percent = (int)((i + 1L) * 100 / selected.Count);
                if (last != percent) progress?.Report(new(item.Path, percent));
                last = percent;
            }
            foreach (var folder in directoryTimes.OrderByDescending(x => x.Path.Length))
            {
                token.ThrowIfCancellationRequested();
                Directory.SetLastWriteTime(folder.Path, folder.Modified);
            }
            token.ThrowIfCancellationRequested();
            EnsureUnchanged(archive);
            for (int i = 0; ; i++)
            {
                string output = Path.Combine(destination, i == 0 ? name : $"{name} ({i})");
                if (Directory.Exists(output) || File.Exists(output)) continue;
                try
                {
                    Directory.Move(stage, output);
                    return output;
                }
                catch (IOException) when (Directory.Exists(output) || File.Exists(output)) { }
            }
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, true);
        }
    }

    private static byte[]? ReadInternetZone(string path)
    {
        string source = path + ":Zone.Identifier";
        if (!File.Exists(source)) return null;
        using var stream = File.OpenRead(source);
        if (stream.Length > 65536) throw new InvalidDataException("The download information is too large.");
        var zone = new byte[stream.Length];
        stream.ReadExactly(zone);
        return zone;
    }

    private sealed class LimitedStream(Stream inner, long limit, CancellationToken token) : Stream
    {
        private long count;
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => count;
        public override long Position { get => count; set => throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int length)
        {
            token.ThrowIfCancellationRequested();
            if (length > limit - count) throw new InvalidDataException("Data exceeds the size listed in the archive.");
            inner.Write(buffer, offset, length);
            count += length;
        }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] b, int o, int c) => throw new NotSupportedException();
        public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
        public override void SetLength(long v) => throw new NotSupportedException();
    }
}

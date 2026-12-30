using SharpSevenZip;
using SharpSevenZip.Exceptions;

namespace DanCoolZip.Core;

public static partial class ArchiveEngine
{
    public const int PreviewLimit = 16 * 1024 * 1024;

    private static SharpSevenZipExtractor Reader(string path, string? password)
    {
        // Some installers and disc images contain more than one recognizable signature.
        var format = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".nsis" => InArchiveFormat.Nsis,
            ".exe" when HasNsisHeader(path) => InArchiveFormat.Nsis,
            ".msi" or ".msp" => InArchiveFormat.Compound,
            ".udf" => InArchiveFormat.Udf,
            _ => (InArchiveFormat?)null
        };
        if (format.HasValue)
            return string.IsNullOrEmpty(password) ? new(path, format.Value) : new(path, password, format.Value);
        return string.IsNullOrEmpty(password) ? new(path) : new(path, password);
    }

    private static bool HasNsisHeader(string path)
    {
        using var input = File.OpenRead(path);
        var bytes = new byte[Math.Min(input.Length, 4 * 1024 * 1024)];
        input.ReadExactly(bytes);
        for (int offset = 4; offset <= bytes.Length - 16; offset += 512)
            if (System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset)) == 0xDEADBEEF &&
                bytes.AsSpan(offset + 4, 12).SequenceEqual("NullsoftInst"u8)) return true;
        return false;
    }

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

    public static void ValidateFileName(string name)
    {
        if (name.Length > 255 || name.Contains('/') || SafeName(name) != name)
            throw new InvalidDataException("Enter a single Windows filename.");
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

    public static ArchiveIndex Open(string path, string? password = null, CancellationToken token = default, int? codePage = null) =>
        Open(path, password, token, codePage, null);

    public static ArchiveIndex Open(string path, string? password, CancellationToken token, int? codePage, string? peaKeyFile)
    {
        token.ThrowIfCancellationRequested();
        var file = new FileInfo(FirstRarVolume(Path.GetFullPath(path), password));
        var parts = DiscoverParts(file.FullName);
        file = parts[0];
        using var guard = new VolumeStream(parts);
        var (codec, tar) = StreamFormat(file.FullName);
        if (codec == "BZ2" && LegacyBzip.Matches(guard)) codec = "BZ";
        if (codec != "" && !tar) return OpenStreamFile(file, codec, password, token);
        FileStream? container = null;
        MemoryStream? unlocked = null;
        ProtectedImage? image = null;
        try { container = PrepareContainer(file, guard, codec, token, codePage); }
        catch (PasswordRequiredException) when (!string.IsNullOrEmpty(password) && file.Extension.ToLowerInvariant() is ".egg" or ".alz" or ".bh" or ".ace" or ".zpaq" or ".pea")
        {
            unlocked = UnlockLegacy(file.FullName, password, token, codePage, peaKeyFile);
        }
        catch (PasswordRequiredException) when (!string.IsNullOrEmpty(password) && file.Extension.ToLowerInvariant() is ".isz" or ".daa" or ".gbi")
        {
            image = UnlockImage(file, password, token);
        }
        try
        {
            using var reader = image != null ? ImageReader(image) :
                unlocked != null ? ProtectedReader(unlocked) : container != null ? ContainerReader(container) : IsNumbered(file.FullName) ? VolumeReader(parts, password) : Reader(file.FullName, password);
            var items = new List<ArchiveItem>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var encoding = unlocked == null && container == null && reader.Format == InArchiveFormat.Zip ? ReadZipNames(file, guard, codePage) : null;
            foreach (var entry in reader.ArchiveFileData)
            {
                token.ThrowIfCancellationRequested();
                if (IsRootMarker(entry.FileName, entry.IsDirectory)) continue;
                var name = SafeName(encoding?.Names.GetValueOrDefault(entry.Index) ?? entry.FileName);
                if (!names.Add(name)) throw new InvalidDataException($"Duplicate archive path: {name}");
                if ((entry.Attributes & (uint)FileAttributes.ReparsePoint) != 0 ||
                    ((entry.Attributes >> 16) & 0xF000) == 0xA000)
                    throw new InvalidDataException($"Archive links are not supported: {name}");
                if (!entry.IsDirectory) files.Add(name);
                items.Add(new(entry.Index, name, entry.IsDirectory, checked((long)entry.Size),
                    entry.LastWriteTime, entry.Encrypted || unlocked != null || image != null)
                {
                    Crc = entry.Crc,
                    Method = entry.Method ?? "",
                    Comment = encoding?.Comments.GetValueOrDefault(entry.Index) ?? entry.Comment ?? ""
                });
            }
            CheckHeader(reader);
            RejectFileParents(names, files);
            if (file.Extension.Equals(".pea", StringComparison.OrdinalIgnoreCase) && items.Count > 0)
            {
                // PEA normally records absolute names. Drop the common source directory.
                int prefix = items[0].Path.LastIndexOf('/') + 1;
                foreach (var item in items)
                    while (prefix > 0 && !item.Path.AsSpan().StartsWith(items[0].Path.AsSpan(0, prefix)))
                        prefix = items[0].Path.LastIndexOf('/', prefix - 2) + 1;
                if (prefix > 0) items = items.Select(x => x with { Path = x.Path[prefix..] }).ToList();
            }
            string format = reader.Format == InArchiveFormat.SevenZip ? "7Z" : reader.Format.ToString().ToUpperInvariant();
            if (container != null || unlocked != null || image != null) format = tar ? "TAR." + codec : file.Extension.TrimStart('.').ToUpperInvariant();
            else if (!IsNumbered(file.FullName))
            {
                var volumes = reader.VolumeFileNames.Where(path => !path.Equals(file.FullName, StringComparison.OrdinalIgnoreCase))
                    .Distinct(StringComparer.OrdinalIgnoreCase).Select(path => new FileInfo(path));
                parts = [file, .. volumes];
                if (reader.Format is InArchiveFormat.Rar or InArchiveFormat.Rar4 &&
                    reader.ArchiveProperties.Any(p => p.Name == "IsVolume" && p.Value is true))
                {
                    if (!CheckRarVolumes(parts.Select(p => p.FullName)) && !reader.Check())
                        throw new InvalidDataException("RAR volumes could not be checked in full.");
                }
            }
            var archive = new ArchiveIndex(file, format, items, parts)
            {
                Container = container,
                ProtectedContainer = unlocked,
                Image = image,
                CodePage = format is "BH" or "ALZ" or "ACE" ? codePage : encoding?.CodePage,
                Comment = encoding?.ArchiveComment ?? reader.ArchiveProperties.FirstOrDefault(p =>
                    string.Equals(p.Name, "Comment", StringComparison.OrdinalIgnoreCase)).Value?.ToString() ?? ""
            };
            container = null;
            unlocked = null;
            image = null;
            return archive;
        }
        catch (SharpSevenZipException ex) when (file.Extension.ToLowerInvariant() is ".zip" or ".zipx" or ".jar" or ".xpi" or ".apk")
        {
            // Ordinary encrypted ZIPs still have a readable directory. Do not prompt repeatedly on a corrupt ZIP.
            throw new InvalidDataException("Cannot read the ZIP directory. Try Repair ZIP on a damaged archive.", ex);
        }
        catch (SharpSevenZipException ex) when (ex.Message.Contains("password", StringComparison.OrdinalIgnoreCase))
        {
            throw new PasswordRequiredException("The archive may be encrypted or damaged.", ex);
        }
        finally
        {
            container?.Dispose();
            image?.Dispose();
            if (unlocked != null)
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(unlocked.GetBuffer());
                unlocked.Dispose();
            }
        }
    }

    internal static void EnsureUnchanged(ArchiveIndex archive)
    {
        var current = archive.Numbered || archive.Format == "PEA" ? DiscoverParts(archive.FilePath) :
            archive.Parts.Select(p => new FileInfo(p.FullName)).ToArray();
        if (current.Length != archive.Parts.Length || current.Where((part, i) => part.FullName != archive.Parts[i].FullName || part.Length != archive.Parts[i].Length || part.LastWriteTimeUtc != archive.Parts[i].LastWriteTimeUtc).Any())
            throw new IOException("The archive changed. Open it again before continuing.");
    }

    private static void ReadEntry(ArchiveIndex archive, string? password, SharpSevenZipExtractor? reader, ArchiveItem item, Stream output, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var stream = new LimitedStream(output, item.Size, token);
        try
        {
            if (reader == null) Decode(archive.FilePath, archive.Format, password, stream, token);
            else reader.ExtractFile(item.Id, stream);
        }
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
        ReadEntry(archive, password, reader, item, buffer, token);
        return buffer.ToArray();
    }

    public static void Test(ArchiveIndex archive, string? password = null, IProgress<ArchiveProgress>? progress = null,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var guard = File.OpenRead(archive.FilePath);
        EnsureUnchanged(archive);
        using var reader = Reader(archive, password);
        if (reader == null)
        {
            ReadEntry(archive, password, null, archive.Items.Single(), Stream.Null, token);
            progress?.Report(new("Test complete", 100));
            return;
        }
        reader.Extracting += (_, e) => progress?.Report(new("Checking files", e.PercentDone));
        try
        {
            CheckHeader(reader);
            if (!reader.Check())
            {
                if (archive.Items.Any(x => x.Encrypted))
                    throw new PasswordRequiredException("Check the password. The archive could also be damaged.");
                throw new InvalidDataException("Archive integrity check failed.");
            }
        }
        catch (SharpSevenZipException ex) when (archive.Items.Any(x => x.Encrypted) &&
            ex.Message.Contains("password", StringComparison.OrdinalIgnoreCase))
        {
            throw new PasswordRequiredException("Check the archive password.", ex);
        }
        token.ThrowIfCancellationRequested();
        progress?.Report(new("Test complete", 100));
    }

    public static string Extract(ArchiveIndex archive, IReadOnlyCollection<int>? ids, string destination,
        string? password = null, IProgress<ArchiveProgress>? progress = null, CancellationToken token = default,
        bool smart = false, bool preserveTree = false)
    {
        token.ThrowIfCancellationRequested();
        using var guard = File.OpenRead(archive.FilePath);
        EnsureUnchanged(archive);
        destination = Path.GetFullPath(destination);
        if (!Directory.Exists(destination)) throw new DirectoryNotFoundException(destination);
        if (ids == null && (!smart || archive.Items.Count > 1) && !preserveTree && string.IsNullOrEmpty(password) &&
            NativeArchive.Extract(archive, destination, progress, token) is { } extracted)
            return extracted;
        var wanted = ids?.ToHashSet();
        var selected = wanted == null ? archive.Items : archive.Items.Where(x => wanted.Contains(x.Id)).ToArray();
        if (selected.Count == 0 || (wanted != null && selected.Count != wanted.Count))
            throw new ArgumentException("No valid files selected.");

        string root = selected[0].Path.Split('/')[0];
        bool shared = !preserveTree && selected.All(x => x.Path.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase) ||
            x.IsFolder && x.Path.Equals(root, StringComparison.OrdinalIgnoreCase));
        string stem = ArchiveFormats.Stem(archive.FilePath);
        string name = shared ? root : SafeName(string.IsNullOrWhiteSpace(stem) ? "Extracted" : stem);
        string stage = Path.Combine(destination, ".dancoolzip-" + Guid.NewGuid().ToString("N"));
        var zone = archive.Parts.Select(part => ReadInternetZone(part.FullName)).FirstOrDefault(value => value != null);
        Directory.CreateDirectory(stage);
        try
        {
            var directoryTimes = new List<(string Path, DateTime Modified)>();
            string Target(ArchiveItem item)
            {
                string relative = shared ? item.Path[root.Length..].TrimStart('/') : item.Path;
                return Path.Combine(stage, relative.Replace('/', Path.DirectorySeparatorChar));
            }
            void ExtractItem(ArchiveItem item, SharpSevenZipExtractor? reader, CancellationToken entryToken)
            {
                entryToken.ThrowIfCancellationRequested();
                string target = Target(item);
                if (item.IsFolder)
                {
                    Directory.CreateDirectory(target);
                }
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    using (var file = new FileStream(target, FileMode.CreateNew, FileAccess.Write))
                        ReadEntry(archive, password, reader, item, file, entryToken);
                    if (zone != null) File.WriteAllBytes(target + ":Zone.Identifier", zone);
                    if (item.Modified.Year > 1601) File.SetLastWriteTime(target, item.Modified);
                }
            }
            foreach (var item in selected.Where(x => x.IsFolder && x.Modified.Year > 1601))
                directoryTimes.Add((Target(item), item.Modified));

            bool solidExtracted = TryExtractSolidSevenZip(archive, selected, Target, zone, progress, token);
            if (!solidExtracted && archive.Format == "ZIP" && archive.Container == null && !archive.IsSplit &&
                !archive.Items.Any(x => x.Encrypted) && selected.Count(x => !x.IsFolder) > 1)
            {
                int workers = Math.Min(Math.Min(Environment.ProcessorCount, 4), selected.Count);
                int completed = 0;
                var sync = new object();
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
                try
                {
                    Parallel.For(0, workers, new ParallelOptions { MaxDegreeOfParallelism = workers }, worker =>
                    {
                        try
                        {
                            using var reader = Reader(archive, password);
                            if (reader != null) CheckHeader(reader);
                            for (int i = worker; i < selected.Count; i += workers)
                            {
                                stop.Token.ThrowIfCancellationRequested();
                                var item = selected[i];
                                ExtractItem(item, reader, stop.Token);
                                lock (sync)
                                {
                                    completed++;
                                    progress?.Report(new(item.Path, (int)(completed * 100L / selected.Count)));
                                }
                            }
                        }
                        catch { stop.Cancel(); throw; }
                    });
                }
                catch (AggregateException ex)
                {
                    var cause = ex.Flatten().InnerExceptions.FirstOrDefault(e => e is not OperationCanceledException) ?? ex.Flatten().InnerExceptions[0];
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(cause).Throw();
                    throw;
                }
            }
            else if (!solidExtracted)
            {
                using var reader = Reader(archive, password);
                if (reader != null) CheckHeader(reader);
                int last = -1;
                for (int i = 0; i < selected.Count; i++)
                {
                    var item = selected[i];
                    ExtractItem(item, reader, token);
                    int percent = (int)((i + 1L) * 100 / selected.Count);
                    if (last != percent) progress?.Report(new(item.Path, percent));
                    last = percent;
                }
            }
            foreach (var folder in directoryTimes.OrderByDescending(x => x.Path.Length))
            {
                token.ThrowIfCancellationRequested();
                Directory.SetLastWriteTime(folder.Path, folder.Modified);
            }
            token.ThrowIfCancellationRequested();
            EnsureUnchanged(archive);
            if (smart && selected.Count == 1 && !selected[0].IsFolder && !selected[0].Path.Contains('/'))
            {
                var path = selected[0].Path;
                var bare = Path.GetFileNameWithoutExtension(path);
                for (int i = 0; ; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var target = Path.Combine(destination, i == 0 ? path : $"{bare} ({i}){Path.GetExtension(path)}");
                    if (Path.Exists(target)) continue;
                    try { File.Move(Path.Combine(stage, path), target, false); return target; }
                    catch (IOException) when (Path.Exists(target)) { }
                }
            }
            for (int i = 0; ; i++)
            {
                token.ThrowIfCancellationRequested();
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

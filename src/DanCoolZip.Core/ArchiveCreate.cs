using SharpSevenZip;

namespace DanCoolZip.Core;

public static partial class ArchiveEngine
{
    public static void ConvertArchive(ArchiveIndex source, string destination, ArchiveKind kind,
        IProgress<ArchiveProgress>? progress = null, CancellationToken token = default)
    {
        if (source.Items.Any(i => i.Encrypted))
            throw new InvalidOperationException("Conversion would remove encryption. Extract and create a protected archive instead.");
        if (Path.Exists(destination)) throw new IOException("Choose a new output file.");
        var scratch = Directory.CreateTempSubdirectory("DanCoolZip-");
        try
        {
            var root = Extract(source, null, scratch.FullName, progress: progress, token: token, preserveTree: true);
            var inputs = Directory.GetFileSystemEntries(root);
            Create(destination, inputs, kind, PackingLevel.Normal, progress: progress, token: token);
        }
        finally { scratch.Delete(true); }
    }

    public static void Create(string destination, IReadOnlyList<string> inputs, ArchiveKind kind,
        PackingLevel level, string? password = null, IProgress<ArchiveProgress>? progress = null,
        CancellationToken token = default, int? threads = null, bool? solid = null)
    {
        if (kind is ArchiveKind.ZipX or ArchiveKind.Lzh or ArchiveKind.Sfx)
        {
            CreateSpecial(destination, inputs, kind, level, password, progress, token, threads, solid);
            return;
        }
        if (kind is ArchiveKind.GZip or ArchiveKind.Xz or ArchiveKind.BZip2 or ArchiveKind.Tgz or ArchiveKind.Tbz2 or ArchiveKind.Txz)
        {
            CreateCompressed(destination, inputs, kind, level, password, progress, token, threads);
            return;
        }
        token.ThrowIfCancellationRequested();
        if (threads is < 1 or > 64) throw new ArgumentOutOfRangeException(nameof(threads));
        if (!Enum.IsDefined(level)) throw new ArgumentOutOfRangeException(nameof(level));
        destination = Path.GetFullPath(destination);
        if (File.Exists(destination) || Directory.Exists(destination))
            throw new IOException("Destination already exists.");
        if (inputs.Count == 0)
            throw new ArgumentException("Select at least one input.");
        if (kind is ArchiveKind.Tar or ArchiveKind.Iso or ArchiveKind.Bh or ArchiveKind.TarZstd && !string.IsNullOrEmpty(password))
            throw new ArgumentException("This format does not support passwords.");
        var destinationParent = Path.GetDirectoryName(destination)!;
        if (!Directory.Exists(destinationParent))
            throw new DirectoryNotFoundException(destinationParent);
        if (string.IsNullOrEmpty(password) && NativeArchive.Create(destination, inputs, kind, level, progress, token, threads))
            return;

        var entries = new List<CreationEntry>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var parents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var input in inputs)
        {
            var source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
            var name = Path.GetFileName(source);
            if (string.IsNullOrEmpty(name) || !names.Add(name))
                throw new IOException("Inputs must have distinct names and cannot be drive roots.");
            parents.Add(Path.GetDirectoryName(source)!);
            CollectCreationEntries(source, name, entries, token);
        }

        if (kind == ArchiveKind.Iso)
        {
            CreateIso(destination, entries, progress, token);
            return;
        }

        string? stage = null;
        var temp = Path.Combine(destinationParent, ".dancoolzip-output-" + Guid.NewGuid().ToString("N"));
        try
        {
            if (kind == ArchiveKind.Bh)
            {
                temp += ".bh";
                WriteBh(temp, entries, level, progress, token);
                using (var check = Open(temp, token: token)) Test(check, token: token);
                token.ThrowIfCancellationRequested();
                File.Move(temp, destination, false);
                progress?.Report(new("Archive created", 100));
                return;
            }
            if (kind == ArchiveKind.TarZstd ||
                (kind == ArchiveKind.Zip && level == PackingLevel.Fast && string.IsNullOrEmpty(password)))
            {
                if (kind == ArchiveKind.TarZstd) WriteTarZstd(temp, entries, level, progress, token, threads);
                else FastZip(temp, entries, progress, token, threads);
                token.ThrowIfCancellationRequested();
                File.Move(temp, destination, false);
                return;
            }
            string root;
            string[] paths;
            if (parents.Count == 1)
            {
                root = parents.Single();
                paths = entries.Select(entry => entry.Source).ToArray();
            }
            else
            {
                stage = Path.Combine(Path.GetTempPath(), "dancoolzip-input-" + Guid.NewGuid().ToString("N"));
                var relativeToDestination = Path.GetRelativePath(destinationParent, stage);
                if (!string.IsNullOrEmpty(password) && !Path.IsPathRooted(relativeToDestination) &&
                    relativeToDestination != ".." && !relativeToDestination.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                    throw new IOException("The temporary directory must be outside the destination folder for encrypted multi-parent archives.");
                Directory.CreateDirectory(stage);
                root = stage;
                foreach (var entry in entries)
                {
                    token.ThrowIfCancellationRequested();
                    var target = Path.Combine(stage, entry.RelativePath);
                    if (entry.IsDirectory)
                        Directory.CreateDirectory(target);
                    else
                    {
                        using (var source = File.OpenRead(entry.Source))
                        using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write))
                        {
                            var buffer = new byte[131072];
                            int count;
                            while ((count = source.Read(buffer)) > 0)
                            {
                                token.ThrowIfCancellationRequested();
                                output.Write(buffer, 0, count);
                            }
                        }
                        File.SetLastWriteTimeUtc(target, entry.LastWriteTimeUtc);
                    }
                }
                foreach (var entry in entries.Where(x => x.IsDirectory).Reverse())
                    Directory.SetLastWriteTimeUtc(Path.Combine(stage, entry.RelativePath), entry.LastWriteTimeUtc);
                paths = entries.Select(entry => Path.Combine(stage, entry.RelativePath)).ToArray();
            }

            token.ThrowIfCancellationRequested();
            var compressor = new SharpSevenZipCompressor
            {
                ArchiveFormat = kind switch
                {
                    ArchiveKind.Zip => OutArchiveFormat.Zip,
                    ArchiveKind.SevenZip => OutArchiveFormat.SevenZip,
                    ArchiveKind.Tar => OutArchiveFormat.Tar,
                    _ => throw new ArgumentOutOfRangeException(nameof(kind))
                },
                CompressionLevel = level switch
                {
                    PackingLevel.Store => CompressionLevel.None,
                    PackingLevel.Fast => CompressionLevel.Fast,
                    PackingLevel.Normal => CompressionLevel.Normal,
                    PackingLevel.Maximum => CompressionLevel.Ultra,
                    _ => throw new ArgumentOutOfRangeException(nameof(level))
                },
                IncludeEmptyDirectories = true,
                ZipEncryptionMethod = ZipEncryptionMethod.Aes256,
                EncryptHeaders = kind == ArchiveKind.SevenZip && !string.IsNullOrEmpty(password)
            };
            if (kind == ArchiveKind.SevenZip && level == PackingLevel.Maximum)
                compressor.CompressionMethod = CompressionMethod.Lzma2;
            if (kind == ArchiveKind.SevenZip && solid.HasValue) compressor.CustomParameters.Add("s", solid.Value ? "on" : "off");
            if (kind == ArchiveKind.Zip) compressor.CustomParameters.Add("cu", "on");
            if (kind != ArchiveKind.Tar && threads.HasValue)
                compressor.CustomParameters.Add("mt", threads.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            compressor.Compressing += (_, e) => progress?.Report(new("Compressing files", e.PercentDone));
            var rootLength = Path.EndsInDirectorySeparator(root) ? root.Length : root.Length + 1;
            if (string.IsNullOrEmpty(password))
                compressor.CompressFiles(temp, rootLength, paths);
            else
                compressor.CompressFilesEncrypted(temp, rootLength, password, paths);
            token.ThrowIfCancellationRequested();
            File.Move(temp, destination, false);
            progress?.Report(new ArchiveProgress("Archive created", 100));
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
            if (stage != null && Directory.Exists(stage)) Directory.Delete(stage, true);
        }
    }

    private sealed record CreationEntry(string Source, string RelativePath, bool IsDirectory, DateTime LastWriteTimeUtc);

    private static void CollectCreationEntries(string source, string relative, List<CreationEntry> entries, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var attributes = File.GetAttributes(source);
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Links are not supported as archive inputs.");
        var directory = (attributes & FileAttributes.Directory) != 0;
        entries.Add(new CreationEntry(source, relative, directory, File.GetLastWriteTimeUtc(source)));
        if (!directory) return;
        foreach (var child in Directory.EnumerateFileSystemEntries(source))
            CollectCreationEntries(child, Path.Combine(relative, Path.GetFileName(child)), entries, token);
    }
}

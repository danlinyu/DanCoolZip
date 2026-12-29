using System.Security.Cryptography;

namespace DanCoolZip.Core;

public static partial class ArchiveEngine
{
    private static ArchiveKind? RepackFormat(ArchiveIndex archive)
    {
        string ext = Path.GetExtension(archive.FilePath).ToLowerInvariant();
        return archive.Format switch
        {
            "TAR" when ext == ".tar" => ArchiveKind.Tar,
            "7Z" when ext == ".7z" => ArchiveKind.SevenZip,
            "TAR.GZ" => ArchiveKind.Tgz,
            "TAR.BZ2" => ArchiveKind.Tbz2,
            "TAR.XZ" => ArchiveKind.Txz,
            "TAR.ZSTD" => ArchiveKind.TarZstd,
            "BH" when ext == ".bh" && !archive.MissingBhChecksums => ArchiveKind.Bh,
            "LZH" when ext is ".lzh" or ".lha" => ArchiveKind.Lzh,
            _ => null
        };
    }

    public static bool CanRepack(ArchiveIndex archive) => archive != null && !archive.IsSplit &&
        !archive.Items.Any(x => x.Encrypted) && RepackFormat(archive) != null;

    public static void Repack(ArchiveIndex archive, IReadOnlyList<string> inputs,
        IReadOnlyCollection<int> remove, string folder, CancellationToken token = default)
    {
        RepackCore(archive, inputs, remove, folder, null, token);
    }

    public enum RepackEditKind { Rename, CreateFolder, ReplaceFile }
    public sealed record RepackEdit(RepackEditKind Kind, int ItemId, string Value);

    public static void RepackWithEdit(ArchiveIndex archive, RepackEdit edit, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(edit);
        RepackCore(archive, Array.Empty<string>(), Array.Empty<int>(), "", edit, token);
    }

    private static void RepackCore(ArchiveIndex archive, IReadOnlyList<string> inputs,
        IReadOnlyCollection<int> remove, string folder, RepackEdit? edit, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(archive);
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(remove);
        ArgumentNullException.ThrowIfNull(folder);
        token.ThrowIfCancellationRequested();
        if (!CanRepack(archive)) throw new InvalidOperationException("This archive cannot be rebuilt safely. Convert it to a new archive instead.");
        if (folder.Length != 0 && SafeName(folder) != folder) throw new ArgumentException("Invalid target folder.", nameof(folder));
        var ids = remove.ToHashSet();
        if (ids.Count != remove.Count || archive.Items.Count(x => ids.Contains(x.Id)) != ids.Count)
            throw new ArgumentException("Invalid removal selection.", nameof(remove));
        var deleted = archive.Items.Where(x => ids.Contains(x.Id)).ToArray();
        bool Removed(ArchiveItem x) => deleted.Any(d => x.Path.Equals(d.Path, StringComparison.OrdinalIgnoreCase) ||
            d.IsFolder && x.Path.StartsWith(d.Path + "/", StringComparison.OrdinalIgnoreCase));
        EnsureUnchanged(archive);
        byte[] originalHash;
        using (var file = File.OpenRead(archive.FilePath)) originalHash = SHA256.HashData(file);
        Test(archive, token: token);
        var format = RepackFormat(archive)!.Value;
        string temp = Path.Combine(Path.GetDirectoryName(archive.FilePath)!, ".dancoolzip-" + Guid.NewGuid().ToString("N") + ArchiveFormats.Suffixes[(int)format]);
        string backup = archive.FilePath + "." + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..8] + ".bak";
        var scratch = Directory.CreateTempSubdirectory("DanCoolZip-repack-");
        try
        {
            string stage;
            if (archive.Items.Count != 0) stage = Extract(archive, null, scratch.FullName, token: token, preserveTree: true);
            else { stage = Path.Combine(scratch.FullName, "stage"); Directory.CreateDirectory(stage); }
            foreach (var item in archive.Items.Where(Removed).OrderByDescending(x => x.Path.Length))
            {
                string path = Path.Combine(stage, item.Path.Replace('/', Path.DirectorySeparatorChar));
                if (item.IsFolder) { if (Directory.Exists(path)) Directory.Delete(path, true); }
                else if (File.Exists(path)) File.Delete(path);
            }
            if (edit != null)
            {
                if (string.IsNullOrEmpty(edit.Value)) throw new ArgumentException("An edit value is required.");
                if (edit.Kind == RepackEditKind.CreateFolder)
                {
                    if (SafeName(edit.Value) != edit.Value) throw new ArgumentException("Invalid folder path.");
                    string dest = Path.Combine(stage, edit.Value.Replace('/', Path.DirectorySeparatorChar));
                    if (Path.Exists(dest)) throw new IOException("An archive entry already has that name.");
                    string? parent = Path.GetDirectoryName(dest);
                    if (parent == null || !Directory.Exists(parent)) throw new IOException("The parent folder does not exist.");
                    Directory.CreateDirectory(dest);
                }
                else
                {
                    var item = archive.Items.SingleOrDefault(x => x.Id == edit.ItemId)
                        ?? throw new ArgumentException("Invalid edit selection.");
                    string source = Path.Combine(stage, item.Path.Replace('/', Path.DirectorySeparatorChar));
                    if (edit.Kind == RepackEditKind.Rename)
                    {
                        if (SafeName(edit.Value) != edit.Value || edit.Value.Contains('/')) throw new ArgumentException("Invalid name.");
                        string dest = Path.Combine(Path.GetDirectoryName(source)!, edit.Value);
                        if (Path.Exists(dest)) throw new IOException("An archive entry already has that name.");
                        if (item.IsFolder) Directory.Move(source, dest); else File.Move(source, dest);
                    }
                    else if (edit.Kind == RepackEditKind.ReplaceFile)
                    {
                        if (item.IsFolder) throw new ArgumentException("Only files can be replaced.");
                        string replacement = Path.GetFullPath(edit.Value);
                        if ((File.GetAttributes(replacement) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                            throw new IOException("Replacement must be a regular file.");
                        if (replacement.Equals(archive.FilePath, StringComparison.OrdinalIgnoreCase)) throw new IOException("Cannot add the archive itself.");
                        File.Copy(replacement, source, true);
                    }
                    else throw new ArgumentException("Unknown edit kind.");
                }
            }
            string targetFolder = stage;
            if (folder.Length > 0 && inputs.Count > 0)
            {
                foreach (var part in folder.Split('/'))
                {
                    targetFolder = Path.Combine(targetFolder, part);
                    if (File.Exists(targetFolder)) throw new IOException("A file occupies the target folder.");
                    Directory.CreateDirectory(targetFolder);
                }
            }
            void CopyInput(string source, string target)
            {
                token.ThrowIfCancellationRequested();
                var attr = File.GetAttributes(source);
                if ((attr & FileAttributes.ReparsePoint) != 0) throw new IOException("Links cannot be added.");
                if (Path.Exists(target)) throw new IOException("An archive entry already has that name.");
                if ((attr & FileAttributes.Directory) != 0)
                {
                    Directory.CreateDirectory(target);
                    foreach (string child in Directory.EnumerateFileSystemEntries(source))
                    {
                        string name = Path.GetFileName(child);
                        if (SafeName(name) != name) throw new IOException("Invalid input name.");
                        CopyInput(child, Path.Combine(target, name));
                    }
                }
                else
                {
                    if (Path.GetFullPath(source).Equals(archive.FilePath, StringComparison.OrdinalIgnoreCase)) throw new IOException("Cannot add the archive itself.");
                    File.Copy(source, target, false);
                }
            }
            foreach (string input in inputs)
            {
                string source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
                string name = Path.GetFileName(source);
                if (SafeName(name) != name) throw new IOException("Invalid input name.");
                if (scratch.FullName.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("The input folder contains the temporary workspace.");
                CopyInput(source, Path.Combine(targetFolder, name));
            }
            var entries = Directory.GetFileSystemEntries(stage);
            if (entries.Length == 0) throw new InvalidOperationException("An empty archive cannot be recreated.");
            Create(temp, entries, format, PackingLevel.Normal, token: token);
            using var result = Open(temp, token: token);
            Test(result, token: token);
            string check = Extract(result, null, scratch.FullName, token: token, preserveTree: true);
            var expected = Directory.EnumerateFileSystemEntries(stage, "*", SearchOption.AllDirectories).ToDictionary(p => Path.GetRelativePath(stage, p), p => p, StringComparer.OrdinalIgnoreCase);
            var actual = Directory.EnumerateFileSystemEntries(check, "*", SearchOption.AllDirectories).ToDictionary(p => Path.GetRelativePath(check, p), p => p, StringComparer.OrdinalIgnoreCase);
            if (expected.Count != actual.Count) throw new InvalidDataException("Recreated archive has different entries.");
            foreach (var (name, source) in expected)
            {
                token.ThrowIfCancellationRequested();
                if (!actual.TryGetValue(name, out var copy) || Directory.Exists(source) != Directory.Exists(copy)) throw new InvalidDataException("Recreated archive has different entries.");
                if (!Directory.Exists(source))
                {
                    using var a = File.OpenRead(source);
                    using var b = File.OpenRead(copy);
                    if (!SHA256.HashData(a).AsSpan().SequenceEqual(SHA256.HashData(b))) throw new InvalidDataException("Recreated archive has different contents.");
                }
            }
            token.ThrowIfCancellationRequested();
            EnsureUnchanged(archive);
            using (var file = File.OpenRead(archive.FilePath))
                if (!originalHash.AsSpan().SequenceEqual(SHA256.HashData(file))) throw new IOException("The archive changed. Open it again before continuing.");
            File.Replace(temp, archive.FilePath, backup);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
            scratch.Delete(true);
        }
    }
}

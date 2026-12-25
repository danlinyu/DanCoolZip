using System.Security.Cryptography;

namespace DanCoolZip.Core;

public static partial class ArchiveEngine
{
    public static bool CanRepack(ArchiveIndex archive) => archive != null &&
        (archive.Format == "TAR" && Path.GetExtension(archive.FilePath).Equals(".tar", StringComparison.OrdinalIgnoreCase) ||
         archive.Format == "7Z" && Path.GetExtension(archive.FilePath).Equals(".7z", StringComparison.OrdinalIgnoreCase)) &&
        archive.Container == null && !archive.IsSplit &&
        !archive.Items.Any(x => x.Encrypted);

    public static void Repack(ArchiveIndex archive, IReadOnlyList<string> inputs,
        IReadOnlyCollection<int> remove, string folder, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(archive);
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(remove);
        ArgumentNullException.ThrowIfNull(folder);
        token.ThrowIfCancellationRequested();
        if (!CanRepack(archive)) throw new InvalidOperationException("Only single, unencrypted TAR and 7z archives can be recreated.");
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
        string temp = Path.Combine(Path.GetDirectoryName(archive.FilePath)!, ".dancoolzip-" + Guid.NewGuid().ToString("N") + ".tmp");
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
            Create(temp, entries, archive.Format == "TAR" ? ArchiveKind.Tar : ArchiveKind.SevenZip, PackingLevel.Normal, token: token);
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

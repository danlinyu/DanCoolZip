using System.IO.Compression;

namespace DanCoolZip.Core;

public static partial class ArchiveEngine
{
    public static void EditZip(ArchiveIndex archive, IReadOnlyList<string> additions, string folder,
        IReadOnlyCollection<int> removals, IProgress<ArchiveProgress>? progress = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(archive);
        ArgumentNullException.ThrowIfNull(additions);
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(removals);
        token.ThrowIfCancellationRequested();
        if (!archive.CanEditZip)
            throw new InvalidOperationException("Only single-file, unencrypted ZIP archives can be edited.");
        if (folder.Length > 0 && (folder.EndsWith('/') || SafeName(folder) != folder))
            throw new ArgumentException("Invalid target folder.", nameof(folder));
        var removed = removals.ToHashSet();
        if (removed.Count != removals.Count || archive.Items.Count(x => removed.Contains(x.Id)) != removed.Count)
            throw new ArgumentException("Invalid removal selection.", nameof(removals));
        if (archive.Items.Where(x => !x.IsFolder).All(x => removed.Contains(x.Id)) && additions.Count == 0)
            throw new InvalidOperationException("The archive must contain at least one file.");
        var names = new HashSet<string>(archive.Items.Select(x => x.Path), StringComparer.OrdinalIgnoreCase);
        var inputs = new List<(string Source, string Name)>();
        var directories = new List<string>();
        foreach (var input in additions)
        {
            token.ThrowIfCancellationRequested();
            var source = Path.GetFullPath(input);
            void AddFile(string file, string name)
            {
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0 || file.Equals(Path.GetFullPath(archive.FilePath), StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Links and the archive itself cannot be added.");
                if (SafeName(name) != name || !names.Add(name)) throw new IOException("An archive entry already has that name.");
                inputs.Add((file, name));
            }
            string baseName = Path.GetFileName(source.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            string target = folder.Length == 0 ? baseName : folder + "/" + baseName;
            if (Directory.Exists(source))
            {
                void Walk(string dir, string name)
                {
                    token.ThrowIfCancellationRequested();
                    if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) throw new IOException("Links cannot be added.");
                    if (SafeName(name) != name || !names.Add(name)) throw new IOException("An archive entry already has that name.");
                    directories.Add(name);
                    foreach (var child in Directory.EnumerateFileSystemEntries(dir))
                    {
                        token.ThrowIfCancellationRequested();
                        string childName = name + "/" + Path.GetFileName(child);
                        if ((File.GetAttributes(child) & FileAttributes.Directory) != 0) Walk(child, childName);
                        else AddFile(child, childName);
                    }
                }
                Walk(source, target);
            }
            else if (File.Exists(source)) AddFile(source, target);
            else throw new FileNotFoundException("Input not found.", source);
        }
        var fileNames = archive.Items.Where(x => !x.IsFolder).Select(x => x.Path)
            .Concat(inputs.Select(x => x.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        RejectFileParents(names, fileNames);
        MutateZip(archive, zip =>
        {
            foreach (var i in removed.OrderDescending()) zip.Entries[i].Delete();
            foreach (var name in directories) zip.CreateEntry(name + "/");
            foreach (var (source, name) in inputs)
            {
                token.ThrowIfCancellationRequested();
                var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                var modified = File.GetLastWriteTime(source);
                entry.LastWriteTime = modified.Year switch
                {
                    < 1980 => new DateTime(1980, 1, 1),
                    > 2107 => new DateTime(2107, 12, 31, 23, 59, 58),
                    _ => modified
                };
                using var input = File.OpenRead(source);
                using var output = entry.Open();
                var buffer = new byte[81920];
                int count;
                while ((count = input.Read(buffer)) != 0)
                {
                    token.ThrowIfCancellationRequested();
                    output.Write(buffer, 0, count);
                }
                progress?.Report(new(name));
            }
        }, token);
    }
}

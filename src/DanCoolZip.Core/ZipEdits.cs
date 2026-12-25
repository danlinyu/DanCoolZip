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
        if (archive.IsSplit || !archive.Format.Equals("ZIP", StringComparison.OrdinalIgnoreCase) || archive.Items.Any(x => x.Encrypted))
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
        foreach (var input in additions)
        {
            token.ThrowIfCancellationRequested();
            var source = Path.GetFullPath(input);
            if (!File.Exists(source) || (File.GetAttributes(source) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new IOException("Only regular files can be added.");
            if (source.Equals(Path.GetFullPath(archive.FilePath), StringComparison.OrdinalIgnoreCase))
                throw new IOException("Cannot add the archive to itself.");
            var name = folder.Length == 0 ? Path.GetFileName(source) : folder + "/" + Path.GetFileName(source);
            if (SafeName(name) != name || !names.Add(name)) throw new IOException("An archive entry already has that name.");
            inputs.Add((source, name));
        }
        var fileNames = archive.Items.Where(x => !x.IsFolder).Select(x => x.Path)
            .Concat(inputs.Select(x => x.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        RejectFileParents(names, fileNames);
        EnsureUnchanged(archive);
        Test(archive, token: token);
        var temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(archive.FilePath))!, ".dancoolzip-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.Copy(archive.FilePath, temp, false);
            EnsureUnchanged(archive);
            using (var stream = new FileStream(temp, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Update))
            {
                var original = archive.Items.ToDictionary(x => x.Id);
                for (int i = 0; i < zip.Entries.Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var entry = zip.Entries[i];
                    bool directory = entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\');
                    if (IsRootMarker(entry.FullName, directory)) continue;
                    if (!original.Remove(i, out var item) || SafeName(entry.FullName) != item.Path ||
                        entry.Length != item.Size || directory != item.IsFolder)
                        throw new InvalidDataException("ZIP entries do not match the index.");
                }
                if (original.Count > 0) throw new InvalidDataException("Missing ZIP entries.");
                foreach (var i in removed.OrderDescending()) zip.Entries[i].Delete();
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
            }
            token.ThrowIfCancellationRequested();
            var edited = Open(temp, token: token);
            Test(edited, token: token);
            token.ThrowIfCancellationRequested();
            EnsureUnchanged(archive);
            File.Replace(temp, archive.FilePath, null);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}

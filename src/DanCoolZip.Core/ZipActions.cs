using System.IO.Compression;

namespace DanCoolZip.Core;

public static partial class ArchiveEngine
{
    private static void CheckEditable(ArchiveIndex archive)
    {
        ArgumentNullException.ThrowIfNull(archive);
        if (!archive.CanEditZip)
            throw new InvalidOperationException("Only single-file, unencrypted ZIP archives can be edited.");
    }

    private static string ZipPath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (SafeName(path) != path) throw new ArgumentException("Invalid archive path.", nameof(path));
        return path;
    }

    private static void MutateZip(ArchiveIndex archive, Action<ZipArchive> edit, CancellationToken token)
    {
        CheckEditable(archive);
        token.ThrowIfCancellationRequested();
        EnsureUnchanged(archive);
        Test(archive, token: token);
        string temp = Path.Combine(Path.GetDirectoryName(archive.FilePath)!, ".dancoolzip-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.Copy(archive.FilePath, temp, false);
            EnsureUnchanged(archive);
            using (var stream = new FileStream(temp, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Update, false, ZipNames.EncodingFor(archive.CodePage)))
            {
                var original = archive.Items.ToDictionary(x => x.Id);
                for (int i = 0; i < zip.Entries.Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var entry = zip.Entries[i];
                    bool directory = entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\');
                    if (IsRootMarker(entry.FullName, directory)) continue;
                    if (!original.Remove(i, out var item) || SafeName(entry.FullName) != item.Path || entry.Length != item.Size || directory != item.IsFolder)
                        throw new InvalidDataException("ZIP entries do not match the index.");
                }
                if (original.Count != 0) throw new InvalidDataException("Missing ZIP entries.");
                edit(zip);
            }
            token.ThrowIfCancellationRequested();
            using var edited = Open(temp, token: token, codePage: archive.CodePage);
            Test(edited, token: token);
            token.ThrowIfCancellationRequested();
            EnsureUnchanged(archive);
            string? backup = archive.BackupName;
            File.Replace(temp, archive.FilePath, backup);
            archive.LastBackupPath = backup;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public static void RenameZip(ArchiveIndex archive, string oldPath, string newPath, CancellationToken token = default)
    {
        CheckEditable(archive);
        oldPath = ZipPath(oldPath); newPath = ZipPath(newPath);
        var selected = archive.Items.Where(x => x.Path.Equals(oldPath, StringComparison.OrdinalIgnoreCase) || x.Path.StartsWith(oldPath + "/", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (selected.Length == 0) throw new FileNotFoundException("Archive path not found.", oldPath);
        if (newPath.StartsWith(oldPath + "/", StringComparison.OrdinalIgnoreCase)) throw new IOException("Cannot move a folder into itself.");
        var selectedIds = selected.Select(x => x.Id).ToHashSet();
        if (archive.Items.Any(x => !selectedIds.Contains(x.Id) && (x.Path.Equals(newPath, StringComparison.OrdinalIgnoreCase) || x.Path.StartsWith(newPath + "/", StringComparison.OrdinalIgnoreCase))))
            throw new IOException("An archive entry already has that name.");
        var renamed = selected.ToDictionary(x => x.Id, x => newPath + x.Path[oldPath.Length..]);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in archive.Items)
            if (!names.Add(renamed.GetValueOrDefault(item.Id, item.Path))) throw new IOException("An archive entry already has that name.");
        RejectFileParents(names, archive.Items.Where(x => !x.IsFolder).Select(x => renamed.GetValueOrDefault(x.Id, x.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase));
        MutateZip(archive, zip =>
        {
            using var reader = Reader(archive, null);
            foreach (var item in selected.OrderByDescending(x => x.Id))
            {
                token.ThrowIfCancellationRequested();
                var old = zip.Entries[item.Id];
                var modified = old.LastWriteTime;
                var attributes = old.ExternalAttributes;
                var comment = old.Comment;
                old.Delete();
                var entry = zip.CreateEntry(renamed[item.Id] + (item.IsFolder ? "/" : ""));
                entry.LastWriteTime = modified;
                entry.ExternalAttributes = attributes;
                entry.Comment = comment;
                if (!item.IsFolder)
                {
                    using var output = entry.Open();
                    ReadEntry(archive, null, reader, item, output, token);
                }
            }
        }, token);
    }

    public static void CreateZipFolder(ArchiveIndex archive, string path, CancellationToken token = default)
    {
        CheckEditable(archive); path = ZipPath(path);
        if (archive.Items.Any(x => x.Path.Equals(path, StringComparison.OrdinalIgnoreCase) || x.Path.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase))) throw new IOException("An archive entry already has that name.");
        RejectFileParents([path], archive.Items.Where(x => !x.IsFolder).Select(x => x.Path).ToHashSet(StringComparer.OrdinalIgnoreCase));
        MutateZip(archive, zip => zip.CreateEntry(path + "/"), token);
    }

    public static void ReplaceZipFile(ArchiveIndex archive, string path, string source, CancellationToken token = default)
    {
        CheckEditable(archive); path = ZipPath(path);
        var item = archive.Items.SingleOrDefault(x => x.Path.Equals(path, StringComparison.OrdinalIgnoreCase) && !x.IsFolder) ?? throw new FileNotFoundException("Archive file not found.", path);
        source = Path.GetFullPath(source);
        if (!File.Exists(source) || (File.GetAttributes(source) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 || source.Equals(Path.GetFullPath(archive.FilePath), StringComparison.OrdinalIgnoreCase)) throw new IOException("A regular source file is required.");
        MutateZip(archive, zip =>
        {
            var old = zip.Entries[item.Id]; var comment = old.Comment; old.Delete();
            var entry = zip.CreateEntry(item.Path, CompressionLevel.Optimal); entry.Comment = comment;
            using var input = File.OpenRead(source); using var output = entry.Open();
            var buffer = new byte[81920]; int n;
            while ((n = input.Read(buffer)) != 0) { token.ThrowIfCancellationRequested(); output.Write(buffer, 0, n); }
        }, token);
    }

    public static string ReadZipComment(ArchiveIndex archive, string? path = null)
    {
        CheckEditable(archive); EnsureUnchanged(archive);
        using var stream = File.OpenRead(archive.FilePath); using var zip = new ZipArchive(stream, ZipArchiveMode.Read, false, ZipNames.EncodingFor(archive.CodePage));
        if (path is null) return zip.Comment;
        path = ZipPath(path);
        var item = archive.Items.SingleOrDefault(x => x.Path.Equals(path, StringComparison.OrdinalIgnoreCase)) ?? throw new FileNotFoundException("Archive entry not found.", path);
        return zip.Entries[item.Id].Comment;
    }

    public static void SetZipComment(ArchiveIndex archive, string? path, string comment, CancellationToken token = default)
    {
        CheckEditable(archive); ArgumentNullException.ThrowIfNull(comment);
        ArchiveItem? item = null;
        if (path is not null) { path = ZipPath(path); item = archive.Items.SingleOrDefault(x => x.Path.Equals(path, StringComparison.OrdinalIgnoreCase)) ?? throw new FileNotFoundException("Archive entry not found.", path); }
        MutateZip(archive, zip => { if (item is null) zip.Comment = comment; else zip.Entries[item.Id].Comment = comment; }, token);
    }
}

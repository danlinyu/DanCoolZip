namespace DanCoolZip.Core;

public enum ConflictMode { KeepBoth, Skip, Overwrite }

public static partial class ArchiveEngine
{
    public static string Merge(ArchiveIndex archive, IReadOnlyCollection<int>? ids, string destination,
        ConflictMode mode, string? password = null, IProgress<ArchiveProgress>? progress = null,
        CancellationToken token = default)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        destination = Path.GetFullPath(destination);
        if (!Directory.Exists(destination)) throw new DirectoryNotFoundException(destination);
        CheckMergePath(destination);
        string work = Path.Combine(destination, ".dancoolzip-merge-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        string backups = Path.Combine(work, "backups");
        Directory.CreateDirectory(backups);
        var undo = new List<Action>();
        bool preserve = false;
        try
        {
            string staged = Extract(archive, ids, work, password, progress, token, preserveTree: true);
            void MergeDirectory(string source, string target)
            {
                foreach (string entry in Directory.EnumerateFileSystemEntries(source).Order(StringComparer.OrdinalIgnoreCase))
                {
                    token.ThrowIfCancellationRequested();
                    string output = Path.Combine(target, Path.GetFileName(entry));
                    bool isDir = Directory.Exists(entry);
                    CheckMergePath(target);
                    if (Path.Exists(output))
                    {
                        CheckMergePath(output);
                        if (isDir && Directory.Exists(output)) { MergeDirectory(entry, output); continue; }
                        if (mode == ConflictMode.Skip) continue;
                        if (mode == ConflictMode.KeepBoth)
                        {
                            string stem = isDir ? Path.GetFileName(entry) : Path.GetFileNameWithoutExtension(entry);
                            string ext = isDir ? "" : Path.GetExtension(entry);
                            for (int i = 1; ; i++)
                            {
                                output = Path.Combine(target, $"{stem} ({i}){ext}");
                                if (!Path.Exists(output)) break;
                            }
                        }
                        else
                        {
                            if (isDir || Directory.Exists(output))
                                throw new IOException($"A file and a folder share the name {output}. Choose Keep both or Skip.");
                            string full = Path.GetFullPath(output).TrimEnd(Path.DirectorySeparatorChar);
                            if (archive.Parts.Any(p => p.FullName.Equals(full, StringComparison.OrdinalIgnoreCase) ||
                                p.FullName.StartsWith(full + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                                throw new IOException("Cannot overwrite an archive part.");
                            string backup = Path.Combine(backups, Guid.NewGuid().ToString("N"));
                            File.Move(output, backup);
                            string original = output;
                            undo.Add(() => File.Move(backup, original));
                        }
                    }
                    if (isDir)
                    {
                        Directory.CreateDirectory(output);
                        string created = output;
                        undo.Add(() => Directory.Delete(created));
                        MergeDirectory(entry, output);
                        Directory.SetLastWriteTimeUtc(output, Directory.GetLastWriteTimeUtc(entry));
                    }
                    else
                    {
                        File.Move(entry, output, false);
                        string created = output;
                        undo.Add(() => File.Delete(created));
                    }
                }
            }
            MergeDirectory(staged, destination);
            token.ThrowIfCancellationRequested();
            return destination;
        }
        catch (Exception error)
        {
            var failures = new List<Exception>();
            for (int i = undo.Count - 1; i >= 0; i--)
                try { undo[i](); } catch (Exception ex) { failures.Add(ex); }
            if (failures.Count > 0)
            {
                preserve = true;
                throw new AggregateException($"Merge failed and rollback was incomplete. Backups remain at {backups}.", new[] { error }.Concat(failures));
            }
            throw;
        }
        finally
        {
            if (!preserve && Directory.Exists(work)) Directory.Delete(work, true);
        }
    }

    private static void CheckMergePath(string path)
    {
        for (string? current = Path.GetFullPath(path); current != null; current = Path.GetDirectoryName(current))
            if (Path.Exists(current) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException($"Merge cannot use a reparse point: {current}");
    }
}

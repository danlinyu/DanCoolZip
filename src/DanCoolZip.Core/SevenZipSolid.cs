using System.IO.Hashing;
using SharpCompress.Archives;
using SharpCompress.Archives.SevenZip;

namespace DanCoolZip.Core;

public static partial class ArchiveEngine
{
    internal static bool TryExtractSolidSevenZip(ArchiveIndex archive, IReadOnlyList<ArchiveItem> selected,
        Func<ArchiveItem, string> target, byte[]? zone, IProgress<ArchiveProgress>? progress, CancellationToken token)
    {
        if (archive.Format != "7Z" || archive.IsSplit || archive.Container != null ||
            archive.Items.Any(x => x.Encrypted || (!x.IsFolder && x.Size > 0 &&
                !IsSupportedSolidMethod(x.Method))) || selected.Count(x => !x.IsFolder) < 2)
            return false;

        IArchive? source = null;
        try
        {
            source = SevenZipArchive.OpenArchive(archive.FilePath);
            var expected = archive.Items.ToDictionary(x => x.Path, StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in source.Entries)
            {
                token.ThrowIfCancellationRequested();
                var path = entry.Key ?? "";
                if (IsRootMarker(path, entry.IsDirectory)) continue;
                path = SafeName(path);
                if (!seen.Add(path) || !expected.TryGetValue(path, out var item) ||
                    item.IsFolder != entry.IsDirectory || item.Size != entry.Size ||
                    item.Crc != (uint)entry.Crc || (!item.IsFolder && item.Size != 0 && item.Crc == 0))
                {
                    source.Dispose();
                    return false;
                }
            }
            if (seen.Count != expected.Count || !source.IsSolid)
            {
                source.Dispose();
                return false;
            }
        }
        catch (OperationCanceledException) { source?.Dispose(); throw; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            source?.Dispose();
            return false;
        }

        using (source)
        using (var reader = source.ExtractAllEntries())
        {
            var wanted = selected.ToDictionary(x => x.Path, StringComparer.OrdinalIgnoreCase);
            var all = archive.Items.ToDictionary(x => x.Path, StringComparer.OrdinalIgnoreCase);
            foreach (var folder in selected.Where(x => x.IsFolder)) Directory.CreateDirectory(target(folder));
            int remaining = selected.Count(x => !x.IsFolder), completed = selected.Count - remaining;
            var buffer = new byte[81920];
            while (remaining > 0 && reader.MoveToNextEntry())
            {
                token.ThrowIfCancellationRequested();
                var entry = reader.Entry;
                if (entry.IsDirectory) continue;
                string path = SafeName(entry.Key ?? "");
                var item = all[path];
                bool extract = wanted.ContainsKey(path);
                string? outputPath = extract ? target(item) : null;
                if (outputPath != null) Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
                using var output = outputPath == null ? Stream.Null : new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write);
                using var bounded = new LimitedStream(output, item.Size, token);
                using var input = reader.OpenEntryStream();
                var crc = new Crc32();
                int read;
                try
                {
                    while (true)
                    {
                        token.ThrowIfCancellationRequested();
                        read = input.Read(buffer, 0, buffer.Length);
                        if (read == 0) break;
                        bounded.Write(buffer, 0, read);
                        crc.Append(buffer.AsSpan(0, read));
                    }
                }
                catch { reader.Cancel(); throw; }
                if (bounded.Length != item.Size || (item.Size != 0 && crc.GetCurrentHashAsUInt32() != item.Crc))
                    throw new InvalidDataException($"Incomplete or damaged data for {item.Path}.");
                if (extract)
                {
                    output.Dispose();
                    if (zone != null) File.WriteAllBytes(outputPath + ":Zone.Identifier", zone);
                    if (item.Modified.Year > 1601) File.SetLastWriteTime(outputPath!, item.Modified);
                    remaining--;
                    completed++;
                    progress?.Report(new(item.Path, (int)(completed * 100L / selected.Count)));
                }
            }
            if (remaining != 0) throw new InvalidDataException("The archive ended before all selected files were extracted.");
        }
        return true;
    }

    private static bool IsSupportedSolidMethod(string method)
    {
        var parts = method.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 1) return false;
        string codec = parts[0].Split(':')[0];
        return codec is "LZMA" or "LZMA2" or "Copy";
    }
}

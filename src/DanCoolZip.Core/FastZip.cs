using System.IO.Compression;
using System.Text;

namespace DanCoolZip.Core;

public static partial class ArchiveEngine
{
    // The Fast preset can avoid spending CPU on already-compressed inputs. Test actual data, not the extension.
    private static CompressionLevel FastLevel(FileStream file, byte[] buffer)
    {
        if (file.Length < 4L * buffer.Length) return CompressionLevel.Fastest;
        file.ReadExactly(buffer);
        file.Position = 0;
        using var sample = new MemoryStream();
        using (var stream = new DeflateStream(sample, CompressionLevel.Fastest, true)) stream.Write(buffer);
        return sample.Length >= buffer.Length ? CompressionLevel.NoCompression : CompressionLevel.Fastest;
    }

    private static void FastZip(string path, List<CreationEntry> entries, IProgress<ArchiveProgress>? progress, CancellationToken token)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        using var zip = new ZipArchive(file, ZipArchiveMode.Create, false, Encoding.UTF8);
        var buffer = new byte[65536];
        int completed = 0;
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            var name = entry.RelativePath.Replace('\\', '/');
            using var source = entry.IsDirectory ? null : new FileStream(entry.Source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            long size = source?.Length ?? 0;
            var member = source == null ? zip.CreateEntry(name + "/") : zip.CreateEntry(name, FastLevel(source, buffer));
            var stamp = entry.LastWriteTimeUtc.ToLocalTime();
            if (stamp.Year is >= 1980 and <= 2107) member.LastWriteTime = stamp;
            if (source != null)
            {
                using var output = member.Open();
                while (source.Position < size)
                {
                    token.ThrowIfCancellationRequested();
                    int count = (int)Math.Min(size - source.Position, buffer.Length);
                    source.ReadExactly(buffer, 0, count);
                    output.Write(buffer, 0, count);
                }
                if (source.Length != size || File.GetLastWriteTimeUtc(entry.Source) != entry.LastWriteTimeUtc)
                    throw new IOException($"Input changed while creating the archive: {name}");
            }
            progress?.Report(new(name, ++completed * 100 / entries.Count));
        }
    }
}

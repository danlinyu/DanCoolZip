using System.IO.Compression;

namespace DanCoolZip.Core;

public enum CompressionPreset { Custom, Fast, Balanced, Maximum, Smart }

public readonly record struct CompressionPlan(ArchiveKind Kind, PackingLevel Level, bool? Solid = null)
{
    public string Suffix => ArchiveFormats.Suffixes[(int)Kind];

    public static CompressionPlan Choose(CompressionPreset preset, IReadOnlyList<string> inputs,
        bool requireZip = false, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (preset == CompressionPreset.Smart)
            preset = !requireZip && BenefitsFromZstd(inputs, token) ? CompressionPreset.Balanced : CompressionPreset.Fast;

        return preset switch
        {
            CompressionPreset.Fast => new(ArchiveKind.Zip, PackingLevel.Fast),
            CompressionPreset.Balanced => new(ArchiveKind.TarZstd, PackingLevel.Normal),
            CompressionPreset.Maximum => new(ArchiveKind.SevenZip, PackingLevel.Maximum, true),
            _ => throw new ArgumentException("Choose Fast, Balanced, Maximum or Smart.")
        };
    }

    // Bound both file reads and directory traversal. Sampling is only a hint.
    // Creation still enumerates and validates every input independently.
    private static bool BenefitsFromZstd(IReadOnlyList<string> inputs, CancellationToken token)
    {
        const int maxPaths = 128;
        var pending = new Queue<string>(inputs.Take(maxPaths));
        byte[] buffer = new byte[32768];
        int paths = pending.Count, files = 0, sampled = 0;
        long bytes = 0;
        using var output = new MemoryStream();
        using (var probe = new DeflateStream(output, CompressionLevel.Fastest, true))
        {
            while (files < 16 && pending.TryDequeue(out var path))
            {
                token.ThrowIfCancellationRequested();
                var attributes = File.GetAttributes(path);
                if (attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Links are not supported as archive inputs.");
                if (attributes.HasFlag(FileAttributes.Directory))
                {
                    foreach (var child in Directory.EnumerateFileSystemEntries(path).Take(maxPaths - paths))
                    {
                        pending.Enqueue(child);
                        paths++;
                    }
                    continue;
                }

                using var file = File.OpenRead(path);
                if (file.Length == 0) continue;
                int count = (int)Math.Min(file.Length, buffer.Length);
                file.Position = (file.Length - count) / 2;
                file.ReadExactly(buffer.AsSpan(0, count));
                probe.Write(buffer, 0, count);
                bytes += file.Length;
                sampled += count;
                files++;
            }
        }
        // Keep small jobs and poorly compressible data in ordinary ZIP.
        return (bytes >= 1048576 || files >= 8) && output.Length * 10 <= sampled * 9L;
    }
}

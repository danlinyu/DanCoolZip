using SharpSevenZip;

namespace DanCoolZip.Core;

public static partial class ArchiveEngine
{
    private static void CreateIso(string destination, List<CreationEntry> entries,
        IProgress<ArchiveProgress>? progress, CancellationToken token)
    {
        var temp = Path.Combine(Path.GetDirectoryName(destination)!, ".dancoolzip-output-" + Guid.NewGuid().ToString("N"));
        try
        {
            var builder = new DiscUtils.Iso9660.CDBuilder { UseJoliet = true, VolumeIdentifier = "DANCOOLZIP" };
            foreach (var entry in entries)
            {
                token.ThrowIfCancellationRequested();
                if (entry.IsDirectory) builder.AddDirectory(entry.RelativePath);
                else builder.AddFile(entry.RelativePath, entry.Source);
            }
            builder.Build(temp);
            token.ThrowIfCancellationRequested();
            File.Move(temp, destination, false);
            progress?.Report(new("Archive created", 100));
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    private static void CreateCompressed(string destination, IReadOnlyList<string> inputs, ArchiveKind kind,
        PackingLevel level, string? password, IProgress<ArchiveProgress>? progress, CancellationToken token, int? threads)
    {
        token.ThrowIfCancellationRequested();
        if (threads is < 1 or > 64) throw new ArgumentOutOfRangeException(nameof(threads));
        if (!string.IsNullOrEmpty(password)) throw new ArgumentException("This format does not support passwords.");
        var compressionLevel = level switch
        {
            PackingLevel.Store => CompressionLevel.None,
            PackingLevel.Fast => CompressionLevel.Fast,
            PackingLevel.Normal => CompressionLevel.Normal,
            PackingLevel.Maximum => CompressionLevel.Ultra,
            _ => throw new ArgumentOutOfRangeException(nameof(level))
        };
        destination = Path.GetFullPath(destination);
        if (File.Exists(destination) || Directory.Exists(destination)) throw new IOException("Destination already exists.");
        var parent = Path.GetDirectoryName(destination)!;
        if (!Directory.Exists(parent)) throw new DirectoryNotFoundException(parent);
        var tarball = kind is ArchiveKind.Tgz or ArchiveKind.Tbz2 or ArchiveKind.Txz;
        if (!tarball && (inputs.Count != 1 || !File.Exists(inputs[0])))
            throw new ArgumentException("This format requires exactly one file.");
        if (inputs.Count == 0) throw new ArgumentException("Select at least one input.");
        var temp = Path.Combine(parent, ".dancoolzip-output-" + Guid.NewGuid().ToString("N"));
        var tar = Path.Combine(Path.GetTempPath(), "dancoolzip-tar-" + Guid.NewGuid().ToString("N"));
        try
        {
            string source;
            if (tarball)
            {
                Create(tar, inputs, ArchiveKind.Tar, level, null, null, token, threads);
                source = tar;
            }
            else
            {
                source = Path.GetFullPath(inputs[0]);
                if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Links are not supported as archive inputs.");
            }
            var compressor = new SharpSevenZipCompressor
            {
                ArchiveFormat = kind switch
                {
                    ArchiveKind.GZip or ArchiveKind.Tgz => OutArchiveFormat.GZip,
                    ArchiveKind.BZip2 or ArchiveKind.Tbz2 => OutArchiveFormat.BZip2,
                    _ => OutArchiveFormat.XZ
                },
                CompressionLevel = compressionLevel
            };
            if (threads.HasValue)
                compressor.CustomParameters.Add("mt", threads.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            compressor.Compressing += (_, e) => progress?.Report(new("Compressing files", e.PercentDone));
            using (var input = File.OpenRead(source))
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                compressor.CompressStream(input, output);
            token.ThrowIfCancellationRequested();
            File.Move(temp, destination, false);
            progress?.Report(new("Archive created", 100));
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
            if (File.Exists(tar)) File.Delete(tar);
        }
    }
}

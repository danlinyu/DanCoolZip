using System.IO;
using System.Runtime.InteropServices;
using DanCoolZip.Core;

namespace DanCoolZip;

internal static class CommandLine
{
    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(uint processId);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetStdHandle(int kind);

    internal static int Run(string[] args)
    {
        // A Windows desktop process has no console unless the caller redirected its streams.
        if (GetStdHandle(-11) is 0 or -1) AttachConsole(uint.MaxValue);
        try
        {
            if (Console.IsOutputRedirected) Console.OutputEncoding = new System.Text.UTF8Encoding(false);
            if (args is ["bh-methods", .. var bh] && bh.Length > 0)
            {
                int failures = 0;
                foreach (var file in bh)
                {
                    try { Console.WriteLine(MainWindow.BhSummary(file, default)); }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
                    { failures++; Console.Error.WriteLine($"{file} · {ex.Message}"); }
                }
                return failures == 0 ? 0 : 1;
            }
            if (args is ["export-iso", var imagePath, var isoPath])
            {
                using var image = ArchiveEngine.Open(imagePath);
                ArchiveEngine.SaveDiscImage(image, isoPath);
                Console.WriteLine(Path.GetFullPath(isoPath));
                return 0;
            }
            if (args is ["zpaq-history", .. var sourcesForHistory] && sourcesForHistory.Length > 0)
            {
                foreach (var version in ArchiveEngine.ListZpaqRevisions(sourcesForHistory))
                    Console.WriteLine($"{version.Number}\t{version.Timestamp}");
                return 0;
            }
            if (args is ["extract-revision", var revision, var destination, .. var backups] && backups.Length > 0 &&
                int.TryParse(revision, out int number) && number > 0)
            {
                using var selected = ArchiveEngine.OpenZpaqRevision(backups, number);
                Console.WriteLine(ArchiveEngine.Extract(selected, null, destination, preserveTree: true));
                return 0;
            }
            if (args is ["extract-zpaq", var parent, .. var volumes] && volumes.Length >= 2)
            {
                using var journal = ArchiveEngine.OpenZpaqParts(volumes);
                Console.WriteLine(ArchiveEngine.Extract(journal, null, parent, preserveTree: true));
                return 0;
            }
            if (args is ["create", "--preset", .. var options])
            {
                if (options is not [var name, var outputBase, .. var presetInputs] || presetInputs.Length == 0)
                    throw new ArgumentException("Specify a preset, output base name and inputs.");
                var preset = name.ToLowerInvariant() switch
                {
                    "fast" => CompressionPreset.Fast,
                    "balanced" => CompressionPreset.Balanced,
                    "maximum" => CompressionPreset.Maximum,
                    "smart" => CompressionPreset.Smart,
                    _ => throw new ArgumentException("Choose fast, balanced, maximum or smart.")
                };
                var plan = CompressionPlan.Choose(preset, presetInputs);
                if (string.IsNullOrWhiteSpace(Path.GetFileName(outputBase)) || outputBase.EndsWith('.'))
                    throw new ArgumentException("Specify a base name for the new archive.");
                if (!Path.HasExtension(outputBase)) outputBase += plan.Suffix;
                else if (OutputFormat(outputBase) != plan.Kind)
                    throw new ArgumentException($"This preset needs {plan.Suffix}. Use a name without an extension to choose automatically.");
                ArchiveEngine.Create(outputBase, presetInputs, plan.Kind, plan.Level, solid: plan.Solid);
                Console.WriteLine(Path.GetFullPath(outputBase));
                return 0;
            }
            var level = PackingLevel.Normal;
            if (args is ["create", "--level", var option, .. var files])
            {
                level = option.ToLowerInvariant() switch
                {
                    "store" => PackingLevel.Store,
                    "fast" => PackingLevel.Fast,
                    "normal" => PackingLevel.Normal,
                    "maximum" => PackingLevel.Maximum,
                    _ => throw new ArgumentException("Choose store, fast, normal or maximum.")
                };
                args = ["create", .. files];
            }
            if (args is ["create", var target, .. var sources] && sources.Length > 0)
            {
                ArchiveEngine.Create(target, sources, OutputFormat(target), level);
                Console.WriteLine(Path.GetFullPath(target));
                return 0;
            }
            if (args is ["split-file", var source, var prefix, var length] && long.TryParse(length, out long partSize))
            {
                Console.WriteLine(ArchiveEngine.SplitFile(source, prefix, partSize));
                return 0;
            }
            if (args is ["join-file", var first, var joined])
            {
                Console.WriteLine(ArchiveEngine.JoinFile(first, joined));
                return 0;
            }
            if (args is ["merge", "keep-both" or "skip" or "overwrite", var path, var folder])
            {
                using var archive = ArchiveEngine.Open(path);
                var mode = args[1] switch { "skip" => ConflictMode.Skip, "overwrite" => ConflictMode.Overwrite, _ => ConflictMode.KeepBoth };
                Console.WriteLine(ArchiveEngine.Merge(archive, null, folder, mode));
                return 0;
            }
            if (args is ["split" or "span", var output, var size, .. var inputs] && inputs.Length > 0 && long.TryParse(size, out long bytes))
            {
                Console.WriteLine(args[0] == "span"
                    ? ArchiveEngine.CreateSpannedZip(output, inputs, PackingLevel.Normal, bytes)
                    : ArchiveEngine.CreateSplit(output, inputs, OutputFormat(output), PackingLevel.Normal, bytes));
                return 0;
            }
            if (args is ["repair-test", var candidate])
            {
                var (recoverable, skipped) = ArchiveEngine.TestRepair(candidate);
                Console.WriteLine($"{recoverable} recoverable, {skipped} skipped.");
                return recoverable == 0 ? 1 : skipped == 0 ? 0 : 3;
            }
            if (args is ["repair", var damaged, var recovered])
            {
                var result = ArchiveEngine.RepairToZip(damaged, recovered);
                Console.WriteLine($"{result.Recovered} recovered, {result.Skipped} skipped. {result.FilePath}");
                return result.Skipped == 0 ? 0 : 3;
            }
            if (args is ["list" or "test" or "scan", _] or ["extract" or "smart" or "convert", _, _])
            {
                using var archive = ArchiveEngine.Open(args[1]);
                if (archive.MissingBhChecksums) Console.Error.WriteLine("FilZip omitted checksums. Only decoding and sizes can be checked.");
                switch (args[0])
                {
                    case "list":
                        foreach (var item in archive.Items)
                            Console.WriteLine($"{item.Size}\t{item.Path}{(item.IsFolder ? "/" : "")}");
                        break;
                    case "test":
                        ArchiveEngine.Test(archive);
                        Console.WriteLine("Archive test passed.");
                        break;
                    case "scan":
                        var scan = ArchiveEngine.Scan(archive);
                        if (scan.BlockedPath != null)
                        {
                            Console.Error.WriteLine("Blocked: " + scan.BlockedPath);
                            return 3;
                        }
                        Console.WriteLine(scan.FilesScanned == 1 ? "1 file scanned." : $"{scan.FilesScanned} files scanned.");
                        break;
                    case "convert":
                        ArchiveEngine.ConvertArchive(archive, args[2], OutputFormat(args[2]));
                        Console.WriteLine(Path.GetFullPath(args[2]));
                        break;
                    default:
                        Console.WriteLine(ArchiveEngine.Extract(archive, null, args[2], smart: args[0] == "smart"));
                        break;
                }
                return 0;
            }
            Console.Error.WriteLine("""
                DanCoolZip --cli list|test|scan ARCHIVE
                DanCoolZip --cli bh-methods FILE.bh ...
                DanCoolZip --cli export-iso DISC_IMAGE NEW_FILE.iso
                DanCoolZip --cli zpaq-history FILE.zpaq ...
                DanCoolZip --cli extract-revision NUMBER EXISTING_FOLDER FILE.zpaq ...
                DanCoolZip --cli extract-zpaq EXISTING_FOLDER FIRST.zpaq SECOND.zpaq ...
                DanCoolZip --cli extract|smart ARCHIVE EXISTING_FOLDER
                DanCoolZip --cli create [--level store|fast|normal|maximum] OUTPUT INPUT...
                DanCoolZip --cli create --preset fast|balanced|maximum|smart OUTPUT_BASE INPUT...
                DanCoolZip --cli split|span OUTPUT BYTES INPUT...
                DanCoolZip --cli split-file SOURCE OUTPUT_BASE BYTES
                DanCoolZip --cli join-file FIRST.001 OUTPUT
                DanCoolZip --cli merge keep-both|skip|overwrite ARCHIVE EXISTING_FOLDER
                DanCoolZip --cli repair-test ARCHIVE
                DanCoolZip --cli repair|convert ARCHIVE NEW_OUTPUT
                """);
            return args is ["help"] ? 0 : 2;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    internal static ArchiveKind OutputFormat(string path)
    {
        if (path.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase)) return ArchiveKind.Tgz;
        if (path.EndsWith(".tar.bz2", StringComparison.OrdinalIgnoreCase)) return ArchiveKind.Tbz2;
        if (path.EndsWith(".tar.xz", StringComparison.OrdinalIgnoreCase)) return ArchiveKind.Txz;
        if (path.EndsWith(".tar.zst", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".tzst", StringComparison.OrdinalIgnoreCase)) return ArchiveKind.TarZstd;
        string suffix = Path.GetExtension(path);
        int index = Array.FindIndex(ArchiveFormats.Suffixes, ext => ext.Equals(suffix, StringComparison.OrdinalIgnoreCase));
        return index < 0 ? throw new ArgumentException("Unknown output format. Choose a supported extension.") : (ArchiveKind)index;
    }
}

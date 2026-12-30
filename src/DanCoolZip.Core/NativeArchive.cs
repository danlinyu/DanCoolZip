using System.Runtime.InteropServices;
using System.Text;

namespace DanCoolZip.Core;

internal static class NativeArchive
{
    // Keep in sync with DanCoolZip.Native/Api.h.
    private enum Operation { Fast = 1, Balanced = 2, ExtractAll = 4 }

    private delegate int Check(int progress);
    private delegate int Verify(int index, [MarshalAs(UnmanagedType.LPWStr)] string? path, int directory, uint size, uint crc);

    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    [DllImport("DanCoolZip.Native.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int DczRun(Operation mode, int count,
        [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr)] string[] paths,
        string destination, int workers, Check check, Verify? verify, StringBuilder output, int capacity);

    internal static bool Create(string destination, IReadOnlyList<string> inputs, ArchiveKind kind, PackingLevel level,
        IProgress<ArchiveProgress>? progress, CancellationToken token, int? threads)
    {
        if (!((kind == ArchiveKind.Zip && level == PackingLevel.Fast && destination.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) ||
            (kind == ArchiveKind.TarZstd && level == PackingLevel.Normal && destination.EndsWith(".tar.zst", StringComparison.OrdinalIgnoreCase))))
            return false;

        var mode = kind == ArchiveKind.Zip ? Operation.Fast : Operation.Balanced;
        return Run(mode, inputs.ToArray(), destination, threads ?? 0, null, progress, token) != null;
    }

    internal static string? Extract(ArchiveIndex archive, string destination, IProgress<ArchiveProgress>? progress,
        CancellationToken token)
    {
        if (archive.Format is not ("ZIP" or "TAR.ZSTD") || archive.IsSplit || archive.CodePage != null ||
            archive.Items.Any(i => i.Encrypted) || archive.ProtectedContainer != null) return null;

        // The native index must describe the same members that the user saw in the browser.
        int Match(int index, string? path, int directory, uint size, uint crc)
        {
            if (path == null) return index == archive.Items.Count ? 1 : 0;
            if ((uint)index >= archive.Items.Count) return 0;
            var item = archive.Items[index];
            return item.Path == path && item.IsFolder == (directory != 0) && item.Size == size &&
                (archive.Format != "ZIP" || item.Crc == crc) ? 1 : 0;
        }
        return Run(Operation.ExtractAll, [archive.FilePath], destination, 0, Match, progress, token);
    }

    private static string? Run(Operation mode, string[] inputs, string destination, int workers, Verify? verify,
        IProgress<ArchiveProgress>? progress, CancellationToken token)
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(Path.Combine(AppContext.BaseDirectory, "DanCoolZip.Native.dll")))
            return null;
        int CheckProgress(int percent)
        {
            if (token.IsCancellationRequested) return 0;
            try
            {
                if (percent >= 0) progress?.Report(new(mode == Operation.ExtractAll ? "Extracting" : "Compressing", percent));
                return 1;
            }
            catch (Exception) { return 0; } // Do not unwind through native code.
        }
        try
        {
            var output = new StringBuilder(1024);
            var status = DczRun(mode, inputs.Length, inputs, destination, workers, CheckProgress, verify, output, output.Capacity);
            if (status < 0) throw new IOException("An input changed while creating the archive.");
            if (status == 1) return output.ToString();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { }
        token.ThrowIfCancellationRequested();
        return null;
    }
}

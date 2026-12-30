using DanCoolZip.Core;
using Xunit;

namespace DanCoolZip.Tests;

public sealed class NativeArchiveTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("dcz-native-");
    public void Dispose() => root.Delete(true);

    [Theory]
    [InlineData(ArchiveKind.Zip, PackingLevel.Fast, ".zip")]
    [InlineData(ArchiveKind.TarZstd, PackingLevel.Normal, ".tar.zst")]
    public void DesktopMatchesNativeIndexAndCleansUpOnCancellation(ArchiveKind kind, PackingLevel level, string suffix)
    {
        string source = root.CreateSubdirectory("測試").FullName;
        Directory.CreateDirectory(Path.Combine(source, "empty"));
        var bytes = new byte[9 * 1024 * 1024 + 123];
        new Random(659).NextBytes(bytes.AsSpan(0, 27001));
        for (int i = 27001; i < bytes.Length; ++i) bytes[i] = bytes[i - 27001];
        File.WriteAllBytes(Path.Combine(source, "file.bin"), bytes);
        string path = Path.Combine(root.FullName, "copy" + suffix);
        Assert.True(NativeArchive.Create(path, [source], kind, level, null, default, 2));
        using var index = ArchiveEngine.Open(path);
        ArchiveEngine.Test(index);
        var output = root.CreateSubdirectory("restore");
        using var stop = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() =>
            NativeArchive.Extract(index, output.FullName, new CancelOnProgress(stop), stop.Token));
        Assert.Empty(output.GetFileSystemInfos());
        var restored = NativeArchive.Extract(index, output.FullName, null, default);
        Assert.Equal(Path.Combine(output.FullName, "測試"), restored);
        Assert.True(Directory.Exists(Path.Combine(restored!, "empty")));
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(restored!, "file.bin")));
        Assert.Equal(restored + " (1)", ArchiveEngine.Extract(index, null, output.FullName));
    }

    [Fact]
    public void DownloadedZipUsesGeneralReaderAndPreservesZone()
    {
        var source = Path.Combine(root.FullName, "example.txt");
        File.WriteAllText(source, "example");
        var archive = Path.Combine(root.FullName, "download.zip");
        ArchiveEngine.Create(archive, [source], ArchiveKind.Zip, PackingLevel.Fast);
        const string zone = "[ZoneTransfer]\r\nZoneId=3\r\n";
        File.WriteAllText(archive + ":Zone.Identifier", zone);
        using var index = ArchiveEngine.Open(archive);
        Assert.Null(NativeArchive.Extract(index, root.FullName, null, default));
        var folder = ArchiveEngine.Extract(index, null, root.FullName);
        Assert.Equal(zone, File.ReadAllText(Path.Combine(folder, "example.txt:Zone.Identifier")));
    }

    private sealed class CancelOnProgress(CancellationTokenSource source) : IProgress<ArchiveProgress>
    {
        public void Report(ArchiveProgress value) => source.Cancel();
    }
}

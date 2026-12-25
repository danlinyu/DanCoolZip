using System.IO.Compression;
using System.Security.Cryptography;
using DanCoolZip.Core;
using Xunit;

namespace DanCoolZip.Tests;

public sealed class ParallelZipTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "dcz-parallel-" + Guid.NewGuid().ToString("N"));
    public ParallelZipTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, true);
    string MakeZip(byte[][] data)
    {
        var path = Path.Combine(root, "input.zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        for (int i = 0; i < data.Length; i++)
        {
            var entry = zip.CreateEntry($"folder/{i}.bin", CompressionLevel.NoCompression);
            entry.LastWriteTime = new DateTimeOffset(2020, 1, 2, 3, 4, 6, TimeSpan.Zero);
            using var stream = entry.Open();
            stream.Write(data[i]);
        }
        return path;
    }
    [Fact]
    public void ExtractsAllBytesAndTimes()
    {
        var data = Enumerable.Range(0, 12).Select(_ => RandomNumberGenerator.GetBytes(100000)).ToArray();
        var path = MakeZip(data);
        var zone = System.Text.Encoding.UTF8.GetBytes("[ZoneTransfer]\r\nZoneId=3\r\n");
        File.WriteAllBytes(path + ":Zone.Identifier", zone);
        using var index = ArchiveEngine.Open(path);
        var output = ArchiveEngine.Extract(index, null, root);
        for (int i = 0; i < data.Length; i++)
        {
            var file = Path.Combine(output, $"{i}.bin");
            Assert.Equal(data[i], File.ReadAllBytes(file));
            Assert.Equal(zone, File.ReadAllBytes(file + ":Zone.Identifier"));
            Assert.Equal(index.Items.Single(x => x.Path == $"folder/{i}.bin").Modified, File.GetLastWriteTime(file));
        }
    }
    [Fact]
    public void CorruptDataFailsAndCleansStage()
    {
        var path = MakeZip(Enumerable.Range(0, 4).Select(_ => RandomNumberGenerator.GetBytes(10000)).ToArray());
        using (var stream = File.Open(path, FileMode.Open, FileAccess.ReadWrite))
        {
            stream.Position = 50;
            int value = stream.ReadByte();
            stream.Position = 50;
            stream.WriteByte((byte)(value ^ 255));
        }
        using var index = ArchiveEngine.Open(path);
        Assert.ThrowsAny<Exception>(() => ArchiveEngine.Extract(index, null, root));
        Assert.Empty(Directory.GetDirectories(root));
    }
    [Fact]
    public void CancellationCleansStage()
    {
        var path = MakeZip(Enumerable.Range(0, 12).Select(_ => RandomNumberGenerator.GetBytes(100000)).ToArray());
        using var index = ArchiveEngine.Open(path);
        using var cts = new CancellationTokenSource();
        var progress = new InlineProgress(_ => cts.Cancel());
        Assert.ThrowsAny<OperationCanceledException>(() => ArchiveEngine.Extract(index, null, root, progress: progress, token: cts.Token));
        Assert.Empty(Directory.GetDirectories(root));
    }
    sealed class InlineProgress(Action<ArchiveProgress> report) : IProgress<ArchiveProgress>
    {
        public void Report(ArchiveProgress value) => report(value);
    }
}

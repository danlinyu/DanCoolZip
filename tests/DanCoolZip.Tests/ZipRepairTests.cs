using System.IO.Compression;
using DanCoolZip.Core;
using Xunit;

namespace DanCoolZip.Tests;

public sealed class ZipRepairTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "repair-" + Guid.NewGuid().ToString("N"));
    public ZipRepairTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, true);
    private string Create(params string[] names)
    {
        string path = Path.Combine(root, "source.zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (string name in names) { using var entry = zip.CreateEntry(name, CompressionLevel.NoCompression).Open(); entry.Write("payload"u8); }
        return path;
    }
    private string Output => Path.Combine(root, "recovered.zip");
    [Fact]
    public void RecoversWithoutCentralDirectory()
    {
        string source = Create("one.txt", "two.txt"); byte[] bytes = File.ReadAllBytes(source);
        int end = Find(bytes, [0x50, 0x4b, 0x01, 0x02]); File.WriteAllBytes(source, bytes[..end]);
        byte[] original = File.ReadAllBytes(source);
        var result = ArchiveEngine.RepairZip(source, Output);
        Assert.Equal(2, result.Recovered); Assert.Equal(original, File.ReadAllBytes(source));
        using var zip = ZipFile.OpenRead(Output); Assert.Equal(2, zip.Entries.Count);
    }
    [Fact]
    public void SkipsDamagedAndUnsafeEntries()
    {
        string source = Create("bad.txt", "../unsafe.txt", "good.txt"); byte[] bytes = File.ReadAllBytes(source);
        int data = 30 + BitConverter.ToUInt16(bytes, 26) + BitConverter.ToUInt16(bytes, 28); bytes[data] ^= 0xff; File.WriteAllBytes(source, bytes);
        var result = ArchiveEngine.RepairZip(source, Output);
        Assert.Equal(1, result.Recovered); Assert.Equal(2, result.Skipped);
        using var zip = ZipFile.OpenRead(Output); Assert.Equal("good.txt", Assert.Single(zip.Entries).FullName);
    }
    [Fact]
    public void RefusesOverwriteAndCancellation()
    {
        string source = Create("one.txt"); byte[] original = File.ReadAllBytes(source); File.WriteAllText(Output, "existing");
        Assert.Throws<IOException>(() => ArchiveEngine.RepairZip(source, Output));
        Assert.Throws<IOException>(() => ArchiveEngine.RepairZip(source, source));
        using var cts = new CancellationTokenSource(); cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => ArchiveEngine.RepairZip(source, Path.Combine(root, "cancel.zip"), token: cts.Token));
        Assert.Equal(original, File.ReadAllBytes(source)); Assert.Equal("existing", File.ReadAllText(Output));
    }
    private static int Find(byte[] bytes, byte[] pattern)
    { for (int i = 0; i <= bytes.Length - pattern.Length; i++) if (bytes.AsSpan(i, pattern.Length).SequenceEqual(pattern)) return i; throw new Exception(); }
}

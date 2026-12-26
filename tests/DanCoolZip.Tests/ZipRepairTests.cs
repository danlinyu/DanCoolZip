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
    [Theory]
    [InlineData(1, "3164cca051c3c60d1c3900")] // Shrink, nine literal codes
    [InlineData(9, "33343236313533b7b00400")] // Deflate64, literal block
    [InlineData(12, "425a6839314159265359fc89191800000008003fe02000220d0c0832621e0def29c177245385090fc8919180")]
    [InlineData(14, "090405005d0000800000188c82b6c411345c4ee7107de0fffd148000")] // Python ZIP_LZMA
    [InlineData(93, "28b52ffd2009490000313233343536373839")]
    [InlineData(95, "fd377a585a000004e6d6b4460200210116000000742fe5a301000831323334353637383900000000fa3919dfbbc95d99000121096c18c5d51fb6f37d010000000004595a")]
    public void RecoversExtendedMethodsAndSkipsDamagedRecords(ushort method, string hex)
    {
        string source = Path.Combine(root, "broken.zipx");
        byte[] compressed = Convert.FromHexString(hex);
        using (var w = new BinaryWriter(File.Create(source)))
        {
            foreach (var name in new[] { "bad", "one" })
            {
                w.Write(0x04034b50);
                w.Write((ushort)63);
                w.Write((ushort)0);
                w.Write(method);
                w.Write(0u);
                w.Write(0xcbf43926u);
                w.Write(compressed.Length);
                w.Write(9);
                w.Write((ushort)3);
                w.Write((ushort)0);
                w.Write(System.Text.Encoding.ASCII.GetBytes(name));
                var payload = compressed.ToArray();
                if (name == "bad") payload[method is 9 or 14 ? 2 : 0] ^= 1;
                w.Write(payload);
            }
        }
        var result = ArchiveEngine.RepairZip(source, Output);
        Assert.Equal(1, result.Recovered);
        Assert.Equal(1, result.Skipped);
        using var archive = ArchiveEngine.Open(Output);
        Assert.Equal("one", Assert.Single(archive.Items).Path);
        Assert.Equal("123456789"u8.ToArray(), ArchiveEngine.Preview(archive, 0));
    }

    private static int Find(byte[] bytes, byte[] pattern)
    { for (int i = 0; i <= bytes.Length - pattern.Length; i++) if (bytes.AsSpan(i, pattern.Length).SequenceEqual(pattern)) return i; throw new Exception(); }
}

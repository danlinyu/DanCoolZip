using System.IO.Compression;
using System.Security.Cryptography;
using DanCoolZip.Core;
using Xunit;

namespace DanCoolZip.Tests;

public sealed class FastDeflateTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "dcz-fast-" + Guid.NewGuid().ToString("N"));
    public FastDeflateTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, true);

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(null)]
    public void RoundTripsBlockBoundariesAndFiles(int? threads)
    {
        string input = Path.Combine(root, "資料");
        Directory.CreateDirectory(Path.Combine(input, "empty"));
        var expected = new Dictionary<string, byte[]>();
        foreach (int size in new[] { 0, 1, 524287, 524288, 524289, 1048576, 1572877 })
        {
            var bytes = new byte[size];
            for (int i = 0; i < bytes.Length; i++) bytes[i] = (byte)((i * 13 + i / 101) % 251);
            string name = $"{size}.bin";
            expected.Add(name, bytes);
            File.WriteAllBytes(Path.Combine(input, name), bytes);
        }
        var random = RandomNumberGenerator.GetBytes(800000);
        expected.Add("random.bin", random);
        File.WriteAllBytes(Path.Combine(input, "random.bin"), random);
        var stamp = new DateTime(2020, 5, 10, 12, 30, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Path.Combine(input, "524289.bin"), stamp);
        string archive = Path.Combine(root, "out.zip");
        ArchiveEngine.Create(archive, [input], ArchiveKind.Zip, PackingLevel.Fast, threads: threads);
        using var zip = ZipFile.OpenRead(archive);
        Assert.NotNull(zip.GetEntry("資料/empty/"));
        foreach (var (name, bytes) in expected)
        {
            var entry = zip.GetEntry("資料/" + name);
            Assert.NotNull(entry);
            using var stream = entry.Open();
            using var output = new MemoryStream();
            stream.CopyTo(output);
            Assert.Equal(bytes, output.ToArray());
        }
        Assert.Equal(stamp, zip.GetEntry("資料/524289.bin")!.LastWriteTime.UtcDateTime);
        Assert.Equal(random.Length, zip.GetEntry("資料/random.bin")!.CompressedLength);
    }

    [Fact]
    public void CancelDuringCreationRemovesOutput()
    {
        string input = Path.Combine(root, "input");
        Directory.CreateDirectory(input);
        File.WriteAllText(Path.Combine(input, "one"), "one");
        File.WriteAllText(Path.Combine(input, "two"), "two");
        string archive = Path.Combine(root, "out.zip");
        using var cts = new CancellationTokenSource();
        Assert.ThrowsAny<OperationCanceledException>(() => ArchiveEngine.Create(archive, [input], ArchiveKind.Zip, PackingLevel.Fast,
            progress: new CancelProgress(cts), token: cts.Token, threads: 2));
        Assert.False(File.Exists(archive));
        Assert.Empty(Directory.GetFiles(root, ".dancoolzip-output-*"));
    }

    [Fact]
    public void ChangedInputRemovesOutput()
    {
        string input = Path.Combine(root, "input");
        Directory.CreateDirectory(input);
        string source = Path.Combine(input, "large.bin");
        File.WriteAllBytes(source, new byte[600000]);
        string archive = Path.Combine(root, "out.zip");
        var progress = new ActionProgress(() => File.SetLastWriteTimeUtc(source, DateTime.UtcNow.AddDays(-1)));
        Assert.Throws<IOException>(() => ArchiveEngine.Create(archive, [input], ArchiveKind.Zip, PackingLevel.Fast,
            progress: progress, threads: 2));
        Assert.False(File.Exists(archive));
        Assert.Empty(Directory.GetFiles(root, ".dancoolzip-output-*"));
    }

    private sealed class CancelProgress(CancellationTokenSource source) : IProgress<ArchiveProgress>
    {
        public void Report(ArchiveProgress value) => source.Cancel();
    }

    private sealed class ActionProgress(Action action) : IProgress<ArchiveProgress>
    {
        public void Report(ArchiveProgress value) => action();
    }
}

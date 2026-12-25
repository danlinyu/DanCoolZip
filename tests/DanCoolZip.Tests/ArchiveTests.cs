using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using DanCoolZip.Core;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace DanCoolZip.Tests;

public sealed class ArchiveTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "DanCoolZip-tests-" + Guid.NewGuid().ToString("N"));
    public ArchiveTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, true);
    private string P(string name) => Path.Combine(root, name);
    private string Create(ArchiveKind kind, string input, string? password = null)
    {
        var path = P("archive." + (kind == ArchiveKind.SevenZip ? "7z" : kind.ToString().ToLowerInvariant()));
        ArchiveEngine.Create(path, new[] { input }, kind, PackingLevel.Normal, password);
        return path;
    }

    [Theory]
    [InlineData(ArchiveKind.Zip)]
    [InlineData(ArchiveKind.Tar)]
    [InlineData(ArchiveKind.SevenZip)]
    public void RoundTripPreservesNestedUnicodeEmptyAndBinary(ArchiveKind kind)
    {
        var input = P("資料 folder");
        Directory.CreateDirectory(Path.Combine(input, "nested", "empty"));
        var data = RandomNumberGenerator.GetBytes(4097);
        File.WriteAllBytes(Path.Combine(input, "nested", "雪.bin"), data);
        File.WriteAllBytes(Path.Combine(input, "zero.txt"), Array.Empty<byte>());
        var index = ArchiveEngine.Open(Create(kind, input));
        var file = Assert.Single(index.Items, i => i.Path == "資料 folder/nested/雪.bin");
        Assert.Equal(data, ArchiveEngine.Preview(index, file.Id));
        ArchiveEngine.Test(index);
        var output = ArchiveEngine.Extract(index, null, root);
        Assert.Equal(data, File.ReadAllBytes(Path.Combine(output, "nested", "雪.bin")));
        Assert.Empty(File.ReadAllBytes(Path.Combine(output, "zero.txt")));
        Assert.True(Directory.Exists(Path.Combine(output, "nested", "empty")));
        Assert.Equal(data, File.ReadAllBytes(Path.Combine(input, "nested", "雪.bin")));
        Assert.NotEqual(input, output);
    }

    [Fact]
    public void ReadsExternalZipAndExtractsOnlySelectedMember()
    {
        var path = P("external.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            foreach (var (name, value) in new[] { ("a/one.txt", "one"), ("b/two.txt", "two") })
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(value);
            }
        }
        var index = ArchiveEngine.Open(path);
        var item = Assert.Single(index.Items, i => i.Path == "a/one.txt");
        Assert.Equal("one", Encoding.UTF8.GetString(ArchiveEngine.Preview(index, item.Id)).TrimStart('\uFEFF'));
        Assert.ThrowsAny<Exception>(() => ArchiveEngine.Extract(index, Array.Empty<int>(), root));
        var output = ArchiveEngine.Extract(index, new[] { item.Id }, root);
        Assert.Equal(P("a"), output);
        Assert.Equal("one", File.ReadAllText(Path.Combine(output, "one.txt")));
        Assert.Single(Directory.GetFiles(root, "*.txt", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(ArchiveKind.Zip)]
    [InlineData(ArchiveKind.SevenZip)]
    public void PasswordProtectsContents(ArchiveKind kind)
    {
        var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var file = P("secret.txt");
        File.WriteAllText(file, "private data");
        var path = Create(kind, file, secret);
        void ReadWith(string? password)
        {
            var index = ArchiveEngine.Open(path, password);
            var item = Assert.Single(index.Items, i => !i.IsFolder);
            _ = ArchiveEngine.Preview(index, item.Id, password);
        }
        Assert.Throws<PasswordRequiredException>(() => ReadWith(null));
        Assert.Throws<PasswordRequiredException>(() => ReadWith(secret + "wrong"));
        var valid = ArchiveEngine.Open(path, secret);
        var entry = Assert.Single(valid.Items, i => !i.IsFolder);
        Assert.Equal("private data", Encoding.UTF8.GetString(ArchiveEngine.Preview(valid, entry.Id, secret)).TrimStart('\uFEFF'));
    }

    [Fact]
    public void CreateDoesNotOverwriteExistingFile()
    {
        var input = P("source.txt");
        var destination = P("existing.zip");
        File.WriteAllText(input, "new");
        File.WriteAllText(destination, "keep");
        Assert.ThrowsAny<Exception>(() => ArchiveEngine.Create(destination, new[] { input }, ArchiveKind.Zip, PackingLevel.Normal));
        Assert.Equal("keep", File.ReadAllText(destination));
    }

    [Fact]
    public void PreCancelledOperationsDoNotPublish()
    {
        var input = P("source.txt");
        File.WriteAllText(input, "data");
        var index = ArchiveEngine.Open(Create(ArchiveKind.Zip, input));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var destination = P("cancel.zip");
        Assert.ThrowsAny<OperationCanceledException>(() => ArchiveEngine.Create(destination, new[] { input }, ArchiveKind.Zip, PackingLevel.Normal, token: cts.Token));
        Assert.False(File.Exists(destination));
        var outDir = P("output");
        Directory.CreateDirectory(outDir);
        Assert.ThrowsAny<OperationCanceledException>(() => ArchiveEngine.Extract(index, null, outDir, token: cts.Token));
        Assert.Empty(Directory.EnumerateFileSystemEntries(outDir));
        Assert.ThrowsAny<OperationCanceledException>(() => ArchiveEngine.Preview(index, index.Items.First(i => !i.IsFolder).Id, token: cts.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => ArchiveEngine.Test(index, token: cts.Token));
    }

    [Theory]
    [InlineData("../escape.txt")]
    [InlineData("nested/../../escape.txt")]
    [InlineData("C:/escape.txt")]
    [InlineData("folder/CON.txt")]
    [InlineData("folder/a:stream")]
    [InlineData("NUL ")]
    [InlineData("COM¹.txt")]
    public void UnsafeArchivePathsCannotEscapeOutput(string entryName)
    {
        var zipPath = P("unsafe.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        using (var writer = new StreamWriter(zip.CreateEntry(entryName).Open())) writer.Write("bad");
        var destination = P("out");
        Directory.CreateDirectory(destination);
        Assert.Throws<InvalidDataException>(() => ArchiveEngine.Open(zipPath));
        Assert.False(File.Exists(P("escape.txt")));
        Assert.Empty(Directory.GetFiles(destination, "escape.txt", SearchOption.AllDirectories));
    }

    [Fact]
    public void DamagedArchiveFailsInsteadOfReturningData()
    {
        var zipPath = P("broken.zip");
        File.WriteAllBytes(zipPath, new byte[] { 0x50, 0x4b, 3, 4, 0, 0, 1, 2, 3 });
        Assert.ThrowsAny<Exception>(() => { var index = ArchiveEngine.Open(zipPath); ArchiveEngine.Test(index); });
    }
}

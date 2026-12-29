using System.Formats.Tar;
using System.Text;
using DanCoolZip.Core;
using Xunit;
using ZstdSharp;

namespace DanCoolZip.Tests;

public sealed class TarZstdTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("dcz-tarzstd-");
    private string P(string name) => Path.Combine(root.FullName, name);
    public void Dispose() => root.Delete(true);

    [Fact]
    public void RoundTripsTreeWithLongUnicodeNamesAndMetadata()
    {
        string tree = Directory.CreateDirectory(P("Tree")).FullName;
        Directory.CreateDirectory(Path.Combine(tree, "empty"));
        string name = new string('a', 110) + "文件.txt";
        byte[] content = Encoding.UTF8.GetBytes("Hello, 世界!");
        string source = Path.Combine(tree, name);
        File.WriteAllBytes(source, content);
        var stamp = new DateTime(2020, 3, 4, 5, 6, 8, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(source, stamp);
        byte[] nested = [0x50, 0x4b, 3, 4, 0, 1, 2, 3];
        File.WriteAllBytes(Path.Combine(tree, "nested.zip"), nested);
        string archive = P("result.tar.zst");
        ArchiveEngine.Create(archive, [tree], ArchiveKind.TarZstd, PackingLevel.Normal, threads: 2);

        byte[] header = File.ReadAllBytes(archive)[..5];
        Assert.Equal(new byte[] { 0x28, 0xb5, 0x2f, 0xfd }, header[..4]);
        Assert.NotEqual(0, header[4] & 4);
        using (var input = File.OpenRead(archive))
        using (var stream = new DecompressionStream(input))
        using (var tar = new TarReader(stream))
        {
            var found = new Dictionary<string, TarEntry>();
            TarEntry? item;
            while ((item = tar.GetNextEntry(copyData: true)) != null) found.Add(item.Name, item);
            Assert.Contains("Tree/empty/", found.Keys);
            var file = found["Tree/" + name];
            Assert.Equal(content.Length, file.Length);
            Assert.Equal(stamp, file.ModificationTime.UtcDateTime);
            using var data = new MemoryStream();
            file.DataStream!.CopyTo(data);
            Assert.Equal(content, data.ToArray());
        }
        using var index = ArchiveEngine.Open(archive);
        ArchiveEngine.Test(index);
        var member = Assert.Single(index.Items, x => x.Path == "Tree/" + name);
        Assert.Equal(content, ArchiveEngine.Preview(index, member.Id));
        var embedded = Assert.Single(index.Items, x => x.Path == "Tree/nested.zip");
        Assert.Equal(nested, ArchiveEngine.Preview(index, embedded.Id));
    }

    [Fact]
    public void CancellationCleansOutput()
    {
        string tree = Directory.CreateDirectory(P("Tree")).FullName;
        File.WriteAllText(Path.Combine(tree, "file.txt"), "data");
        string archive = P("result.tar.zst");
        using var cancel = new CancellationTokenSource();
        var progress = new InlineProgress(_ => cancel.Cancel());
        Assert.Throws<OperationCanceledException>(() =>
            ArchiveEngine.Create(archive, [tree], ArchiveKind.TarZstd, PackingLevel.Normal, progress: progress, token: cancel.Token));
        Assert.False(File.Exists(archive));
        Assert.Empty(Directory.GetFiles(root.FullName, ".dancoolzip-output-*"));
    }

    [Fact]
    public void ChangedInputFailsAndCleansOutput()
    {
        string tree = Directory.CreateDirectory(P("Tree")).FullName;
        string file = Path.Combine(tree, "file.txt");
        File.WriteAllText(file, "before");
        string archive = P("result.tar.zst");
        var progress = new InlineProgress(_ => File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-2)));
        Assert.Throws<IOException>(() => ArchiveEngine.Create(archive, [tree], ArchiveKind.TarZstd, PackingLevel.Normal, progress: progress));
        Assert.False(File.Exists(archive));
        Assert.Empty(Directory.GetFiles(root.FullName, ".dancoolzip-output-*"));
    }

    private sealed class InlineProgress(Action<ArchiveProgress> action) : IProgress<ArchiveProgress>
    {
        public void Report(ArchiveProgress value) => action(value);
    }
}

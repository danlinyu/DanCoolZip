using DanCoolZip.Core;
using SharpSevenZip;
using Xunit;

namespace DanCoolZip.Tests;

public sealed class SinglePassTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "dcz-solid-" + Guid.NewGuid().ToString("N"));
    public SinglePassTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, true);

    private string MakeArchive(bool solid = true, string? password = null)
    {
        var input = Path.Combine(root, "source");
        Directory.CreateDirectory(input);
        for (int i = 0; i < 8; i++) File.WriteAllText(Path.Combine(input, $"{i}.csv"), $"value,{i}\n" + new string('a', 10000));
        var path = Path.Combine(root, "data.7z");
        ArchiveEngine.Create(path, [input], ArchiveKind.SevenZip, PackingLevel.Normal, password, solid: solid);
        return path;
    }

    [Fact]
    public void SolidArchiveExtractsSelectedFilesAndPreservesTree()
    {
        string path = MakeArchive();
        using (var seven = new SharpSevenZipExtractor(path)) Assert.True(seven.IsSolid);
        using var index = ArchiveEngine.Open(path);
        var selected = index.Items.Where(x => x.Path.EndsWith("2.csv") || x.Path.EndsWith("6.csv")).ToArray();
        Assert.Equal(2, selected.Length);
        var output = Directory.CreateDirectory(Path.Combine(root, "out"));
        string extracted = ArchiveEngine.Extract(index, selected.Select(x => x.Id).ToArray(), output.FullName, preserveTree: true);
        foreach (var item in selected)
            Assert.Equal(File.ReadAllBytes(Path.Combine(root, item.Path.Replace('/', Path.DirectorySeparatorChar))),
                File.ReadAllBytes(Path.Combine(extracted, item.Path.Replace('/', Path.DirectorySeparatorChar))));
        Assert.Equal(2, Directory.GetFiles(extracted, "*", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public void CancellationAfterFirstFileCleansStaging()
    {
        using var index = ArchiveEngine.Open(MakeArchive());
        var output = Directory.CreateDirectory(Path.Combine(root, "out"));
        using var cancel = new CancellationTokenSource();
        Assert.ThrowsAny<OperationCanceledException>(() => ArchiveEngine.Extract(index, null, output.FullName,
            progress: new InlineProgress(_ => cancel.Cancel()), token: cancel.Token));
        Assert.Empty(output.EnumerateFileSystemInfos());
    }

    [Fact]
    public void UsesSequentialReaderForSolidArchive()
    {
        using var index = ArchiveEngine.Open(MakeArchive());
        var output = Directory.CreateDirectory(Path.Combine(root, "direct"));
        Assert.True(ArchiveEngine.TryExtractSolidSevenZip(index, index.Items,
            item => Path.Combine(output.FullName, item.Path.Replace('/', Path.DirectorySeparatorChar)),
            null, null, CancellationToken.None));
        Assert.Equal(8, Directory.GetFiles(output.FullName, "*.csv", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public void DamagedSolidDataFailsAndCleansStaging()
    {
        var path = MakeArchive();
        using (var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite))
        {
            file.Position = 40;
            int value = file.ReadByte();
            file.Position = 40;
            file.WriteByte((byte)(value ^ 0xff));
        }
        using var index = ArchiveEngine.Open(path);
        var output = Directory.CreateDirectory(Path.Combine(root, "out"));
        Assert.ThrowsAny<Exception>(() => ArchiveEngine.Extract(index, null, output.FullName));
        Assert.Empty(output.EnumerateFileSystemInfos());
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, "secret")]
    public void NonSolidAndEncryptedArchivesStillExtract(bool solid, string? password)
    {
        using var index = ArchiveEngine.Open(MakeArchive(solid, password), password);
        var output = Directory.CreateDirectory(Path.Combine(root, "out"));
        string extracted = ArchiveEngine.Extract(index, null, output.FullName, password);
        Assert.Equal(8, Directory.GetFiles(extracted, "*.csv", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public void SplitArchiveUsesExistingExtractor()
    {
        var input = Directory.CreateDirectory(Path.Combine(root, "source"));
        var random = new Random(45);
        for (int i = 0; i < 2; i++)
        {
            var bytes = new byte[10000];
            random.NextBytes(bytes);
            File.WriteAllBytes(Path.Combine(input.FullName, $"{i}.bin"), bytes);
        }
        string path = ArchiveEngine.CreateSplit(Path.Combine(root, "data.7z"), [input.FullName],
            ArchiveKind.SevenZip, PackingLevel.Store, 4096);
        using var index = ArchiveEngine.Open(path);
        Assert.True(index.IsSplit);
        var output = Directory.CreateDirectory(Path.Combine(root, "out"));
        string extracted = ArchiveEngine.Extract(index, null, output.FullName);
        for (int i = 0; i < 2; i++)
            Assert.Equal(File.ReadAllBytes(Path.Combine(input.FullName, $"{i}.bin")),
                File.ReadAllBytes(Path.Combine(extracted, $"{i}.bin")));
    }

    [Fact]
    public void UnknownCodecFallsBackBeforeWriting()
    {
        using var original = ArchiveEngine.Open(MakeArchive());
        var changed = original.Items.Select(x => x.IsFolder ? x : x with { Method = "unknown" }).ToList();
        using var index = new ArchiveIndex(new FileInfo(original.FilePath), "7Z", changed);
        var output = Directory.CreateDirectory(Path.Combine(root, "out"));
        Assert.False(ArchiveEngine.TryExtractSolidSevenZip(index, index.Items,
            item => Path.Combine(output.FullName, item.Path), null, null, CancellationToken.None));
        Assert.Empty(output.EnumerateFileSystemInfos());
        string extracted = ArchiveEngine.Extract(index, null, output.FullName);
        Assert.Equal(8, Directory.GetFiles(extracted, "*.csv", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public void IncorrectListedSizeCannotPublishExcessData()
    {
        using var original = ArchiveEngine.Open(MakeArchive());
        bool replaced = false;
        var changed = original.Items.Select(item =>
        {
            if (item.IsFolder || replaced) return item;
            replaced = true;
            return item with { Size = 1 };
        }).ToList();
        using var index = new ArchiveIndex(new FileInfo(original.FilePath), "7Z", changed);
        var output = Directory.CreateDirectory(Path.Combine(root, "out"));
        Assert.ThrowsAny<Exception>(() => ArchiveEngine.Extract(index, null, output.FullName));
        Assert.Empty(output.EnumerateFileSystemInfos());
    }

    private sealed class InlineProgress(Action<ArchiveProgress> report) : IProgress<ArchiveProgress>
    {
        public void Report(ArchiveProgress value) => report(value);
    }
}

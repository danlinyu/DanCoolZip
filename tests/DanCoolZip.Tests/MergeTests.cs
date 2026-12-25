using System.IO.Compression;
using DanCoolZip.Core;
using Xunit;

namespace DanCoolZip.Tests;

public sealed class MergeTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "merge-tests-" + Guid.NewGuid().ToString("N"));
    public MergeTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, true);
    private ArchiveIndex MakeZip(string name, params (string path, string content)[] entries)
    {
        string path = Path.Combine(root, name);
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            foreach (var entry in entries)
                using (var writer = new StreamWriter(zip.CreateEntry(entry.path).Open())) writer.Write(entry.content);
        return ArchiveEngine.Open(path);
    }

    [Theory]
    [InlineData(ConflictMode.KeepBoth, "old", "new")]
    [InlineData(ConflictMode.Skip, "old", null)]
    [InlineData(ConflictMode.Overwrite, "new", null)]
    public void ResolvesFileConflict(ConflictMode mode, string expected, string? copy)
    {
        using var archive = MakeZip("input.zip", ("folder/a.txt", "new"));
        Directory.CreateDirectory(Path.Combine(root, "folder"));
        File.WriteAllText(Path.Combine(root, "folder", "a.txt"), "old");
        Assert.Equal(root, ArchiveEngine.Merge(archive, null, root, mode));
        Assert.Equal(expected, File.ReadAllText(Path.Combine(root, "folder", "a.txt")));
        string other = Path.Combine(root, "folder", "a (1).txt");
        if (copy == null) Assert.False(File.Exists(other)); else Assert.Equal(copy, File.ReadAllText(other));
    }

    [Fact]
    public void TypeConflictRollsBackEarlierOverwritesAndPreservesFolderContents()
    {
        using var archive = MakeZip("input.zip", ("a.txt", "new"), ("z", "file"));
        File.WriteAllText(Path.Combine(root, "a.txt"), "old");
        string folder = Directory.CreateDirectory(Path.Combine(root, "z")).FullName;
        File.WriteAllText(Path.Combine(folder, "keep.txt"), "untouched");
        Assert.Throws<IOException>(() => ArchiveEngine.Merge(archive, null, root, ConflictMode.Overwrite));
        Assert.Equal("old", File.ReadAllText(Path.Combine(root, "a.txt")));
        Assert.Equal("untouched", File.ReadAllText(Path.Combine(folder, "keep.txt")));
        Assert.Empty(Directory.GetDirectories(root, ".dancoolzip-*"));
    }

    [Fact]
    public void NeverOverwritesArchive()
    {
        using var archive = MakeZip("input.zip", ("input.zip", "replacement"));
        byte[] before = File.ReadAllBytes(archive.FilePath);
        Assert.Throws<IOException>(() => ArchiveEngine.Merge(archive, null, root, ConflictMode.Overwrite));
        Assert.Equal(before, File.ReadAllBytes(archive.FilePath));
    }
}

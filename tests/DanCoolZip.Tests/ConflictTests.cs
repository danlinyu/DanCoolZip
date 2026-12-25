using System.IO.Compression;
using DanCoolZip.Core;
using Xunit;

namespace DanCoolZip.Tests;

public sealed class ConflictTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "conflict-" + Guid.NewGuid().ToString("N"));
    public ConflictTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, true);
    private ArchiveIndex Archive()
    {
        string path = Path.Combine(root, "input.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            foreach (var name in new[] { "a.txt", "b.txt" })
                using (var writer = new StreamWriter(zip.CreateEntry(name).Open())) writer.Write("new");
        File.WriteAllText(Path.Combine(root, "a.txt"), "old");
        File.WriteAllText(Path.Combine(root, "b.txt"), "old");
        return ArchiveEngine.Open(path);
    }
    [Fact]
    public void ApplyToRestCallsOnce()
    {
        using var archive = Archive(); int calls = 0;
        ArchiveEngine.Merge(archive, null, root, ConflictMode.Skip, conflict: item => { calls++; Assert.Equal(3, item.DestinationSize); return new(ConflictChoice.Overwrite, true); });
        Assert.Equal(1, calls);
        Assert.Equal("new", File.ReadAllText(Path.Combine(root, "b.txt")));
    }
    [Fact]
    public void CancelRollsBackEarlierOverwrite()
    {
        using var archive = Archive(); int calls = 0;
        Assert.Throws<OperationCanceledException>(() => ArchiveEngine.Merge(archive, null, root, ConflictMode.Skip, conflict: _ => new(++calls == 1 ? ConflictChoice.Overwrite : ConflictChoice.Cancel)));
        Assert.Equal("old", File.ReadAllText(Path.Combine(root, "a.txt")));
    }
    [Fact]
    public void ChangedDestinationIsNotOverwritten()
    {
        using var archive = Archive();
        Assert.Throws<IOException>(() => ArchiveEngine.Merge(archive, null, root, ConflictMode.Skip, conflict: item => { File.WriteAllText(item.DestinationPath, "changed"); return new(ConflictChoice.Overwrite); }));
        Assert.Equal("changed", File.ReadAllText(Path.Combine(root, "a.txt")));
    }
}

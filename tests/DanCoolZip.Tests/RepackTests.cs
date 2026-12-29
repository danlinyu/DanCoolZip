using DanCoolZip.Core;
using Xunit;

namespace DanCoolZip.Tests;

public sealed class RepackTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "DanCoolZip-repack-test-" + Guid.NewGuid().ToString("N"));
    public RepackTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, true);

    [Theory]
    [InlineData(ArchiveKind.Tar, "tar")]
    [InlineData(ArchiveKind.TarZstd, "tar.zst")]
    [InlineData(ArchiveKind.SevenZip, "7z")]
    [InlineData(ArchiveKind.Bh, "bh")]
    [InlineData(ArchiveKind.Lzh, "lzh")]
    [InlineData(ArchiveKind.Lzh, "lha")]
    public void RecreatesAndBacksUp(ArchiveKind kind, string extension)
    {
        var source = Path.Combine(root, "source"); Directory.CreateDirectory(source);
        Directory.CreateDirectory(Path.Combine(source, "empty"));
        File.WriteAllText(Path.Combine(source, "keep"), "keep");
        File.WriteAllText(Path.Combine(source, "remove"), "remove");
        var path = Path.Combine(root, "test." + extension);
        ArchiveEngine.Create(path, [source], kind, PackingLevel.Normal);
        var old = File.ReadAllBytes(path);
        using var archive = ArchiveEngine.Open(path);
        var addition = Path.Combine(root, "new"); File.WriteAllText(addition, "new");
        ArchiveEngine.Repack(archive, [addition], [archive.Items.Single(x => x.Path == "source/remove").Id], "source");
        var backup = Assert.Single(Directory.GetFiles(root, "test." + extension + ".*.bak"));
        Assert.Equal(old, File.ReadAllBytes(backup));
        using var updated = ArchiveEngine.Open(path);
        Assert.DoesNotContain(updated.Items, x => x.Path == "source/remove");
        Assert.Contains(updated.Items, x => x.Path == "source/empty" && x.IsFolder);
        var extracted = ArchiveEngine.Extract(updated, null, root, preserveTree: true);
        Assert.Equal("keep", File.ReadAllText(Path.Combine(extracted, "source", "keep")));
        Assert.Equal("new", File.ReadAllText(Path.Combine(extracted, "source", "new")));
    }

    [Fact]
    public void DuplicateAndStaleArchiveLeaveOriginalUntouched()
    {
        var file = Path.Combine(root, "input"); File.WriteAllText(file, "one");
        var path = Path.Combine(root, "test.tar"); ArchiveEngine.Create(path, [file], ArchiveKind.Tar, PackingLevel.Normal);
        var archive = ArchiveEngine.Open(path); var original = File.ReadAllBytes(path);
        Assert.ThrowsAny<IOException>(() => ArchiveEngine.Repack(archive, [file], [], ""));
        Assert.Equal(original, File.ReadAllBytes(path));
        using (var stream = new FileStream(path, FileMode.Append)) stream.WriteByte(0);
        var changed = File.ReadAllBytes(path);
        Assert.ThrowsAny<IOException>(() => ArchiveEngine.Repack(archive, [], [], ""));
        Assert.Equal(changed, File.ReadAllBytes(path));
        Assert.Empty(Directory.GetFiles(root, "*.bak"));
    }
}

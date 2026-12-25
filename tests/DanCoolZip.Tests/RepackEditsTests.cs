using DanCoolZip.Core;
using Xunit;

namespace DanCoolZip.Tests;

public sealed class RepackEditsTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "DanCoolZip-edit-" + Guid.NewGuid().ToString("N"));
    public RepackEditsTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, true);

    [Theory]
    [InlineData(ArchiveKind.Tar, "tar")]
    [InlineData(ArchiveKind.Tgz, "tar.gz")]
    [InlineData(ArchiveKind.Tbz2, "tbz2")]
    [InlineData(ArchiveKind.Txz, "txz")]
    [InlineData(ArchiveKind.SevenZip, "7z")]
    public void EditsRoundTripAndRejectCollisions(ArchiveKind kind, string ext)
    {
        var dir = Path.Combine(root, "source"); Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "one"), "old");
        File.WriteAllText(Path.Combine(dir, "two"), "two");
        var path = Path.Combine(root, "test." + ext);
        ArchiveEngine.Create(path, [dir], kind, PackingLevel.Normal);
        void Edit(ArchiveEngine.RepackEditKind type, string item, string value)
        {
            using var archive = ArchiveEngine.Open(path);
            int id = type == ArchiveEngine.RepackEditKind.CreateFolder ? 0 : archive.Items.Single(x => x.Path == item).Id;
            ArchiveEngine.RepackWithEdit(archive, new(type, id, value));
        }
        var old = File.ReadAllBytes(path);
        Assert.ThrowsAny<IOException>(() => Edit(ArchiveEngine.RepackEditKind.Rename, "source/one", "two"));
        Assert.Equal(old, File.ReadAllBytes(path));
        Edit(ArchiveEngine.RepackEditKind.Rename, "source", "renamed");
        Edit(ArchiveEngine.RepackEditKind.Rename, "renamed/one", "first");
        Edit(ArchiveEngine.RepackEditKind.CreateFolder, "", "renamed/empty");
        string replacement = Path.Combine(root, "replacement"); File.WriteAllText(replacement, "new");
        Edit(ArchiveEngine.RepackEditKind.ReplaceFile, "renamed/first", replacement);
        using var result = ArchiveEngine.Open(path);
        var output = ArchiveEngine.Extract(result, null, root, preserveTree: true);
        Assert.Equal("new", File.ReadAllText(Path.Combine(output, "renamed", "first")));
        Assert.Equal("two", File.ReadAllText(Path.Combine(output, "renamed", "two")));
        bool DirectoryExists() => Directory.Exists(Path.Combine(output, "renamed", "empty"));
        Assert.True(DirectoryExists());
    }
}

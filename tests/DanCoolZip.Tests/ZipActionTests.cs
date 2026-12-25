using System.IO.Compression;
using System.Text;
using DanCoolZip.Core;
using Xunit;

namespace DanCoolZip.Tests;

public sealed class ZipActionTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "zip-actions-" + Guid.NewGuid().ToString("N"));
    private string ArchivePath => Path.Combine(root, "test.zip");
    public ZipActionTests()
    {
        Directory.CreateDirectory(root);
        using var zip = ZipFile.Open(ArchivePath, ZipArchiveMode.Create);
        using var writer = new StreamWriter(zip.CreateEntry("old/file.txt").Open());
        writer.Write("original");
    }
    public void Dispose() => Directory.Delete(root, true);
    private ArchiveIndex Index() => ArchiveEngine.Open(ArchivePath);

    [Fact]
    public void EditsTreesFilesAndComments()
    {
        ArchiveEngine.RenameZip(Index(), "old", "moved");
        ArchiveEngine.CreateZipFolder(Index(), "empty");
        var source = Path.Combine(root, "replacement.txt"); File.WriteAllText(source, "replacement");
        ArchiveEngine.ReplaceZipFile(Index(), "moved/file.txt", source);
        ArchiveEngine.SetZipComment(Index(), null, "archive comment");
        ArchiveEngine.SetZipComment(Index(), "moved/file.txt", "entry comment");
        Assert.Equal("archive comment", ArchiveEngine.ReadZipComment(Index()));
        Assert.Equal("entry comment", ArchiveEngine.ReadZipComment(Index(), "moved/file.txt"));
        var index = Index();
        Assert.Equal("replacement", Encoding.UTF8.GetString(ArchiveEngine.Preview(index, index.Items.Single(x => x.Path == "moved/file.txt").Id)));
        Assert.Contains(index.Items, x => x.Path == "empty" && x.IsFolder);
        var tree = Path.Combine(root, "tree"); Directory.CreateDirectory(Path.Combine(tree, "nested"));
        File.WriteAllText(Path.Combine(tree, "nested", "data.txt"), "data");
        ArchiveEngine.EditZip(Index(), [tree], "", [], token: default);
        Assert.Contains(Index().Items, x => x.Path == "tree/nested/data.txt");
    }

    [Fact]
    public void RejectsConflictsAndStaleIndex()
    {
        ArchiveEngine.CreateZipFolder(Index(), "target");
        Assert.ThrowsAny<Exception>(() => ArchiveEngine.RenameZip(Index(), "old", "target"));
        var stale = Index();
        ArchiveEngine.CreateZipFolder(Index(), "other");
        Assert.ThrowsAny<Exception>(() => ArchiveEngine.SetZipComment(stale, null, "stale"));
        Assert.Contains(Index().Items, x => x.Path == "old/file.txt");
    }
}

using System.IO.Compression;
using DanCoolZip.Core;
using Xunit;

namespace DanCoolZip.Tests;

public sealed class ZipEditsTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "DanCoolZip-edit-" + Guid.NewGuid().ToString("N"));
    public ZipEditsTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, true);
    string CreateZip()
    {
        var path = Path.Combine(root, "test.zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, value) in new[] { ("photos/keep.txt", "keep"), ("photos/remove.txt", "remove") })
        { using var writer = new StreamWriter(zip.CreateEntry(name).Open()); writer.Write(value); }
        return path;
    }
    [Fact]
    public void AddAndDeletePreserveOtherEntries()
    {
        var path = CreateZip(); var index = ArchiveEngine.Open(path);
        var input = Path.Combine(root, "new.txt"); File.WriteAllText(input, "added");
        ArchiveEngine.EditZip(index, new[] { input }, "photos/north", new[] { index.Items.Single(x => x.Path.EndsWith("remove.txt")).Id });
        using var zip = ZipFile.OpenRead(path);
        Assert.Null(zip.GetEntry("photos/remove.txt"));
        using var keep = new StreamReader(zip.GetEntry("photos/keep.txt")!.Open()); Assert.Equal("keep", keep.ReadToEnd());
        using var added = new StreamReader(zip.GetEntry("photos/north/new.txt")!.Open()); Assert.Equal("added", added.ReadToEnd());
    }
    [Fact]
    public void RejectsDuplicateAndDeletingAllFilesWithoutChangingArchive()
    {
        var path = CreateZip(); var index = ArchiveEngine.Open(path); var before = File.ReadAllBytes(path);
        var input = Path.Combine(root, "keep.txt"); File.WriteAllText(input, "replacement");
        Assert.ThrowsAny<Exception>(() => ArchiveEngine.EditZip(index, new[] { input }, "photos", Array.Empty<int>()));
        Assert.ThrowsAny<Exception>(() => ArchiveEngine.EditZip(index, Array.Empty<string>(), "", index.Items.Select(x => x.Id).ToArray()));
        Assert.Equal(before, File.ReadAllBytes(path));
    }
    [Fact]
    public void RejectsStaleIndexAndCancellation()
    {
        var path = CreateZip(); var index = ArchiveEngine.Open(path);
        using (var file = new FileStream(path, FileMode.Append)) file.WriteByte(0);
        var before = File.ReadAllBytes(path);
        Assert.ThrowsAny<Exception>(() => ArchiveEngine.EditZip(index, Array.Empty<string>(), "", new[] { index.Items[0].Id }));
        using var cts = new CancellationTokenSource(); cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => ArchiveEngine.EditZip(index, Array.Empty<string>(), "", Array.Empty<int>(), token: cts.Token));
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public void ZipWithDotRootUsesOriginalEntryNumbers()
    {
        var path = Path.Combine(root, "dot.zip");
        using (var source = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            source.CreateEntry("./");
            using (var first = source.CreateEntry("./one.txt").Open()) first.Write("one"u8);
            using (var second = source.CreateEntry("./two.txt").Open()) second.Write("two"u8);
        }
        var archive = ArchiveEngine.Open(path);
        var remove = archive.Items.Single(x => x.Path == "two.txt");
        ArchiveEngine.EditZip(archive, [], "", [remove.Id]);
        var remaining = ArchiveEngine.Open(path).Items;
        Assert.Equal("one.txt", Assert.Single(remaining).Path);
    }

    [Fact]
    public void AddingAnOlderFileDoesNotChangeTheOriginalTimestamp()
    {
        string path = CreateZip();
        string file = Path.Combine(root, "history.txt");
        File.WriteAllText(file, "before 1980");
        File.SetLastWriteTimeUtc(file, DateTime.UnixEpoch);
        ArchiveEngine.EditZip(ArchiveEngine.Open(path), [file], "", []);
        Assert.Equal(DateTime.UnixEpoch, File.GetLastWriteTimeUtc(file));
        using var zip = ZipFile.OpenRead(path);
        Assert.Equal(1980, zip.GetEntry("history.txt")!.LastWriteTime.Year);
    }

    [Fact]
    public void ExtractPreservesNestedFolderAndSharedRootTimes()
    {
        string path = Path.Combine(root, "folders.zip");
        using (var source = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            source.CreateEntry("maps/").LastWriteTime = new DateTime(2009, 2, 3);
            source.CreateEntry("maps/tiles/").LastWriteTime = new DateTime(2010, 3, 4);
            using var item = source.CreateEntry("maps/tiles/tile.bin").Open();
            item.Write("tile"u8);
        }
        string result = ArchiveEngine.Extract(ArchiveEngine.Open(path), null, root);
        Assert.Equal(new DateTime(2009, 2, 3), Directory.GetLastWriteTime(result));
        Assert.Equal(new DateTime(2010, 3, 4), Directory.GetLastWriteTime(Path.Combine(result, "tiles")));
    }
}

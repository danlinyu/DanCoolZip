using DanCoolZip.Core;
using SharpSevenZip;
using Xunit;

namespace DanCoolZip.Tests;

public class CreationTests
{
    [Theory]
    [InlineData(ArchiveKind.Zip)]
    [InlineData(ArchiveKind.SevenZip)]
    [InlineData(ArchiveKind.Tar)]
    public void DestinationInsideInputIncludesOnlyOriginalFilesAndEmptyDirectories(ArchiveKind kind)
    {
        var root = Path.Combine(Path.GetTempPath(), "dcz-create-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var input = Path.Combine(root, "input");
            Directory.CreateDirectory(Path.Combine(input, "empty"));
            var file = Path.Combine(input, "content.txt");
            File.WriteAllText(file, "original content");
            var time = new DateTime(2020, 5, 10, 12, 30, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(file, time);
            var destination = Path.Combine(input, "result.arc");

            ArchiveEngine.Create(destination, [input], kind, PackingLevel.Normal);

            using var archive = new SharpSevenZipExtractor(destination);
            var items = archive.ArchiveFileData;
            Assert.Equal(3, items.Count);
            Assert.Contains(items, x => x.FileName.Replace('\\', '/') == "input/empty" && x.IsDirectory);
            var content = Assert.Single(items, x => x.FileName.Replace('\\', '/') == "input/content.txt");
            using var bytes = new MemoryStream();
            archive.ExtractFile(content.Index, bytes);
            Assert.Equal("original content", System.Text.Encoding.UTF8.GetString(bytes.ToArray()));
            Assert.True(Math.Abs((content.LastWriteTime.ToUniversalTime() - time).TotalSeconds) <= 2);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public void MultiParentEncryptedArchivePreservesFilesAndDirectories()
    {
        var root = Path.Combine(Path.GetTempPath(), "dcz-create-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var first = Path.Combine(root, "first", "folder");
            var second = Path.Combine(root, "second");
            Directory.CreateDirectory(Path.Combine(first, "empty"));
            Directory.CreateDirectory(second);
            File.WriteAllText(Path.Combine(first, "one.txt"), "one");
            var file = Path.Combine(second, "two.txt");
            File.WriteAllText(file, "two");
            var time = new DateTime(2020, 5, 10, 12, 30, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(file, time);
            var destination = Path.Combine(root, "result.7z");

            ArchiveEngine.Create(destination, [first, file], ArchiveKind.SevenZip, PackingLevel.Normal, "secret");

            using var archive = new SharpSevenZipExtractor(destination, "secret");
            var items = archive.ArchiveFileData;
            Assert.Contains(items, x => x.FileName.Replace('\\', '/') == "folder/empty" && x.IsDirectory);
            var content = Assert.Single(items, x => x.FileName == "two.txt");
            using var bytes = new MemoryStream();
            archive.ExtractFile(content.Index, bytes);
            Assert.Equal("two", System.Text.Encoding.UTF8.GetString(bytes.ToArray()));
            Assert.True(Math.Abs((content.LastWriteTime.ToUniversalTime() - time).TotalSeconds) <= 2);
            Assert.Empty(Directory.GetFileSystemEntries(root, ".dancoolzip-input-*"));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}

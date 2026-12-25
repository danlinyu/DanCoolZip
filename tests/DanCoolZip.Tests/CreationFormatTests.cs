using DanCoolZip.Core;
using SharpSevenZip;
using Xunit;

namespace DanCoolZip.Tests;

public class CreationFormatTests
{
    [Fact]
    public void ZipXUsesXzCompression()
    {
        var root = Path.Combine(Path.GetTempPath(), "dcz-zipx-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var source = Path.Combine(root, "source.txt");
            var destination = Path.Combine(root, "out.zipx");
            File.WriteAllText(source, new string('a', 200_000));
            ArchiveEngine.Create(destination, [source], ArchiveKind.ZipX, PackingLevel.Normal);
            var bytes = File.ReadAllBytes(destination);
            Assert.Equal(95, BitConverter.ToUInt16(bytes, 8));
            using var archive = new SharpSevenZipExtractor(destination);
            using var output = new MemoryStream();
            archive.ExtractFile(0, output);
            Assert.Equal(File.ReadAllBytes(source), output.ToArray());
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(ArchiveKind.GZip, "gz", false)]
    [InlineData(ArchiveKind.BZip2, "bz2", false)]
    [InlineData(ArchiveKind.Xz, "xz", false)]
    [InlineData(ArchiveKind.Tgz, "tgz", true)]
    [InlineData(ArchiveKind.Tbz2, "tbz2", true)]
    [InlineData(ArchiveKind.Txz, "txz", true)]
    [InlineData(ArchiveKind.Iso, "iso", true)]
    public void CreatedArchivesRoundTrip(ArchiveKind kind, string extension, bool folder)
    {
        var root = Path.Combine(Path.GetTempPath(), "dcz-format-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var directory = Path.Combine(root, "input");
            Directory.CreateDirectory(Path.Combine(directory, "empty"));
            var file = Path.Combine(directory, "雪.txt");
            File.WriteAllText(file, "hello archive");
            var destination = Path.Combine(root, "result." + extension);
            ArchiveEngine.Create(destination, [folder ? directory : file], kind, PackingLevel.Normal);
            using var outer = new SharpSevenZipExtractor(destination);
            if (folder && kind != ArchiveKind.Iso)
            {
                var tar = Path.Combine(root, "result.tar");
                using (var stream = File.Create(tar)) outer.ExtractFile(0, stream);
                using var inner = new SharpSevenZipExtractor(tar);
                Verify(inner, true);
            }
            else Verify(outer, folder);
        }
        finally { Directory.Delete(root, true); }
    }

    private static void Verify(SharpSevenZipExtractor archive, bool folder)
    {
        var item = Assert.Single(archive.ArchiveFileData, x => !x.IsDirectory);
        if (folder) Assert.Contains("雪.txt", item.FileName);
        using var output = new MemoryStream();
        archive.ExtractFile(item.Index, output);
        Assert.Equal("hello archive", System.Text.Encoding.UTF8.GetString(output.ToArray()));
        if (folder) Assert.Contains(archive.ArchiveFileData, x => x.IsDirectory && x.FileName.Contains("empty", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(ArchiveKind.GZip)]
    [InlineData(ArchiveKind.Tgz)]
    [InlineData(ArchiveKind.Iso)]
    public void RejectsPasswordsAndCancelledOperations(ArchiveKind kind)
    {
        var root = Path.Combine(Path.GetTempPath(), "dcz-format-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var source = Path.Combine(root, "source");
            var destination = Path.Combine(root, "out");
            File.WriteAllText(source, "data");
            Assert.Throws<ArgumentException>(() => ArchiveEngine.Create(destination, [source], kind, PackingLevel.Normal, "secret"));
            Assert.ThrowsAny<OperationCanceledException>(() => ArchiveEngine.Create(destination, [source], kind, PackingLevel.Normal, token: new CancellationToken(true)));
            Assert.False(File.Exists(destination));
        }
        finally { Directory.Delete(root, true); }
    }
}

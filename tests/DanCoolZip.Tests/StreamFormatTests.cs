using System.IO.Compression;
using System.Text;
using DanCoolZip.Core;
using K4os.Compression.LZ4.Streams;
using Xunit;

namespace DanCoolZip.Tests;

public sealed class StreamFormatTests : IDisposable
{
    readonly DirectoryInfo root = Directory.CreateTempSubdirectory("dcz-stream-");
    string P(string name) => Path.Combine(root.FullName, name);
    static readonly byte[] Sample = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("hello archive\n", 10000)));
    public void Dispose() => root.Delete(true);

    [Theory]
    [InlineData(ArchiveKind.Tgz, "tgz")]
    [InlineData(ArchiveKind.Tgz, "tar.gz")]
    [InlineData(ArchiveKind.Tbz2, "tbz")]
    [InlineData(ArchiveKind.Tbz2, "tar.bz2")]
    [InlineData(ArchiveKind.Txz, "txz")]
    [InlineData(ArchiveKind.Txz, "tar.xz")]
    [InlineData(ArchiveKind.Iso, "iso")]
    [InlineData(ArchiveKind.Lzh, "lzh")]
    [InlineData(ArchiveKind.ZipX, "zipx")]
    public void OneStepTree(ArchiveKind kind, string suffix)
    {
        string source = root.CreateSubdirectory("Tree").FullName;
        File.WriteAllBytes(Path.Combine(source, "Note.txt"), Sample);
        var file = P("content." + suffix);
        ArchiveEngine.Create(file, [source], kind, PackingLevel.Normal);
        string? temp;
        using (var index = ArchiveEngine.Open(file))
        {
            temp = index.Container?.Name;
            var item = Assert.Single(index.Items, i => !i.IsFolder);
            Assert.Equal("Tree/Note.txt", item.Path);
            Check(index, item, null);
        }
        Assert.False(File.Exists(temp));
    }

    [Theory]
    [InlineData("gz")]
    [InlineData("bz2")]
    [InlineData("bz")]
    [InlineData("xz")]
    [InlineData("lz4")]
    [InlineData("br")]
    [InlineData("zst")]
    [InlineData("aes")]
    public void ReadSingleFile(string suffix)
    {
        var file = P("demo.dat." + suffix);
        var password = suffix == "aes" ? "sample file key" : null;
        if (suffix is "gz" or "bz2" or "bz" or "xz")
        {
            var source = P("input.txt");
            File.WriteAllBytes(source, Sample);
            var kind = suffix == "gz" ? ArchiveKind.GZip : suffix == "xz" ? ArchiveKind.Xz : ArchiveKind.BZip2;
            ArchiveEngine.Create(file, [source], kind, PackingLevel.Normal);
        }
        else if (password != null)
        {
            using (var stream = File.Create(file)) SharpAESCrypt.AESCrypt.Encrypt(password, new MemoryStream(Sample), stream);
            Assert.Throws<PasswordRequiredException>(() => ArchiveEngine.Open(file));
            Assert.Throws<PasswordRequiredException>(() => ArchiveEngine.Open(file, "incorrect"));
        }
        else
        {
            using var target = File.Create(file);
            using Stream encoder = suffix switch
            {
                "br" => new BrotliStream(target, CompressionLevel.Fastest),
                "lz4" => LZ4Stream.Encode(target),
                _ => new ZstdSharp.CompressionStream(target)
            };
            encoder.Write(Sample);
        }
        using var index = ArchiveEngine.Open(file, password);
        var item = Assert.Single(index.Items);
        Assert.Equal("demo.dat", item.Path);
        Check(index, item, password);
    }

    void Check(ArchiveIndex index, ArchiveItem item, string? password)
    {
        Assert.Equal(Sample.Length, item.Size);
        Assert.Equal(Sample, ArchiveEngine.Preview(index, item.Id, password));
        ArchiveEngine.Test(index, password);
        var output = ArchiveEngine.Extract(index, [item.Id], root.FullName, password);
        var file = Assert.Single(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
        Assert.Equal(Sample, File.ReadAllBytes(file));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(15)]
    public void GzipRejectsTruncatedTrailersAndData(int missing)
    {
        var path = P("data.gz");
        using (var stream = new GZipStream(File.Create(path), CompressionLevel.Optimal)) stream.Write(Sample);
        var input = File.ReadAllBytes(path);
        File.WriteAllBytes(path, input[..^missing]);
        Assert.Throws<InvalidDataException>(() => ArchiveEngine.Open(path));
    }

    [Fact]
    public void FilenameOverrideAndComments()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var file = P("legacy.zip");
        using (var zip = new ZipArchive(File.Create(file), ZipArchiveMode.Create, false, Encoding.GetEncoding(936)))
        {
            zip.Comment = "Project";
            var entry = zip.CreateEntry("文件.txt");
            entry.Comment = "Sample";
            using var output = entry.Open();
            output.Write(Sample);
        }
        using var index = ArchiveEngine.Open(file, codePage: 936);
        Assert.Equal("Project", index.Comment);
        var item = Assert.Single(index.Items);
        Assert.Equal("文件.txt", item.Path);
        Assert.Equal("Sample", item.Comment);
        Check(index, item, null);
    }
}

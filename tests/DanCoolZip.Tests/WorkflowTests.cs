using System.IO.Compression;
using System.IO.Hashing;
using System.Text;
using DanCoolZip.Core;
using Xunit;

namespace DanCoolZip.Tests;

public sealed class WorkflowTests : IDisposable
{
    readonly DirectoryInfo root = Directory.CreateTempSubdirectory("dcz-workflow-");
    string P(string name) => Path.Combine(root.FullName, name);
    public void Dispose() => root.Delete(true);

    [Theory]
    [InlineData(ArchiveKind.Zip, ".zip")]
    [InlineData(ArchiveKind.ZipX, ".zipx")]
    public void RenameBacksUpOriginalBytesAndPreservesComments(ArchiveKind kind, string extension)
    {
        string source = P("Résumé.txt"), path = P("book" + extension);
        File.WriteAllText(source, "100% original");
        ArchiveEngine.Create(path, [source], kind, PackingLevel.Normal);
        using (var initial = ArchiveEngine.Open(path)) ArchiveEngine.SetZipComment(initial, "Résumé.txt", "notes");
        byte[] original = File.ReadAllBytes(path);
        using var before = ArchiveEngine.Open(path);
        before.BackupBeforeEdit = true;
        ArchiveEngine.RenameZip(before, "Résumé.txt", "文件.txt");
        string backup = Assert.Single(Directory.GetFiles(root.FullName, "*.bak"));
        Assert.Equal(backup, before.LastBackupPath);
        Assert.Equal(original, File.ReadAllBytes(backup));
        using var after = ArchiveEngine.Open(path);
        var item = Assert.Single(after.Items);
        Assert.Equal("文件.txt", item.Path);
        Assert.Equal("notes", item.Comment);
        Assert.Equal(File.ReadAllBytes(source), ArchiveEngine.Preview(after, item.Id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SolidModeCanBeChanged(bool solid)
    {
        var inputs = new[] { P("one.txt"), P("two.txt") };
        foreach (var file in inputs) File.WriteAllText(file, new string('z', 8000));
        string dest = P("docs.7z");
        ArchiveEngine.Create(dest, inputs, ArchiveKind.SevenZip, PackingLevel.Normal, solid: solid);
        using var reader = new SharpSevenZip.SharpSevenZipExtractor(dest);
        Assert.Equal(solid, reader.IsSolid);
        Assert.True(reader.Check());
    }

    [Fact]
    public void FastZipStoresRandomInputAndCompressesSharedText()
    {
        byte[] noise = new byte[300000];
        new Random(42).NextBytes(noise);
        string random = P("noise.txt"), text = P("text.bin"), dest = P("fast.zip");
        File.WriteAllBytes(random, noise);
        File.WriteAllBytes(text, new byte[noise.Length]);
        using var shared = new FileStream(text, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        ArchiveEngine.Create(dest, [random, text], ArchiveKind.Zip, PackingLevel.Fast);
        using var zip = ZipFile.OpenRead(dest);
        Assert.Equal(noise.Length, zip.GetEntry("noise.txt")!.CompressedLength);
        Assert.True(zip.GetEntry("text.bin")!.CompressedLength < noise.Length);
        using var index = ArchiveEngine.Open(dest);
        ArchiveEngine.Test(index);
        Assert.Equal(noise, ArchiveEngine.Preview(index, index.Items.Single(x => x.Path == "noise.txt").Id));
    }

    [Fact]
    public void ConvertPreservesTreeAndRefusesToOverwrite()
    {
        string folder = root.CreateSubdirectory("tree").FullName;
        File.WriteAllText(Path.Combine(folder, "file.txt"), "abc");
        var source = P("old.tgz");
        ArchiveEngine.Create(source, [folder], ArchiveKind.Tgz, PackingLevel.Normal);
        using var archive = ArchiveEngine.Open(source);
        var dest = P("new.zip");
        ArchiveEngine.ConvertArchive(archive, dest, ArchiveKind.Zip);
        Assert.Throws<IOException>(() => ArchiveEngine.ConvertArchive(archive, dest, ArchiveKind.Zip));
        using var check = ZipFile.OpenRead(dest);
        using var text = new StreamReader(check.GetEntry("tree/file.txt")!.Open());
        Assert.Equal("abc", text.ReadToEnd());
    }

    [Theory]
    [InlineData(ArchiveKind.Zip, "zip")]
    [InlineData(ArchiveKind.Sfx, "exe")]
    public void ConversionCannotSilentlyRemoveEncryption(ArchiveKind kind, string ext)
    {
        string file = P("note.txt"), source = P("input." + ext);
        File.WriteAllText(file, "private");
        ArchiveEngine.Create(source, [file], kind, PackingLevel.Normal, "fixture");
        using var archive = ArchiveEngine.Open(source, "fixture");
        ArchiveEngine.Test(archive, "fixture");
        Assert.Throws<InvalidOperationException>(() => ArchiveEngine.ConvertArchive(archive, P("plain.tar"), ArchiveKind.Tar));
        Assert.False(File.Exists(P("plain.tar")));
    }

    [Fact]
    public void DebIncludesVersionAndChecksMemberLength()
    {
        string path = P("package.deb");
        string Member(string name, string bytes) =>
            $"{name,-16}{0,-12}{0,-6}{0,-6}{100644,-8}{bytes.Length,-10}`\n{bytes}" + (bytes.Length % 2 == 0 ? "" : "\n");
        string data = "!<arch>\n" + Member("debian-binary", "2.0\n") + Member("control.tar", "abc") + Member("data.tar", "contents");
        File.WriteAllText(path, data);
        using (var archive = ArchiveEngine.Open(path))
        {
            Assert.Equal(["debian-binary", "control.tar", "data.tar"], archive.Items.Select(x => x.Path));
            Assert.Equal("2.0\n"u8.ToArray(), ArchiveEngine.Preview(archive, 0));
        }
        File.WriteAllText(path, data[..^1]);
        Assert.Throws<InvalidDataException>(() => ArchiveEngine.Open(path));
    }

    [Fact]
    public void PeaStripsSourceRootAndVerifiesChecksums()
    {
        string path = P("notes.pea");
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, true);
        writer.Write(new byte[] { 0xEA, 1, 6, 2, 0, 0x33, 0x30, 1, 0x21, 0 });
        writer.Write("\0\0POD\0"u8);
        writer.Write(new byte[] { 0, 0, 2, 2 });
        int start = (int)stream.Position;
        byte[] name = "C:\\Folder\\file.txt"u8.ToArray();
        writer.Write((ushort)name.Length); writer.Write(name); writer.Write(0); writer.Write(32); writer.Write(3L);
        writer.Write("abc"u8);
        writer.Write(Crc32.HashToUInt32(stream.ToArray().AsSpan(start)));
        writer.Write("\0\0EOA\0"u8);
        writer.Write(Crc32.HashToUInt32(stream.ToArray()));
        writer.Write(Crc32.HashToUInt32(stream.ToArray()));
        byte[] bytes = stream.ToArray();
        File.WriteAllBytes(path, bytes);
        using (var archive = ArchiveEngine.Open(path))
        {
            Assert.Equal("file.txt", Assert.Single(archive.Items).Path);
            Assert.Equal("abc"u8.ToArray(), ArchiveEngine.Preview(archive, 0));
        }
        bytes[^1] ^= 1;
        File.WriteAllBytes(path, bytes);
        Assert.Throws<InvalidDataException>(() => ArchiveEngine.Open(path));
    }

    [Theory]
    [InlineData(10)]
    [InlineData(13)]
    [InlineData(19)]
    public void PeaChecksEveryVolumeAcrossHeaderAndTagBoundaries(int block)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, true);
        writer.Write(new byte[] { 0xEA, 1, 6, 2, 0, 0x33, 0x30, 1, 0x21, 0 });
        writer.Write("\0\0POD\0"u8);
        writer.Write(new byte[] { 0, 0, 2, 2 });
        int start = (int)stream.Position;
        writer.Write((ushort)5);
        writer.Write("a.txt"u8);
        writer.Write(0);
        writer.Write(32);
        writer.Write(3L);
        writer.Write("abc"u8);
        writer.Write(Crc32.HashToUInt32(stream.ToArray().AsSpan(start)));
        writer.Write("\0\0EOA\0"u8);
        writer.Write(Crc32.HashToUInt32(stream.ToArray()));
        var chunks = stream.ToArray().Chunk(block).ToArray();
        string Part(int i) => P($"notes.{i:D6}.pea");
        for (int i = 0; i < chunks.Length; i++)
            File.WriteAllBytes(Part(i + 1), [.. chunks[i], .. Crc32.Hash(chunks[i])]);
        using (var archive = ArchiveEngine.Open(Part(chunks.Length)))
        {
            Assert.True(archive.IsSplit);
            Assert.Equal(Part(1), archive.FilePath);
            Assert.Equal("notes", ArchiveFormats.Stem(archive.FilePath));
            Assert.Equal("abc"u8.ToArray(), ArchiveEngine.Preview(archive, 0));
            Assert.Equal(stream.Length + 4L * chunks.Length, archive.Length);
            File.WriteAllBytes(Part(chunks.Length + 1), [1]);
            Assert.Throws<IOException>(() => ArchiveEngine.EnsureUnchanged(archive));
            File.Delete(Part(chunks.Length + 1));
        }
        byte[] damaged = File.ReadAllBytes(Part(2));
        damaged[^1] ^= 1;
        File.WriteAllBytes(Part(2), damaged);
        Assert.Contains("volume 2 checksum", Assert.Throws<InvalidDataException>(() => ArchiveEngine.Open(Part(1))).Message);
        File.Delete(Part(2));
        Assert.Throws<InvalidDataException>(() => ArchiveEngine.Open(Part(3)));
    }

    [Fact]
    public void ZpaqStreamCombinesContinuationSegmentsAndRejectsTraversal()
    {
        void Decode(string name)
        {
            using var data = new MemoryStream();
            using var writer = new BinaryWriter(data);
            foreach (var segment in new[] { name, "" })
            {
                writer.Write(segment.Length); writer.Write(0); writer.Write(3);
                writer.Write(Encoding.ASCII.GetBytes(segment)); writer.Write("abc"u8);
            }
            writer.Write(-1);
            data.Position = 0;
            using var input = new BinaryReader(data);
            using var scratch = new MemoryStream();
            using var zip = ZipFile.Open(P("out.zip"), ZipArchiveMode.Create);
            ArchiveEngine.ReadZpaqSegments(input, zip, scratch, default);
        }
        Decode("item.txt");
        using (var zip = ZipFile.OpenRead(P("out.zip")))
        using (var reader = new StreamReader(zip.GetEntry("item.txt")!.Open())) Assert.Equal("abcabc", reader.ReadToEnd());
        File.Delete(P("out.zip"));
        Assert.Throws<InvalidDataException>(() => Decode("../escape.txt"));
    }
}

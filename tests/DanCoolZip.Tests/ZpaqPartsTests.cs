using System.IO.Compression;
using System.Text;
using DanCoolZip.Core;
using Xunit;

namespace DanCoolZip.Tests;

public class ZpaqPartsTests
{
    [Theory]
    [InlineData(1, "first")]
    [InlineData(2, "second")]
    public void RevisionPreservesFilesDeletedByLaterUpdates(int number, string expected)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        void Send(string date, char type, byte[] data)
        {
            var name = Encoding.ASCII.GetBytes($"jDC{date}{type}0000000001");
            var comment = Encoding.ASCII.GetBytes($"{data.Length} jDC\u0001");
            writer.Write(name.Length);
            writer.Write(comment.Length);
            writer.Write(data.Length);
            writer.Write(name);
            writer.Write(comment);
            writer.Write(data);
        }
        // Each index adds an empty file. The second also deletes the first.
        Send("20260101000000", 'c', new byte[8]);
        Send("20260101000000", 'i', [.. BitConverter.GetBytes(20260101000000L), .. "first\0"u8, .. new byte[8]]);
        Send("20260102000000", 'c', new byte[8]);
        Send("20260102000000", 'i', [.. new byte[8], .. "first\0"u8,
            .. BitConverter.GetBytes(20260102000000L), .. "second\0"u8, .. new byte[8]]);
        writer.Write(-1);
        stream.Position = 0;
        using var reader = new BinaryReader(stream);
        using var target = new MemoryStream();
        using var scratch = new MemoryStream();
        var history = new List<ZpaqRevision>();
        using (var zip = new ZipArchive(target, ZipArchiveMode.Create, true))
            ArchiveEngine.ReadZpaqSegments(reader, zip, scratch, default, true, number, history);
        Assert.Equal([new ZpaqRevision(1, "20260101000000"), new ZpaqRevision(2, "20260102000000")], history);
        using var result = new ZipArchive(target, ZipArchiveMode.Read);
        Assert.Equal(expected, Assert.Single(result.Entries).FullName);
    }

    [Fact]
    public void RejectsNamesThatDoNotStartAtOne()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string a = Path.Combine(root, "part002.zpaq");
            string b = Path.Combine(root, "part003.zpaq");
            File.WriteAllText(a, "a");
            File.WriteAllText(b, "b");
            Assert.Throws<InvalidDataException>(() => ArchiveEngine.OpenZpaqParts([a, b]));
        }
        finally { Directory.Delete(root, true); }
    }
}

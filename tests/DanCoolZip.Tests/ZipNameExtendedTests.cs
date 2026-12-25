using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using DanCoolZip.Core;
using Xunit;

namespace DanCoolZip.Tests;

public class ZipNameExtendedTests
{
    [Fact]
    public void ReadsZip64CentralDirectoryFromStream()
    {
        using var data = new MemoryStream();
        using (var zip = new ZipArchive(data, ZipArchiveMode.Create, true)) zip.CreateEntry("hello.txt");
        var bytes = data.ToArray();
        int end = bytes.Length - 22;
        uint offset = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(end + 16));
        uint size = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(end + 12));
        using var extended = new MemoryStream();
        extended.Write(bytes.AsSpan(0, end));
        using var writer = new BinaryWriter(extended, Encoding.UTF8, true);
        writer.Write(0x06064b50u); writer.Write(44ul); writer.Write((ushort)45); writer.Write((ushort)45);
        writer.Write(0u); writer.Write(0u); writer.Write(1ul); writer.Write(1ul); writer.Write((ulong)size); writer.Write((ulong)offset);
        writer.Write(0x07064b50u); writer.Write(0u); writer.Write((ulong)end); writer.Write(1u);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(end + 8), ushort.MaxValue);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(end + 10), ushort.MaxValue);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(end + 12), uint.MaxValue);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(end + 16), uint.MaxValue);
        extended.Write(bytes.AsSpan(end));
        extended.Position = 0;
        var result = ZipNames.Read(extended, 437);
        Assert.NotNull(result);
        Assert.Equal("hello.txt", result.Names[0]);
    }

    [Fact]
    public void NumberedZipUsesRequestedNameAndCommentEncoding()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string file = Path.Combine(dir.FullName, "archive.zip");
            using (var zip = ZipFile.Open(file, ZipArchiveMode.Create, ZipNames.EncodingFor(1252)))
            {
                var entry = zip.CreateEntry("résumé.txt");
                entry.Comment = "résumé";
                using var data = entry.Open();
                data.Write("example"u8);
            }
            string first = ArchiveEngine.SplitFile(file, Path.Combine(dir.FullName, "split.zip"), 47);
            using var opened = ArchiveEngine.Open(first, codePage: 1252);
            var item = Assert.Single(opened.Items);
            Assert.Equal("résumé.txt", item.Path);
            Assert.Equal("résumé", item.Comment);
            Assert.Equal("example"u8.ToArray(), ArchiveEngine.Preview(opened, item.Id));
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnicodePathMustMatchLegacyNameCrc(bool valid)
    {
        using var data = new MemoryStream();
        using (var zip = new ZipArchive(data, ZipArchiveMode.Create, true)) zip.CreateEntry("old");
        var bytes = data.ToArray();
        int start = bytes.AsSpan().LastIndexOf("PK\x01\x02"u8);
        var path = "中文"u8.ToArray();
        int added = path.Length + 9;
        int end = bytes.Length - 22;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(start + 30), (ushort)added);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(end + 12), (uint)(end - start + added));
        data.SetLength(0);
        data.Write(bytes, 0, end);
        using var w = new BinaryWriter(data, Encoding.UTF8, true);
        w.Write((ushort)0x7075);
        w.Write((ushort)(added - 4));
        w.Write((byte)1);
        w.Write(valid ? System.IO.Hashing.Crc32.HashToUInt32("old"u8) : 0u);
        w.Write(path);
        data.Write(bytes.AsSpan(end));
        data.Position = 0;
        var info = ZipNames.Read(data, null);
        Assert.NotNull(info);
        Assert.Equal(valid ? "中文" : null, info.Names.GetValueOrDefault(0));
    }

    [Fact]
    public void ExplicitCodePageAppliesToArchiveComment()
    {
        using var data = new MemoryStream();
        using (var zip = new ZipArchive(data, ZipArchiveMode.Create, true)) zip.CreateEntry("a");
        var bytes = data.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(bytes.Length - 2), 2);
        data.SetLength(0); data.Write(bytes); data.Write(new byte[] { 0xc3, 0xa9 }); data.Position = 0;
        Assert.Equal("├⌐", ZipNames.Read(data, 437)!.ArchiveComment);
    }
}

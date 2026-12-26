using System.IO.Compression;
using System.IO.Hashing;
using System.Text;
using DanCoolZip.Core;
using Xunit;

namespace DanCoolZip.Tests;

public class AceTests
{
    private static byte[] Header(byte[] body)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write((ushort)~Crc32.HashToUInt32(body));
        w.Write((ushort)body.Length);
        w.Write(body);
        return ms.ToArray();
    }

    private static byte[] Archive(string name = "file.txt", byte method = 0, ushort flags = 1)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        byte[] main = new byte[26];
        Encoding.ASCII.GetBytes("**ACE**").CopyTo(main, 3);
        w.Write(Header(main));
        using var block = new MemoryStream();
        using (var h = new BinaryWriter(block, Encoding.ASCII, true))
        {
            h.Write((byte)1); h.Write(flags); h.Write(3u); h.Write(3u); h.Write(0u); h.Write(0u);
            h.Write(~Crc32.HashToUInt32("abc"u8)); h.Write(method); h.Write((byte)0); h.Write((ushort)0); h.Write((ushort)0);
            byte[] n = Encoding.ASCII.GetBytes(name); h.Write((ushort)n.Length); h.Write(n);
        }
        w.Write(Header(block.ToArray())); w.Write("abc"u8);
        return ms.ToArray();
    }

    [Fact]
    public void StoredEntriesAreCheckedAndConverted()
    {
        string dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        try
        {
            string src = Path.Combine(dir, "input.ace"), dst = Path.Combine(dir, "out.zip");
            byte[] data = Archive(); File.WriteAllBytes(src, data);
            using (var index = ArchiveEngine.Open(src)) Assert.Equal("abc"u8.ToArray(), ArchiveEngine.Preview(index, 0));
            ArchiveEngine.ConvertAce(src, dst, default);
            using (var zip = ZipFile.OpenRead(dst))
            using (var reader = new StreamReader(zip.GetEntry("file.txt")!.Open())) Assert.Equal("abc", reader.ReadToEnd());
            File.Delete(dst);
            data[^1] ^= 1; File.WriteAllBytes(src, data);
            Assert.Throws<InvalidDataException>(() => ArchiveEngine.ConvertAce(src, dst, default));
            Assert.False(File.Exists(dst));
            File.WriteAllBytes(src, Archive("../bad"));
            Assert.Throws<InvalidDataException>(() => ArchiveEngine.ConvertAce(src, dst, default));
            File.WriteAllBytes(src, Archive(method: 1));
            if (File.Exists(ArchiveEngine.AceDecoder))
                Assert.Throws<InvalidDataException>(() => ArchiveEngine.ConvertAce(src, dst, default));
            else
                Assert.Throws<NotSupportedException>(() => ArchiveEngine.ConvertAce(src, dst, default));
            File.WriteAllBytes(src, Archive(flags: 0x4001));
            if (File.Exists(ArchiveEngine.ExtendedAce))
                Assert.Throws<PasswordRequiredException>(() => ArchiveEngine.ConvertAce(src, dst, default));
            else
                Assert.Throws<NotSupportedException>(() => ArchiveEngine.ConvertAce(src, dst, default));
            Assert.False(File.Exists(dst));
        }
        finally { Directory.Delete(dir, true); }
    }
}

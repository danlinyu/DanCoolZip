using System.IO.Compression;
using System.IO.Hashing;
using System.Text;
using DanCoolZip.Core;
using Xunit;

namespace DanCoolZip.Tests;

public class MoreAceTests
{
    private static void Header(BinaryWriter writer, byte[] body)
    {
        writer.Write((ushort)~Crc32.HashToUInt32(body));
        writer.Write((ushort)body.Length);
        writer.Write(body);
    }

    private static void Volume(string path, byte number, ushort flags, string name, byte[] data, uint crc)
    {
        using var writer = new BinaryWriter(File.Create(path));
        byte[] main = new byte[26];
        main[2] = 8;
        Encoding.ASCII.GetBytes("**ACE**").CopyTo(main, 3);
        main[13] = number;
        Header(writer, main);
        using var stream = new MemoryStream();
        using (var header = new BinaryWriter(stream, Encoding.ASCII, true))
        {
            header.Write((byte)1); header.Write(flags); header.Write((uint)data.Length); header.Write(6u);
            header.Write(0u); header.Write(0u); header.Write(crc); header.Write((byte)0); header.Write((byte)0);
            header.Write((ushort)0); header.Write((ushort)0);
            byte[] bytes = CodePagesEncodingProvider.Instance.GetEncoding(437)!.GetBytes(name);
            header.Write((ushort)bytes.Length); header.Write(bytes);
        }
        Header(writer, stream.ToArray());
        writer.Write(data);
    }

    [Fact]
    public void SplitStoredMemberChecksSequenceAndChecksum()
    {
        string dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        string source = Path.Combine(dir, "input.ace"), next = Path.Combine(dir, "input.c00");
        string output = Path.Combine(dir, "out.zip");
        uint crc = ~Crc32.HashToUInt32("abcdef"u8);
        try
        {
            Volume(source, 0, 0x2001, "file.txt", "abc"u8.ToArray(), 0);
            Volume(next, 1, 0x1001, "file.txt", "def"u8.ToArray(), crc);
            ArchiveEngine.ConvertAce(source, output, default);
            using (var zip = ZipFile.OpenRead(output))
            using (var reader = new StreamReader(zip.GetEntry("file.txt")!.Open()))
                Assert.Equal("abcdef", reader.ReadToEnd());
            File.Delete(output);
            Volume(next, 1, 0x1001, "other.txt", "def"u8.ToArray(), crc);
            Assert.Throws<InvalidDataException>(() => ArchiveEngine.ConvertAce(source, output, default));
            Assert.False(File.Exists(output));
            Volume(next, 1, 0x1001, "file.txt", "dex"u8.ToArray(), crc);
            Assert.Throws<InvalidDataException>(() => ArchiveEngine.ConvertAce(source, output, default));
            Assert.False(File.Exists(output));
            File.Delete(next);
            Assert.Throws<FileNotFoundException>(() => ArchiveEngine.ConvertAce(source, output, default));
            Assert.False(File.Exists(output));
        }
        finally { Directory.Delete(dir, true); }
    }
    [Fact]
    public void SplitMemberNamesUseSelectedCodePage()
    {
        string dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        string source = Path.Combine(dir, "input.ace"), output = Path.Combine(dir, "out.zip");
        try
        {
            Volume(source, 0, 0x2001, "café.txt", "abc"u8.ToArray(), 0);
            Volume(Path.Combine(dir, "input.c00"), 1, 0x1001, "café.txt", "def"u8.ToArray(), ~Crc32.HashToUInt32("abcdef"u8));
            ArchiveEngine.ConvertAce(source, output, default);
            using var zip = ZipFile.OpenRead(output);
            Assert.NotNull(zip.GetEntry("café.txt"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void SplitArchiveKeepsEntriesFollowingContinuation()
    {
        string dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        string source = Path.Combine(dir, "input.ace"), next = Path.Combine(dir, "input.c00");
        string extra = Path.Combine(dir, "extra.ace"), output = Path.Combine(dir, "out.zip");
        uint crc = ~Crc32.HashToUInt32("abcdef"u8);
        try
        {
            Volume(source, 0, 0x2001, "first.txt", "abc"u8.ToArray(), 0);
            Volume(next, 1, 0x1001, "first.txt", "def"u8.ToArray(), crc);
            Volume(extra, 0, 1, "second.txt", "abcdef"u8.ToArray(), crc);
            byte[] bytes = File.ReadAllBytes(extra);
            using (var stream = new FileStream(next, FileMode.Append)) stream.Write(bytes.AsSpan(30));
            ArchiveEngine.ConvertAce(source, output, default);
            using var zip = ZipFile.OpenRead(output);
            Assert.Equal(2, zip.Entries.Count);
            Assert.NotNull(zip.GetEntry("first.txt"));
            Assert.NotNull(zip.GetEntry("second.txt"));
        }
        finally { Directory.Delete(dir, true); }
    }

}

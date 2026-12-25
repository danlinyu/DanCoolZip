using System.IO.Compression;
using System.Text;
using DanCoolZip.Core;
using Xunit;

namespace DanCoolZip.Tests;

public class LegacyFormatTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EggExtractsStoredAndDeflateAndRejectsBadCrc(bool deflate)
    {
        string dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        try
        {
            string egg = Path.Combine(dir, "a.egg"), zip = Path.Combine(dir, "a.zip");
            byte[] data = Encoding.UTF8.GetBytes("123456789");
            using var packed = new MemoryStream();
            if (deflate) { using var compressor = new DeflateStream(packed, CompressionLevel.Optimal, true); compressor.Write(data); }
            else packed.Write(data);
            void Fixture(uint crc)
            {
                using var w = new BinaryWriter(File.Create(egg));
                w.Write(0x41474745u); w.Write((ushort)0x100); w.Write(1u); w.Write(0u); w.Write(0x08E28222u);
                w.Write(0x0A8590E3u); w.Write(0u); w.Write((ulong)data.Length);
                w.Write(0x0A8591ACu); w.Write((byte)0); w.Write((ushort)5); w.Write(Encoding.UTF8.GetBytes("a.txt")); w.Write(0x08E28222u);
                w.Write(0x02B50C13u); w.Write((byte)(deflate ? 1 : 0)); w.Write((byte)0); w.Write((uint)data.Length); w.Write((uint)packed.Length); w.Write(crc); w.Write(0x08E28222u); w.Write(packed.ToArray()); w.Write(0x08E28222u);
            }
            Fixture(0xCBF43926);
            using (var index = ArchiveEngine.Open(egg)) Assert.Equal(data, ArchiveEngine.Preview(index, 0));
            ArchiveEngine.ConvertLegacy(egg, zip, default);
            using (var archive = ZipFile.OpenRead(zip))
            using (var reader = new StreamReader(archive.GetEntry("a.txt")!.Open())) Assert.Equal("123456789", reader.ReadToEnd());
            File.Delete(zip);
            Fixture(0);
            Assert.Throws<InvalidDataException>(() => ArchiveEngine.ConvertLegacy(egg, zip, default));
            Assert.False(File.Exists(zip));
        }
        finally { Directory.Delete(dir, true); }
    }
}

public class MoreLegacyFormatTests
{
    [Theory]
    [InlineData("uu", "#0V%T\n`", "Cat")]
    [InlineData("uue", "#0V%T\n`", "Cat")]
    [InlineData("xxe", "1Eq3o\n+", "Cat")]
    public void DecodesTextFormats(string extension, string body, string expected)
    {
        WithTemp(dir =>
        {
            string source = Path.Combine(dir, "test." + extension), dest = Path.Combine(dir, "out.zip");
            File.WriteAllText(source, "begin 644 item.txt\n" + body + "\nend\n");
            using (var index = ArchiveEngine.Open(source)) Assert.Equal(Encoding.ASCII.GetBytes(expected), ArchiveEngine.Preview(index, 0));
            ArchiveEngine.ConvertLegacy(source, dest, default);
            using var zip = ZipFile.OpenRead(dest);
            using var text = new StreamReader(zip.GetEntry("item.txt")!.Open());
            Assert.Equal(expected, text.ReadToEnd());
        });
    }

    [Fact]
    public void AsarChecksHashAndRejectsLinks()
    {
        WithTemp(dir =>
        {
            string source = Path.Combine(dir, "test.asar"), dest = Path.Combine(dir, "out.zip");
            void Fixture(string json)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(json), data = Encoding.ASCII.GetBytes("abc");
                int padded = (bytes.Length + 3) & ~3;
                using var w = new BinaryWriter(File.Create(source));
                w.Write(4); w.Write(8 + padded); w.Write(4 + padded); w.Write(bytes.Length); w.Write(bytes); w.Write(new byte[padded - bytes.Length]); w.Write(data);
            }
            const string hash = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";
            Fixture("{\"files\":{\"item.txt\":{\"size\":3,\"offset\":\"0\",\"integrity\":{\"algorithm\":\"SHA256\",\"hash\":\"" + hash + "\"}}}}");
            using (var index = ArchiveEngine.Open(source)) Assert.Equal("abc"u8.ToArray(), ArchiveEngine.Preview(index, 0));
            ArchiveEngine.ConvertLegacy(source, dest, default);
            using (var zip = ZipFile.OpenRead(dest)) using (var text = new StreamReader(zip.GetEntry("item.txt")!.Open())) Assert.Equal("abc", text.ReadToEnd());
            File.Delete(dest);
            Fixture("{\"files\":{\"item.txt\":{\"size\":3,\"offset\":\"0\",\"integrity\":{\"algorithm\":\"SHA256\",\"hash\":\"bad\"}}}}");
            Assert.Throws<InvalidDataException>(() => ArchiveEngine.ConvertLegacy(source, dest, default));
            Assert.False(File.Exists(dest));
            Fixture("{\"files\":{\"item.txt\":{\"size\":3,\"offset\":\"0\",\"integrity\":{\"algorithm\":\"SHA256\",\"hash\":\"" + hash + "\",\"blockSize\":3,\"blocks\":[\"bad\"]}}}}");
            Assert.Throws<InvalidDataException>(() => ArchiveEngine.ConvertLegacy(source, dest, default));
            Assert.False(File.Exists(dest));
            Fixture("{\"files\":{\"item.txt\":{\"link\":\"other\"}}}");
            Assert.Throws<NotSupportedException>(() => ArchiveEngine.ConvertLegacy(source, dest, default));
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AlzChecksStoredAndDeflate(bool deflate)
    {
        WithTemp(dir =>
        {
            string source = Path.Combine(dir, "test.alz"), dest = Path.Combine(dir, "out.zip");
            byte[] data = Encoding.ASCII.GetBytes("123456789");
            using var packed = new MemoryStream();
            if (deflate) { using var compressor = new DeflateStream(packed, CompressionLevel.Optimal, true); compressor.Write(data); } else packed.Write(data);
            void Fixture(uint crc)
            {
                using var w = new BinaryWriter(File.Create(source));
                w.Write(0x015a4c41u); w.Write(10u); w.Write(0x015a4c42u);
                w.Write((ushort)8); w.Write((byte)0); w.Write(0u); w.Write((byte)0x10); w.Write((byte)0);
                w.Write((byte)(deflate ? 2 : 0)); w.Write((byte)0); w.Write(crc); w.Write((byte)packed.Length); w.Write((byte)data.Length); w.Write(Encoding.ASCII.GetBytes("item.txt")); w.Write(packed.ToArray());
                w.Write(0x015a4c43u); w.Write(0u); w.Write(0u); w.Write(0x035a4c43u); w.Write(0x025a4c43u);
            }
            Fixture(0xCBF43926);
            using (var index = ArchiveEngine.Open(source)) Assert.Equal(data, ArchiveEngine.Preview(index, 0));
            ArchiveEngine.ConvertLegacy(source, dest, default);
            using (var zip = ZipFile.OpenRead(dest)) using (var text = new StreamReader(zip.GetEntry("item.txt")!.Open())) Assert.Equal("123456789", text.ReadToEnd());
            File.Delete(dest);
            Fixture(0);
            Assert.Throws<InvalidDataException>(() => ArchiveEngine.ConvertLegacy(source, dest, default));
            Assert.False(File.Exists(dest));
        });
    }

    private static void WithTemp(Action<string> action)
    {
        string dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        try { action(dir); } finally { Directory.Delete(dir, true); }
    }
}

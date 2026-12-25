using System.IO.Compression;
using System.Text;
using DanCoolZip.Core;
using Xunit;

namespace DanCoolZip.Tests;

public class UncommonFormatTests
{
    [Fact]
    public void StoredPmaChecksDataAndDeletesFailedOutput()
    {
        string dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        try
        {
            string input = Path.Combine(dir, "test.pma"), output = Path.Combine(dir, "out.zip");
            byte[] header = Convert.FromHexString("2D706D302D090000000900000000000000200005612E7478743DBB");
            using (var w = new BinaryWriter(File.Create(input)))
            {
                w.Write((byte)header.Length); w.Write((byte)header.Sum(x => (int)x)); w.Write(header);
                w.Write(Encoding.ASCII.GetBytes("123456789")); w.Write((byte)0);
            }
            ArchiveEngine.ConvertUncommon(input, output, default);
            using (var zip = ZipFile.OpenRead(output))
            using (var read = new StreamReader(zip.GetEntry("a.txt")!.Open())) Assert.Equal("123456789", read.ReadToEnd());
            File.Delete(output);
            byte[] corrupt = File.ReadAllBytes(input); corrupt[corrupt.Length - 2] ^= 1; File.WriteAllBytes(input, corrupt);
            Assert.Throws<InvalidDataException>(() => ArchiveEngine.ConvertUncommon(input, output, default));
            Assert.False(File.Exists(output));
        }
        finally { Directory.Delete(dir, true); }
    }
}

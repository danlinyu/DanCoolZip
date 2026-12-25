using System.Text;
using DanCoolZip.Core;
using Xunit;

namespace DanCoolZip.Tests;

public class PmaTests
{
    // Short PMARC bitstreams from the opening whitespace of lhasa's PM1 and PM2 test files.
    [Theory]
    [InlineData("-pm1-", "e7e9e90041919fac3cfcdc8d4c90ed0bd9aa088e526d45a894cd8b4190dac2f559980ff8bd9e3f53abcde9f4cf91862daeb9544cad1005e01c6beaf6e07f47a5", 4)]
    [InlineData("-pm2-", "e9c111239002112333555557784794d26001e100a3d3aab61d20406a746a78d522292253a963303b42a817fe578cb98055f46d4f54d3352d487a35042ac6ac29", 20)]
    public void ReadsCompressedPmaAndChecksDataCrc(string method, string hex, int length)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "sample.pma");
            byte[] packed = Convert.FromHexString(hex);
            byte[] plain = Encoding.ASCII.GetBytes(length == 4 ? "\t\t  " : new string(' ', length));
            ushort crc = 0;
            foreach (var c in plain)
            {
                crc ^= c;
                for (int j = 0; j < 8; j++) crc = (ushort)((crc >> 1) ^ ((crc & 1) == 1 ? 0xa001 : 0));
            }
            void Write(ushort checksum)
            {
                using var data = new MemoryStream();
                using var w = new BinaryWriter(data);
                w.Write(Encoding.ASCII.GetBytes(method));
                w.Write(packed.Length);
                w.Write(length);
                w.Write(0);
                w.Write((byte)32);
                w.Write((byte)0);
                w.Write((byte)2);
                w.Write("X."u8);
                w.Write(checksum);
                var header = data.ToArray();
                File.WriteAllBytes(path, [(byte)header.Length, (byte)header.Sum(b => b), .. header, .. packed, 0]);
            }
            Write(crc);
            using (var archive = ArchiveEngine.Open(path))
            {
                Assert.Equal("X", Assert.Single(archive.Items).Path);
                Assert.Equal(plain, ArchiveEngine.Preview(archive, 0));
            }
            Write((ushort)(crc ^ 1));
            Assert.Throws<InvalidDataException>(() => ArchiveEngine.Open(path));
        }
        finally { dir.Delete(true); }
    }
}

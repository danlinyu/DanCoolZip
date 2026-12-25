using DanCoolZip.Core;
using Xunit;

namespace DanCoolZip.Tests;

public class DiscImageTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void ConvertsRawDataSectors(int mode)
    {
        string dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        try
        {
            string source = Path.Combine(dir, "test.bin"), dest = Path.Combine(dir, "test.iso");
            byte[] expected = new byte[17 * 2048];
            new Random(42).NextBytes(expected);
            expected[16 * 2048] = 1;
            "CD001"u8.CopyTo(expected.AsSpan(16 * 2048 + 1));
            expected[16 * 2048 + 6] = 1;
            using (var stream = File.Create(source))
                for (int i = 0; i < 17; i++)
                {
                    byte[] sector = new byte[2352];
                    sector.AsSpan(1, 10).Fill(255);
                    sector[15] = (byte)mode;
                    expected.AsSpan(i * 2048, 2048).CopyTo(sector.AsSpan(mode == 1 ? 16 : 24));
                    stream.Write(sector);
                }
            ArchiveEngine.ConvertDiscImage(source, dest, CancellationToken.None);
            Assert.Equal(expected, File.ReadAllBytes(dest));
            var bad = File.ReadAllBytes(source);
            bad[1] = 0;
            File.WriteAllBytes(source, bad);
            File.Delete(dest);
            Assert.Throws<InvalidDataException>(() => ArchiveEngine.ConvertDiscImage(source, dest, CancellationToken.None));
            Assert.False(File.Exists(dest));
            if (mode == 2)
            {
                bad[1] = 255;
                bad[18] = bad[22] = 0x20;
                File.WriteAllBytes(source, bad);
                Assert.Throws<NotSupportedException>(() => ArchiveEngine.ConvertDiscImage(source, dest, CancellationToken.None));
                Assert.False(File.Exists(dest));
            }
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void RejectsUnsupportedFormat()
    {
        Assert.Throws<NotSupportedException>(() => ArchiveEngine.ConvertDiscImage("file.isz", "file.iso", CancellationToken.None));
    }
}

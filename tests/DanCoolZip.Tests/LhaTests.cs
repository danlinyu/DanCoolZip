using DanCoolZip.Core;
using Xunit;

namespace DanCoolZip.Tests;

public class LhaTests
{
    [Theory]
    [InlineData(PackingLevel.Normal, true)]
    [InlineData(PackingLevel.Store, false)]
    public void SelectsCompressedOrStoredMethod(PackingLevel level, bool compressed)
    {
        var root = Path.Combine(Path.GetTempPath(), "lha-method-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var input = Path.Combine(root, "input.txt");
            File.WriteAllText(input, string.Concat(Enumerable.Repeat("abcde", 20000)));
            var archive = Path.Combine(root, "out.lzh");
            ArchiveEngine.WriteLzh(archive, new[] { input }, level, null, default);
            var data = File.ReadAllBytes(archive);
            Assert.Equal(compressed ? "-lh7-" : "-lh0-", System.Text.Encoding.ASCII.GetString(data, 2, 5));
            if (compressed) Assert.True(data.Length < 100000);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void IncompressibleDataFallsBackToStored()
    {
        var root = Path.Combine(Path.GetTempPath(), "lha-random-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var input = Path.Combine(root, "input.bin");
            var bytes = new byte[32768];
            new Random(123).NextBytes(bytes);
            File.WriteAllBytes(input, bytes);
            var archive = Path.Combine(root, "out.lzh");
            ArchiveEngine.WriteLzh(archive, new[] { input }, PackingLevel.Normal, null, default);
            var data = File.ReadAllBytes(archive);
            Assert.Equal("-lh0-", System.Text.Encoding.ASCII.GetString(data, 2, 5));
            Assert.Equal(bytes, data.Skip(data[0] + 2).Take(bytes.Length).ToArray());
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void WritesStoredNestedFileWithCorrectHeaderAndCrc()
    {
        var root = Path.Combine(Path.GetTempPath(), "lha-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "folder"));
        try
        {
            File.WriteAllText(Path.Combine(root, "folder", "a.txt"), "123456789");
            var archive = Path.Combine(root, "out.lzh");
            ArchiveEngine.WriteLzh(archive, new[] { Path.Combine(root, "folder") }, PackingLevel.Normal, null, default);
            var data = File.ReadAllBytes(archive);
            int next = data[0] + 2;
            Assert.Equal("-lhd-", System.Text.Encoding.ASCII.GetString(data, 2, 5));
            Assert.Equal("-lh0-", System.Text.Encoding.ASCII.GetString(data, next + 2, 5));
            int headerLength = data[next];
            Assert.Equal(0xBB3D, BitConverter.ToUInt16(data, next + headerLength));
            Assert.Equal("123456789", System.Text.Encoding.ASCII.GetString(data, next + headerLength + 2, 9));
            Assert.Equal(0, data[^1]);
        }
        finally { Directory.Delete(root, true); }
    }
}

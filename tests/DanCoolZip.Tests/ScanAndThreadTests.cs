using DanCoolZip.Core;
using Xunit;

namespace DanCoolZip.Tests;

public class ScanAndThreadTests
{
    [Fact]
    public void AmsiClassificationIncludesPolicyBlocksAndMalware()
    {
        Assert.All(new[] { 0, 1, 0x3fff, 0x5000, 0x7fff }, code => Assert.False(ArchiveEngine.IsBlocked(code)));
        Assert.All(new[] { 0x4000, 0x4fff, 0x8000, 0x8001 }, code => Assert.True(ArchiveEngine.IsBlocked(code)));
        Assert.False(ArchiveEngine.IsPolicyBlock(0x8000));
    }

    [Theory]
    [InlineData(ArchiveKind.Zip)]
    [InlineData(ArchiveKind.SevenZip)]
    public void CustomThreadLimitRoundTrip(ArchiveKind kind)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var input = Path.Combine(folder.FullName, "Sample.txt");
            var output = Path.Combine(folder.FullName, kind == ArchiveKind.Zip ? "out.zip" : "out.7z");
            File.WriteAllText(input, "Archive test");
            Assert.Throws<ArgumentOutOfRangeException>(() => ArchiveEngine.Create(output, [input], kind, PackingLevel.Fast, threads: 65));
            ArchiveEngine.Create(output, [input], kind, PackingLevel.Fast, threads: 64);
            var archive = ArchiveEngine.Open(output);
            ArchiveEngine.Test(archive);
            Assert.Equal(File.ReadAllBytes(input), ArchiveEngine.Preview(archive, 0));
        }
        finally { folder.Delete(true); }
    }
}

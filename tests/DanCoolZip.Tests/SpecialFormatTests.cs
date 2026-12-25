using DanCoolZip.Core;
using Xunit;

namespace DanCoolZip.Tests;

public class SpecialFormatTests
{
    [Theory]
    [InlineData(ArchiveKind.ZipX, "zipx")]
    [InlineData(ArchiveKind.Sfx, "exe")]
    [InlineData(ArchiveKind.Lzh, "lzh")]
    public void MultipleFilesRoundTripWithoutLaunching(ArchiveKind kind, string ext)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var source = dir.CreateSubdirectory("Folder");
            File.WriteAllText(Path.Combine(source.FullName, "sample.txt"), "Known contents");
            var dest = Path.Combine(dir.FullName, $"example.{ext}");
            ArchiveEngine.Create(dest, [source.FullName], kind, PackingLevel.Normal);
            var index = ArchiveEngine.Open(dest);
            var item = Assert.Single(index.Items, x => !x.IsFolder);
            Assert.Equal("Folder/sample.txt", item.Path);
            Assert.Equal("Known contents"u8.ToArray(), ArchiveEngine.Preview(index, item.Id));
            Assert.Throws<IOException>(() => ArchiveEngine.Create(dest, [source.FullName], kind, PackingLevel.Normal));
        }
        finally { dir.Delete(true); }
    }
}

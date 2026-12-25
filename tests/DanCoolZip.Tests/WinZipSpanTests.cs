using DanCoolZip.Core;
using Xunit;

namespace DanCoolZip.Tests;

public sealed class WinZipSpanTests : IDisposable
{
    readonly DirectoryInfo root = Directory.CreateTempSubdirectory("dcz-span-");
    public void Dispose() => root.Delete(true);

    [Theory]
    [InlineData(PackingLevel.Store, null)]
    [InlineData(PackingLevel.Fast, null)]
    [InlineData(PackingLevel.Normal, "sample")]
    public void WritesTraditionalZipVolumes(PackingLevel level, string? password)
    {
        string zip = Path.Combine(root.FullName, "set.zip");
        var random = new Random(35);
        var files = new List<string>();
        foreach (var size in new[] { 65490, 4, 185120, 7655 })
        {
            var bytes = new byte[size];
            random.NextBytes(bytes);
            string path = Path.Combine(root.FullName, $"sample {size}.dat");
            File.WriteAllBytes(path, bytes);
            files.Add(path);
        }
        Assert.Equal(zip, ArchiveEngine.CreateSpannedZip(zip, files, level, 65536, password));
        var parts = root.GetFiles("set.z*");
        Assert.True(parts.Length >= 4);
        Assert.All(parts, part => Assert.InRange(part.Length, 1, 65536));
        using var archive = ArchiveEngine.Open(Path.ChangeExtension(zip, "z01"), password);
        Assert.True(archive.IsSplit);
        Assert.False(archive.CanEditZip);
        Assert.Equal(parts.Length, archive.Parts.Length);
        string output = ArchiveEngine.Extract(archive, null, root.FullName, password);
        foreach (string file in files)
            Assert.Equal(File.ReadAllBytes(file), File.ReadAllBytes(Path.Combine(output, Path.GetFileName(file))));
        Assert.Throws<IOException>(() => ArchiveEngine.CreateSpannedZip(zip, files, level, 65536));
    }
}

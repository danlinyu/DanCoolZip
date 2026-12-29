using DanCoolZip.Core;
using Xunit;

namespace DanCoolZip.Tests;

public sealed class CompressionPresetTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("dcz-plans-");
    private string PathFor(string name) => Path.Combine(root.FullName, name);
    public void Dispose() => root.Delete(true);

    [Theory]
    [InlineData(CompressionPreset.Fast, ".zip")]
    [InlineData(CompressionPreset.Balanced, ".tar.zst")]
    [InlineData(CompressionPreset.Maximum, ".7z")]
    [InlineData(CompressionPreset.Smart, ".tar.zst")]
    public void RestoresEveryMember(CompressionPreset preset, string suffix)
    {
        var tree = root.CreateSubdirectory("data");
        var contents = new string('x', 140000);
        for (int i = 0; i < 8; i++) File.WriteAllText(Path.Combine(tree.FullName, $"{i}.csv"), contents + i);
        var inputs = new[] { tree.FullName };
        var plan = CompressionPlan.Choose(preset, inputs);
        Assert.Equal(suffix, plan.Suffix);
        var path = PathFor("result" + suffix);
        ArchiveEngine.Create(path, inputs, plan.Kind, plan.Level, threads: 2, solid: plan.Solid);
        using var archive = ArchiveEngine.Open(path);
        if (preset == CompressionPreset.Maximum)
        {
            Assert.True(plan.Solid);
            Assert.All(archive.Items.Where(x => !x.IsFolder), x => Assert.Contains("LZMA2", x.Method, StringComparison.OrdinalIgnoreCase));
        }
        string restored = ArchiveEngine.Extract(archive, null, root.CreateSubdirectory("out").FullName, preserveTree: true);
        for (int i = 0; i < 8; i++) Assert.Equal(contents + i, File.ReadAllText(Path.Combine(restored, "data", $"{i}.csv")));
    }

    [Fact]
    public void SmartUsesContentsAndHonorsZipConstraints()
    {
        var path = PathFor("bytes.dat");
        var data = new byte[1048576];
        File.WriteAllBytes(path, data);
        Assert.Equal(ArchiveKind.TarZstd, CompressionPlan.Choose(CompressionPreset.Smart, [path]).Kind);
        Assert.Equal(ArchiveKind.Zip, CompressionPlan.Choose(CompressionPreset.Smart, [path], requireZip: true).Kind);
        new Random(1729).NextBytes(data);
        File.WriteAllBytes(path, data);
        Assert.Equal(ArchiveKind.Zip, CompressionPlan.Choose(CompressionPreset.Smart, [path]).Kind);
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.Throws<OperationCanceledException>(() => CompressionPlan.Choose(CompressionPreset.Smart, [path], token: stop.Token));
    }

    [Fact]
    public void TarZstdRejectsProtectionAndStore()
    {
        var input = PathFor("secret.txt");
        File.WriteAllText(input, "sample");
        var output = PathFor("output.tar.zst");
        Assert.Throws<ArgumentException>(() => ArchiveEngine.Create(output, [input], ArchiveKind.TarZstd, PackingLevel.Normal, "example"));
        Assert.Throws<ArgumentException>(() => ArchiveEngine.Create(output, [input], ArchiveKind.TarZstd, PackingLevel.Store));
        Assert.Single(root.GetFiles());
    }

    [Theory]
    [InlineData(CompressionPreset.Fast)]
    [InlineData(CompressionPreset.Maximum)]
    [InlineData(CompressionPreset.Smart)]
    public void ProtectedVolumesKeepProtection(CompressionPreset preset)
    {
        var path = PathFor("random.bin");
        var data = new byte[16384];
        new Random(641).NextBytes(data);
        File.WriteAllBytes(path, data);
        var plan = CompressionPlan.Choose(preset, [path], requireZip: preset == CompressionPreset.Smart);
        var first = ArchiveEngine.CreateSplit(PathFor("parts" + plan.Suffix), [path], plan.Kind, plan.Level,
            4096, "example", threads: 2, solid: plan.Solid);
        using var index = ArchiveEngine.Open(first, "example");
        Assert.True(index.IsSplit);
        Assert.True(Assert.Single(index.Items).Encrypted);
        var folder = ArchiveEngine.Extract(index, null, root.FullName, "example");
        Assert.Equal(data, File.ReadAllBytes(Path.Combine(folder, "random.bin")));
    }
}

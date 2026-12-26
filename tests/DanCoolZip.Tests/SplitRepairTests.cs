using System.IO.Compression;
using DanCoolZip.Core;
using Xunit;

namespace DanCoolZip.Tests;

public sealed class SplitRepairTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("split-repair-");
    public void Dispose() => root.Delete(true);

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void RecoversAcrossPartsWithoutCentralDirectory(bool numbered, bool selectLast)
    {
        var bytes = new MemoryStream();
        byte[] data = new byte[5000];
        new Random(13).NextBytes(data);
        using (var archive = new ZipArchive(bytes, ZipArchiveMode.Create, true))
        using (var entry = archive.CreateEntry("test.bin", CompressionLevel.NoCompression).Open()) entry.Write(data);
        byte[] zip = bytes.ToArray();
        int end = zip.AsSpan().IndexOf("PK\x01\x02"u8);
        Assert.True(end > 100);
        string prefix = Path.Combine(root.FullName, "source");
        string first = prefix + (numbered ? ".zip.001" : ".z01");
        string last = prefix + (numbered ? ".zip.002" : ".zip");
        File.WriteAllBytes(first, zip[..2600]);
        File.WriteAllBytes(last, zip[2600..end]);
        string output = Path.Combine(root.FullName, "recovered.zip");
        var source = selectLast ? last : first;
        const string zone = "[ZoneTransfer]\r\nZoneId=3\r\n";
        if (OperatingSystem.IsWindows()) File.WriteAllText((selectLast ? first : last) + ":Zone.Identifier", zone);
        Assert.Equal((1, 0), ArchiveEngine.TestRepair(source));
        Assert.Equal(2, root.GetFiles().Length);
        Assert.Equal(1, ArchiveEngine.RepairZip(source, output).Recovered);
        if (OperatingSystem.IsWindows()) Assert.Equal(zone, File.ReadAllText(output + ":Zone.Identifier"));
        using var recovered = ZipFile.OpenRead(output);
        using var input = recovered.GetEntry("test.bin")!.Open();
        using var result = new MemoryStream();
        input.CopyTo(result);
        Assert.Equal(data, result.ToArray());
        Assert.Equal(zip[..2600], File.ReadAllBytes(first));
        Assert.Equal(zip[2600..end], File.ReadAllBytes(last));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingMiddlePartFailsAndDoesNotPublish(bool numbered)
    {
        string prefix = Path.Combine(root.FullName, "source");
        string first = prefix + (numbered ? ".zip.001" : ".z01");
        File.WriteAllBytes(first, [1, 2, 3]);
        File.WriteAllBytes(prefix + (numbered ? ".zip.003" : ".z03"), [1]);
        if (!numbered) File.WriteAllBytes(prefix + ".zip", [1]);
        string output = Path.Combine(root.FullName, "out.zip");
        Assert.Throws<InvalidDataException>(() => ArchiveEngine.RepairZip(first, output));
        Assert.False(File.Exists(output));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DestinationCannotFillAnExistingSetGap(bool numbered)
    {
        string source = Path.Combine(root.FullName, "broken.zip");
        File.WriteAllBytes(source, [1]);
        string prefix = Path.Combine(root.FullName, "other");
        File.WriteAllBytes(prefix + (numbered ? ".zip.003" : ".z03"), [1]);
        string output = prefix + (numbered ? ".zip.002" : ".z02");
        Assert.Throws<IOException>(() => ArchiveEngine.RepairZip(source, output));
        Assert.False(File.Exists(output));
    }

    [Fact]
    public void FinalDirectoryRequiresAllDeclaredParts()
    {
        var zip = Path.Combine(root.FullName, "last.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create)) archive.CreateEntry("entry");
        byte[] content = File.ReadAllBytes(zip);
        content[^18] = 1;
        File.WriteAllBytes(zip, content);
        Assert.Throws<InvalidDataException>(() => ArchiveEngine.TestRepair(zip));
    }

    [Fact]
    public void StandaloneZipDoesNotPullInUnrelatedFiles()
    {
        var zip = Path.Combine(root.FullName, "one.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create)) archive.CreateEntry("a");
        using (var archive = ZipFile.Open(Path.ChangeExtension(zip, "z01"), ZipArchiveMode.Create)) archive.CreateEntry("b");
        Assert.Equal((1, 0), ArchiveEngine.TestRepair(zip));
        Assert.Throws<InvalidDataException>(() => ArchiveEngine.TestRepair(Path.ChangeExtension(zip, "z01")));
    }

    [Fact]
    public void PreviewDoesNotPublishDamagedOrCanceledData()
    {
        var zip = Path.Combine(root.FullName, "test.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            using (var member = archive.CreateEntry("bad", CompressionLevel.NoCompression).Open()) member.Write("content"u8);
            archive.CreateEntry("good");
        }
        byte[] data = File.ReadAllBytes(zip);
        data[data.AsSpan().IndexOf("content"u8)] ^= 1;
        File.WriteAllBytes(zip, data);
        Assert.Throws<OperationCanceledException>(() => ArchiveEngine.TestRepair(zip, token: new CancellationToken(true)));
        Assert.Equal((1, 1), ArchiveEngine.TestRepair(zip));
        Assert.Single(root.GetFiles());
        Assert.Equal(data, File.ReadAllBytes(zip));
        var result = ArchiveEngine.RepairToZip(zip, Path.Combine(root.FullName, "result.zip"));
        Assert.Equal((1, 1), (result.Recovered, result.Skipped));
        using var repaired = ZipFile.OpenRead(result.FilePath);
        Assert.Equal("good", Assert.Single(repaired.Entries).FullName);
    }
}

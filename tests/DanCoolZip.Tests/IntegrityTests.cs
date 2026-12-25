using System.IO.Compression;
using System.Text;
using DanCoolZip.Core;
using Xunit;

namespace DanCoolZip.Tests;

public sealed class IntegrityTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("DCZip-");
    private string Zip => Path.Combine(root.FullName, "sample.zip");
    public void Dispose() => root.Delete(true);

    private void Pack(params string[] names)
    {
        using var zip = ZipFile.Open(Zip, ZipArchiveMode.Create);
        foreach (var name in names)
        {
            using var file = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
            file.Write("test-data-original"u8);
        }
    }

    [Fact]
    public void CorruptPayloadFailsTestAndDoesNotPublishPartialFiles()
    {
        Pack("first.txt", "second.txt");
        var bytes = File.ReadAllBytes(Zip);
        int offset = bytes.AsSpan().LastIndexOf("test-data-original"u8);
        Assert.True(offset > 0);
        bytes[offset] ^= 1;
        File.WriteAllBytes(Zip, bytes);
        var archive = ArchiveEngine.Open(Zip);
        Assert.Throws<InvalidDataException>(() => ArchiveEngine.Test(archive));
        Assert.ThrowsAny<Exception>(() => ArchiveEngine.Extract(archive, null, root.FullName));
        Assert.Empty(root.GetDirectories());
        Assert.Equal(bytes, File.ReadAllBytes(Zip));
    }

    [Theory]
    [InlineData("Data/one.txt", "data/ONE.TXT")]
    [InlineData("parent", "Parent/one.txt")]
    public void ConflictingNamesAreRejected(string a, string b)
    {
        Pack(a, b);
        Assert.Throws<InvalidDataException>(() => ArchiveEngine.Open(Zip));
    }

    [Fact]
    public void PreviewRefusesOversizedFile()
    {
        using (var zip = ZipFile.Open(Zip, ZipArchiveMode.Create))
        using (var file = zip.CreateEntry("data.txt").Open())
            file.Write(new byte[ArchiveEngine.PreviewLimit + 1]);
        var archive = ArchiveEngine.Open(Zip);
        Assert.Throws<InvalidOperationException>(() => ArchiveEngine.Preview(archive, archive.Items.Single().Id));
    }

    [Fact]
    public void ExtractionRestoresTimeAndKeepsTheDownloadMark()
    {
        Pack("notes.txt");
        const string zone = "[ZoneTransfer]\r\nZoneId=3\r\n";
        File.WriteAllText(Zip + ":Zone.Identifier", zone);
        var archive = ArchiveEngine.Open(Zip);
        string output = ArchiveEngine.Extract(archive, null, root.FullName);
        string file = Path.Combine(output, "notes.txt");
        Assert.Equal(archive.Items[0].Modified.ToUniversalTime(), File.GetLastWriteTimeUtc(file));
        Assert.Equal(zone, File.ReadAllText(file + ":Zone.Identifier"));
    }

    [Fact]
    public void StandardZipReaderRecognizesCreatedFiles()
    {
        var path = Path.Combine(root.FullName, "résumé.txt");
        File.WriteAllText(path, "資料");
        ArchiveEngine.Create(Zip, [path], ArchiveKind.Zip, PackingLevel.Fast);
        using var standard = ZipFile.OpenRead(Zip);
        var item = Assert.Single(standard.Entries);
        Assert.Equal("résumé.txt", item.Name);
        using var contents = new StreamReader(item.Open(), Encoding.UTF8);
        Assert.Equal("資料", contents.ReadToEnd());
    }

    [Fact]
    public void CancelMidExtractionCleansUp()
    {
        Pack("one", "two");
        var archive = ArchiveEngine.Open(Zip);
        using var cts = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() => ArchiveEngine.Extract(archive, null, root.FullName,
            progress: new StopAfterFirst(cts), token: cts.Token));
        Assert.Empty(root.GetDirectories());
    }

    private sealed class StopAfterFirst(CancellationTokenSource cts) : IProgress<ArchiveProgress>
    {
        public void Report(ArchiveProgress progress) => cts.Cancel();
    }
}

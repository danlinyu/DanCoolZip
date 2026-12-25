using System.IO.Compression;
using DanCoolZip.Core;
using Xunit;

namespace DanCoolZip.Tests;

public sealed class StreamingRepairTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("stream-repair-");
    public void Dispose() => root.Delete(true);

    [Theory]
    [InlineData(CompressionLevel.NoCompression, true)]
    [InlineData(CompressionLevel.Optimal, true)]
    [InlineData(CompressionLevel.Optimal, false)]
    public void DescriptorEntriesSurviveLostIndex(CompressionLevel compression, bool signed)
    {
        string source = Path.Combine(root.FullName, "broken.zip");
        string target = Path.Combine(root.FullName, "restored.zip");
        var payload = Enumerable.Repeat((byte)71, 190000).ToArray();
        var data = new NonSeekable();
        using (var zip = new ZipArchive(data, ZipArchiveMode.Create, true))
        {
            zip.CreateEntry("empty/");
            var file = zip.CreateEntry("notes/測試.txt", compression);
            file.LastWriteTime = new DateTime(2022, 1, 2, 6, 30, 0);
            using var stream = file.Open();
            stream.Write(payload);
        }
        byte[] original = data.ToArray();
        data.Dispose();
        int end = original.AsSpan().IndexOf("PK\x01\x02"u8);
        Assert.True(end > 16);
        byte[] damaged = original[..end];
        if (!signed)
        {
            Assert.True(damaged.AsSpan(end - 16).StartsWith("PK\x07\x08"u8));
            damaged = [.. damaged[..(end - 16)], .. damaged[(end - 12)..]];
        }
        File.WriteAllBytes(source, damaged);
        var result = ArchiveEngine.RepairZip(source, target);
        Assert.Equal(1, result.Recovered);
        Assert.Equal(0, result.Skipped);
        Assert.Equal(damaged, File.ReadAllBytes(source));
        using var recovered = ZipFile.OpenRead(target);
        Assert.NotNull(recovered.GetEntry("empty/"));
        var restored = recovered.GetEntry("notes/測試.txt")!;
        Assert.Equal(2022, restored.LastWriteTime.Year);
        using var read = restored.Open();
        using var actual = new MemoryStream();
        read.CopyTo(actual);
        Assert.Equal(payload, actual.ToArray());
    }

    [Fact]
    public void MissingPayloadNeverPublishesPartialOutput()
    {
        string source = Path.Combine(root.FullName, "broken.zip");
        string target = Path.Combine(root.FullName, "restored.zip");
        using (var zip = ZipFile.Open(source, ZipArchiveMode.Create))
        using (var data = zip.CreateEntry("payload.txt").Open()) data.Write("test data"u8);
        using (var stream = File.OpenWrite(source)) stream.SetLength(42);
        Assert.Throws<InvalidDataException>(() => ArchiveEngine.RepairZip(source, target));
        Assert.Equal(source, Assert.Single(Directory.GetFiles(root.FullName)));
    }

    private sealed class NonSeekable : MemoryStream
    {
        public override bool CanSeek => false;
        public override long Seek(long offset, SeekOrigin loc) => throw new NotSupportedException();
    }
}

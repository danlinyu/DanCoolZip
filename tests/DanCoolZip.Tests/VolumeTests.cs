using DanCoolZip.Core;
using System.IO.Compression;
using System.Buffers.Binary;
using Xunit;

namespace DanCoolZip.Tests;

public class VolumeTests
{
    [Theory]
    [InlineData(ArchiveKind.Zip, false)]
    [InlineData(ArchiveKind.Zip, true)]
    [InlineData(ArchiveKind.SevenZip, false)]
    [InlineData(ArchiveKind.SevenZip, true)]
    public void RoundTripAndFailures(ArchiveKind kind, bool encrypted)
    {
        string root = Path.Combine(Path.GetTempPath(), "dcz-vol-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            byte[] bytes = new byte[12000];
            new Random(13).NextBytes(bytes);
            string file = Path.Combine(root, "input.bin");
            File.WriteAllBytes(file, bytes);
            string dest = Path.Combine(root, kind == ArchiveKind.Zip ? "result.zip" : "result.7z");
            string? password = encrypted ? "secret" : null;
            string first = ArchiveEngine.CreateSplit(dest, [file], kind, PackingLevel.Store, 4096, password);
            Assert.Equal(dest + ".001", first);
            var archive = ArchiveEngine.Open(first, password);
            Assert.True(archive.IsSplit);
            Assert.Throws<InvalidOperationException>(() => ArchiveEngine.EditZip(archive, [], "", []));
            Assert.Equal(first, ArchiveEngine.Open(dest + ".002", password).FilePath);
            Assert.Equal(Directory.GetFiles(root, Path.GetFileName(dest) + ".*").Sum(x => new FileInfo(x).Length), archive.Length);
            var item = Assert.Single(archive.Items);
            Assert.Equal(bytes, ArchiveEngine.Preview(archive, item.Id, password));
            ArchiveEngine.Test(archive, password);
            string output = ArchiveEngine.Extract(archive, [item.Id], root, password);
            Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(output, "input.bin")));
            Assert.Throws<IOException>(() => ArchiveEngine.CreateSplit(dest, [file], kind, PackingLevel.Store, 4096, password));
            using (var damaged = new FileStream(dest + ".002", FileMode.Open, FileAccess.Write)) damaged.SetLength(1);
            Assert.ThrowsAny<Exception>(() => ArchiveEngine.Open(first, password));
            Assert.ThrowsAny<Exception>(() => ArchiveEngine.Test(archive, password));
            File.Delete(dest + ".002");
            Assert.ThrowsAny<Exception>(() => ArchiveEngine.Open(first, password));
            Assert.ThrowsAny<Exception>(() => ArchiveEngine.Test(archive, password));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void SpannedZipCountsEveryDiskAndRefusesEditing()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            // The local record is on disk 0. The central directory starts at offset 0 of disk 1.
            var buffer = new MemoryStream();
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
            using (var file = zip.CreateEntry("readme.txt", CompressionLevel.NoCompression).Open())
                file.Write("sample"u8);
            var bytes = buffer.ToArray();
            int end = bytes.Length - 22;
            int central = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(end + 16));
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(end + 4), 1);
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(end + 6), 1);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(end + 16), 0);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(central + 42), 4);
            string disk = Path.Combine(root.FullName, "set.z01");
            string last = Path.ChangeExtension(disk, ".zip");
            File.WriteAllBytes(disk, [0x50, 0x4b, 7, 8, .. bytes[..central]]);
            File.WriteAllBytes(last, bytes[central..]);
            var index = ArchiveEngine.Open(disk);
            Assert.True(index.IsSplit);
            Assert.Equal(bytes.Length + 4, index.Length);
            Assert.Equal(last, index.FilePath);
            Assert.Equal("sample"u8.ToArray(), ArchiveEngine.Preview(index, 0));
            Assert.Throws<InvalidOperationException>(() => ArchiveEngine.EditZip(index, [], "", []));
            File.Delete(disk);
            Assert.ThrowsAny<IOException>(() => ArchiveEngine.Test(index));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void CancellationAndStalePartsLeaveNoNewVolumes()
    {
        string root = Path.Combine(Path.GetTempPath(), "dcz-vol-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string file = Path.Combine(root, "input"); File.WriteAllText(file, "data");
            string dest = Path.Combine(root, "out.zip");
            using var cancel = new CancellationTokenSource(); cancel.Cancel();
            Assert.Throws<OperationCanceledException>(() => ArchiveEngine.CreateSplit(dest, [file], ArchiveKind.Zip, PackingLevel.Store, 20, token: cancel.Token));
            Assert.Empty(Directory.GetFiles(root, "out.zip.*"));
            File.WriteAllText(dest + ".010", "existing");
            Assert.Throws<IOException>(() => ArchiveEngine.CreateSplit(dest, [file], ArchiveKind.Zip, PackingLevel.Store, 20));
            Assert.Equal("existing", File.ReadAllText(dest + ".010"));
        }
        finally { Directory.Delete(root, true); }
    }
}

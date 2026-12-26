using DanCoolZip.Core;
using Xunit;

namespace DanCoolZip.Tests;

public sealed class BhTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();
    public void Dispose() => root.Delete(true);

    private static byte[] Record(byte[] name, byte method = 0, bool folder = false)
    {
        using var bytes = new MemoryStream();
        using var w = new BinaryWriter(bytes);
        // Raw Deflate for ASCII 123456789, produced independently with zlib.
        byte[] packed = folder ? [] : method == 0 ? "123456789"u8.ToArray() : Convert.FromHexString("33343236313533B7B00400");
        w.Write("BH\x05\x07"u8);
        w.Write((ushort)(37 + name.Length + 3));
        w.Write(0);
        w.Write(method);
        w.Write(0x54c41883);
        w.Write(packed.Length);
        w.Write(folder ? 0 : 9);
        w.Write(folder ? 0u : 0xcbf43926u);
        w.Write((ushort)(folder ? 16 : 32));
        w.Write(0);
        w.Write((ushort)name.Length);
        w.Write((ushort)3);
        w.Write(name);
        w.Write("abc"u8);
        w.Write(packed);
        return bytes.ToArray();
    }

    [Fact]
    public void InspectionCountsFileHeadersWithoutDecodingTheirPayload()
    {
        var path = Path.Combine(root.FullName, "headers.bh");
        byte[] data = [.. Record("docs"u8.ToArray(), folder: true),
            .. Record([65], 3), .. Record([66], 1), .. Record([67], 12), .. Record([68], 3), .. Record([69], 99)];
        File.WriteAllBytes(path, data);
        var counts = ArchiveEngine.InspectBhMethods(path);
        Assert.Equal([1, 3, 12, 99], counts.Keys);
        Assert.Equal([1, 2, 1, 1], counts.Values);
        File.WriteAllBytes(path, data[..^1]);
        Assert.Throws<InvalidDataException>(() => ArchiveEngine.InspectBhMethods(path));
    }

    [Fact]
    public void MixedArchiveSupportsTestPreviewExtractionAndCodePage()
    {
        var path = Path.Combine(root.FullName, "demo.bh");
        File.WriteAllBytes(path, [.. Record("docs"u8.ToArray(), folder:true),
            .. Record("docs\\a.txt"u8.ToArray(), 2), .. Record("b.txt"u8.ToArray(), 8), .. Record([0xe9, 46, 99])]);
        Assert.True(ArchiveFormats.IsArchive(path));
        using var archive = ArchiveEngine.Open(path, codePage: 1252);
        Assert.Equal("BH", archive.Format);
        Assert.False(archive.CanEditZip);
        Assert.Equal(["docs", "docs/a.txt", "b.txt", "é.c"], archive.Items.Select(i => i.Path));
        Assert.Equal(2022, archive.Items[1].Modified.Year);
        ArchiveEngine.Test(archive);
        string output = ArchiveEngine.Extract(archive, null, root.FullName);
        foreach (var entry in archive.Items.Where(i => !i.IsFolder))
        {
            Assert.Equal("123456789"u8.ToArray(), ArchiveEngine.Preview(archive, entry.Id));
            Assert.Equal("123456789", File.ReadAllText(Path.Combine(output, entry.Path)));
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void FuseDecodesOneLiteralTable(int method)
    {
        // One LZH block, 9 symbols with a constant literal (A) and no distances.
        var payload = Convert.FromHexString("00090000041000");
        var record = Record("a"u8.ToArray())[..41];
        record[10] = (byte)method;
        BitConverter.GetBytes(payload.Length).CopyTo(record, 15);
        BitConverter.GetBytes(System.IO.Hashing.Crc32.HashToUInt32("AAAAAAAAA"u8)).CopyTo(record, 23);
        string path = Path.Combine(root.FullName, "literal.bh");
        File.WriteAllBytes(path, [.. record, .. payload]);
        using var archive = ArchiveEngine.Open(path);
        Assert.Equal("AAAAAAAAA"u8.ToArray(), ArchiveEngine.Preview(archive, 0));
    }

    [Fact]
    public void InvalidRecordsNeverLeaveConvertedData()
    {
        var input = Path.Combine(root.FullName, "bad.bh");
        var output = Path.Combine(root.FullName, "converted.zip");
        byte[] good = Record("f"u8.ToArray());
        void Check(byte[] data)
        {
            File.WriteAllBytes(input, data);
            var error = RecordException();
            Assert.True(error is EndOfStreamException or InvalidDataException or NotSupportedException, error?.Message);
            Assert.False(File.Exists(output));
        }
        Exception? RecordException() => Xunit.Record.Exception(() => ArchiveEngine.ConvertLegacy(input, output, default));
        foreach (int position in new[] { 0, 4, 9, 10, 15, 19, 23, 33, 35 })
        {
            var bytes = good.ToArray();
            bytes[position] ^= 1;
            Check(bytes);
        }
        Check(good[..^1]);
        Check([.. good, .. good]);
        Check([.. good, .. Record("f/other"u8.ToArray())]);
        Check(Record("../bad"u8.ToArray()));
        Check(Record("NUL"u8.ToArray()));
        File.WriteAllBytes(input, good);
        Assert.Throws<OperationCanceledException>(() => ArchiveEngine.ConvertLegacy(input, output, new CancellationToken(true)));
        Assert.False(File.Exists(output));
    }
}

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
    public void PaclConsecutiveRepeatsMustMatchEveryByte()
    {
        var path = Path.Combine(root.FullName, "repeated.bh");
        var record = Record("file.txt"u8.ToArray(), 8);
        File.WriteAllBytes(path, [.. record, .. record]);
        Assert.Throws<InvalidDataException>(() => ArchiveEngine.Open(path));
        new byte[] { 0x25, 3, 0x32, 4 }.CopyTo(record, 6);
        byte[] input = [.. record, .. record, .. record];
        File.WriteAllBytes(path, input);
        using (var archive = ArchiveEngine.Open(path))
        {
            var item = Assert.Single(archive.Items);
            Assert.Equal("123456789"u8.ToArray(), ArchiveEngine.Preview(archive, item.Id));
        }
        Assert.Equal(3, ArchiveEngine.InspectBhMethods(path)[8]);
        Assert.Equal((1, 2), ArchiveEngine.TestRepair(path));
        var result = ArchiveEngine.RepairToZip(path, Path.Combine(root.FullName, "only-once.zip"));
        Assert.Equal((1, 2), (result.Recovered, result.Skipped));
        input[^1] ^= 1;
        File.WriteAllBytes(path, input);
        Assert.Throws<InvalidDataException>(() => ArchiveEngine.Open(path));
        File.WriteAllBytes(path, [.. record, .. Record([65]), .. record]);
        Assert.Throws<InvalidDataException>(() => ArchiveEngine.Open(path));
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

    // PACL 7 -cb and FilZip 3.06 Maximum. Each compressed 60 copies of the same line.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OriginalBhWritersRestoreExactBytes(bool filZip)
    {
        var path = Path.Combine(root.FullName, "original.bh");
        byte[] data = Convert.FromHexString(filZip
            ? "42480507350025D50001084D159A5D21000000B00400000000000020000000000010000000626874" +
            "6573742F736D616C6C2E7478747349CC73CECFCF89CA2C5070F25028492D2EE1E57219151B151B15" +
            "1B151B846200"
            : "424805072E0025D80C020CD5149A5D58000000B0040000D3AF5BC320000000000009000000736D61" +
            "6C6C2E747874425A68393141592653590CA12E7C0000D1D780001240001C4000102225CC00200070" +
            "50D34C0009AAA4308CD349A50F2866871435A1DD0DA86F43BA1FA871439A19A18A1A50C50CD0CD0F" +
            "286287F1772453850900CA12E7C0");
        File.WriteAllBytes(path, data);
        using (var archive = ArchiveEngine.Open(path))
        {
            var item = Assert.Single(archive.Items);
            Assert.Equal(filZip ? "bhtest/small.txt" : "small.txt", item.Path);
            Assert.Equal(filZip, archive.MissingBhChecksums);
            Assert.Equal(!filZip, ArchiveEngine.CanRepack(archive));
            Assert.False(item.Encrypted);
            Assert.Equal(SmallInput(), ArchiveEngine.Preview(archive, item.Id));
            ArchiveEngine.Test(archive);
        }
        data[19]++;
        File.WriteAllBytes(path, data);
        Assert.Throws<InvalidDataException>(() => ArchiveEngine.Open(path));
    }

    static byte[] SmallInput() => System.Text.Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("DanCoolZip BH test\r\n", 60)));

    [Fact]
    public void PowerArchiverProtectedBzip2RequiresTheKnownPassword()
    {
        // PACL 7 -a -cb -sPACLsample on the same disposable input.
        string path = Path.Combine(root.FullName, "protected.bh");
        File.WriteAllBytes(path, Convert.FromHexString(
            "424805072E0025D80C030CD5149A5D64000000B0040000D3AF5BC320000000000009000000736D61" +
            "6C6C2E747874137703836EB698CC69D76B6870C9D52C8638C3E2F22A7AF3A395D1C478A5C8C92AD4" +
            "827838C9C2FBC6D897D06F073849A57C789D76581C7005418438BAA5B92FA9FCE3FEB76EED5A48AF" +
            "B983ED55234BFBE923750DE3239642808A19DE94A68D1DA46ED7"));
        Assert.Throws<PasswordRequiredException>(() => ArchiveEngine.Open(path));
        Assert.Throws<PasswordRequiredException>(() => ArchiveEngine.Open(path, "another"));
        using var archive = ArchiveEngine.Open(path, "PACLsample");
        Assert.True(Assert.Single(archive.Items).Encrypted);
        Assert.Equal(SmallInput(), ArchiveEngine.Preview(archive, 0, "PACLsample"));
        Assert.False(archive.MissingBhChecksums);
    }

    [Theory]
    [InlineData(PackingLevel.Store, 0)]
    [InlineData(PackingLevel.Fast, 8)]
    [InlineData(PackingLevel.Normal, 8)]
    [InlineData(PackingLevel.Maximum, 12)]
    public void BhWriterPreservesDirectoriesAndFileBytes(PackingLevel level, int method)
    {
        string folder = root.CreateSubdirectory("文档").FullName;
        Directory.CreateDirectory(Path.Combine(folder, "empty"));
        File.WriteAllBytes(Path.Combine(folder, "hello.txt"), SmallInput());
        File.WriteAllBytes(Path.Combine(folder, "tiny"), [0xFF]);
        File.WriteAllBytes(Path.Combine(folder, "zero"), []);
        var path = Path.Combine(root.FullName, "archive.bh");
        ArchiveEngine.Create(path, [folder], ArchiveKind.Bh, level);
        var methods = ArchiveEngine.InspectBhMethods(path);
        Assert.Equal(3, methods.Values.Sum());
        Assert.Equal(method == 0 ? 3 : 1, methods[method]);
        using var archive = ArchiveEngine.Open(path);
        Assert.False(archive.MissingBhChecksums);
        string dest = ArchiveEngine.Extract(archive, null, root.FullName, preserveTree: true);
        Assert.True(Directory.Exists(Path.Combine(dest, "文档", "empty")));
        Assert.Equal(SmallInput(), File.ReadAllBytes(Path.Combine(dest, "文档", "hello.txt")));
        Assert.Equal([0xff], File.ReadAllBytes(Path.Combine(dest, "文档", "tiny")));
        Assert.Empty(File.ReadAllBytes(Path.Combine(dest, "文档", "zero")));
        Assert.Throws<IOException>(() => ArchiveEngine.Create(path, [folder], ArchiveKind.Bh, level));
    }

    [Fact]
    public void BhCreationRejectsPasswordAndOversizedNamesWithoutPublishing()
    {
        var input = Path.Combine(root.FullName, new string('文', 87));
        var dest = Path.Combine(root.FullName, "invalid.bh");
        File.WriteAllBytes(input, [42]);
        Assert.Throws<ArgumentException>(() => ArchiveEngine.Create(dest, [input], ArchiveKind.Bh, PackingLevel.Normal, "sample"));
        Assert.Throws<IOException>(() => ArchiveEngine.Create(dest, [input], ArchiveKind.Bh, PackingLevel.Normal));
        Assert.Equal([input], Directory.GetFileSystemEntries(root.FullName));
    }

    [Fact]
    public void RepairRecoversOnlyCheckedRecordsAndStopsAtTruncation()
    {
        string path = Path.Combine(root.FullName, "broken.bh");
        string dest = Path.Combine(root.FullName, "kept.zip");
        var bad = Record("bad"u8.ToArray());
        bad[23] ^= 1;
        byte[] data = [.. Record("one"u8.ToArray()), .. bad, .. Record("unknown"u8.ToArray(), 99),
            .. Record("two"u8.ToArray(), 8), .. Record("cut"u8.ToArray())[..^2]];
        File.WriteAllBytes(path, data);
        Assert.Throws<InvalidDataException>(() => ArchiveEngine.Open(path));
        var preview = ArchiveEngine.TestRepair(path);
        Assert.False(File.Exists(dest));
        var result = ArchiveEngine.RepairToZip(path, dest);
        Assert.Equal(preview, (result.Recovered, result.Skipped));
        Assert.Equal((2, 3), (result.Recovered, result.Skipped));
        Assert.Equal(data, File.ReadAllBytes(path));
        using var archive = ArchiveEngine.Open(dest);
        Assert.Equal(["one", "two"], archive.Items.Select(item => item.Path));
        foreach (var item in archive.Items) Assert.Equal("123456789"u8.ToArray(), ArchiveEngine.Preview(archive, item.Id));
        Assert.Throws<IOException>(() => ArchiveEngine.RepairToZip(path, dest));
    }

    [Fact]
    public void ZeroChecksumIsNotAGeneralExemption()
    {
        var path = Path.Combine(root.FullName, "not-filzip.bh");
        var data = Record("name.txt"u8.ToArray(), 8);
        Array.Clear(data, 23, 4);
        File.WriteAllBytes(path, data);
        Assert.Throws<InvalidDataException>(() => ArchiveEngine.Open(path));
        data[9] = 1;
        Array.Resize(ref data, data.Length + 1);
        data[15] = 12;
        File.WriteAllBytes(path, data);
        Assert.Throws<PasswordRequiredException>(() => ArchiveEngine.Open(path));
        var dest = Path.Combine(root.FullName, "bad.zip");
        Assert.Throws<InvalidDataException>(() => ArchiveEngine.RepairToZip(path, dest));
        Assert.False(File.Exists(dest));
    }
}

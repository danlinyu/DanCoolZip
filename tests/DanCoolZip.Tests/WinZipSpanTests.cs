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
    [Fact]
    public void WritesDirectoryAcrossVolumes()
    {
        string input = Path.Combine(root.FullName, "input");
        Directory.CreateDirectory(input);
        var files = new List<string>();
        for (int i = 0; i < 1000; i++)
        {
            string path = Path.Combine(input, $"{i:D4}-{new string('x', 90)}.txt");
            File.WriteAllText(path, "sample");
            files.Add(path);
        }
        string zip = Path.Combine(root.FullName, "many.zip");
        ArchiveEngine.CreateSpannedZip(zip, files, PackingLevel.Store, 65536);
        byte[] last = File.ReadAllBytes(zip);
        int end = last.Length - 22;
        int finalDisk = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(last.AsSpan(end + 4));
        int directoryDisk = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(last.AsSpan(end + 6));
        Assert.True(directoryDisk < finalDisk);
        using var archive = ArchiveEngine.Open(zip);
        Assert.Equal(1000, archive.Items.Count);
        ArchiveEngine.Test(archive);
    }

    [Fact]
    public void ReadsLegacyNamesWhenDirectorySpansDisks()
    {
        using var data = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(data, System.IO.Compression.ZipArchiveMode.Create, true, ZipNames.EncodingFor(1252)))
        {
            foreach (string name in new[] { "résumé.txt", "café.txt" })
            {
                using var entry = zip.CreateEntry(name).Open();
                entry.Write("data"u8);
            }
        }
        byte[] bytes = data.ToArray();
        int end = bytes.Length - 22;
        int central = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(end + 16));
        int split = central;
        for (int i = 0; i < 2; i++)
        {
            var header = bytes.AsSpan(split);
            uint local = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(header[42..]);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(header[42..], local + 4);
            split += 46 + System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(header[28..]) +
                System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(header[30..]) +
                System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(header[32..]);
            if (i == 0) central = split;
        }
        int start = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(end + 16));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(end + 4), 1);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(end + 8), 1);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(end + 16), (uint)start + 4);
        string path = Path.Combine(root.FullName, "legacy.zip");
        File.WriteAllBytes(Path.ChangeExtension(path, ".z01"), [0x50, 0x4b, 7, 8, .. bytes[..central]]);
        File.WriteAllBytes(path, bytes[central..]);
        using var archive = ArchiveEngine.Open(path, codePage: 1252);
        Assert.Equal(new[] { "résumé.txt", "café.txt" }, archive.Items.Select(x => x.Path));
        Assert.All(archive.Items, item => Assert.Equal("data"u8.ToArray(), ArchiveEngine.Preview(archive, item.Id)));
        File.Delete(Path.ChangeExtension(path, ".z01"));
        Assert.ThrowsAny<Exception>(() => ArchiveEngine.Open(path, codePage: 1252));
    }

}

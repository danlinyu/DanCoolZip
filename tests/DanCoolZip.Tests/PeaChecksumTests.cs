using System.Buffers.Binary;
using System.Security.Cryptography;
using DanCoolZip.Core;
using Xunit;

namespace DanCoolZip.Tests;

public sealed class PeaChecksumTests
{
    // PeaZip 11.5.0 created /tests/known.dat with content "abc", time 2024-01-01 UTC,
    // no stream or item tag, and the following independent volume tags.
    [Theory]
    [InlineData(25, "9FFABC09198023D7126D2F90956F99CCE399C23FB6E8D51DB07DBB436F0E142FB0E391CB0E63BC94ADEB8DB9EC3A7613448CE546AD916CF2BB90616ADBB7BB94")]
    [InlineData(24, "8805803A05046B541970046741901DD32272974E0F59E0965EFEE2A5EDDC4E61")]
    [InlineData(3, "62A3C193CD48C764")]
    [InlineData(17, "FD3180084DCD18128801EB21C2639DCFC856E25E")]
    [InlineData(22, "57449B92353DD37DAF5A87CB123F8387ECB2F4054FB69DC6AF3B0C532B48BEBD")]
    [InlineData(23, "B4E2D8B42FB58EA7530A3B7111AEBB77265FC11AF047A4A4F670F75A7607D51315DC955DEF64183333FA0FAF65ECAFE65E478E6B84BEB02C98875D0F85E8BADF")]
    [InlineData(21, "AD6168C3403772548817A3F102B9C8410AA52DF4005103AD4C8FB64B123A98EA1D51AC5F37334B76578963DCC7E8BB38A4186F9E9931922D0571D103203ABD18")]
    public void VerifiesPeaZipVolumeTags(int algorithm, string expected)
    {
        using var file = new MemoryStream();
        using var writer = new BinaryWriter(file);
        writer.Write(new byte[] { 0xEA, 1, 6, (byte)algorithm, 0, 0x33, 0x30, 1, 0x21, 0 });
        writer.Write("\0\0POD\0"u8);
        writer.Write(0);
        writer.Write((ushort)16);
        writer.Write("/tests/known.dat"u8);
        writer.Write(1704067200);
        writer.Write(32);
        writer.Write(3L);
        writer.Write("abc\0\0EOA\0"u8);
        writer.Write(Convert.FromHexString(expected));
        string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.pea");
        try
        {
            var bytes = file.ToArray();
            File.WriteAllBytes(path, bytes);
            using (var archive = ArchiveEngine.Open(path))
                Assert.Equal("abc"u8.ToArray(), ArchiveEngine.Preview(archive, Assert.Single(archive.Items).Id));
            bytes[^1] ^= 1;
            File.WriteAllBytes(path, bytes);
            Assert.Throws<InvalidDataException>(() => ArchiveEngine.Open(path));
        }
        finally { File.Delete(path); }
    }

    private static byte[] Tag(int algorithm, byte[] bytes)
    {
        if (algorithm == 1)
        {
            long a = 1, b = 0;
            foreach (byte value in bytes) { a += value; b += a; }
            byte[] result = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(result, (uint)((b % 65521 << 16) | (a % 65521)));
            return result;
        }
        return algorithm switch
        {
            16 => MD5.HashData(bytes),
            18 => SHA1.HashData(bytes),
            _ => throw new ArgumentOutOfRangeException(nameof(algorithm))
        };
    }

    [Theory]
    [InlineData(1)]
    [InlineData(16)]
    [InlineData(18)]
    public void ReadsAndChecksEachIntegrityLevel(int algorithm)
    {
        Assert.Equal("27014D02", Convert.ToHexString(Tag(1, "abc"u8.ToArray())));
        using var file = new MemoryStream();
        using var writer = new BinaryWriter(file);
        writer.Write(new byte[] { 0xEA, 1, 6, (byte)algorithm, 0, 0x33, 0x30, 1, 0x21, 0 });
        writer.Write("\0\0POD\0"u8);
        writer.Write(new byte[] { 0, 0, (byte)algorithm, (byte)algorithm });
        int itemTag = 0;
        foreach (byte name in new byte[] { (byte)'a', (byte)'b' })
        {
            int start = (int)file.Position;
            writer.Write((ushort)1); writer.Write(name); writer.Write(0); writer.Write(32); writer.Write(3L); writer.Write("abc"u8);
            itemTag = (int)file.Position;
            writer.Write(Tag(algorithm, file.ToArray()[start..]));
        }
        writer.Write("\0\0EOA\0"u8);
        int streamTag = (int)file.Position;
        writer.Write(Tag(algorithm, file.ToArray()));
        int volumeTag = (int)file.Position;
        writer.Write(Tag(algorithm, file.ToArray()));
        byte[] original = file.ToArray();
        string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.pea");
        try
        {
            File.WriteAllBytes(path, original);
            using (var archive = ArchiveEngine.Open(path))
            {
                Assert.Equal(2, archive.Items.Count);
                foreach (var item in archive.Items)
                    Assert.Equal("abc"u8.ToArray(), ArchiveEngine.Preview(archive, item.Id));
            }
            foreach (int index in new[] { itemTag, streamTag, volumeTag })
            {
                byte[] corrupt = (byte[])original.Clone();
                corrupt[index] ^= 1;
                File.WriteAllBytes(path, corrupt);
                Assert.Throws<InvalidDataException>(() => ArchiveEngine.Open(path));
            }
        }
        finally { File.Delete(path); }
    }
}

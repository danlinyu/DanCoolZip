using System.Buffers.Binary;
using System.Security.Cryptography;
using DanCoolZip.Core;
using Xunit;

namespace DanCoolZip.Tests;

public class ProtectedImageTests
{
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void PasswordUnlocksIszAndExportsExactlyTheOriginalIso(int mode)
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            string FileInRoot(string name) => Path.Combine(temp.FullName, name);
            var text = FileInRoot("readme.txt");
            File.WriteAllText(text, "Original file");
            var original = FileInRoot("original.iso");
            ArchiveEngine.Create(original, [text], ArchiveKind.Iso, PackingLevel.Normal);
            byte[] image = File.ReadAllBytes(original);
            var path = FileInRoot("sample.isz");
            byte[] protectedBytes = StoredIsz(image, mode);
            File.WriteAllBytes(path, protectedBytes);
            Assert.Throws<PasswordRequiredException>(() => ArchiveEngine.Open(path));
            Assert.Throws<PasswordRequiredException>(() => ArchiveEngine.Open(path, "incorrect"));
            using var opened = ArchiveEngine.Open(path, "test");
            var member = Assert.Single(opened.Items, x => !x.IsFolder);
            Assert.True(member.Encrypted);
            Assert.Equal(File.ReadAllBytes(text), ArchiveEngine.Preview(opened, member.Id, "test"));
            string target = FileInRoot("copy.iso");
            Assert.Throws<OperationCanceledException>(() => ArchiveEngine.SaveDiscImage(opened, target, token: new(true)));
            Assert.False(File.Exists(target));
            ArchiveEngine.SaveDiscImage(opened, target);
            Assert.Throws<IOException>(() => ArchiveEngine.SaveDiscImage(opened, target));
            Assert.Equal(image, File.ReadAllBytes(target));
            Assert.Equal(protectedBytes, File.ReadAllBytes(path));
        }
        finally { temp.Delete(true); }
    }

    // One stored chunk. The table begins at byte 64 and the data at byte 68.
    private static byte[] StoredIsz(byte[] image, int mode)
    {
        byte[] header = new byte[68];
        "IsZ!"u8.CopyTo(header);
        header[4] = 64;
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), 2048);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(12), image.Length / 2048);
        header[16] = (byte)mode;
        header[25] = 1;
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(29), image.Length);
        header[33] = 4;
        header[35] = 64;
        header[43] = 68;
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(64), image.Length | (1 << 30));
        for (int i = 0; i < 4; i++) header[64 + i] ^= (byte)~header[i];
        using var aes = Aes.Create();
        byte[] key = new byte[mode * 8];
        "test"u8.CopyTo(key);
        aes.Key = key;
        return [.. header, .. aes.EncryptEcb(image, PaddingMode.None)];
    }
}

using System.Buffers.Binary;
using System.Reflection;
using System.IO.Compression;
using System.IO.Hashing;
using DanCoolZip.Core;
using Xunit;

namespace DanCoolZip.Tests;

public class DiscVariantTests
{
    [Theory]
    [InlineData(64, 68, true)]
    [InlineData(64, 67, true)]
    [InlineData(64, 66, false)]
    public void IszTableMayHavePaddingButCannotOverlapData(int table, int data, bool valid)
    {
        string source = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".isz");
        string dest = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".iso");
        byte[] image = new byte[18 * 2048];
        new Random(42).NextBytes(image);
        byte[] header = new byte[64];
        "IsZ!"u8.CopyTo(header);
        header[4] = 64;
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), 2048);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(12), 18);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(25), 1);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(29), 65536);
        header[33] = 3;
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(35), table);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(43), data);
        uint entry = (1u << 22) | (uint)image.Length;
        byte[] pointer = new byte[3];
        for (int i = 0; i < pointer.Length; i++)
            pointer[i] = (byte)((entry >> (8 * i)) ^ (255 - header[i]));
        try
        {
            using (var file = File.Create(source))
            {
                file.Write(header);
                file.Write(pointer);
                while (file.Position < data) file.WriteByte(0);
                file.Write(image);
            }
            void Expand()
            {
                var method = typeof(ArchiveEngine).GetMethod("ExpandDisc", BindingFlags.NonPublic | BindingFlags.Static)!;
                try { method.Invoke(null, [source, dest, false, CancellationToken.None]); }
                catch (TargetInvocationException e) { throw e.InnerException!; }
            }
            if (valid)
            {
                Expand();
                Assert.Equal(image, File.ReadAllBytes(dest));
            }
            else Assert.Throws<InvalidDataException>(Expand);
        }
        finally
        {
            if (File.Exists(source)) File.Delete(source);
            if (File.Exists(dest)) File.Delete(dest);
        }
    }
    [Theory]
    [InlineData("valid")]
    [InlineData("missing")]
    [InlineData("swapped")]
    [InlineData("corrupt")]
    [InlineData("trailing")]
    public void SplitDaaValidatesAllVolumes(string variation)
    {
        string dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        try
        {
            byte[] image = new byte[18 * 2048];
            new Random(71).NextBytes(image);
            using var packed = new MemoryStream();
            using (var deflate = new DeflateStream(packed, CompressionLevel.Optimal, true)) deflate.Write(image);
            byte[] data = packed.ToArray();
            int firstLength = data.Length / 3, secondLength = data.Length / 3;
            byte[] header = new byte[76];
            "DAA\0"u8.CopyTo(header);
            void Set(byte[] b, int offset, int value) => BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(offset), value);
            Set(header, 16, 88); Set(header, 20, 0x100); Set(header, 24, 91);
            Set(header, 36, 65536); Set(header, 40, image.Length);
            Set(header, 48, 91 + data.Length + 200);
            Set(header, 72, unchecked((int)Crc32.HashToUInt32(header.AsSpan(0, 72))));
            byte[] descriptor = new byte[12]; Set(descriptor, 0, 1); Set(descriptor, 4, 12); Set(descriptor, 8, 3);
            byte[] pointer = [(byte)(data.Length >> 16), (byte)data.Length, (byte)(data.Length >> 8)];
            string part1 = Path.Combine(dir, "image.part01.daa");
            string part2 = Path.Combine(dir, "image.part02.daa");
            string part3 = Path.Combine(dir, "image.part03.daa");
            using (var f = File.Create(part1)) { f.Write(header); f.Write(descriptor); f.Write(pointer); f.Write(data, 0, firstLength); }
            void Part(string path, int ordinal, int offset, int length)
            {
                byte[] h = new byte[100]; "DAA VOL\0"u8.CopyTo(h);
                Set(h, 16, 100); Set(h, 36, unchecked((int)Crc32.HashToUInt32(h.AsSpan(0, 36))));
                Set(h, 40, 1); Set(h, 44, 60); Set(h, 48, ordinal); Set(h, 52, ordinal - 1);
                using var f = File.Create(path); f.Write(h); f.Write(data, offset, length);
            }
            Part(part2, 2, firstLength, secondLength);
            Part(part3, 3, firstLength + secondLength, data.Length - firstLength - secondLength);
            if (variation == "missing") File.Delete(part3);
            if (variation == "swapped") { byte[] b = File.ReadAllBytes(part2); File.Copy(part3, part2, true); File.WriteAllBytes(part3, b); }
            if (variation == "corrupt") { byte[] b = File.ReadAllBytes(part2); b[0] = 0; File.WriteAllBytes(part2, b); }
            if (variation == "trailing") using (var f = File.OpenWrite(part3)) { f.Position = f.Length; f.WriteByte(0); }
            string output = Path.Combine(dir, "out.iso");
            void Expand()
            {
                var method = typeof(ArchiveEngine).GetMethod("ExpandDisc", BindingFlags.NonPublic | BindingFlags.Static)!;
                try { method.Invoke(null, [part1, output, true, CancellationToken.None]); }
                catch (TargetInvocationException e) { throw e.InnerException!; }
            }
            if (variation == "valid") { Expand(); Assert.Equal(image, File.ReadAllBytes(output)); }
            else if (variation == "missing") Assert.Throws<FileNotFoundException>(Expand);
            else Assert.Throws<InvalidDataException>(Expand);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("missing")]
    [InlineData("wrong-serial")]
    [InlineData("wrong-number")]
    [InlineData("wrong-range")]
    [InlineData("truncated")]
    public void SplitIszValidatesSegments(string variation)
    {
        string dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        try
        {
            byte[] image = new byte[18 * 2048]; new Random(100).NextBytes(image);
            const int firstData = 20000, dataOffset = 140, tableOffset = 136;
            int left = image.Length - firstData;
            byte[] header = new byte[64]; "IsZ!"u8.CopyTo(header); header[4] = 64; header[5] = 1;
            void Set(byte[] b, int p, int value) => BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(p), value);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), 2048);
            Set(header, 6, 123456); Set(header, 12, 18); Set(header, 17, 1000000);
            Set(header, 25, 1); Set(header, 29, 65536); header[33] = 3;
            Set(header, 35, tableOffset); Set(header, 39, 64); Set(header, 43, dataOffset);
            byte[] entries = new byte[72];
            Set(entries, 0, dataOffset + firstData); Set(entries, 8, 1); Set(entries, 16, dataOffset); Set(entries, 20, left);
            Set(entries, 24, 64 + left); Set(entries, 32, 0); Set(entries, 36, variation == "wrong-range" ? 0 : 1);
            Set(entries, 40, 64 + left);
            for (int j = 0; j < entries.Length; j++) entries[j] ^= (byte)(255 - header[j % 4]);
            uint value = (1u << 22) | (uint)image.Length;
            byte[] pointer = new byte[3];
            for (int j = 0; j < 3; j++) pointer[j] = (byte)((value >> (8 * j)) ^ (255 - header[j]));
            string source = Path.Combine(dir, "image.isz"), second = Path.Combine(dir, "image.i01");
            using (var file = File.Create(source))
            { file.Write(header); file.Write(entries); file.Write(pointer); file.WriteByte(0); file.Write(image, 0, firstData); }
            header[34] = variation == "wrong-number" ? (byte)2 : (byte)1;
            if (variation == "wrong-serial") header[6] ^= 1;
            if (variation != "missing") using (var file = File.Create(second))
            { file.Write(header); file.Write(image, firstData, variation == "truncated" ? left - 1 : left); }
            string dest = Path.Combine(dir, "out.iso");
            void Expand()
            {
                var method = typeof(ArchiveEngine).GetMethod("ExpandDisc", BindingFlags.NonPublic | BindingFlags.Static)!;
                try { method.Invoke(null, [source, dest, false, CancellationToken.None]); }
                catch (TargetInvocationException e) { throw e.InnerException!; }
            }
            if (variation == "valid") { Expand(); Assert.Equal(image, File.ReadAllBytes(dest)); }
            else if (variation == "missing") Assert.Throws<FileNotFoundException>(Expand);
            else Assert.Throws<InvalidDataException>(Expand);
        }
        finally { Directory.Delete(dir, true); }
    }

}

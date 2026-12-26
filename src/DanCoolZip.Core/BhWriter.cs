using System.IO.Compression;
using System.IO.Hashing;
using System.Text;
using SharpCompress.Compressors.BZip2;

namespace DanCoolZip.Core;

public static partial class ArchiveEngine
{
    private static void WriteBh(string path, List<CreationEntry> entries, PackingLevel level,
        IProgress<ArchiveProgress>? progress, CancellationToken token)
    {
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var writer = new BinaryWriter(output);
        byte[] buffer = new byte[131072];
        var utf8 = new UTF8Encoding(false, true);
        for (int index = 0; index < entries.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var entry = entries[index];
            progress?.Report(new(entry.RelativePath, (int)(index * 100L / entries.Count)));
            var relative = entry.RelativePath.Replace('\\', '/');
            var name = utf8.GetBytes(relative + (entry.IsDirectory ? "/" : ""));
            if (SafeName(relative) != relative || name.Length > 258)
                throw new IOException("BH paths must fit in 258 UTF-8 bytes.");

            long record = output.Position;
            long data = record + 37 + name.Length;
            output.Position = data;
            byte method = 0;
            uint size = 0, crc = 0;
            if (!entry.IsDirectory)
            {
                using var source = File.OpenRead(entry.Source);
                if (source.Length > uint.MaxValue) throw new IOException("BH files must be smaller than 4 GiB.");
                size = (uint)source.Length;
                var hash = new Crc32();
                if (size > 0 && level != PackingLevel.Store)
                {
                    method = level == PackingLevel.Maximum ? (byte)12 : (byte)8;
                    using Stream encoder = method == 12
                        ? BZip2Stream.Create(new LimitedStream(output, long.MaxValue, token), SharpCompress.Compressors.CompressionMode.Compress, false)
                        : new DeflateStream(output, level == PackingLevel.Fast ? CompressionLevel.Fastest : CompressionLevel.Optimal, true);
                    Copy(encoder);
                }
                if (method == 0 || output.Position - data >= size)
                {
                    if (method != 0)
                    {
                        method = 0;
                        source.Position = 0;
                        output.SetLength(data);
                        output.Position = data;
                        hash.Reset();
                    }
                    Copy(output);
                }
                crc = hash.GetCurrentHashAsUInt32();

                void Copy(Stream target)
                {
                    int n;
                    while ((n = source.Read(buffer)) > 0)
                    {
                        token.ThrowIfCancellationRequested();
                        hash.Append(buffer.AsSpan(0, n));
                        target.Write(buffer, 0, n);
                    }
                    if (source.Position != size) throw new IOException("A file changed during compression.");
                }
            }
            long end = output.Position;
            output.Position = record;
            var date = entry.LastWriteTimeUtc.ToLocalTime();
            if (date.Year < 1980) date = new DateTime(1980, 1, 1);
            if (date.Year > 2107) date = new DateTime(2107, 12, 31);
            writer.Write("BH\x05\x07"u8);
            writer.Write((ushort)(37 + name.Length));
            writer.Write(0x25); // PACL 9 uses version 0x25 and zero reserved bytes and flags.
            writer.Write(method);
            writer.Write((ushort)(date.Hour << 11 | date.Minute << 5 | date.Second / 2));
            writer.Write((ushort)((date.Year - 1980) << 9 | date.Month << 5 | date.Day));
            writer.Write(checked((uint)(end - data)));
            writer.Write(size);
            writer.Write(crc);
            writer.Write((ushort)(entry.IsDirectory ? FileAttributes.Directory : FileAttributes.Archive));
            writer.Write(0);
            writer.Write((ushort)name.Length);
            writer.Write((ushort)0);
            writer.Write(name);
            output.Position = end;
        }
    }
}

using System.IO.Compression;
using System.IO.Hashing;
using System.Text;

namespace DanCoolZip.Core;

public static partial class ArchiveEngine
{
    private const int FastBlockSize = 512 * 1024;
    // At most 32 workers, with one input and one output block each, plus codec buffers.
    private const int FastWorkerLimit = 32;
    private const long FastClassicLimit = 0x7fff0000;

    private static CompressionLevel FastLevel(FileStream file, byte[] buffer)
    {
        if (file.Length < 4L * buffer.Length) return CompressionLevel.Fastest;
        // A file's header may be unusually repetitive or already compressed.
        int part = buffer.Length / 3;
        file.ReadExactly(buffer.AsSpan(0, part));
        file.Position = (file.Length - part) / 2;
        file.ReadExactly(buffer.AsSpan(part, part));
        file.Position = file.Length - (buffer.Length - 2 * part);
        file.ReadExactly(buffer.AsSpan(2 * part));
        file.Position = 0;
        using var sample = new MemoryStream();
        using (var stream = new DeflateStream(sample, CompressionLevel.Fastest, true)) stream.Write(buffer);
        return sample.Length >= buffer.Length ? CompressionLevel.NoCompression : CompressionLevel.Fastest;
    }

    private sealed record FastItem(CreationEntry Entry, byte[] Name, long Size);
    private sealed record FastResult(FastItem Item, byte[] Data, ushort Method, uint Crc);
    private sealed record FastCentral(FastItem Item, ushort Method, uint Crc, uint Compressed, uint Offset, ushort Time, ushort Date);

    private static void FastZip(string path, List<CreationEntry> entries, IProgress<ArchiveProgress>? progress, CancellationToken token, int? threads = null)
    {
        int workers = Math.Clamp(threads ?? Environment.ProcessorCount, 1, FastWorkerLimit);
        var items = new List<FastItem>(entries.Count);
        long bound = 22;
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            var name = Encoding.UTF8.GetBytes(entry.RelativePath.Replace('\\', '/') + (entry.IsDirectory ? "/" : ""));
            long size = entry.IsDirectory ? 0 : new FileInfo(entry.Source).Length;
            // Allow for DEFLATE expansion, headers, and central directory, without overflow.
            if (name.Length > ushort.MaxValue || size > FastClassicLimit || bound > FastClassicLimit - Math.Min(FastClassicLimit, size * 2 + 256L + name.Length * 2L))
            {
                FastZipStreaming(path, entries, progress, token);
                return;
            }
            bound += size * 2 + 256L + name.Length * 2L;
            items.Add(new(entry, name, size));
        }
        if (entries.Count >= ushort.MaxValue || bound > FastClassicLimit)
        {
            FastZipStreaming(path, entries, progress, token);
            return;
        }

        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 131072);
        using var writer = new BinaryWriter(output, Encoding.UTF8, true);
        var central = new List<FastCentral>(items.Count);
        int index = 0;
        while (index < items.Count)
        {
            token.ThrowIfCancellationRequested();
            var item = items[index];
            if (!item.Entry.IsDirectory && item.Size > FastBlockSize)
            {
                WriteLargeFast(writer, central, item, workers, token);
                index++;
                progress?.Report(new(item.Entry.RelativePath, index * 100 / items.Count));
                continue;
            }
            int count = 0;
            while (index + count < items.Count && count < workers && items[index + count].Size <= FastBlockSize) count++;
            var results = new FastResult[count];
            Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = workers, CancellationToken = token }, i =>
                results[i] = PrepareSmallFast(items[index + i], token));
            foreach (var result in results)
            {
                token.ThrowIfCancellationRequested();
                WritePreparedFast(writer, central, result);
                index++;
                progress?.Report(new(result.Item.Entry.RelativePath, index * 100 / items.Count));
            }
        }
        uint centralStart = checked((uint)output.Position);
        foreach (var entry in central) WriteCentralFast(writer, entry);
        uint centralSize = checked((uint)(output.Position - centralStart));
        writer.Write(0x06054b50u); writer.Write((ushort)0); writer.Write((ushort)0);
        writer.Write((ushort)central.Count); writer.Write((ushort)central.Count);
        writer.Write(centralSize); writer.Write(centralStart); writer.Write((ushort)0);
    }

    private static FastResult PrepareSmallFast(FastItem item, CancellationToken token)
    {
        if (item.Entry.IsDirectory) return new(item, [], 0, 0);
        token.ThrowIfCancellationRequested();
        using var source = new FileStream(item.Entry.Source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (source.Length != item.Size) throw ChangedFast(item);
        var bytes = new byte[(int)item.Size];
        source.ReadExactly(bytes);
        CheckFast(item, source);
        token.ThrowIfCancellationRequested();
        uint crc = Crc32.HashToUInt32(bytes);
        using var compressed = new MemoryStream();
        using (var deflate = new DeflateStream(compressed, CompressionLevel.Fastest, true)) deflate.Write(bytes);
        return compressed.Length < bytes.Length
            ? new(item, compressed.ToArray(), 8, crc)
            : new(item, bytes, 0, crc);
    }

    private static byte[] CompressFastBlock(byte[] bytes, bool final)
    {
        using var output = new MemoryStream(bytes.Length + 1024);
        byte[] result;
        using (var stream = new DeflateStream(output, CompressionLevel.Fastest, true))
        {
            stream.Write(bytes);
            if (!final)
            {
                stream.Flush();
                result = output.ToArray();
                if (!result.AsSpan().EndsWith(new byte[] { 0, 0, 255, 255 }))
                    throw new InvalidDataException("DEFLATE sync flush marker missing.");
                return result;
            }
        }
        return output.ToArray();
    }

    private static void WriteLargeFast(BinaryWriter writer, List<FastCentral> central, FastItem item, int workers, CancellationToken token)
    {
        using var source = new FileStream(item.Entry.Source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 131072);
        if (source.Length != item.Size) throw ChangedFast(item);
        ushort method = FastLevel(source, new byte[65536]) == CompressionLevel.NoCompression ? (ushort)0 : (ushort)8;
        var (offset, time, date) = WriteLocalFast(writer, item, method);
        long start = writer.BaseStream.Position;
        var crc = new Crc32();
        long remaining = item.Size;
        while (remaining > 0)
        {
            token.ThrowIfCancellationRequested();
            int n = (int)Math.Min(workers, (remaining + FastBlockSize - 1) / FastBlockSize);
            var input = new byte[n][];
            var last = new bool[n];
            for (int i = 0; i < n; i++)
            {
                token.ThrowIfCancellationRequested();
                input[i] = new byte[(int)Math.Min(FastBlockSize, remaining)];
                source.ReadExactly(input[i]);
                crc.Append(input[i]);
                remaining -= input[i].Length;
                last[i] = remaining == 0;
            }
            if (method == 8)
                Parallel.For(0, n, new ParallelOptions { MaxDegreeOfParallelism = workers, CancellationToken = token }, i => input[i] = CompressFastBlock(input[i], last[i]));
            foreach (var block in input) { token.ThrowIfCancellationRequested(); writer.Write(block); }
        }
        CheckFast(item, source);
        uint compressed = checked((uint)(writer.BaseStream.Position - start));
        FinishLocalFast(writer, central, item, method, crc.GetCurrentHashAsUInt32(), compressed, offset, time, date);
    }

    private static void WritePreparedFast(BinaryWriter writer, List<FastCentral> central, FastResult result)
    {
        var (offset, time, date) = WriteLocalFast(writer, result.Item, result.Method);
        writer.Write(result.Data);
        FinishLocalFast(writer, central, result.Item, result.Method, result.Crc, (uint)result.Data.Length, offset, time, date);
    }

    private static (uint Offset, ushort Time, ushort Date) WriteLocalFast(BinaryWriter writer, FastItem item, ushort method)
    {
        var stamp = item.Entry.LastWriteTimeUtc.ToLocalTime();
        if (stamp.Year < 1980 || stamp.Year > 2107) stamp = new DateTime(1980, 1, 1);
        ushort time = (ushort)((stamp.Hour << 11) | (stamp.Minute << 5) | (stamp.Second / 2));
        ushort date = (ushort)(((stamp.Year - 1980) << 9) | (stamp.Month << 5) | stamp.Day);
        uint offset = checked((uint)writer.BaseStream.Position);
        writer.Write(0x04034b50u); writer.Write((ushort)20); writer.Write((ushort)0x800); writer.Write(method);
        writer.Write(time); writer.Write(date); writer.Write(0u); writer.Write(0u); writer.Write(0u);
        writer.Write((ushort)item.Name.Length); writer.Write((ushort)0); writer.Write(item.Name);
        return (offset, time, date);
    }

    private static void FinishLocalFast(BinaryWriter writer, List<FastCentral> central, FastItem item, ushort method, uint crc, uint compressed, uint offset, ushort time, ushort date)
    {
        long end = writer.BaseStream.Position;
        writer.BaseStream.Position = offset + 14;
        writer.Write(crc); writer.Write(compressed); writer.Write(checked((uint)item.Size));
        writer.BaseStream.Position = end;
        central.Add(new(item, method, crc, compressed, offset, time, date));
    }

    private static void WriteCentralFast(BinaryWriter writer, FastCentral e)
    {
        writer.Write(0x02014b50u); writer.Write((ushort)20); writer.Write((ushort)20); writer.Write((ushort)0x800); writer.Write(e.Method);
        writer.Write(e.Time); writer.Write(e.Date); writer.Write(e.Crc); writer.Write(e.Compressed); writer.Write(checked((uint)e.Item.Size));
        writer.Write((ushort)e.Item.Name.Length); writer.Write((ushort)0); writer.Write((ushort)0); writer.Write((ushort)0); writer.Write((ushort)0);
        writer.Write(e.Item.Entry.IsDirectory ? 0x10u : 0u); writer.Write(e.Offset); writer.Write(e.Item.Name);
    }

    private static IOException ChangedFast(FastItem item) => new($"Input changed while creating the archive: {item.Entry.RelativePath}");
    private static void CheckFast(FastItem item, FileStream source)
    {
        if (source.Length != item.Size || File.GetLastWriteTimeUtc(item.Entry.Source) != item.Entry.LastWriteTimeUtc) throw ChangedFast(item);
    }

    private static void FastZipStreaming(string path, List<CreationEntry> entries, IProgress<ArchiveProgress>? progress, CancellationToken token)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        using var zip = new ZipArchive(file, ZipArchiveMode.Create, false, Encoding.UTF8);
        var buffer = new byte[65536];
        int completed = 0;
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            var name = entry.RelativePath.Replace('\\', '/');
            using var source = entry.IsDirectory ? null : new FileStream(entry.Source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            long size = source?.Length ?? 0;
            var member = source == null ? zip.CreateEntry(name + "/") : zip.CreateEntry(name, FastLevel(source, buffer));
            var stamp = entry.LastWriteTimeUtc.ToLocalTime();
            if (stamp.Year is >= 1980 and <= 2107) member.LastWriteTime = stamp;
            if (source != null)
            {
                using var output = member.Open();
                while (source.Position < size)
                {
                    token.ThrowIfCancellationRequested();
                    int count = (int)Math.Min(size - source.Position, buffer.Length);
                    source.ReadExactly(buffer, 0, count);
                    output.Write(buffer, 0, count);
                }
                if (source.Length != size || File.GetLastWriteTimeUtc(entry.Source) != entry.LastWriteTimeUtc)
                    throw new IOException($"Input changed while creating the archive: {name}");
            }
            progress?.Report(new(name, ++completed * 100 / entries.Count));
        }
    }
}

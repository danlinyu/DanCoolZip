using System.IO.Hashing;
using System.Text;
using SharpSevenZip;

namespace DanCoolZip.Core;

public static partial class ArchiveEngine
{
    private static void CreateSpecial(string destination, IReadOnlyList<string> inputs, ArchiveKind kind,
        PackingLevel level, string? password, IProgress<ArchiveProgress>? progress, CancellationToken token, int? threads, bool? solid)
    {
        token.ThrowIfCancellationRequested();
        if (threads is < 1 or > 64) throw new ArgumentOutOfRangeException(nameof(threads));
        if (inputs.Count == 0) throw new ArgumentException("Select files or folders first.");
        if (kind != ArchiveKind.Sfx && !string.IsNullOrEmpty(password))
            throw new ArgumentException("Choose ZIP or 7z for password protection.");
        destination = Path.GetFullPath(destination);
        if (Path.Exists(destination)) throw new IOException("Destination already exists.");
        string stage = Path.Combine(Path.GetDirectoryName(destination)!, ".dancoolzip-" + Guid.NewGuid().ToString("N"));
        string temp = stage + Path.GetExtension(destination);
        string payload = stage + ".data";
        try
        {
            if (kind == ArchiveKind.Sfx)
            {
                Create(payload, inputs, ArchiveKind.SevenZip, level, password, progress, token, threads, solid);
                token.ThrowIfCancellationRequested();
                // Only the plain extraction dialog. No installation or post-extraction commands.
                new SharpSevenZipSfx(SfxModule.Simple).MakeSfx(payload, temp);
            }
            else if (kind == ArchiveKind.Lzh) WriteLzh(temp, inputs, level, progress, token);
            else WriteZipX(temp, payload, inputs, level, progress, token, threads);
            using (var check = Open(temp, password, token)) Test(check, password, token: token);
            token.ThrowIfCancellationRequested();
            File.Move(temp, destination, false);
            progress?.Report(new("Archive created", 100));
        }
        finally
        {
            File.Delete(temp);
            File.Delete(payload);
        }
    }

    private sealed record ZipXEntry(byte[] Name, bool Directory, uint Stamp, uint Crc, uint Size, uint Packed, uint Offset)
    {
        public void Write(BinaryWriter writer, bool central)
        {
            writer.Write(central ? 0x02014b50 : 0x04034b50);
            if (central) writer.Write((ushort)63);
            writer.Write((ushort)63);
            writer.Write((ushort)0x800);
            writer.Write((ushort)(Directory ? 0 : 95));
            writer.Write(Stamp);
            writer.Write(Crc);
            writer.Write(Packed);
            writer.Write(Size);
            writer.Write(checked((ushort)Name.Length));
            writer.Write((ushort)0);
            if (central)
            {
                writer.Write((ushort)0);
                writer.Write(0);
                writer.Write(Directory ? 16 : 32);
                writer.Write(Offset);
            }
            writer.Write(Name);
        }
    }

    // The wrapper does not expose method 95, so write standard ZIP records around real XZ streams.
    private static void WriteZipX(string destination, string payload, IReadOnlyList<string> inputs,
        PackingLevel level, IProgress<ArchiveProgress>? progress, CancellationToken token, int? threads)
    {
        var entries = new List<CreationEntry>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var input in inputs)
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
            string name = Path.GetFileName(full);
            if (name.Length == 0 || !names.Add(name)) throw new IOException("Select inputs with distinct names.");
            CollectCreationEntries(full, name, entries, token);
        }
        if (entries.Count >= ushort.MaxValue) throw new IOException("Use ZIP or 7z for this many files.");
        using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write);
        using var writer = new BinaryWriter(output);
        var index = new List<ZipXEntry>();
        var buffer = new byte[131072];
        static uint Size(long length) => length >= uint.MaxValue ? throw new IOException("Use ZIP or 7z for archives of 4 GiB or more.") : (uint)length;
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            progress?.Report(new(entry.RelativePath, index.Count * 100 / entries.Count));
            uint crc = 0, size = 0, packed = 0;
            if (!entry.IsDirectory)
            {
                using var source = File.OpenRead(entry.Source);
                size = Size(source.Length);
                var hash = new Crc32();
                int count;
                while ((count = source.Read(buffer)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    hash.Append(buffer.AsSpan(0, count));
                }
                crc = hash.GetCurrentHashAsUInt32();
                CreateCompressed(payload, [entry.Source], ArchiveKind.Xz, level, null, null, token, threads);
                packed = Size(new FileInfo(payload).Length);
            }
            var date = entry.LastWriteTimeUtc.ToLocalTime();
            uint stamp = (uint)(Math.Clamp(date.Year - 1980, 0, 127) << 25 | date.Month << 21 | date.Day << 16 |
                date.Hour << 11 | date.Minute << 5 | date.Second / 2);
            var name = Encoding.UTF8.GetBytes(entry.RelativePath.Replace('\\', '/') + (entry.IsDirectory ? "/" : ""));
            var record = new ZipXEntry(name, entry.IsDirectory, stamp, crc, size, packed, Size(output.Position));
            record.Write(writer, false);
            if (!entry.IsDirectory)
            {
                using (var part = File.OpenRead(payload))
                {
                    int count;
                    while ((count = part.Read(buffer)) > 0)
                    {
                        token.ThrowIfCancellationRequested();
                        output.Write(buffer, 0, count);
                    }
                }
                File.Delete(payload);
            }
            index.Add(record);
        }
        uint offset = Size(output.Position);
        foreach (var record in index) record.Write(writer, true);
        uint bytes = Size(output.Position) - offset;
        writer.Write(0x06054b50);
        writer.Write(0);
        writer.Write((ushort)index.Count);
        writer.Write((ushort)index.Count);
        writer.Write(bytes);
        writer.Write(offset);
        writer.Write((ushort)0);
    }
}

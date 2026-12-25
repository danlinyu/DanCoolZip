using System.Text;

namespace DanCoolZip.Core;

public static partial class ArchiveEngine
{
    internal static void WriteLzh(string destination, IReadOnlyList<string> inputs, PackingLevel level,
        IProgress<ArchiveProgress>? progress, CancellationToken token)
    {
        if (!Enum.IsDefined(level)) throw new ArgumentOutOfRangeException(nameof(level));
        if (inputs.Count == 0) throw new ArgumentException("Select at least one input.", nameof(inputs));
        var entries = new List<CreationEntry>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var input in inputs)
        {
            var source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
            var name = Path.GetFileName(source);
            if (string.IsNullOrEmpty(name) || !names.Add(name))
                throw new IOException("Inputs must have distinct names and cannot be drive roots.");
            CollectCreationEntries(source, name, entries, token);
        }
        using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        using var writer = new BinaryWriter(output, Encoding.ASCII, true);
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            var name = entry.RelativePath.Replace(Path.DirectorySeparatorChar, '\\').Replace(Path.AltDirectorySeparatorChar, '\\');
            if (entry.IsDirectory) name += "\\";
            if (name.Length > 230 || name.Any(c => c < 32 || c > 126))
                throw new IOException("LZH level 0 requires an ASCII path of at most 230 characters.");
            var bytes = Encoding.ASCII.GetBytes(name);
            using var headerStream = new MemoryStream();
            using var header = new BinaryWriter(headerStream, Encoding.ASCII, true);
            header.Write(Encoding.ASCII.GetBytes(entry.IsDirectory ? "-lhd-" : "-lh0-"));
            header.Write(0u); header.Write(0u);
            var date = entry.LastWriteTimeUtc.ToLocalTime();
            var year = Math.Clamp(date.Year, 1980, 2107);
            uint dos = (uint)(((year - 1980) << 25) | (date.Month << 21) | (date.Day << 16) | (date.Hour << 11) | (date.Minute << 5) | (date.Second / 2));
            header.Write(dos); header.Write((byte)0x20); header.Write((byte)0);
            header.Write((byte)bytes.Length); header.Write(bytes); header.Write((ushort)0);
            var raw = headerStream.ToArray();
            var headerStart = output.Position;
            writer.Write((byte)raw.Length); writer.Write((byte)0); writer.Write(raw);
            uint size = 0; ushort crc = 0;
            using var compressed = new FileStream(Path.GetTempFileName(), FileMode.Create, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.DeleteOnClose);
            var encoder = new Lh7Encoder(compressed);
            if (!entry.IsDirectory)
            {
                using var source = File.OpenRead(entry.Source);
                var buffer = new byte[32768];
                int count;
                while ((count = source.Read(buffer, 0, buffer.Length)) != 0)
                {
                    token.ThrowIfCancellationRequested();
                    if ((ulong)size + (uint)count > uint.MaxValue) throw new IOException("LZH files cannot exceed 4 GiB minus one byte.");
                    size += (uint)count;
                    foreach (byte b in buffer.AsSpan(0, count))
                    {
                        crc ^= b;
                        for (int i = 0; i < 8; i++) crc = (ushort)((crc >> 1) ^ ((crc & 1) != 0 ? 0xA001 : 0));
                    }
                    writer.Write(buffer, 0, count);
                    if (level != PackingLevel.Store) encoder.WriteBlock(buffer, count);
                }
            }
            encoder.Finish();
            uint packedSize = size;
            if (!entry.IsDirectory && level != PackingLevel.Store && compressed.Length < size)
            {
                packedSize = checked((uint)compressed.Length);
                Encoding.ASCII.GetBytes("-lh7-").CopyTo(raw, 0);
                output.Position = headerStart + raw.Length + 2;
                compressed.Position = 0;
                compressed.CopyTo(output);
                output.SetLength(output.Position);
            }
            var end = output.Position;
            BitConverter.GetBytes(packedSize).CopyTo(raw, 5); BitConverter.GetBytes(size).CopyTo(raw, 9);
            BitConverter.GetBytes(crc).CopyTo(raw, raw.Length - 2);
            output.Position = headerStart + 1;
            writer.Write((byte)raw.Sum(b => (int)b)); writer.Write(raw);
            output.Position = end;
            progress?.Report(new ArchiveProgress("Writing LZH archive"));
        }
        token.ThrowIfCancellationRequested();
        writer.Write((byte)0);
    }
}

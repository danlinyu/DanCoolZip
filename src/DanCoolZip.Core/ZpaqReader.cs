using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace DanCoolZip.Core;

public static partial class ArchiveEngine
{
    private static void ReadZpaq(string path, ZipArchive output, CancellationToken token)
    {
        var helper = ArchiveFormats.ZpaqHelper;
        if (!File.Exists(helper)) throw new NotSupportedException("This build does not include the ZPAQ reader.");
        using var process = Process.Start(new ProcessStartInfo(helper)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(helper)!,
            ArgumentList = { Path.GetFullPath(path) }
        }) ?? throw new IOException("Could not start the ZPAQ reader.");

        void Stop()
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { }
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        using var cancel = timeout.Token.Register(Stop);
        try
        {
            using var scratch = new FileStream(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")),
                FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536, FileOptions.DeleteOnClose);
            using var reader = new BinaryReader(process.StandardOutput.BaseStream);
            ReadZpaqSegments(reader, output, scratch, timeout.Token);
            process.WaitForExit();
            if (process.ExitCode != 0) throw new InvalidDataException("The ZPAQ reader failed.");
        }
        catch (Exception ex) when (timeout.IsCancellationRequested && !token.IsCancellationRequested)
        {
            throw new TimeoutException("The ZPAQ reader exceeded five minutes.", ex);
        }
        catch (EndOfStreamException ex)
        {
            token.ThrowIfCancellationRequested();
            throw new InvalidDataException("Damaged, encrypted, oversized or unsupported ZPAQ archive.", ex);
        }
        finally { Stop(); }
    }

    private sealed record Fragment(long Position, int Length, byte[] Digest);
    private static readonly UTF8Encoding ZpaqNames = new(false, true);

    // ZPAQ level 2, section 8. Apply revisions to the index in order. Only emit the latest live files.
    internal static void ReadZpaqSegments(BinaryReader reader, ZipArchive output, Stream scratch, CancellationToken token)
    {
        var index = new Dictionary<string, uint[]>(StringComparer.Ordinal);
        var fragments = new Dictionary<uint, Fragment>();
        var pending = new Dictionary<uint, int>();
        string previous = "";
        bool? journaling = null;
        Stream? current = null;
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                int nameSize = reader.ReadInt32();
                if (nameSize == -1) break;
                int commentSize = reader.ReadInt32(), size = reader.ReadInt32();
                if (nameSize is < 0 or > 65535 || commentSize is < 0 or > 65535 || size is < 0 or > 268435456)
                    throw new InvalidDataException("Invalid ZPAQ segment size.");
                byte[] metadata = new byte[nameSize + commentSize];
                reader.BaseStream.ReadExactly(metadata);
                string name = ZpaqNames.GetString(metadata, 0, nameSize);
                var comment = metadata.AsSpan(nameSize);
                bool journal = comment.EndsWith("jDC\u0001"u8);
                journaling ??= journal;
                if (journaling != journal) throw new InvalidDataException("Mixed ZPAQ segment types.");
                byte[] data = new byte[size];
                reader.BaseStream.ReadExactly(data);
                if (!journal)
                {
                    if (name.Length > 0 || current == null)
                    {
                        current?.Dispose();
                        current = output.CreateEntry(SafeName(name.Length == 0 ? "Contents" : name), CompressionLevel.NoCompression).Open();
                    }
                    current.Write(data);
                    continue;
                }

                if (name.Length != 28 || !name.StartsWith("jDC", StringComparison.Ordinal) ||
                    string.CompareOrdinal(previous, name) >= 0 || name.AsSpan(3, 14).ContainsAnyExceptInRange('0', '9') ||
                    !uint.TryParse(name.AsSpan(18), NumberStyles.None, CultureInfo.InvariantCulture, out uint first) || first == 0 ||
                    !comment.SequenceEqual(Encoding.ASCII.GetBytes(size.ToString(CultureInfo.InvariantCulture) + " jDC\u0001")))
                    throw new InvalidDataException("Invalid ZPAQ journal header.");
                if (name[17] != 'c' && (previous.Length == 0 || !previous.AsSpan(0, 17).SequenceEqual(name.AsSpan(0, 17))))
                    throw new InvalidDataException("Missing ZPAQ transaction.");
                previous = name;
                switch (name[17])
                {
                    case 'c':
                        if (pending.Count != 0 || size != 8 || BinaryPrimitives.ReadInt64LittleEndian(data) < 0)
                            throw new InvalidDataException("Incomplete ZPAQ transaction.");
                        break;
                    case 'd':
                        if (size < 8) throw new InvalidDataException("Truncated ZPAQ fragment list.");
                        var start = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(size - 8));
                        int count = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(size - 4));
                        if ((start != 0 && start != first) || count < 1 || count > (size - 8) / 4 || !pending.TryAdd(first, count))
                            throw new InvalidDataException("Invalid ZPAQ fragment list.");
                        int end = size - 8 - count * 4, offset = 0;
                        for (int i = 0; i < count; i++)
                        {
                            token.ThrowIfCancellationRequested();
                            int length = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(end + 4 * i));
                            if (length < 0 || length > end - offset || !fragments.TryAdd(checked(first + (uint)i),
                                new Fragment(scratch.Position + offset, length, SHA1.HashData(data.AsSpan(offset, length)))))
                                throw new InvalidDataException("Invalid ZPAQ fragment.");
                            offset += length;
                        }
                        if (offset != end) throw new InvalidDataException("Invalid fragment size total.");
                        scratch.Write(data, 0, end);
                        break;
                    case 'h':
                        if (!pending.Remove(first, out int expected) || size != 4L + 24L * expected)
                            throw new InvalidDataException("Missing ZPAQ fragment data.");
                        for (int i = 0; i < expected; i++)
                        {
                            var fragment = fragments[first + (uint)i];
                            if (!fragment.Digest.AsSpan().SequenceEqual(data.AsSpan(4 + i * 24, 20)) ||
                                fragment.Length != BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(24 + i * 24)))
                                throw new InvalidDataException("ZPAQ fragment checksum or length mismatch.");
                        }
                        break;
                    case 'i':
                        if (pending.Count != 0) throw new InvalidDataException("Unverified ZPAQ fragments.");
                        ReadZpaqIndex(data, index, fragments, token);
                        break;
                    default: throw new InvalidDataException("Unknown ZPAQ record.");
                }
            }
        }
        finally { current?.Dispose(); }
        if (journaling == null || pending.Count != 0) throw new InvalidDataException("Incomplete ZPAQ archive.");
        var buffer = new byte[131072];
        foreach (var (path, ids) in index)
        {
            token.ThrowIfCancellationRequested();
            using var dest = output.CreateEntry(path, CompressionLevel.NoCompression).Open();
            foreach (var id in ids)
            {
                var fragment = fragments[id];
                scratch.Position = fragment.Position;
                int left = fragment.Length;
                while (left > 0)
                {
                    token.ThrowIfCancellationRequested();
                    int n = Math.Min(left, buffer.Length);
                    scratch.ReadExactly(buffer, 0, n);
                    dest.Write(buffer, 0, n);
                    left -= n;
                }
            }
        }
    }

    private static void ReadZpaqIndex(byte[] data, Dictionary<string, uint[]> index, Dictionary<uint, Fragment> fragments, CancellationToken token)
    {
        using var input = new MemoryStream(data, false);
        using var reader = new BinaryReader(input);
        while (input.Position < input.Length)
        {
            token.ThrowIfCancellationRequested();
            long date = reader.ReadInt64();
            int start = (int)input.Position, end = Array.IndexOf(data, (byte)0, start);
            if (end < 0 || end - start > 65535) throw new InvalidDataException("Invalid ZPAQ filename.");
            string original = ZpaqNames.GetString(data, start, end - start);
            string path = SafeName(original) + (original.EndsWith('/') ? "/" : "");
            input.Position = end + 1;
            if (date == 0) { index.Remove(path); continue; }
            int attributes = reader.ReadInt32();
            if (attributes is < 0 or > 65535 || attributes > input.Length - input.Position)
                throw new InvalidDataException("Invalid ZPAQ attributes.");
            var attr = reader.ReadBytes(attributes);
            if (attr.Length >= 3 && ((attr[0] == 'u' && (attr[2] & 0xf0) == 0xa0) ||
                (attr[0] == 'w' && (attr[2] & 4) != 0))) throw new InvalidDataException("ZPAQ links are unsupported.");
            int count = reader.ReadInt32();
            if (count < 0 || count > (input.Length - input.Position) / 4 || (path.EndsWith('/') && count != 0))
                throw new InvalidDataException("Invalid ZPAQ file size.");
            var ids = new uint[count];
            for (int i = 0; i < count; i++)
                if (!fragments.ContainsKey(ids[i] = reader.ReadUInt32())) throw new InvalidDataException("Missing ZPAQ fragment.");
            index[path] = ids;
        }
    }
}

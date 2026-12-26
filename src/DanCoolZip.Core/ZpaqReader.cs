using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace DanCoolZip.Core;

public sealed record ZpaqRevision(int Number, string Timestamp);

public static partial class ArchiveEngine
{
    private static void ReadZpaq(string path, ZipArchive output, CancellationToken token, bool requireJournal = false, int? revision = null, List<ZpaqRevision>? revisions = null, string? password = null)
    {
        var helper = ArchiveFormats.ZpaqHelper;
        if (!File.Exists(helper)) throw new NotSupportedException("This build does not include the ZPAQ reader.");
        using var process = Process.Start(new ProcessStartInfo(helper)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardInput = true,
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
            byte[] secret = password == null ? [] : Encoding.UTF8.GetBytes(password);
            try
            {
                if (secret.Length > 65535) throw new ArgumentException("Password is too long.", nameof(password));
                using var writer = new BinaryWriter(process.StandardInput.BaseStream);
                writer.Write(secret.Length);
                writer.Write(secret);
            }
            finally { CryptographicOperations.ZeroMemory(secret); }
            using Stream scratch = password != null ? new ZpaqSecretMemory() : new FileStream(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")),
                FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536, FileOptions.DeleteOnClose);
            using var reader = new BinaryReader(process.StandardOutput.BaseStream);
            ReadZpaqSegments(reader, output, scratch, timeout.Token, requireJournal, revision, revisions);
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
            throw new PasswordRequiredException("A ZPAQ password may be required, or the archive may be damaged.", ex);
        }
        finally { Stop(); }
    }

    public static ArchiveIndex OpenZpaqParts(IReadOnlyList<string> paths, CancellationToken token = default, string? password = null)
    {
        if (paths.Count < 2) throw new ArgumentException("Select at least two ZPAQ volumes.", nameof(paths));
        return OpenZpaqRevisionCore(paths, null, token, password);
    }

    public static ArchiveIndex OpenZpaqRevision(IReadOnlyList<string> paths, int revision, CancellationToken token = default, string? password = null)
    {
        if (revision < 1) throw new ArgumentOutOfRangeException(nameof(revision));
        return OpenZpaqRevisionCore(paths, revision, token, password);
    }

    public static IReadOnlyList<ZpaqRevision> ListZpaqRevisions(IReadOnlyList<string> paths, CancellationToken token = default, string? password = null)
    {
        var revisions = new List<ZpaqRevision>();
        var parts = ZpaqFiles(paths);
        using var guard = new VolumeStream(parts);
        using var output = new ZipArchive(Stream.Null, ZipArchiveMode.Create);
        if (parts.Length == 1) ReadZpaq(parts[0].FullName, output, token, true, revisions: revisions, password: password);
        else ReadZpaqParts(parts.Select(p => p.FullName).ToArray(), output, token, revisions: revisions, password: password);
        return revisions.AsReadOnly();
    }

    private static FileInfo[] ZpaqFiles(IReadOnlyList<string> paths)
    {
        if (paths == null || paths.Count == 0) throw new ArgumentException("Select at least one ZPAQ file.", nameof(paths));
        var parts = paths.Select(p => new FileInfo(Path.GetFullPath(p))).ToArray();
        if (parts.Length > 1)
        {
            var first = System.Text.RegularExpressions.Regex.Match(parts[0].FullName, @"^(.*?)([0-9]+)\.zpaq$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (!first.Success || first.Groups[2].Value.Length < 2)
                throw new InvalidDataException("ZPAQ volumes must have matching numbered names starting at 1.");
            string prefix = first.Groups[1].Value;
            int width = first.Groups[2].Value.Length;
            for (int i = 0; i < parts.Length; i++)
            {
                if (!parts[i].FullName.Equals(prefix + (i + 1).ToString("D" + width, CultureInfo.InvariantCulture) + ".zpaq", StringComparison.OrdinalIgnoreCase) || !parts[i].Exists || parts[i].Length == 0)
                    throw new InvalidDataException("Select consecutive ZPAQ volumes in order, beginning with volume 1.");
                _ = parts[i].LastWriteTimeUtc;
            }
        }
        else if (!parts[0].Exists || parts[0].Length == 0) throw new InvalidDataException("Select a nonempty ZPAQ file.");
        _ = parts[0].LastWriteTimeUtc;
        return parts;
    }

    private static ArchiveIndex OpenZpaqRevisionCore(IReadOnlyList<string> paths, int? revision, CancellationToken token, string? password)
    {
        var parts = ZpaqFiles(paths);
        if (password != null) return OpenProtectedZpaq(parts, revision, token, password);
        string temporary = Path.Combine(Path.GetTempPath(), "dancoolzip-" + Guid.NewGuid().ToString("N") + ".zip");
        FileStream? container = null;
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
                if (parts.Length == 1) ReadZpaq(parts[0].FullName, zip, token, requireJournal: true, revision);
                else ReadZpaqParts(parts.Select(p => p.FullName).ToArray(), zip, token, revision);
            using var index = Open(temporary, token: token);
            foreach (var part in parts)
            {
                var current = new FileInfo(part.FullName);
                if (!current.Exists || current.Length != part.Length || current.LastWriteTimeUtc != part.LastWriteTimeUtc)
                    throw new IOException("The archive changed. Open it again before continuing.");
            }
            container = new FileStream(temporary, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 4096, FileOptions.DeleteOnClose);
            var result = new ArchiveIndex(parts[0], "ZPAQ", index.Items.ToList(), parts) { Container = container, Revision = revision };
            container = null;
            return result;
        }
        catch { container?.Dispose(); File.Delete(temporary); throw; }
    }

    // Volumes have no archive identifier or total count. The caller must obtain an
    // explicit ordered selection rather than infer membership from filenames.
    internal static void ReadZpaqParts(IReadOnlyList<string> paths, ZipArchive output, CancellationToken token, int? revision = null, List<ZpaqRevision>? revisions = null, string? password = null)
    {
        if (paths.Count < 2 || paths.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).Count() != paths.Count)
            throw new ArgumentException("Select at least two distinct ZPAQ volumes in order.", nameof(paths));
        string temporary = Path.Combine(Path.GetTempPath(), "dancoolzip-zpaq-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var combined = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                foreach (string path in paths)
                {
                    token.ThrowIfCancellationRequested();
                    using var part = File.OpenRead(path);
                    if (part.Length == 0) throw new InvalidDataException("An empty ZPAQ volume was selected.");
                    var buffer = new byte[81920];
                    int count;
                    while ((count = part.Read(buffer, 0, buffer.Length)) != 0)
                    {
                        token.ThrowIfCancellationRequested();
                        combined.Write(buffer, 0, count);
                    }
                }
            ReadZpaq(temporary, output, token, requireJournal: true, revision, revisions, password);
        }
        finally { File.Delete(temporary); }
    }

    private sealed class ZpaqSecretMemory : MemoryStream
    {
        private const int Limit = 128 * 1024 * 1024;
        public override void Write(byte[] buffer, int offset, int count)
        {
            if (Position + count > Limit) throw new InvalidDataException("Protected ZPAQ exceeds 128 MiB.");
            base.Write(buffer, offset, count);
        }
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (Position + buffer.Length > Limit) throw new InvalidDataException("Protected ZPAQ exceeds 128 MiB.");
            base.Write(buffer);
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing && TryGetBuffer(out var b)) CryptographicOperations.ZeroMemory(b.AsSpan());
            base.Dispose(disposing);
        }
    }

    private static ArchiveIndex OpenProtectedZpaq(FileInfo[] parts, int? revision, CancellationToken token, string password)
    {
        var memory = new MemoryStream();
        try
        {
            using (var limited = new LimitedStream(memory, 128 * 1024 * 1024, token))
            using (var zip = new ZipArchive(limited, ZipArchiveMode.Create, true))
            {
                if (parts.Length == 1) ReadZpaq(parts[0].FullName, zip, token, true, revision, password: password);
                else ReadZpaqParts(parts.Select(p => p.FullName).ToArray(), zip, token, revision, password: password);
            }
            memory.Position = 0;
            using var reader = ProtectedReader(memory);
            var items = new List<ArchiveItem>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in reader.ArchiveFileData)
            {
                token.ThrowIfCancellationRequested();
                if (IsRootMarker(entry.FileName, entry.IsDirectory)) continue;
                string name = SafeName(entry.FileName);
                if (!names.Add(name)) throw new InvalidDataException("Duplicate archive path.");
                if (!entry.IsDirectory) files.Add(name);
                items.Add(new(entry.Index, name, entry.IsDirectory, checked((long)entry.Size), entry.LastWriteTime, true));
            }
            CheckHeader(reader);
            RejectFileParents(names, files);
            foreach (var part in parts)
            {
                var current = new FileInfo(part.FullName);
                if (!current.Exists || current.Length != part.Length || current.LastWriteTimeUtc != part.LastWriteTimeUtc)
                    throw new IOException("The archive changed. Open it again before continuing.");
            }
            return new ArchiveIndex(parts[0], "ZPAQ", items, parts) { ProtectedContainer = memory, Revision = revision };
        }
        catch { CryptographicOperations.ZeroMemory(memory.GetBuffer()); memory.Dispose(); throw; }
    }

    private sealed record Fragment(long Position, int Length, byte[] Digest);
    private static readonly UTF8Encoding ZpaqNames = new(false, true);

    // ZPAQ level 2, section 8. Validate every update, even when returning an earlier version.
    internal static void ReadZpaqSegments(BinaryReader reader, ZipArchive output, Stream scratch, CancellationToken token, bool requireJournal = false, int? revision = null, List<ZpaqRevision>? revisions = null)
    {
        var index = new Dictionary<string, uint[]>(StringComparer.Ordinal);
        Dictionary<string, uint[]>? selected = null;
        int version = 0;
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
                if (nameSize is < 0 or > 65535 || commentSize is < 0 or > 65535 || size is < 0 or > 268435456 || scratch is ZpaqSecretMemory && size > 128 * 1024 * 1024)
                    throw new InvalidDataException("Invalid ZPAQ segment size.");
                byte[] metadata = new byte[nameSize + commentSize];
                reader.BaseStream.ReadExactly(metadata);
                string name = ZpaqNames.GetString(metadata, 0, nameSize);
                var comment = metadata.AsSpan(nameSize);
                bool journal = comment.EndsWith("jDC\u0001"u8);
                if (requireJournal && !journal) throw new InvalidDataException("ZPAQ volume sets must contain journal records.");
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
                        if (version == revision) selected = new Dictionary<string, uint[]>(index, StringComparer.Ordinal);
                        version++;
                        revisions?.Add(new ZpaqRevision(version, name.Substring(3, 14)));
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
        if (version == revision) selected = new Dictionary<string, uint[]>(index, StringComparer.Ordinal);
        if (revision != null && selected == null) throw new ArgumentOutOfRangeException(nameof(revision), "The requested ZPAQ revision does not exist.");
        if (revisions != null && version == 0) throw new InvalidDataException("This ZPAQ file has no journal revisions.");
        if (revisions != null && revision == null) return;
        var buffer = new byte[131072];
        foreach (var (path, ids) in selected ?? index)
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

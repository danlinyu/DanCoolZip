using System.Buffers.Binary;
using System.Globalization;

namespace DanCoolZip.Core;

public static partial class ArchiveEngine
{
    // Repackage a newly created classic ZIP while preserving complete ZIP records.
    public static string CreateSpannedZip(string destination, IReadOnlyList<string> inputs,
        PackingLevel level, long volumeBytes, string? password = null, IProgress<ArchiveProgress>? progress = null,
        CancellationToken token = default, int? threads = null)
    {
        if (!destination.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a .zip destination.");
        if (volumeBytes < 65536) throw new ArgumentException("A split ZIP volume must be at least 64 KiB.");
        destination = Path.GetFullPath(destination);
        string parent = Path.GetDirectoryName(destination)!;
        string prefix = Path.GetFileNameWithoutExtension(destination) + ".z";
        void CheckNames()
        {
            if (Path.Exists(destination) || Directory.EnumerateFileSystemEntries(parent)
                .Select(Path.GetFileName).Any(s => s!.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                    s.Length >= prefix.Length + 2 && s[prefix.Length..].All(char.IsAsciiDigit)))
                throw new IOException("A ZIP or a split volume with this name already exists.");
        }

        CheckNames();
        string staging = Path.Combine(parent, ".dancoolzip-span-" + Guid.NewGuid().ToString("N"));
        string whole = staging + ".zip";
        var published = new List<string>();
        try
        {
            Create(whole, inputs, ArchiveKind.Zip, level, password, progress, token, threads);
            token.ThrowIfCancellationRequested();
            if (new FileInfo(whole).Length <= volumeBytes)
            {
                CheckNames();
                File.Move(whole, destination);
                return destination;
            }
            Directory.CreateDirectory(staging);
            string last = Path.Combine(staging, Path.GetFileName(destination));
            int disks = WriteZipDisks(whole, last, volumeBytes, progress, token);
            using (var check = Open(last, password, token))
            {
                if (check.Parts.Length != disks) throw new InvalidDataException("Cannot reopen all split ZIP volumes.");
                Test(check, password, progress, token);
            }
            CheckNames();
            for (int i = 1; i <= disks; i++)
            {
                token.ThrowIfCancellationRequested();
                string target = i == disks ? destination : DiskName(destination, i);
                File.Move(Path.Combine(staging, Path.GetFileName(target)), target);
                published.Add(target);
            }
            return destination;
        }
        catch { foreach (var part in published) File.Delete(part); throw; }
        finally
        {
            File.Delete(whole);
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
        }
    }

    private static string DiskName(string zip, int number) =>
        Path.ChangeExtension(zip, "z" + number.ToString("D2", CultureInfo.InvariantCulture));

    private static int WriteZipDisks(string whole, string last, long limit,
        IProgress<ArchiveProgress>? progress, CancellationToken token)
    {
        static ushort Word(byte[] bytes, int i) => BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(i));
        static uint Dword(byte[] bytes, int i) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(i));
        static void SetWord(byte[] bytes, int i, int value) =>
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i), checked((ushort)value));
        static void SetDword(byte[] bytes, int i, long value) =>
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i), checked((uint)value));
        static NotSupportedException TooLarge() => new("Use numbered parts for ZIP64 archives or ZIP records larger than one volume.");

        using var input = File.OpenRead(whole);
        if (input.Length >= uint.MaxValue - 4) throw TooLarge();
        var end = new byte[22];
        input.Position = input.Length - end.Length;
        input.ReadExactly(end);
        int count = Word(end, 10);
        long start = Dword(end, 16);
        long tail = input.Length - start;
        if (Dword(end, 0) != 0x06054b50 || Dword(end, 4) != 0 || Word(end, 20) != 0 ||
            count == ushort.MaxValue || count != Word(end, 8) || tail != Dword(end, 12) + 22L)
            throw TooLarge();

        var records = new List<(long Local, long Directory, long Packed)>();
        var header = new byte[46];
        input.Position = start;
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            long position = input.Position;
            input.ReadExactly(header);
            if (Dword(header, 0) != 0x02014b50 || Word(header, 34) != 0) throw TooLarge();
            records.Add((Dword(header, 42), position, Dword(header, 20)));
            input.Position += Word(header, 28) + Word(header, 30) + Word(header, 32);
        }
        if (input.Position != input.Length - 22) throw TooLarge();
        records.Sort((a, b) => a.Local.CompareTo(b.Local));
        byte[] buffer = new byte[131072];
        int disk = 0;
        FileStream output = File.Open(last, FileMode.CreateNew, FileAccess.Write);
        try
        {
            void Fit(long bytes)
            {
                if (bytes > limit) throw TooLarge();
                if (output.Position + bytes <= limit) return;
                token.ThrowIfCancellationRequested();
                output.Dispose();
                if (++disk >= ushort.MaxValue) throw TooLarge();
                File.Move(last, DiskName(last, disk));
                output = File.Open(last, FileMode.CreateNew, FileAccess.Write);
                progress?.Report(new($"Writing disk {disk + 1}", (int)(input.Position * 100 / input.Length)));
            }
            void Copy(long bytes)
            {
                if (bytes < 0) throw new InvalidDataException("Invalid ZIP record boundaries.");
                while (bytes > 0)
                {
                    token.ThrowIfCancellationRequested();
                    Fit(1);
                    int n = (int)Math.Min(buffer.Length, Math.Min(bytes, limit - output.Position));
                    input.ReadExactly(buffer, 0, n);
                    output.Write(buffer, 0, n);
                    bytes -= n;
                }
            }

            output.Write("PK\x07\x08"u8);
            var locations = new Dictionary<long, (int Disk, long Offset)>();
            input.Position = 0;
            for (int i = 0; i < records.Count; i++)
            {
                var record = records[i];
                if (input.Position != record.Local) throw new InvalidDataException("Invalid local ZIP offset.");
                input.ReadExactly(header, 0, 30);
                if (Dword(header, 0) != 0x04034b50) throw new InvalidDataException("Missing local ZIP header.");
                int extra = Word(header, 26) + Word(header, 28);
                Fit(30L + extra);
                locations.Add(record.Directory, (disk, output.Position));
                output.Write(header, 0, 30);
                Copy(extra + record.Packed);
                long descriptor = (i + 1 == records.Count ? start : records[i + 1].Local) - input.Position;
                Fit(descriptor);
                Copy(descriptor);
            }

            long directoryOffset = 0;
            int directoryDisk = disk;
            int entriesOnDisk = 0;
            int entryDisk = -1;
            for (int i = 0; i < count; i++)
            {
                long position = input.Position;
                var location = locations[position];
                input.ReadExactly(header);
                int extra = Word(header, 28) + Word(header, 30) + Word(header, 32);
                Fit(46L + extra);
                if (i == 0) { directoryDisk = disk; directoryOffset = output.Position; }
                if (entryDisk != disk) { entryDisk = disk; entriesOnDisk = 0; }
                entriesOnDisk++;
                SetWord(header, 34, location.Disk);
                SetDword(header, 42, location.Offset);
                output.Write(header);
                Copy(extra);
            }
            Fit(end.Length);
            if (count == 0) { directoryDisk = disk; directoryOffset = output.Position; }
            SetWord(end, 4, disk);
            SetWord(end, 6, directoryDisk);
            SetWord(end, 8, entryDisk == disk ? entriesOnDisk : 0);
            SetDword(end, 16, directoryOffset);
            output.Write(end);
            return disk + 1;
        }
        finally { output.Dispose(); }
    }
}

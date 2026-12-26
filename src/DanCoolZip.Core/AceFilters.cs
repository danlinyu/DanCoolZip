using System.Diagnostics;
using System.IO.Compression;
using System.IO.Hashing;
using System.Text;

namespace DanCoolZip.Core;

public static partial class ArchiveEngine
{
    internal static string ExtendedAce => Path.Combine(AppContext.BaseDirectory, "x64", "AceFilters", "AceFilters.exe");

    private static void ConvertExtendedAce(string source, string destination, int? codePage, CancellationToken token)
    {
        bool created = false;
        try
        {
            using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write);
            created = true;
            using var zip = new ZipArchive(output, ZipArchiveMode.Create);
            ReadExtendedAce(source, zip, token, codePage, null);
        }
        catch { if (created) File.Delete(destination); throw; }
    }

    private static void ReadProtectedAce(string source, ZipArchive output, CancellationToken token, int? codePage, string password)
        => ReadExtendedAce(source, output, token, codePage, password);

    private static void ReadExtendedAce(string source, ZipArchive? zip, CancellationToken token, int? codePage, string? password, bool probe = false)
    {
        token.ThrowIfCancellationRequested();
        if (password != null && Encoding.UTF8.GetByteCount(password) > 65536)
            throw new ArgumentException("This ACE password exceeds 64 KiB.");
        var start = new ProcessStartInfo(ExtendedAce)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            StandardInputEncoding = new UTF8Encoding(false, true),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(ExtendedAce)!,
            ArgumentList = { Path.GetFullPath(source), "cp" + (codePage ?? 437) }
        };
        if (probe) start.ArgumentList.Add("probe");
        using var process = Process.Start(start) ?? throw new IOException("Could not start the extended ACE reader.");
        void Stop()
        {
            try { if (!process.HasExited) process.Kill(true); }
            catch (InvalidOperationException) { }
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        using var cancel = timeout.Token.Register(Stop);
        var errors = process.StandardError.ReadToEndAsync();
        try
        {
            using (var input = process.StandardInput)
                if (password != null) input.Write(password);
            using var records = new BinaryReader(process.StandardOutput.BaseStream);
            byte[] signature = records.ReadBytes(8);
            if (signature.AsSpan().SequenceEqual("DCACEREQ"u8))
                throw new PasswordRequiredException("Enter the ACE password.");
            if (probe && signature.AsSpan().SequenceEqual("DCACENON"u8))
            {
                process.WaitForExit();
                if (process.ExitCode != 0) throw new InvalidDataException("ACE preflight failed.");
                return;
            }
            if (!signature.AsSpan().SequenceEqual("DCACE01\0"u8))
                throw new InvalidDataException("The ACE archive is damaged, encrypted or unsupported.");
            int count = records.ReadInt32();
            if (count is <= 0 or > 10000) throw new InvalidDataException("Invalid ACE entry count.");
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            byte[] buffer = new byte[65536];
            var encoding = new UTF8Encoding(false, true);
            long total = 0;
            for (int index = 0; index < count; index++)
            {
                timeout.Token.ThrowIfCancellationRequested();
                int length = records.ReadInt32();
                byte kind = records.ReadByte();
                long size = records.ReadInt64();
                uint expected = records.ReadUInt32();
                if (length is < 1 or > 65535 || size is < 0 or > 268_435_456 || kind > 1 || kind == 1 && size != 0 ||
                    (total += size) > 4L * 1024 * 1024 * 1024)
                    throw new InvalidDataException("Invalid ACE entry metadata.");
                records.BaseStream.ReadExactly(buffer, 0, length);
                string name = encoding.GetString(buffer, 0, length);
                if (SafeName(name) != name || !names.Add(name))
                    throw new InvalidDataException("Unsafe or duplicate ACE name.");
                if (kind == 0) files.Add(name);
                using var file = zip!.CreateEntry(name + (kind == 1 ? "/" : ""), CompressionLevel.NoCompression).Open();
                var crc = new Crc32();
                while (size > 0)
                {
                    timeout.Token.ThrowIfCancellationRequested();
                    int n = (int)Math.Min(size, buffer.Length);
                    records.BaseStream.ReadExactly(buffer, 0, n);
                    crc.Append(buffer.AsSpan(0, n));
                    file.Write(buffer, 0, n);
                    size -= n;
                }
                if (~crc.GetCurrentHashAsUInt32() != expected) throw new InvalidDataException("ACE checksum mismatch.");
            }
            RejectFileParents(names, files);
            if (!records.ReadBytes(4).AsSpan().SequenceEqual("DONE"u8) || records.BaseStream.ReadByte() != -1)
                throw new InvalidDataException("Incomplete ACE data.");
            process.WaitForExit();
            _ = errors.GetAwaiter().GetResult();
            timeout.Token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0) throw new InvalidDataException("The extended ACE decoder failed.");
        }
        catch (Exception ex)
        {
            token.ThrowIfCancellationRequested();
            if (timeout.IsCancellationRequested) throw new TimeoutException("ACE decoding exceeded five minutes.", ex);
            if (password != null && ex is EndOfStreamException) throw new PasswordRequiredException("Check the ACE password or archive integrity.", ex);
            if (ex is EndOfStreamException) throw new InvalidDataException("Incomplete ACE stream.", ex);
            throw;
        }
        finally { Stop(); }
    }
}

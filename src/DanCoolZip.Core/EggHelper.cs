using System.Diagnostics;
using System.IO.Compression;
using System.Text;

namespace DanCoolZip.Core;

public static partial class ArchiveEngine
{
    private static string EggDecoder => Path.Combine(AppContext.BaseDirectory, "x64", "DanCoolZip.Egg.exe");

    private static MemoryStream UnlockEgg(string path, string password, CancellationToken token)
    {
        // Avoid plaintext files on disk while browsing a protected EGG or ALZ.
        var memory = new MemoryStream();
        try
        {
            using var limited = new LimitedStream(memory, 128 * 1024 * 1024, token);
            using (var zip = new ZipArchive(limited, ZipArchiveMode.Create, true))
                ReadEggHelper(path, zip, token, password);
            return memory;
        }
        catch
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(memory.GetBuffer());
            memory.Dispose();
            throw;
        }
    }

    private static void ReadEggHelper(string path, ZipArchive output, CancellationToken token, string? password = null)
    {
        string helper = EggDecoder;
        if (!File.Exists(helper)) throw new NotSupportedException("This build does not include the EGG and ALZ reader.");
        using var process = Process.Start(new ProcessStartInfo(helper)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(helper)!,
            ArgumentList = { Path.GetFullPath(path) }
        }) ?? throw new IOException("Could not start the EGG and ALZ reader.");
        void Stop()
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { }
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        using var cancel = timeout.Token.Register(Stop);
        var errors = process.StandardError.ReadToEndAsync();
        try
        {
            using var reader = new BinaryReader(process.StandardOutput.BaseStream, new UTF8Encoding(false, true));
            var buffer = new byte[131072];
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (true)
            {
                timeout.Token.ThrowIfCancellationRequested();
                int nameLength = reader.ReadInt32();
                if (nameLength == -1) break;
                if (nameLength == -2)
                {
                    if (string.IsNullOrEmpty(password)) throw new PasswordRequiredException("This archive requires a password.");
                    var bytes = Encoding.UTF8.GetBytes(password);
                    try
                    {
                        using var pipe = process.StandardInput.BaseStream;
                        pipe.Write(bytes);
                    }
                    finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes); }
                    continue;
                }
                long size = reader.ReadInt64();
                if (nameLength is <= 0 or > 65535 || size < 0) throw new InvalidDataException("Invalid EGG or ALZ entry metadata.");
                byte[] nameBytes = reader.ReadBytes(nameLength);
                if (nameBytes.Length != nameLength) throw new EndOfStreamException();
                string name = new UTF8Encoding(false, true).GetString(nameBytes);
                bool directory = name.EndsWith('/') || name.EndsWith('\\');
                string safeName = SafeName(name);
                if (!names.Add(safeName) || (directory && size != 0))
                    throw new InvalidDataException("Duplicate or invalid EGG or ALZ entry.");
                if (!directory) files.Add(safeName);
                using var dest = output.CreateEntry(safeName + (directory ? "/" : ""), CompressionLevel.NoCompression).Open();
                while (size > 0)
                {
                    timeout.Token.ThrowIfCancellationRequested();
                    int count = (int)Math.Min(size, buffer.Length);
                    reader.BaseStream.ReadExactly(buffer, 0, count);
                    dest.Write(buffer, 0, count);
                    size -= count;
                }
            }
            RejectFileParents(names, files);
            process.WaitForExit();
            if (process.ExitCode != 0) throw new InvalidDataException("The EGG and ALZ reader failed: " + errors.GetAwaiter().GetResult().Trim());
        }
        catch (Exception ex) when (timeout.IsCancellationRequested && !token.IsCancellationRequested)
        {
            throw new TimeoutException("The EGG and ALZ reader exceeded five minutes.", ex);
        }
        catch (EndOfStreamException ex)
        {
            token.ThrowIfCancellationRequested();
            if (process.WaitForExit(2000) && process.ExitCode == 4)
                throw new PasswordRequiredException("Check the supplied password.", ex);
            throw new InvalidDataException("Damaged or unsupported EGG or ALZ archive.", ex);
        }
        finally { Stop(); }
    }
}

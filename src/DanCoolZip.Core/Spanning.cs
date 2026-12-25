using System.Security.Cryptography;
using System.Globalization;

namespace DanCoolZip.Core;

public static partial class ArchiveEngine
{
    public static string SplitFile(string source, string destination, long volumeBytes,
        IProgress<ArchiveProgress>? progress = null, CancellationToken token = default) =>
        WriteFileParts(source, destination, volumeBytes, true, progress, token);

    private static void CheckSplitDestination(string path)
    {
        if (Path.Exists(path) || Path.Exists(path + ".dcz.sha256") || NumberedFiles(path).Count != 0)
            throw new IOException("Destination or a numbered part already exists.");
    }

    private static string WriteFileParts(string source, string destination, long volumeBytes, bool checksumFile,
        IProgress<ArchiveProgress>? progress, CancellationToken token)
    {
        if (volumeBytes <= 0) throw new ArgumentOutOfRangeException(nameof(volumeBytes));
        source = Path.GetFullPath(source);
        destination = Path.GetFullPath(destination);
        string parent = Path.GetDirectoryName(destination)!;
        if (!Directory.Exists(parent)) throw new DirectoryNotFoundException(parent);
        string stage = Path.Combine(parent, ".dancoolzip-split-" + Guid.NewGuid().ToString("N"));
        string manifest = destination + ".dcz.sha256";
        using var digest = checksumFile ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
        var zone = ReadInternetZone(source);
        var published = new List<string>();
        try
        {
            CheckSplitDestination(destination);
            Directory.CreateDirectory(stage);
            using (var input = File.OpenRead(source))
            {
                if (input.Length == 0) throw new InvalidDataException("Cannot split an empty file.");
                byte[] buffer = new byte[131072];
                int part = 0;
                while (input.Position < input.Length)
                {
                    token.ThrowIfCancellationRequested();
                    part = checked(part + 1);
                    string name = Path.Combine(stage, part.ToString("D3", CultureInfo.InvariantCulture));
                    using var output = new FileStream(name, FileMode.CreateNew, FileAccess.Write);
                    long remaining = volumeBytes;
                    while (remaining > 0 && input.Position < input.Length)
                    {
                        token.ThrowIfCancellationRequested();
                        int n = input.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                        if (n == 0) throw new EndOfStreamException();
                        digest?.AppendData(buffer, 0, n);
                        output.Write(buffer, 0, n);
                        remaining -= n;
                    }
                    progress?.Report(new ArchiveProgress($"Writing part {part}", (int)(100.0 * input.Position / input.Length)));
                }
            }
            CheckSplitDestination(destination);
            token.ThrowIfCancellationRequested();
            if (digest != null)
            {
                string checksum = Path.Combine(stage, "checksum");
                File.WriteAllText(checksum, Convert.ToHexString(digest.GetHashAndReset()));
                File.Move(checksum, manifest);
                published.Add(manifest);
            }
            foreach (string part in Directory.EnumerateFiles(stage).OrderByDescending(x => x.Length).ThenByDescending(x => x, StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                string target = destination + "." + Path.GetFileName(part);
                if (zone != null) File.WriteAllBytes(part + ":Zone.Identifier", zone);
                File.Move(part, target, false);
                published.Add(target);
            }
            token.ThrowIfCancellationRequested();
            return destination + ".001";
        }
        catch { foreach (string path in published) File.Delete(path); throw; }
        finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
    }

    public static string JoinFile(string firstPart, string destination,
        IProgress<ArchiveProgress>? progress = null, CancellationToken token = default)
    {
        firstPart = Path.GetFullPath(firstPart);
        destination = Path.GetFullPath(destination);
        if (!firstPart.EndsWith(".001", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Select the .001 part.", nameof(firstPart));
        string prefix = firstPart[..^4];
        var parts = NumberedFiles(prefix);
        var manifest = new FileInfo(prefix + ".dcz.sha256");
        string? expected = null;
        if (manifest.Exists)
        {
            if (manifest.Length != 64) throw new InvalidDataException("Invalid part checksum file.");
            expected = File.ReadAllText(manifest.FullName);
        }
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        if (parts.Count == 0) throw new FileNotFoundException("No parts found.", firstPart);
        for (int i = 0; i < parts.Count; i++)
            if (!string.Equals(parts[i], prefix + "." + (i + 1).ToString("D3", CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Parts are missing or incorrectly numbered.");
        long size = new FileInfo(parts[0]).Length;
        if (size == 0 || parts.SkipLast(1).Any(p => new FileInfo(p).Length != size) || new FileInfo(parts[^1]).Length is 0 || new FileInfo(parts[^1]).Length > size)
            throw new InvalidDataException("Parts have inconsistent sizes.");
        string parent = Path.GetDirectoryName(destination)!;
        if (!Directory.Exists(parent)) throw new DirectoryNotFoundException(parent);
        if (Path.Exists(destination)) throw new IOException("Destination already exists.");
        string temp = Path.Combine(parent, ".dancoolzip-join-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
            {
                byte[] buffer = new byte[131072];
                for (int i = 0; i < parts.Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    using var input = File.OpenRead(parts[i]);
                    int n;
                    while ((n = input.Read(buffer, 0, buffer.Length)) != 0)
                    {
                        token.ThrowIfCancellationRequested();
                        digest.AppendData(buffer, 0, n);
                        output.Write(buffer, 0, n);
                    }
                    progress?.Report(new ArchiveProgress($"Joining part {i + 1}", (int)(100L * (i + 1) / parts.Count)));
                }
            }
            token.ThrowIfCancellationRequested();
            if (expected != null && !Convert.ToHexString(digest.GetHashAndReset()).Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The parts are incomplete or damaged. The joined file failed its SHA-256 check.");
            var zone = parts.Select(ReadInternetZone).FirstOrDefault(value => value != null);
            if (zone != null) File.WriteAllBytes(temp + ":Zone.Identifier", zone);
            File.Move(temp, destination, false);
            return destination;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static List<string> NumberedFiles(string prefix)
    {
        string parent = Path.GetDirectoryName(prefix)!;
        string name = Path.GetFileName(prefix) + ".";
        return Directory.EnumerateFileSystemEntries(parent)
            .Where(p => Path.GetFileName(p).StartsWith(name, StringComparison.OrdinalIgnoreCase))
            .Where(p => { string suffix = Path.GetFileName(p)[name.Length..]; return suffix.Length >= 3 && suffix.All(char.IsAsciiDigit); })
            .OrderBy(p => Path.GetFileName(p).Length).ThenBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
    }
}

using System.Security.Cryptography;
using SharpSevenZip;

namespace DanCoolZip.Core;

public static partial class ArchiveEngine
{
    public static bool NeedsCopyWorkspace(ArchiveIndex source)
    {
        if (source.Items.Sum(x => x.Size) > 256L * 1024 * 1024) return true;
        // The stream compressor infers folders from file paths and drops empty directories.
        var parents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in source.Items.Where(x => !x.IsFolder))
            for (int i = item.Path.IndexOf('/'); i >= 0; i = item.Path.IndexOf('/', i + 1))
                parents.Add(item.Path[..i]);
        return source.Items.Any(x => x.IsFolder && !parents.Contains(x.Path));
    }

    public static void CreateProtectedCopy(ArchiveIndex source, string destination, string? currentPassword, string newPassword,
        IProgress<ArchiveProgress>? progress = null, CancellationToken token = default, bool allowWorkspace = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(newPassword);
        token.ThrowIfCancellationRequested();
        destination = Path.GetFullPath(destination);
        ArchiveKind kind = Path.GetExtension(destination).ToLowerInvariant() switch
        {
            ".zip" => ArchiveKind.Zip,
            ".7z" => ArchiveKind.SevenZip,
            _ => throw new ArgumentException("Use a ZIP or 7z filename.")
        };
        if (Path.Exists(destination)) throw new IOException("Choose a new output file.");
        if (!source.Items.Any(x => !x.IsFolder)) throw new InvalidOperationException("Choose an archive containing files.");
        bool useDisk = NeedsCopyWorkspace(source);
        if (useDisk && !allowWorkspace)
            throw new InvalidOperationException("This copy requires permission to use temporary files.");
        if (source.Image == null && source.ProtectedContainer == null && source.Items.Any(i => i.Encrypted) && string.IsNullOrEmpty(currentPassword))
            throw new PasswordRequiredException("Enter the current archive password.");
        using var guard = File.OpenRead(source.FilePath);
        Test(source, currentPassword, progress, token);

        string temp = Path.Combine(Path.GetDirectoryName(destination)!, ".dancoolzip-" + Guid.NewGuid().ToString("N") + Path.GetExtension(destination));
        DirectoryInfo? scratch = null;
        var buffers = new List<MemoryStream>();
        try
        {
            if (useDisk)
            {
                scratch = Directory.CreateTempSubdirectory("DanCoolZip-copy-");
                string root = Extract(source, null, scratch.FullName, currentPassword, progress, token, preserveTree: true);
                Create(temp, Directory.GetFileSystemEntries(root), kind, PackingLevel.Normal, newPassword, progress, token);
            }
            else
            {
                using var reader = Reader(source, currentPassword);
                var files = new Dictionary<string, StreamWithAttributes>();
                foreach (var item in source.Items.Where(i => !i.IsFolder))
                {
                    var data = new MemoryStream(checked((int)item.Size));
                    buffers.Add(data);
                    ReadEntry(source, currentPassword, reader, item, data, token);
                    data.Position = 0;
                    files.Add(item.Path, new StreamWithAttributes(data, null, item.Modified, null));
                }
                var compressor = new SharpSevenZipCompressor
                {
                    ArchiveFormat = kind == ArchiveKind.Zip ? OutArchiveFormat.Zip : OutArchiveFormat.SevenZip,
                    ZipEncryptionMethod = ZipEncryptionMethod.Aes256,
                    EncryptHeaders = kind == ArchiveKind.SevenZip
                };
                if (kind == ArchiveKind.Zip) compressor.CustomParameters.Add("cu", "on");
                compressor.Compressing += (_, e) => progress?.Report(new("Encrypting files", e.PercentDone));
                token.ThrowIfCancellationRequested();
                compressor.CompressStreamDictionary(files, temp, newPassword);
            }
            token.ThrowIfCancellationRequested();
            using (var copy = Open(temp, newPassword, token))
            {
                if (copy.Items.Any(i => !i.IsFolder && i.Size > 0 && !i.Encrypted))
                    throw new InvalidDataException("The new archive contains unprotected data.");
                Test(copy, newPassword, progress, token);
                progress?.Report(new("Verifying file contents"));
                VerifyCopy(source, currentPassword, copy, newPassword, token);
            }
            EnsureUnchanged(source);
            var zone = source.Parts.Select(part => ReadInternetZone(part.FullName)).FirstOrDefault(value => value != null);
            if (zone != null) File.WriteAllBytes(temp + ":Zone.Identifier", zone);
            token.ThrowIfCancellationRequested();
            File.Move(temp, destination, false);
        }
        finally
        {
            foreach (var data in buffers)
            {
                CryptographicOperations.ZeroMemory(data.GetBuffer());
                data.Dispose();
            }
            if (File.Exists(temp)) File.Delete(temp);
            scratch?.Delete(true);
        }
    }

    private static void VerifyCopy(ArchiveIndex original, string? oldKey, ArchiveIndex copy, string newKey, CancellationToken token)
    {
        Dictionary<string, string> Digests(ArchiveIndex archive, string? password)
        {
            using var reader = Reader(archive, password);
            var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var item in archive.Items)
            {
                token.ThrowIfCancellationRequested();
                for (int i = item.Path.IndexOf('/'); i >= 0; i = item.Path.IndexOf('/', i + 1))
                    hashes.TryAdd(item.Path[..i], "");
                if (item.IsFolder) { hashes.TryAdd(item.Path, ""); continue; }
                using var hash = SHA256.Create();
                using var sink = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write);
                ReadEntry(archive, password, reader, item, sink, token);
                sink.FlushFinalBlock();
                hashes.Add(item.Path, Convert.ToHexString(hash.Hash!));
            }
            return hashes;
        }

        var expected = Digests(original, oldKey);
        var actual = Digests(copy, newKey);
        if (expected.Count != actual.Count || expected.Any(x => actual.GetValueOrDefault(x.Key) != x.Value))
            throw new InvalidDataException("The copy differs from the original.");
    }
}

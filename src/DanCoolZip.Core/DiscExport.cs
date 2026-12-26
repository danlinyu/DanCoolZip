using System.IO.MemoryMappedFiles;
using System.Security.Cryptography;

namespace DanCoolZip.Core;

public static partial class ArchiveEngine
{
    public static bool CanSaveDiscImage(ArchiveIndex archive) => archive.Image != null ||
        archive.Container != null && archive.Format is "ISZ" or "DAA" or "GBI" or "BIN";

    public static void SaveDiscImage(ArchiveIndex archive, string destination,
        IProgress<ArchiveProgress>? progress = null, CancellationToken token = default)
    {
        if (!CanSaveDiscImage(archive)) throw new NotSupportedException("Choose an open disc image.");
        token.ThrowIfCancellationRequested();
        destination = Path.GetFullPath(destination);
        if (!destination.EndsWith(".iso", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a name ending in .iso.");
        if (Path.Exists(destination)) throw new IOException("Choose a new output file.");
        using var guard = new VolumeStream(archive.Parts);
        EnsureUnchanged(archive);
        using Stream source = archive.Image != null ? archive.Image.CreateView(MemoryMappedFileAccess.Read) :
            new FileStream(archive.Container!.Name, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        string stage = Path.Combine(Path.GetDirectoryName(destination)!, $".dancoolzip-{Guid.NewGuid():N}.tmp");
        byte[] buffer = new byte[1024 * 1024];
        bool created = false;
        try
        {
            using (var file = new FileStream(stage, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                created = true;
                byte[] Digest(Stream stream, bool writing)
                {
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    while (stream.Position < stream.Length)
                    {
                        token.ThrowIfCancellationRequested();
                        int n = stream.Read(buffer);
                        if (n == 0) throw new EndOfStreamException();
                        hash.AppendData(buffer, 0, n);
                        if (writing) file.Write(buffer, 0, n);
                        progress?.Report(new(writing ? "Saving image" : "Checking image",
                            (writing ? 0 : 50) + (int)(50 * stream.Position / stream.Length)));
                    }
                    return hash.GetHashAndReset();
                }
                byte[] expected = Digest(source, true);
                file.Flush(true);
                file.Position = 0;
                if (file.Length != source.Length || !expected.SequenceEqual(Digest(file, false)))
                    throw new InvalidDataException("The saved image differs from the source.");
            }
            var zone = archive.Parts.Select(p => ReadInternetZone(p.FullName)).FirstOrDefault(z => z != null);
            if (zone != null) File.WriteAllBytes(stage + ":Zone.Identifier", zone);
            EnsureUnchanged(archive);
            token.ThrowIfCancellationRequested();
            File.Move(stage, destination, false);
            created = false;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(buffer);
            if (created) File.Delete(stage);
        }
    }
}

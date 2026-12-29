namespace DanCoolZip.Core;

public enum ArchiveKind { Zip, SevenZip, Tar, GZip, Xz, Tgz, BZip2, Tbz2, Txz, Iso, ZipX, Lzh, Sfx, Bh, TarZstd }
public enum PackingLevel { Store, Fast, Normal, Maximum }

public sealed record ArchiveItem(int Id, string Path, bool IsFolder, long Size, DateTime Modified, bool Encrypted)
{
    public string Comment { get; init; } = "";
    public uint Crc { get; init; }
    public string Method { get; init; } = "";
}

public sealed class ArchiveIndex : IDisposable
{
    internal ArchiveIndex(FileInfo file, string format, List<ArchiveItem> items, FileInfo[]? parts = null)
    {
        FilePath = file.FullName;
        Parts = parts ?? [file];
        Length = Parts.Sum(part => part.Length);
        ModifiedUtc = file.LastWriteTimeUtc;
        Format = format;
        Items = items.AsReadOnly();
    }

    internal FileInfo[] Parts { get; }
    internal bool Numbered => ArchiveEngine.IsNumbered(FilePath);
    public bool MissingBhChecksums => Format == "BH" && Items.Any(i => i.Comment == ArchiveEngine.MissingBhCrc);
    public bool IsSplit => Parts.Length > 1 || Numbered;
    public int? Revision { get; init; }
    public string[]? ZpaqVolumes => Format == "ZPAQ" && Parts.Length > 1 ? Parts.Select(p => p.FullName).ToArray() : null;
    internal bool IsStream { get; init; }
    internal ProtectedImage? Image { get; init; }
    internal MemoryStream? ProtectedContainer { get; init; }
    internal FileStream? Container { get; init; }
    public int? CodePage { get; init; }
    public string Comment { get; init; } = "";
    public string? LastBackupPath { get; internal set; }
    public bool BackupBeforeEdit { get; set; }
    internal string? BackupName => BackupBeforeEdit ?
        FilePath + "." + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..8] + ".bak" : null;
    public bool CanEditZip => Format == "ZIP" && Container == null && !IsSplit && !Items.Any(x => x.Encrypted) &&
        !Path.GetExtension(FilePath).Equals(".exe", StringComparison.OrdinalIgnoreCase);
    public void Dispose()
    {
        Container?.Dispose();
        Image?.Dispose();
        if (ProtectedContainer != null)
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(ProtectedContainer.GetBuffer());
            ProtectedContainer.Dispose();
        }
    }
    public string FilePath { get; }
    public string Format { get; }
    public long Length { get; }
    public DateTime ModifiedUtc { get; }
    public IReadOnlyList<ArchiveItem> Items { get; }
}

public sealed record ArchiveProgress(string Message, int? Percent = null);
public sealed class PasswordRequiredException(string message, Exception? inner = null) : IOException(message, inner);

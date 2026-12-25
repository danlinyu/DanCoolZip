namespace DanCoolZip.Core;

public enum ArchiveKind { Zip, SevenZip, Tar }
public enum PackingLevel { Store, Fast, Normal, Maximum }

public sealed record ArchiveItem(int Id, string Path, bool IsFolder, long Size, DateTime Modified, bool Encrypted);

public sealed class ArchiveIndex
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
    public bool IsSplit => Parts.Length > 1 || Numbered;
    public string FilePath { get; }
    public string Format { get; }
    public long Length { get; }
    public DateTime ModifiedUtc { get; }
    public IReadOnlyList<ArchiveItem> Items { get; }
}

public sealed record ArchiveProgress(string Message, int? Percent = null);
public sealed class PasswordRequiredException(string message, Exception? inner = null) : IOException(message, inner);

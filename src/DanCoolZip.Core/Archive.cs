namespace DanCoolZip.Core;

public enum ArchiveKind { Zip, SevenZip, Tar }
public enum PackingLevel { Store, Fast, Normal, Maximum }

public sealed record ArchiveItem(int Id, string Path, bool IsFolder, long Size, DateTime Modified, bool Encrypted);

public sealed class ArchiveIndex
{
    internal ArchiveIndex(FileInfo file, string format, List<ArchiveItem> items)
    {
        FilePath = file.FullName;
        Length = file.Length;
        ModifiedUtc = file.LastWriteTimeUtc;
        Format = format;
        Items = items.AsReadOnly();
    }

    public string FilePath { get; }
    public string Format { get; }
    public long Length { get; }
    public DateTime ModifiedUtc { get; }
    public IReadOnlyList<ArchiveItem> Items { get; }
}

public sealed record ArchiveProgress(string Message, int? Percent = null);
public sealed class PasswordRequiredException(string message, Exception? inner = null) : IOException(message, inner);

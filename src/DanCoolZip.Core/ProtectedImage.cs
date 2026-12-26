using System.Buffers.Binary;
using System.IO.MemoryMappedFiles;
using SharpSevenZip;

namespace DanCoolZip.Core;

// Unnamed mappings let each ISO/UDF reader seek independently without leaving an unlocked image file.
internal sealed class ProtectedImage : IDisposable
{
    private readonly MemoryMappedFile storage;
    private readonly long length;
    internal ProtectedImage(long size)
    {
        if (size < 17 * 2048 || size % 2048 != 0)
            throw new InvalidDataException("Invalid disc image size.");
        long limit = Math.Min(16L << 30, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 2);
        if (size > limit)
            throw new NotSupportedException($"This protected image exceeds the memory limit of {limit / 1048576:N0} MiB.");
        length = size;
        storage = MemoryMappedFile.CreateNew(null, size);
    }

    internal Stream CreateView(MemoryMappedFileAccess access) => storage.CreateViewStream(0, length, access);
    public void Dispose() => storage.Dispose();
}

public static partial class ArchiveEngine
{
    private static SharpSevenZipExtractor ImageReader(ProtectedImage image)
    {
        var view = image.CreateView(MemoryMappedFileAccess.Read);
        try { return new(view, false, DiscFileSystem(view, verify: true)); }
        catch { view.Dispose(); throw; }
    }

    private static ProtectedImage UnlockImage(FileInfo source, string password, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        bool isz = source.Extension.Equals(".isz", StringComparison.OrdinalIgnoreCase);
        using var input = source.OpenRead();
        Span<byte> header = stackalloc byte[48];
        input.ReadExactly(header);
        long size = isz ? 2048L * BinaryPrimitives.ReadUInt32LittleEndian(header[12..]) :
            BinaryPrimitives.ReadInt64LittleEndian(header[40..]);
        var image = new ProtectedImage(size);
        try
        {
            using var output = image.CreateView(MemoryMappedFileAccess.ReadWrite);
            if (isz) ExpandDiscToStream(source.FullName, output, false, password, token);
            else ReadExtendedDisc(source.FullName, output, password, token);
            if (output.Position != size) throw new InvalidDataException("Incomplete disc image.");
            token.ThrowIfCancellationRequested();
            return image;
        }
        catch { image.Dispose(); throw; }
    }

    private static bool NeedsExtendedDiscReader(string source)
    {
        if (source.EndsWith(".gbi", StringComparison.OrdinalIgnoreCase)) return true;
        using var input = File.OpenRead(source);
        Span<byte> header = stackalloc byte[24];
        input.ReadExactly(header);
        return BinaryPrimitives.ReadInt32LittleEndian(header[20..]) == 0x110;
    }

    private static void ReadExtendedDisc(string source, Stream output, string? password, CancellationToken token)
    {
#if DISC_READER
        var parts = DiscoverParts(source);
        Stream? OpenPart(int number) => number >= 2 && number <= parts.Length ? parts[number - 1].OpenRead() : null;
        try
        {
            using var input = File.OpenRead(source);
            using var image = FileFormat.Daa.DaaImage.Read(input, password, OpenPart);
            if (image.IsEncrypted && string.IsNullOrEmpty(password))
                throw new PasswordRequiredException("Enter the disc image password.");
            if (image.VolumeCount != parts.Length || image.IsoSize < 17 * 2048 || image.IsoSize % 2048 != 0)
                throw new InvalidDataException("Check the image size and volume sequence.");
            using var limited = new LimitedStream(output, image.IsoSize, token);
            image.CopyIsoTo(input, limited);
            if (limited.Position != image.IsoSize) throw new InvalidDataException("Incomplete disc image.");
        }
        catch (Compression.Registry.ArchivePasswordException ex)
        {
            throw new PasswordRequiredException("Check the disc image password.", ex);
        }
#else
        throw new NotSupportedException("This disc image requires the optional DAA and GBI reader.");
#endif
    }
}

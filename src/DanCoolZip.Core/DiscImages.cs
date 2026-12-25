namespace DanCoolZip.Core;

public static partial class ArchiveEngine
{
    // Converts a single raw CD data track containing 2048-byte ISO sectors.
    internal static void ConvertDiscImage(string source, string destination, CancellationToken token)
    {
        if (!Path.GetExtension(source).Equals(".bin", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("Only raw BIN disc images are supported by this converter.");

        using var input = File.OpenRead(source);
        const int sectorSize = 2352;
        if (input.Length < 17L * sectorSize || input.Length % sectorSize != 0)
            throw new InvalidDataException("The BIN image is not a complete raw CD data track.");

        bool created = false;
        try
        {
            using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            created = true;
            byte[] sector = new byte[sectorSize];
            long count = input.Length / sectorSize;
            for (long i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                input.ReadExactly(sector);
                if (sector[0] != 0 || sector[11] != 0 || !sector.AsSpan(1, 10).SequenceEqual(new byte[] { 255, 255, 255, 255, 255, 255, 255, 255, 255, 255 }))
                    throw new InvalidDataException("Invalid raw CD sector sync pattern.");
                int offset = sector[15] switch
                {
                    1 => 16,
                    2 when sector.AsSpan(16, 4).SequenceEqual(sector.AsSpan(20, 4)) && (sector[18] & 0x20) == 0 => 24,
                    2 => throw new NotSupportedException("Mode 2 Form 2 or invalid subheader is not supported."),
                    _ => throw new NotSupportedException("Only Mode 1 and Mode 2 Form 1 data sectors are supported.")
                };
                if (i == 16 && (sector[offset] != 1 || !sector.AsSpan(offset + 1, 5).SequenceEqual("CD001"u8) || sector[offset + 6] != 1))
                    throw new InvalidDataException("The BIN image does not contain an ISO 9660 primary volume descriptor at sector 16.");
                output.Write(sector, offset, 2048);
            }
        }
        catch
        {
            if (created) File.Delete(destination);
            throw;
        }
    }
}

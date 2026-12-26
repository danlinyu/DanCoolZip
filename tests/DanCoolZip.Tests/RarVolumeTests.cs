using DanCoolZip.Core;
using Xunit;

namespace DanCoolZip.Tests;

public class RarVolumeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Rar4EndMarkerReportsMissingNextVolume(bool next)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, [.. "Rar!\x1a\x07\0"u8, 0, 0, 0x7b, (byte)(next ? 1 : 0), 0, 7, 0]);
            if (next) Assert.Throws<InvalidDataException>(() => ArchiveEngine.CheckRarVolumes([path]));
            else Assert.True(ArchiveEngine.CheckRarVolumes([path]));
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MarkerlessRar4ReportsSplitFile(bool split)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, [.. "Rar!\x1a\x07\0"u8, 0, 0, 0x74, (byte)(split ? 2 : 0), 0, 7, 0]);
            if (split) Assert.Throws<InvalidDataException>(() => ArchiveEngine.CheckRarVolumes([path]));
            else Assert.True(ArchiveEngine.CheckRarVolumes([path]));
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Rar5EndMarkerReportsMissingNextVolume(bool next)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, [.. "Rar!\x1a\x07\x01\0"u8, 0, 0, 0, 0, 3, 5, 0, (byte)(next ? 1 : 0)]);
            if (next) Assert.Throws<InvalidDataException>(() => ArchiveEngine.CheckRarVolumes([path]));
            else Assert.True(ArchiveEngine.CheckRarVolumes([path]));
        }
        finally { File.Delete(path); }
    }
}

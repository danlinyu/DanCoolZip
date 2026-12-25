using DanCoolZip.Core;
using Xunit;

namespace DanCoolZip.Tests;

public class SpanningTests
{
    [Fact]
    public void RawPartsRoundTripAndRejectCollisionsAndGaps()
    {
        string dir = Path.Combine(Path.GetTempPath(), "dc-split-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            byte[] data = new byte[2501];
            new Random(42).NextBytes(data);
            string source = Path.Combine(dir, "source"), prefix = Path.Combine(dir, "parts"), joined = Path.Combine(dir, "joined");
            File.WriteAllBytes(source, data);
            string first = ArchiveEngine.SplitFile(source, prefix, 1000);
            Assert.Equal(prefix + ".001", first);
            Assert.Equal(joined, ArchiveEngine.JoinFile(first, joined));
            Assert.Equal(data, File.ReadAllBytes(joined));
            Assert.Throws<IOException>(() => ArchiveEngine.JoinFile(first, joined));
            Assert.Throws<IOException>(() => ArchiveEngine.SplitFile(source, prefix, 1000));
            byte[] last = File.ReadAllBytes(prefix + ".003");
            File.Delete(prefix + ".003");
            Assert.Throws<InvalidDataException>(() => ArchiveEngine.JoinFile(first, Path.Combine(dir, "truncated")));
            Assert.False(File.Exists(Path.Combine(dir, "truncated")));
            last[5] ^= 1;
            File.WriteAllBytes(prefix + ".003", last);
            Assert.Throws<InvalidDataException>(() => ArchiveEngine.JoinFile(first, Path.Combine(dir, "bad")));
            Assert.False(File.Exists(Path.Combine(dir, "bad")));
            File.Delete(prefix + ".002");
            Assert.Throws<InvalidDataException>(() => ArchiveEngine.JoinFile(first, Path.Combine(dir, "gap")));
            Assert.False(File.Exists(Path.Combine(dir, "gap")));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void CancelledSplitLeavesNoParts()
    {
        string dir = Path.Combine(Path.GetTempPath(), "dc-split-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string source = Path.Combine(dir, "source"), prefix = Path.Combine(dir, "parts");
            File.WriteAllBytes(source, new byte[100]);
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(() => ArchiveEngine.SplitFile(source, prefix, 10, token: cancellation.Token));
            Assert.Single(Directory.GetFiles(dir));
        }
        finally { Directory.Delete(dir, true); }
    }
}

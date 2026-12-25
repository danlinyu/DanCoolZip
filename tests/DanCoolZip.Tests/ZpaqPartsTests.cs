using DanCoolZip.Core;
using Xunit;

namespace DanCoolZip.Tests;

public class ZpaqPartsTests
{
    [Fact]
    public void RejectsNamesThatDoNotStartAtOne()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string a = Path.Combine(root, "part002.zpaq");
            string b = Path.Combine(root, "part003.zpaq");
            File.WriteAllText(a, "a");
            File.WriteAllText(b, "b");
            Assert.Throws<InvalidDataException>(() => ArchiveEngine.OpenZpaqParts([a, b]));
        }
        finally { Directory.Delete(root, true); }
    }
}

using DanCoolZip.Core;
using Xunit;

namespace DanCoolZip.Tests;

public sealed class ProtectedCopyTests : IDisposable
{
    readonly DirectoryInfo root = Directory.CreateTempSubdirectory();
    public void Dispose() => root.Delete(true);

    [Theory]
    [InlineData(ArchiveKind.Zip, ".7z", false)]
    [InlineData(ArchiveKind.SevenZip, ".zip", false)]
    [InlineData(ArchiveKind.Zip, ".zip", true)]
    [InlineData(ArchiveKind.SevenZip, ".7z", true)]
    public void ChangeRequiresAccessAndPreservesOriginal(ArchiveKind kind, string suffix, bool emptyFolder)
    {
        string before = Path.Combine(root.FullName, kind == ArchiveKind.Zip ? "old.zip" : "old.7z");
        string after = Path.Combine(root.FullName, "new" + suffix);
        var docs = root.CreateSubdirectory("资料");
        if (emptyFolder) docs.CreateSubdirectory("empty");
        File.WriteAllText(Path.Combine(docs.FullName, "résumé.txt"), "Example text ☕");
        File.WriteAllBytes(Path.Combine(docs.FullName, "zero"), []);
        ArchiveEngine.Create(before, [docs.FullName], kind, PackingLevel.Normal, "current");
        const string zone = "[ZoneTransfer]\r\nZoneId=3\r\n";
        if (OperatingSystem.IsWindows()) File.WriteAllText(before + ":Zone.Identifier", zone);
        var original = File.ReadAllBytes(before);
        using var archive = ArchiveEngine.Open(before, "current");
        Assert.Equal(emptyFolder, ArchiveEngine.NeedsCopyWorkspace(archive));
        Assert.Throws<PasswordRequiredException>(() => ArchiveEngine.CreateProtectedCopy(archive, after, null, "next", allowWorkspace: true));
        Assert.ThrowsAny<IOException>(() => ArchiveEngine.CreateProtectedCopy(archive, after, "incorrect", "next", allowWorkspace: true));
        Assert.Throws<ArgumentException>(() => ArchiveEngine.CreateProtectedCopy(archive, after, "current", ""));
        Assert.Throws<IOException>(() => ArchiveEngine.CreateProtectedCopy(archive, before, "current", "next"));
        Assert.Throws<OperationCanceledException>(() => ArchiveEngine.CreateProtectedCopy(archive, after, "current", "next", token: new(true)));
        if (emptyFolder) Assert.Throws<InvalidOperationException>(() => ArchiveEngine.CreateProtectedCopy(archive, after, "current", "next"));
        Assert.False(File.Exists(after));
        ArchiveEngine.CreateProtectedCopy(archive, after, "current", "next", allowWorkspace: emptyFolder);
        if (OperatingSystem.IsWindows()) Assert.Equal(zone, File.ReadAllText(after + ":Zone.Identifier"));
        Assert.Equal(original, File.ReadAllBytes(before));
        ArchiveEngine.Test(archive, "current");
        using var result = ArchiveEngine.Open(after, "next");
        ArchiveEngine.Test(result, "next");
        Assert.ThrowsAny<IOException>(() => ArchiveEngine.Test(result, "current"));
        var text = result.Items.Single(i => i.Path == "资料/résumé.txt");
        Assert.True(text.Encrypted);
        Assert.Equal("Example text ☕"u8.ToArray(), ArchiveEngine.Preview(result, text.Id, "next"));
        Assert.Contains(result.Items, i => i.Path == "资料/zero");
        Assert.Equal(emptyFolder, result.Items.Any(i => i.Path == "资料/empty" && i.IsFolder));
        Assert.Empty(root.GetFiles(".dancoolzip-*"));
    }
}

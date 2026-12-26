using System.IO;
using DanCoolZip.Core;

namespace DanCoolZip.Smoke;

static partial class Program
{
    static void CustomNameChecks()
    {
        var date = new DateTime(2025, 6, 30, 17, 30, 45);
        Check(CustomFilename.Expand("${NAME}_%Y%m%d.zip", "Example", date).Name == "Example_20250630.zip", "Custom filename name and date");
        var example = CustomFilename.Expand("%Y-%m-%d_%H-%M-%S.7z", "Example", date);
        Check(example.Name == "2025-06-30_17-30-45.7z" && example.Kind == ArchiveKind.SevenZip, "Custom filename time and format");
        Check(CustomFilename.Expand("backup_%y%m%d.zip", "Example", date).Name == "backup_250630.zip", "Custom filename short year");
        Check(CustomFilename.Expand("", "Example", date).Name == "Example_20250630.zip", "Custom filename default");
        foreach (var kind in Enum.GetValues<ArchiveKind>().Where(k => !ArchiveFormats.OneFile(k) && k != ArchiveKind.Sfx))
            Check(CustomFilename.Expand("${NAME}" + ArchiveFormats.Suffixes[(int)kind].ToUpperInvariant(), "Example", date).Kind == kind, "Custom format " + kind);
        foreach (var bad in new[] { "../bad.zip", "a\\b.zip", "CON.zip", "CON .zip", "com0.zip", "x:%Y.zip", "%Q.zip", "${BAD}.zip", "bad.rar", ".zip", "a.exe", "a.gz", new string('b', 252) + ".zip" })
        {
            bool rejected = false;
            try { CustomFilename.Expand(bad, "Example", date); } catch (InvalidDataException) { rejected = true; }
            Check(rejected, "Reject custom pattern " + bad);
        }
        var verbs = ExplorerIntegration.RegistryPlan(@"C:\DanCoolZip\DanCoolZip.exe");
        Check(verbs.Count(x => x.Value.Contains("--quick-custom")) == 2, "Custom verb for files and folders");
        var temp = Directory.CreateTempSubdirectory("dcz-custom-");
        try
        {
            string path = Path.Combine(temp.FullName, "preferences.json");
            var prefs = new Preferences { CustomNamePattern = "backup_%y%m%d.7z" };
            prefs.Write(path);
            Check(Preferences.Read(path).CustomNamePattern == prefs.CustomNamePattern, "Custom pattern persists");
            File.WriteAllText(path, "{\"CustomNamePattern\":\"../bad.zip\"}");
            bool rejected = false;
            try { Preferences.Read(path); } catch (InvalidDataException) { rejected = true; }
            Check(rejected, "Reject imported unsafe pattern");
        }
        finally { temp.Delete(true); }
    }
}

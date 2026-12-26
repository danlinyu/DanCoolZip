using System.IO;
using DanCoolZip.Core;

namespace DanCoolZip.Smoke;

static partial class Program
{
    static async Task BatchConversionChecks()
    {
        var temp = Directory.CreateTempSubdirectory("dcz-batch-convert-");
        try
        {
            var a = Directory.CreateDirectory(Path.Combine(temp.FullName, "a")).FullName;
            var b = Directory.CreateDirectory(Path.Combine(temp.FullName, "b")).FullName;
            var dest = Directory.CreateDirectory(Path.Combine(temp.FullName, "out")).FullName;
            var input = Path.Combine(temp.FullName, "sample.txt");
            File.WriteAllText(input, "batch content");
            var first = Path.Combine(a, "same.zip");
            var second = Path.Combine(b, "same.zip");
            var protectedFile = Path.Combine(a, "protected.zip");
            ArchiveEngine.Create(first, [input], ArchiveKind.Zip, PackingLevel.Normal);
            File.Copy(first, second);
            ArchiveEngine.Create(protectedFile, [input], ArchiveKind.Zip, PackingLevel.Normal, password: "secret");
            File.WriteAllText(Path.Combine(dest, "same.7z"), "existing");
            var batch = new BatchWindow([first, second, protectedFile], BatchAction.Convert7z, scanBeforeExtract: true);
            Show(batch);
            Check(batch.Folder.IsEnabled && batch.Action.Text == "Convert to 7z", "Batch conversion accepts an initial format and a destination");
            batch.Folder.Text = dest;
            Click(batch.Run);
            await WaitFor(() => batch.Run.IsEnabled);
            var results = batch.Results.ToArray();
            Check(results[0].StartsWith("Converted to ") && results[1].StartsWith("Converted to ") &&
                results[0] != results[1] && results[2].Contains("remove encryption") && batch.Status.Text.Contains("1 failed") &&
                File.ReadAllText(Path.Combine(dest, "same.7z")) == "existing", "Batch conversion avoids collisions and rejects encryption");
            foreach (var result in results.Take(2))
            {
                using var output = ArchiveEngine.Open(result["Converted to ".Length..]);
                Check(ArchiveEngine.Preview(output, output.Items.Single().Id).SequenceEqual(File.ReadAllBytes(input)), "Converted 7z preserves content");
            }
            await Capture(batch, "batch-convert");
            batch.Action.SelectedIndex = (int)BatchAction.ConvertZip;
            Click(batch.Run);
            await WaitFor(() => batch.Run.IsEnabled);
            Check(batch.Results.Take(2).All(r => r.StartsWith("Converted to ") && File.Exists(r["Converted to ".Length..])), "Batch converts to ZIP");
            batch.Close();
        }
        finally { temp.Delete(true); }
    }
}

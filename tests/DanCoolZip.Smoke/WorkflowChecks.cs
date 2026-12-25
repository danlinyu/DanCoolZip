using System.IO;
using DanCoolZip.Core;

namespace DanCoolZip.Smoke;

static partial class Program
{
    static async Task Workflows(DirectoryInfo temp, MainWindow main)
    {
        var root = temp.CreateSubdirectory("Tasks").FullName;
        var sample = Path.Combine(root, "Daily notes.txt");
        File.WriteAllText(sample, "original");
        var create = new CreateWindow([sample]);
        Show(create);
        Check(create.Format.Items.Count == ArchiveFormats.Suffixes.Length, "All writers in the format picker");
        foreach (var format in Enum.GetValues<ArchiveKind>())
        {
            create.Format.SelectedIndex = (int)format;
            Check(create.Kind == format && create.SolidMode.HasValue == (format is ArchiveKind.SevenZip or ArchiveKind.Sfx) &&
                create.Protect.IsEnabled == ArchiveFormats.SupportsPassword(format) &&
                create.Split.IsEnabled == ArchiveFormats.SupportsSplit(format) &&
                CommandLine.OutputFormat("test" + ArchiveFormats.Suffixes[(int)format]) == format, "Options for " + format);
        }
        create.Format.SelectedIndex = (int)ArchiveKind.Zip;
        create.Traditional.IsChecked = true;
        create.Split.Text = "None";
        Check(!create.ReadLimits(), "Traditional split ZIP needs a size");
        create.Split.Text = "10";
        Check(create.Traditional.IsVisible && create.ReadLimits() && create.Error.Text.Length == 0 && create.VolumeBytes == 10 * 1048576, "WinZip parts option");
        await Capture(create, "create-winzip");
        create.Close();

        var preferences = new Preferences { DefaultFormat = ArchiveKind.Tgz, BackupZip = true, RecycleZipBackup = true, Threads = 3, Accent = "Teal", SmartExtract = true };
        var prefs = Path.Combine(root, "prefs.json");
        preferences.Write(prefs);
        Check(Preferences.Read(prefs) == preferences, "Export and import settings");
        File.WriteAllText(prefs, "{\"Threads\":65}");
        try { Preferences.Read(prefs); throw new Exception("Invalid thread limit accepted"); }
        catch (InvalidDataException) { Check(true, "Reject invalid settings"); }
        var settings = new SettingsWindow(preferences);
        Show(settings);
        await Capture(settings, "settings");
        Check(settings.Smart.IsChecked == true && settings.Backup.IsChecked == true && settings.Recycle.IsChecked == true && settings.Threads.Text == "3" &&
            settings.Format.SelectedIndex == (int)ArchiveKind.Tgz, "Settings controls reflect saved choices");
        settings.Close();

        await main.LaunchAsync(["--quick-zip", sample]);
        var zip = Path.ChangeExtension(sample, ".zip");
        Check(File.Exists(zip) && main.AddButton.IsEnabled, "Quick ZIP opens an editable archive");
        Click(main.ToolsButton);
        Check(main.ConvertItem.IsEnabled && main.EditMenu.IsEnabled && main.SmartItem.IsEnabled && main.EncodingItem.IsEnabled, "ZIP tools available");
        main.ToolsMenu.IsOpen = false;
        main.Files.SelectedIndex = 0;
        var export = await main.ExportSelectionAsync();
        Check(export.Length == 1 && File.ReadAllText(export[0]) == "original", "Prepare file bytes for clipboard and drag out");
        await main.LaunchAsync(["--smart", zip]);
        Check(File.ReadAllText(Path.Combine(root, "Daily notes (1).txt")) == "original", "Smart extraction keeps both files");
        await main.MergeToAsync(root, ConflictMode.KeepBoth);
        Check(File.ReadAllText(Path.Combine(root, "Daily notes (2).txt")) == "original", "Merge preserves existing names");
        string outer = Path.Combine(root, "outer.zip");
        ArchiveEngine.Create(outer, [zip], ArchiveKind.Zip, PackingLevel.Normal);
        await main.OpenAsync(outer);
        string copy = Path.Combine(root, "working.zip");
        File.Copy(zip, copy);
        using (var child = ArchiveEngine.Open(copy)) ArchiveEngine.RenameZip(child, "Daily notes.txt", "Changed.txt");
        await main.ImportWorkingCopyAsync(Path.GetFileName(zip), copy, true);
        using (var updated = ArchiveEngine.Open(outer))
            Check(ArchiveEngine.Preview(updated, 0).SequenceEqual(File.ReadAllBytes(copy)), "Changed nested ZIP is saved to its parent");
        await main.LaunchAsync(["--quick-7z", sample]);
        var seven = Path.ChangeExtension(sample, ".7z");
        Check(File.Exists(seven) && main.AddButton.IsEnabled, "Quick 7z allows changes with a backup");
        var nested = new MainWindow(false, zip);
        Show(nested);
        await nested.OpenAsync(zip);
        Click(nested.ToolsButton);
        Check(!nested.EditMenu.IsEnabled && !nested.SmartItem.IsEnabled && !nested.AddButton.IsEnabled, "Nested copy cannot be edited in place");
        nested.ToolsMenu.IsOpen = false;
        nested.Close();

        var batch = new BatchWindow([zip, seven, zip]);
        Show(batch);
        Check(batch.Sources.Items.Count == 2, "Batch removes repeated archive paths");
        Click(batch.Run);
        await WaitFor(() => batch.Run.IsEnabled);
        Check(batch.Meter.Value == 100 && batch.Results.All(r => r == "Test passed"), "Batch tests both formats");
        var dest = Directory.CreateDirectory(Path.Combine(root, "Output")).FullName;
        batch.Action.SelectedIndex = 1;
        batch.Folder.Text = dest;
        Click(batch.Run);
        await WaitFor(() => batch.Run.IsEnabled);
        var results = Directory.GetFiles(dest, "*.txt", SearchOption.AllDirectories);
        Check(results.Length == 2 && results.All(file => File.ReadAllText(file) == "original") &&
            batch.Results.All(r => r.StartsWith("Extracted to ")), "Concurrent extraction keeps colliding folders separate");
        await Capture(batch, "batch");
        batch.Close();
        var damaged = Path.Combine(root, "bad.zip");
        File.WriteAllText(damaged, "invalid data");
        var mixed = new BatchWindow([zip, damaged]);
        Show(mixed);
        Click(mixed.Run);
        await WaitFor(() => mixed.Run.IsEnabled);
        Check(mixed.Results.First() == "Test passed" && mixed.Results.Last().StartsWith("Failed:"), "A damaged archive does not stop the batch");
        mixed.Close();
    }
}

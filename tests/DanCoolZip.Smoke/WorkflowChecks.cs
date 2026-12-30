using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using DanCoolZip.Core;

namespace DanCoolZip.Smoke;

static partial class Program
{
    static async Task Workflows(DirectoryInfo temp, MainWindow main)
    {
        var root = temp.CreateSubdirectory("Tasks").FullName;
        var sample = Path.Combine(root, "Daily notes.txt");
        File.WriteAllText(sample, "original");
        var monitor = new WorkingCopyDialog(main, sample, SHA256.HashData(File.ReadAllBytes(sample)));
        Show(monitor);
        await Task.Delay(1400);
        var continueButton = monitor.ContinueButton;
        await Capture(monitor, "working-copy");
        Check(!continueButton.IsEnabled, "Monitor waits for a saved change");
        var replacement = sample + ".new";
        File.WriteAllText(replacement, "edited");
        File.Move(replacement, sample, true);
        await WaitFor(() => continueButton.IsEnabled);
        Check(continueButton.IsEnabled, "Monitor detects stable rename-on-save");
        using (var locked = new FileStream(sample, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await WaitFor(() => !continueButton.IsEnabled);
            Check(!continueButton.IsEnabled, "Monitor retries a locked file");
        }
        await WaitFor(() => continueButton.IsEnabled);
        Check(continueButton.IsEnabled, "Monitor recovers after lock release");
        monitor.Close();
        File.WriteAllText(sample, "original");
        var create = new CreateWindow([sample]);
        Show(create);
        Check(create.Format.Items.Count == ArchiveFormats.Suffixes.Length, "All writers in the format picker");
        Check(create.Preset.SelectedIndex == (int)CompressionPreset.Custom && create.Format.IsEnabled, "Custom preserves manual settings");
        create.Preset.SelectedIndex = (int)CompressionPreset.Fast;
        Check(create.Kind == ArchiveKind.Zip && create.Level == PackingLevel.Fast && !create.Format.IsEnabled &&
            create.Threads.IsEnabled && !create.Compression.IsEnabled, "Fast chooses ZIP and allows a thread limit");
        create.Protect.IsChecked = true;
        create.Preset.SelectedIndex = (int)CompressionPreset.Balanced;
        Check(create.Protect.IsChecked == true && create.Kind == ArchiveKind.Zip && create.Error.Text.Length > 0,
            "Changing presets cannot remove encryption");
        create.Protect.IsChecked = false;
        create.Preset.SelectedIndex = (int)CompressionPreset.Balanced;
        Check(create.Kind == ArchiveKind.TarZstd && create.Level == PackingLevel.Normal && !create.Protect.IsEnabled &&
            !create.Split.IsEnabled && create.Threads.IsEnabled, "Balanced chooses Zstandard at Normal compression");
        await Capture(create, "create-balanced");
        create.Preset.SelectedIndex = (int)CompressionPreset.Maximum;
        Check(create.Kind == ArchiveKind.SevenZip && create.Level == PackingLevel.Maximum && create.SolidMode == true &&
            create.Protect.IsEnabled && create.Split.IsEnabled, "Maximum chooses solid 7z");
        create.Preset.SelectedIndex = (int)CompressionPreset.Smart;
        await WaitFor(() => create.CreateButton.IsEnabled);
        Check(create.Kind == ArchiveKind.Zip && create.Level == PackingLevel.Fast, "Smart chooses ZIP for a short note");
        await Capture(create, "create-smart");
        create.Preset.SelectedIndex = (int)CompressionPreset.Custom;
        Check(create.Format.IsEnabled && create.Compression.IsEnabled, "Custom restores editable options");
        foreach (var format in Enum.GetValues<ArchiveKind>())
        {
            create.Format.SelectedIndex = (int)format;
            Check(create.Kind == format && create.SolidMode.HasValue == (format is ArchiveKind.SevenZip or ArchiveKind.Sfx) &&
                create.Protect.IsEnabled == ArchiveFormats.SupportsPassword(format) &&
                create.Split.IsEnabled == ArchiveFormats.SupportsSplit(format) &&
                CommandLine.OutputFormat("test" + ArchiveFormats.Suffixes[(int)format]) == format, "Options for " + format);
        }
        create.Format.SelectedIndex = (int)ArchiveKind.Bh;
        Check(!create.Threads.IsEnabled && create.SplitNote.Text.Contains("BZip2"), "BH writer describes the Maximum setting");
        await Capture(create, "create-bh");
        create.Format.SelectedIndex = (int)ArchiveKind.Zip;
        create.Protect.IsChecked = true;
        Check(create.Remember.IsVisible && create.Remember.IsChecked == false, "Saving a new archive password is opt-in");
        await Capture(create, "create-protected");
        create.Remember.IsChecked = true;
        create.Protect.IsChecked = false;
        Check(!create.Remember.IsVisible && create.Remember.IsChecked == false, "Clearing password protection clears the save request");
        create.Traditional.IsChecked = true;
        create.Split.Text = "None";
        Check(!create.ReadLimits(), "Traditional split ZIP needs a size");
        create.Split.Text = "10";
        Check(create.Traditional.IsVisible && create.ReadLimits() && create.Error.Text.Length == 0 && create.VolumeBytes == 10 * 1048576, "WinZip parts option");
        await Capture(create, "create-winzip");
        create.Close();

        var preferences = new Preferences { DefaultFormat = ArchiveKind.Tgz, BackupZip = true, RecycleZipBackup = true, Threads = 3, Accent = "Teal", SmartExtract = true, ScanOnOpen = true };
        var prefs = Path.Combine(root, "prefs.json");
        preferences.Write(prefs);
        Check(Preferences.Read(prefs) == preferences, "Export and import settings");
        File.WriteAllText(prefs, "{\"Threads\":65}");
        try { Preferences.Read(prefs); throw new Exception("Invalid thread limit accepted"); }
        catch (InvalidDataException) { Check(true, "Reject invalid settings"); }
        var settings = new SettingsWindow(preferences);
        Show(settings);
        await Capture(settings, "settings");
        Check(settings.ScanOnOpen.IsChecked == true && settings.Smart.IsChecked == true && settings.Backup.IsChecked == true && settings.Recycle.IsChecked == true && settings.Threads.Text == "3" &&
            settings.Format.SelectedIndex == (int)ArchiveKind.Tgz, "Settings controls reflect saved choices");
        settings.CustomPattern.Text = "${NAME}_%Y.7z";
        Check(settings.PatternExample.Text.Contains("Example_") && settings.PatternExample.Text.EndsWith(".7z"), "Live custom filename example");
        settings.Close();
        var custom = new MainWindow(false, options: new Preferences { CustomNamePattern = "custom.7z" });
        Show(custom);
        await custom.LaunchAsync(["--quick-custom", sample]);
        await custom.LaunchAsync(["--quick-custom", sample]);
        Check(File.Exists(Path.Combine(root, "custom.7z")) && File.Exists(Path.Combine(root, "custom (1).7z")), "Custom archive creates 7z and preserves existing file");
        custom.Close();

        var multi = Directory.CreateDirectory(Path.Combine(root, "Multi")).FullName;
        var first = Path.Combine(multi, "one.txt");
        var second = Path.Combine(multi, "two.txt");
        var folder = Directory.CreateDirectory(Path.Combine(multi, "folder")).FullName;
        Directory.CreateDirectory(Path.Combine(folder, "empty"));
        Directory.CreateDirectory(Path.Combine(folder, "nested"));
        File.WriteAllText(first, "one");
        File.WriteAllText(second, "two");
        File.WriteAllText(Path.Combine(folder, "nested", "three.txt"), "three");
        string[] selection = [first, second, folder, first];
        bool HasSelection(string archivePath)
        {
            using var archive = ArchiveEngine.Open(archivePath);
            var files = archive.Items.Where(item => !item.IsFolder).ToDictionary(
                item => item.Path.Replace('\\', '/'), item => System.Text.Encoding.UTF8.GetString(ArchiveEngine.Preview(archive, item.Id)));
            return files.Count == 3 && files.GetValueOrDefault("one.txt") == "one" &&
                files.GetValueOrDefault("two.txt") == "two" && files.GetValueOrDefault("folder/nested/three.txt") == "three" &&
                archive.Items.Any(item => item.IsFolder && item.Path.Replace('\\', '/').TrimEnd('/') == "folder/empty");
        }
        await main.LaunchAsync(["--quick-zip", .. selection]);
        var multiZip = Path.Combine(multi, "Multi.zip");
        Check(File.Exists(multiZip) && HasSelection(multiZip), "Quick ZIP combines files and folders, including empty directories");
        var originalZip = File.ReadAllBytes(multiZip);
        await main.LaunchAsync(["--quick-zip", .. selection]);
        Check(originalZip.SequenceEqual(File.ReadAllBytes(multiZip)) && HasSelection(Path.Combine(multi, "Multi (1).zip")),
            "Quick ZIP keeps an existing archive unchanged");
        await main.LaunchAsync(["--quick-7z", .. selection]);
        Check(HasSelection(Path.Combine(multi, "Multi.7z")), "Quick 7z combines files and folders");
        var multiCustom = new MainWindow(false, options: new Preferences { CustomNamePattern = "${NAME}-custom.7z" });
        Show(multiCustom);
        await multiCustom.LaunchAsync(["--quick-custom", .. selection]);
        Check(HasSelection(Path.Combine(multi, "Multi-custom.7z")), "Custom quick archive uses the selection folder name");
        multiCustom.Close();
        var other = Directory.CreateDirectory(Path.Combine(root, "Other")).FullName;
        var otherFile = Path.Combine(other, "other.txt");
        File.WriteAllText(otherFile, "other");
        await main.LaunchAsync(["--quick-zip", first, otherFile]);
        using (var mixedParents = ArchiveEngine.Open(Path.Combine(multi, "Multi (2).zip")))
            Check(mixedParents.Items.Count(item => !item.IsFolder) == 2 &&
                mixedParents.Items.Any(item => item.Path == "other.txt"), "Quick ZIP accepts sources from different folders");
        bool rejectedInsideFolder = false;
        try { await main.LaunchAsync(["--quick-zip", first, multi]); }
        catch (IOException) { rejectedInsideFolder = true; }
        Check(rejectedInsideFolder, "Quick archive rejects output inside a selected folder");

        const string shellPrefix = "DANCOOLZIP_SELECTED_";
        const string unrelatedName = "DANCOOLZIP_SELECTED_NOT_A_CHUNK";
        string? unrelatedBefore = Environment.GetEnvironmentVariable(unrelatedName);
        var payload = Directory.CreateDirectory(Path.Combine(root, "Payload")).FullName;
        var longPaths = Enumerable.Range(0, 240).Select(i => Path.Combine(payload,
            $"文件 {i:D3} " + new string('x', 145) + ".txt")).ToArray();
        foreach (var path in longPaths) File.WriteAllText(path, Path.GetFileName(path));
        var existing = Path.Combine(payload, "Payload.zip");
        File.WriteAllText(existing, "existing archive");
        try
        {
            Environment.SetEnvironmentVariable(unrelatedName, "keep");
            Environment.SetEnvironmentVariable(shellPrefix + "0000", string.Join('|', longPaths.Take(120)));
            Environment.SetEnvironmentVariable(shellPrefix + "0001", string.Join('|', longPaths.Skip(120)));
            Check(longPaths.Sum(path => path.Length + 1) > 32767, "Shell selection exceeds the command line limit");
            await main.LaunchAsync(["--quick-zip", "--shell-selection", "240", "2"]);
            using (var archive = ArchiveEngine.Open(Path.Combine(payload, "Payload (1).zip")))
            {
                var item = archive.Items.Single(entry => entry.Path == Path.GetFileName(longPaths[0]));
                Check(archive.Items.Count(entry => !entry.IsFolder) == 240 &&
                    System.Text.Encoding.UTF8.GetString(ArchiveEngine.Preview(archive, item.Id)) == Path.GetFileName(longPaths[0]) &&
                    File.ReadAllText(existing) == "existing archive", "Long Unicode shell selection creates one archive and keeps the existing file");
            }
            Check(Environment.GetEnvironmentVariable(shellPrefix + "0000") == null &&
                Environment.GetEnvironmentVariable(shellPrefix + "0001") == null &&
                Environment.GetEnvironmentVariable(unrelatedName) == "keep", "Shell selection variables are cleared without changing unrelated variables");

            bool InvalidSelection(string[] args, string? chunk0, string? chunk1 = null)
            {
                Environment.SetEnvironmentVariable(shellPrefix + "0000", chunk0);
                Environment.SetEnvironmentVariable(shellPrefix + "0001", chunk1);
                bool rejected = false;
                try { MainWindow.ExpandShellSelection(args); }
                catch (InvalidDataException) { rejected = true; }
                return rejected && Environment.GetEnvironmentVariable(shellPrefix + "0000") == null &&
                    Environment.GetEnvironmentVariable(shellPrefix + "0001") == null;
            }
            Check(InvalidSelection(["--quick-zip", "--shell-selection", "2", "2"], longPaths[0]), "Missing shell chunk rejects the whole selection");
            Check(InvalidSelection(["--quick-zip", "--shell-selection", "2", "1"], longPaths[0]), "Mismatched shell selection count is rejected");
            Check(InvalidSelection(["--quick-zip", "--shell-selection", "bad", "1"], longPaths[0]), "Malformed shell selection count is rejected");
            Check(InvalidSelection(["--quick-zip", "--shell-selection", "2", "1"], longPaths[0] + "|"), "Empty shell selection path is rejected");
            Check(InvalidSelection(["--quick-zip", "--shell-selection", "1", "1"], "relative.txt"), "Relative shell selection path is rejected");
            Check(InvalidSelection(["--open", "--shell-selection", "1", "1"], longPaths[0]), "Unsupported shell selection verb is rejected");
        }
        finally
        {
            Environment.SetEnvironmentVariable(shellPrefix + "0000", null);
            Environment.SetEnvironmentVariable(shellPrefix + "0001", null);
            Environment.SetEnvironmentVariable(unrelatedName, unrelatedBefore);
        }

        await main.LaunchAsync(["--quick-zip", sample]);
        var zip = Path.ChangeExtension(sample, ".zip");
        Check(File.Exists(zip) && main.AddButton.IsEnabled, "Quick ZIP opens an editable archive");
        Click(main.ToolsButton);
        Check(main.ConvertItem.IsEnabled && main.EditMenu.IsEnabled && main.SmartItem.IsEnabled && main.EncodingItem.IsEnabled, "ZIP tools available");
        main.ToolsMenu.IsOpen = false;
        main.Files.SelectedIndex = 0;
        var export = await main.ExportSelectionAsync();
        Check(export.Length == 1 && File.ReadAllText(export[0]) == "original", "Prepare file bytes for clipboard and drag out");
        CheckVirtualFile(root, File.ReadAllBytes(export[0]));
        await main.LaunchAsync(["--smart", zip]);
        Check(File.ReadAllText(Path.Combine(root, "Daily notes (1).txt")) == "original", "Smart extraction keeps both files");
        await main.MergeToAsync(root, ConflictMode.KeepBoth);
        Check(File.ReadAllText(Path.Combine(root, "Daily notes (2).txt")) == "original", "Merge preserves existing names");
        bool prompted = false;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        timer.Tick += async (_, _) =>
        {
            var dialog = Application.Current.Windows.OfType<ConflictWindow>().FirstOrDefault();
            if (dialog == null) return;
            timer.Stop();
            dialog.Left = -14000;
            var row = ((StackPanel)dialog.Content).Children.OfType<StackPanel>().Single();
            await Capture(dialog, "conflict");
            Click(row.Children.OfType<Button>().Single(b => Equals(b.Content, "Skip")));
            prompted = true;
        };
        timer.Start();
        try { await main.MergeToAsync(root, ConflictMode.KeepBoth, true); }
        finally { timer.Stop(); }
        Check(prompted && !File.Exists(Path.Combine(root, "Daily notes (3).txt")), "Ask for a merge decision and skip the conflict");
        var secured = Path.Combine(root, "protected.7z");
        var changed = Path.Combine(root, "changed.zip");
        await main.ProtectAsync(secured, "one", false, false);
        await main.ProtectAsync(changed, "two", false, false);
        using (var passwordCopy = ArchiveEngine.Open(changed, "two"))
            Check(passwordCopy.Items.Single().Encrypted && ArchiveEngine.Preview(passwordCopy, 0, "two").SequenceEqual(File.ReadAllBytes(sample)) &&
                main.Status.Text.Contains("Verified") && File.Exists(secured), "Desktop protects a copy and changes its password");
        Check(MainWindow.CanOpenInNotepad("notes.TXT") && !MainWindow.CanOpenInNotepad("notes.txt.exe") &&
            !MainWindow.CanOpenInNotepad("archive.zip"), "Only .txt working copies offer Notepad");
        string outer = Path.Combine(root, "outer.zip");
        ArchiveEngine.Create(outer, [zip], ArchiveKind.Zip, PackingLevel.Normal);
        await main.OpenAsync(outer);
        string copy = Path.Combine(root, "working.zip");
        File.Copy(zip, copy);
        using (var child = ArchiveEngine.Open(copy)) ArchiveEngine.RenameZip(child, "Daily notes.txt", "Changed.txt");
        var before = File.ReadAllBytes(outer);
        bool refused = false;
        try { await main.ImportWorkingCopyAsync(Path.GetFileName(zip), copy, true, SHA256.HashData(File.ReadAllBytes(zip))); }
        catch (IOException) { refused = true; }
        Check(refused && before.SequenceEqual(File.ReadAllBytes(outer)), "Reject a working copy changed after confirmation");
        await main.ImportWorkingCopyAsync(Path.GetFileName(zip), copy, true, SHA256.HashData(File.ReadAllBytes(copy)));
        using (var updated = ArchiveEngine.Open(outer))
            Check(ArchiveEngine.Preview(updated, 0).SequenceEqual(File.ReadAllBytes(copy)), "Changed nested ZIP is saved to its parent");
        string sevenParent = Path.Combine(root, "nested-parent.7z");
        ArchiveEngine.Create(sevenParent, [copy], ArchiveKind.SevenZip, PackingLevel.Normal);
        using (var parent = ArchiveEngine.Open(sevenParent))
            ArchiveEngine.RepackWithEdit(parent, new(ArchiveEngine.RepackEditKind.ReplaceFile, parent.Items.Single().Id, zip));
        using (var parent = ArchiveEngine.Open(sevenParent))
            Check(ArchiveEngine.Preview(parent, parent.Items.Single().Id).SequenceEqual(File.ReadAllBytes(zip)), "ZIP working copy saved inside 7z");
        string sevenChild = Path.Combine(root, "nested-child.7z");
        ArchiveEngine.Create(sevenChild, [sample], ArchiveKind.SevenZip, PackingLevel.Normal);
        string zipParent = Path.Combine(root, "nested-parent.zip");
        ArchiveEngine.Create(zipParent, [sevenChild], ArchiveKind.Zip, PackingLevel.Normal);
        using (var child = ArchiveEngine.Open(sevenChild))
            ArchiveEngine.RepackWithEdit(child, new(ArchiveEngine.RepackEditKind.ReplaceFile, child.Items.Single().Id, copy));
        await main.OpenAsync(zipParent);
        await main.ImportWorkingCopyAsync(Path.GetFileName(sevenChild), sevenChild, true);
        using (var parent = ArchiveEngine.Open(zipParent))
            Check(ArchiveEngine.Preview(parent, parent.Items.Single().Id).SequenceEqual(File.ReadAllBytes(sevenChild)), "7z working copy saved inside ZIP");
        await main.LaunchAsync(["--quick-7z", sample]);
        var seven = Path.ChangeExtension(sample, ".7z");
        Check(File.Exists(seven) && main.AddButton.IsEnabled, "Quick 7z allows changes with a backup");
        Click(main.ToolsButton);
        Check(main.EditMenu.IsEnabled && main.ProtectItem.IsEnabled && !main.ArchiveCommentItem.IsEnabled, "7z exposes supported edit commands");
        main.ToolsMenu.IsOpen = false;
        var nested = new MainWindow(false, zip, preferences);
        Show(nested);
        await nested.OpenAsync(zip);
        Check(!new Preferences().ScanOnOpen && nested.Status.Text.Contains("Windows antivirus scanned 1 file"),
            "Optional antivirus scan completes before browsing a nested ZIP");
        Click(nested.ToolsButton);
        Check(!nested.EditMenu.IsEnabled && !nested.SmartItem.IsEnabled && !nested.AddButton.IsEnabled, "Nested copy cannot be edited in place");
        nested.ToolsMenu.IsOpen = false;
        nested.Close();

        var batch = new BatchWindow([zip, seven, zip], scanBeforeExtract: true);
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

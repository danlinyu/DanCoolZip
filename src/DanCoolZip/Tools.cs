using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls.Primitives;
using DanCoolZip.Core;
using Microsoft.Win32;

namespace DanCoolZip;

public partial class MainWindow
{
    internal async Task LaunchAsync(string[] args)
    {
        args = ExpandShellSelection(args);
        if (args is ["--split-file", var split]) { await SplitFileAsync(split); return; }
        if (args is ["--join-file", var first]) { await JoinFileAsync(first); return; }
        if (args is ["--quick-custom", .. var customSources] && customSources.Length > 0)
        {
            await QuickCreateAsync(customSources);
            return;
        }
        if (args is ["--quick-zip" or "--quick-7z", .. var sources] && sources.Length > 0)
        {
            await QuickCreateAsync(sources, args[0] == "--quick-zip" ? ArchiveKind.Zip : ArchiveKind.SevenZip);
            return;
        }
        if (args is ["--batch" or "--batch-test" or "--batch-scan" or "--batch-extract" or "--batch-zip" or "--batch-7z", ..])
        {
            ShowBatch(args[1..], args[0] switch
            {
                "--batch-scan" => BatchAction.Scan,
                "--batch-extract" => BatchAction.Extract,
                "--batch-zip" => BatchAction.ConvertZip,
                "--batch-7z" => BatchAction.Convert7z,
                _ => BatchAction.Test
            });
            return;
        }
        if (args is ["--compress", ..] && args.Length > 1)
        {
            await NewAsync(args[1..]);
            return;
        }
        if (args is not ["--open" or "--extract" or "--smart" or "--test" or "--scan" or "--repair", var path])
        {
            await ReceiveAsync(args);
            return;
        }
        if (args[0] == "--repair") { await ChooseRepairAsync(path); return; }
        var previous = browser;
        await OpenAsync(path);
        if (browser == null || browser == previous) return;
        switch (args[0])
        {
            case "--extract": await ExtractToAsync(Path.GetDirectoryName(browser.Archive.FilePath)!); break;
            case "--smart": await ExtractToAsync(Path.GetDirectoryName(browser.Archive.FilePath)!, true); break;
            case "--test": await TestAsync(); break;
            case "--scan" when !preferences.ScanOnOpen: await ScanAsync(); break;
        }
    }

    internal static string[] ExpandShellSelection(string[] args)
    {
        if (!args.Contains("--shell-selection")) return args;
        const string prefix = "DANCOOLZIP_SELECTED_";
        const int maxChunks = 1024;
        var values = new Dictionary<int, string>();
        for (int i = 0; i < maxChunks; i++)
        {
            string name = prefix + i.ToString("D4", CultureInfo.InvariantCulture);
            if (Environment.GetEnvironmentVariable(name) is not string value) continue;
            Environment.SetEnvironmentVariable(name, null);
            values.Add(i, value);
        }

        if (args is not ["--quick-zip" or "--quick-7z" or "--quick-custom" or "--compress" or
            "--batch-test" or "--batch-scan" or "--batch-extract" or "--batch-zip" or "--batch-7z",
            "--shell-selection", var countText, var chunksText] ||
            !int.TryParse(countText, NumberStyles.None, CultureInfo.InvariantCulture, out int count) ||
            count is < 1 or > 100000 ||
            !int.TryParse(chunksText, NumberStyles.None, CultureInfo.InvariantCulture, out int chunks) ||
            chunks < 1 || values.Count != chunks)
            throw new InvalidDataException("Invalid shell selection.");

        var paths = new List<string>(count);
        var invalidNameChars = Path.GetInvalidFileNameChars();
        var invalidPathChars = Path.GetInvalidPathChars();
        for (int i = 0; i < chunks; i++)
        {
            if (!values.TryGetValue(i, out string? value)) throw new InvalidDataException("Missing shell selection chunk.");
            foreach (string path in value.Split('|'))
            {
                if (!Path.IsPathFullyQualified(path) || path.IndexOfAny(invalidPathChars) >= 0 ||
                    path[Path.GetPathRoot(path)!.Length..].Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                        .Any(part => part.IndexOfAny(invalidNameChars) >= 0))
                    throw new InvalidDataException("Invalid shell selection path.");
                paths.Add(path);
                if (paths.Count > count) throw new InvalidDataException("Shell selection count does not match.");
            }
        }
        if (paths.Count != count) throw new InvalidDataException("Shell selection count does not match.");
        return [args[0], .. paths];
    }

    private void ToolsClick(object sender, RoutedEventArgs e)
    {
        ToolsMenu.PlacementTarget = ToolsButton;
        ToolsMenu.Placement = PlacementMode.Bottom;
        ToolsMenu.IsOpen = true;
    }

    private void ToolsOpened(object sender, RoutedEventArgs e)
    {
        ExportDiscItem.Visibility = browser != null && ArchiveEngine.CanSaveDiscImage(browser.Archive) ? Visibility.Visible : Visibility.Collapsed;
        ExportDiscItem.IsEnabled = !blocked;
        ZpaqHistoryItem.IsEnabled = !blocked && browser?.Archive.Format == "ZPAQ";
        EditMenu.IsEnabled = CanChangeArchive;
        ArchiveCommentItem.IsEnabled = CanChangeZip;
        SaveCurrentItem.IsEnabled = !blocked && browser != null && browser.Archive.Items.Any(x => x.Encrypted);
        ProtectItem.IsEnabled = !blocked && browser != null && browser.Archive.Items.Any(x => !x.IsFolder);
        InfoItem.IsEnabled = browser != null;
        ConvertItem.IsEnabled = !blocked && browser != null && !browser.Archive.Items.Any(i => i.Encrypted);
        EncodingItem.IsEnabled = !blocked && browser?.Archive.Format is "ZIP" or "BH" or "ALZ" or "ACE";
        MergeItem.IsEnabled = !blocked && browser != null && ExtractButton.IsEnabled;
        SmartItem.IsEnabled = !blocked && browser is { ReadOnly: false } && ExtractButton.IsEnabled;
        RecycleMenu.IsEnabled = !blocked && browser is { ReadOnly: false } && CanRecycle(browser.Archive);
        ScanItem.IsEnabled = browser != null && ScanButton.IsEnabled;
        GalleryItem.IsEnabled = browser != null && GalleryButton.IsEnabled;
        try
        {
            ExplorerItem.Header = ExplorerIntegration.IsInstalled(Environment.ProcessPath!) ?
                "Remove Explorer integration…" : "Enable Explorer integration…";
            ExplorerItem.IsEnabled = true;
        }
        catch (Exception ex) { ExplorerItem.IsEnabled = false; ExplorerItem.ToolTip = ex.Message; }
    }

    private async void ExplorerClick(object sender, RoutedEventArgs e)
    {
        try
        {
            string path = Environment.ProcessPath!;
            bool remove = ExplorerIntegration.IsInstalled(path);
            string message = remove
                ? "Remove DanCoolZip from the Explorer menu, Preview pane and list of default apps for this Windows account?"
                : $"Add DanCoolZip to the Explorer menu and list of default apps for this Windows account? This also enables available archive previews and keeps existing preview handlers. Keep this copy in place.\n\n{path}";
            if (MessageBox.Show(this, message, "Explorer integration", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            ExplorerItem.IsEnabled = false;
            string? notice = await Task.Run(() => remove ? ExplorerIntegration.Remove() : ExplorerIntegration.Install(path));
            if (notice != null) MessageBox.Show(this, notice, "Explorer integration");
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Explorer integration"); }
        finally { ExplorerItem.IsEnabled = true; }
    }

    private void DefaultsClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!ExplorerIntegration.IsInstalled(Environment.ProcessPath!))
            {
                MessageBox.Show(this, "Enable Explorer integration from Tools first.", "Default apps");
                return;
            }
            Process.Start(new ProcessStartInfo("ms-settings:defaultapps?registeredAppUser=DanCoolZip") { UseShellExecute = true });
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Default apps"); }
    }

    private async void SaveCurrentClick(object sender, RoutedEventArgs e)
    {
        if (blocked || job != null || browser == null || !browser.Archive.Items.Any(x => x.Encrypted)) return;
        var archive = browser.Archive;
        await RunAsync("Checking the current password", archive.FilePath, password, (key, progress, token) =>
        {
            if (string.IsNullOrEmpty(key)) throw new PasswordRequiredException("Enter the current password.");
            ArchiveEngine.Test(archive, key, progress, token);
            return () => PasswordWindow.Choose(this, false, Path.GetFileName(archive.FilePath), key);
        });
    }

    private void RecoverClick(object sender, RoutedEventArgs e) => PasswordWindow.Recover(this);

    private void PasswordsClick(object sender, RoutedEventArgs e) => PasswordWindow.Choose(this, false);

    private string? PickRepairSource()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose a damaged archive",
            Filter = "ZIP, ZIPX, split ZIP and BH archives|*.zip;*.zipx;*.z01;*.zip.001;*.bh|All files|*.*"
        };
        if (browser?.Archive is { Format: "ZIP" or "BH" } archive)
            dialog.FileName = archive.FilePath;
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private async void RepairClick(object sender, RoutedEventArgs e)
    {
        if (PickRepairSource() is { } path) await ChooseRepairAsync(path);
    }

    private async void TestRepairClick(object sender, RoutedEventArgs e)
    {
        if (PickRepairSource() is not { } path) return;
        bool save = false;
        await RunAsync("Checking recoverable files", path, browser?.Archive.FilePath == path ? password : null, (_, progress, token) =>
        {
            var (recoverable, skipped) = ArchiveEngine.TestRepair(path, progress, token);
            return () =>
            {
                var summary = $"Recoverable files: {recoverable:N0}. Skipped entries: {skipped:N0}.";
                SetStatus(summary);
                if (recoverable == 0)
                    MessageBox.Show(this, "No intact, supported, unencrypted files were found.", "Test repair");
                else
                    save = MessageBox.Show(this, $"{summary}\n\nSave the verified files to a new ZIP?", "Test repair",
                        MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
            };
        });
        if (save) await ChooseRepairAsync(path);
    }

    private async Task ChooseRepairAsync(string source)
    {
        string name = Path.GetFileNameWithoutExtension(source);
        if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && Path.GetExtension(source).TrimStart('.').All(char.IsAsciiDigit))
            name = Path.GetFileNameWithoutExtension(name);
        var dialog = new SaveFileDialog
        {
            Title = "Save recovered files in a new ZIP",
            FileName = name + ".repaired.zip",
            InitialDirectory = Path.GetDirectoryName(source),
            AddExtension = true,
            DefaultExt = ".zip",
            Filter = "ZIP archive|*.zip",
            OverwritePrompt = false
        };
        while (dialog.ShowDialog(this) == true)
        {
            if (File.Exists(dialog.FileName))
            {
                MessageBox.Show(this, "Choose a new file name. Repair keeps existing files intact.", "Repair archive");
                continue;
            }
            await RepairAsync(source, dialog.FileName);
            return;
        }
    }

    internal Task RepairAsync(string source, string destination) =>
        RunAsync("Recovering files", source, null, (_, progress, token) =>
        {
            var result = ArchiveEngine.RepairToZip(source, destination, progress, token);
            var message = $"Recovered {result.Recovered:N0} files. Skipped {result.Skipped:N0} entries. Original unchanged.";
            return PrepareView(ArchiveEngine.Open(result.FilePath, token: token), null, progress, token,
                message, Path.GetDirectoryName(result.FilePath));
        });

    private async void ScanClick(object sender, RoutedEventArgs e) => await ScanAsync();

    internal Task ScanAsync()
    {
        if (browser == null) return Task.CompletedTask;
        var archive = browser.Archive;
        return RunAsync("Scanning with Windows antivirus", archive.FilePath, password, (key, progress, token) =>
        {
            var result = ArchiveEngine.Scan(archive, key, progress, token);
            return () =>
            {
                if (result.BlockedPath == null)
                {
                    SetStatus(ScanSummary(result));
                    return;
                }
                ReportBlocked(archive.FilePath, result);
            };
        });
    }

    static string ScanSummary(ScanResult result) => result.FilesScanned == 0 ? "No nonempty files to scan." :
        $"Windows antivirus scanned {result.FilesScanned:N0} {(result.FilesScanned == 1 ? "file" : "files")} and reported no threats.";

    void ReportBlocked(string path, ScanResult result)
    {
        bool same = string.Equals(browser?.Archive.FilePath, path, StringComparison.OrdinalIgnoreCase);
        if (same)
        {
            blocked = true;
            AddButton.IsEnabled = GalleryButton.IsEnabled = PreviewButton.IsEnabled = false;
            SetPreview(false);
            RefreshSelection();
        }
        string reason = result.BlockedByPolicy ? "Windows policy blocked this file." : "Your antivirus flagged this file.";
        string action = same ? "Preview, editing and extraction are disabled for this archive." : "DanCoolZip did not open this archive.";
        MessageBox.Show(this, $"{reason}\n\n{result.BlockedPath}\n\n{action}", "Archive blocked", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}

using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using DanCoolZip.Core;
using Microsoft.Win32;

namespace DanCoolZip;

public partial class MainWindow
{
    internal static string BhSummary(string file, CancellationToken token)
    {
        var counts = ArchiveEngine.InspectBhMethods(file, token);
        string methods = counts.Count == 0 ? "No file records" :
            string.Join(", ", counts.Select(pair => $"method {pair.Key} × {pair.Value}"));
        return $"{file} · {methods}";
    }

    private async void BhMethodsClick(object sender, RoutedEventArgs e)
    {
        var choose = new OpenFileDialog { Title = "Inspect BlakHole compression methods", Filter = "BlakHole archives|*.bh", Multiselect = true };
        if (choose.ShowDialog(this) != true) return;
        var files = choose.FileNames;
        await RunAsync("Reading BH headers", "", null, (_, progress, token) =>
        {
            var rows = new List<string> { "File counts by method. Use Test to check file contents.", "" };
            foreach (var file in files)
            {
                token.ThrowIfCancellationRequested();
                progress.Report(new(Path.GetFileName(file)));
                try { rows.Add(BhSummary(file, token)); }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
                { rows.Add($"{file} · {ex.Message}"); }
            }
            return () => ZipPrompt("BlakHole methods", string.Join(Environment.NewLine, rows), true, true);
        });
    }

    private async void SaveDiscClick(object sender, RoutedEventArgs e)
    {
        if (job != null || blocked || browser == null || !ArchiveEngine.CanSaveDiscImage(browser.Archive)) return;
        var archive = browser.Archive;
        var picker = new SaveFileDialog
        {
            Title = "Save an unencrypted ISO copy",
            Filter = "Disc image (*.iso)|*.iso",
            FileName = Path.GetFileNameWithoutExtension(archive.FilePath) + ".iso",
            OverwritePrompt = false
        };
        if (picker.ShowDialog(this) != true) return;
        if (archive.Items.Any(x => x.Encrypted) && MessageBox.Show(this,
            "The ISO will contain all files without password protection. Save this copy?", "Save disc image",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        string target = picker.FileName;
        await RunAsync("Saving disc image", archive.FilePath, password, (_, progress, token) =>
        {
            ArchiveEngine.SaveDiscImage(archive, target, progress, token);
            return () => ShowFileResult("Verified ISO copy", target);
        });
    }

    private async void ZpaqHistoryClick(object sender, RoutedEventArgs e)
    {
        if (job != null || blocked || browser?.Archive.Format != "ZPAQ") return;
        var archive = browser.Archive;
        var paths = archive.ZpaqVolumes ?? [archive.FilePath];
        IReadOnlyList<ZpaqRevision>? revisions = null;
        await RunAsync("Reading backup history", archive.FilePath, password, (key, _, token) =>
        {
            var list = ArchiveEngine.ListZpaqRevisions(paths, token, key);
            return () => revisions = list;
        });
        if (revisions == null || browser?.Archive != archive) return;
        var versions = new ListBox { MaxHeight = 280, MinHeight = 90, Margin = new Thickness(0, 14, 0, 14) };
        foreach (var version in revisions.Reverse())
        {
            string date = DateTime.TryParseExact(version.Timestamp, "yyyyMMddHHmmss", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var stamp) ? stamp.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : version.Timestamp;
            versions.Items.Add(new ListBoxItem { Content = $"Version {version.Number}     {date}", Tag = version.Number, Padding = new Thickness(8) });
        }
        versions.SelectedIndex = 0;
        var open = new Button { Content = "Open version", IsDefault = true, Style = (Style)FindResource("Primary") };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(0, 0, 8, 0) };
        var controls = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, open } };
        var panel = new StackPanel
        {
            Margin = new Thickness(20),
            Children = {
            new TextBlock { Text = "Select a version to browse or extract. The backup stays unchanged.", TextWrapping = TextWrapping.Wrap },
            versions, controls }
        };
        var window = new Window
        {
            Owner = this,
            Title = "ZPAQ version history",
            Content = panel,
            Width = 435,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.Height,
            Style = (Style)FindResource("BaseWindow")
        };
        open.Click += (_, _) => window.DialogResult = true;
        if (window.ShowDialog() == true && versions.SelectedItem is ListBoxItem { Tag: int number })
            await OpenRevisionAsync(paths, number);
    }

    internal Task OpenRevisionAsync(string[] paths, int number) =>
        RunAsync("Reading backup version", paths[0], password, (key, _, token) =>
        {
            var selection = new Browser(ArchiveEngine.OpenZpaqRevision(paths, number, token, key));
            return () =>
            {
                Display(selection, key);
                SetStatus($"ZPAQ version {number} · Select files to extract.");
            };
        });
}

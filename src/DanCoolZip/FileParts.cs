using System.IO;
using System.Windows;
using System.Windows.Controls;
using DanCoolZip.Core;
using Microsoft.Win32;

namespace DanCoolZip;

public partial class MainWindow
{
    async void SplitFileClick(object sender, RoutedEventArgs e)
    {
        var select = new OpenFileDialog { Title = "Split a file into numbered parts" };
        if (select.ShowDialog(this) != true) return;
        await SplitFileAsync(select.FileName);
    }

    async Task SplitFileAsync(string source)
    {
        var raw = ZipPrompt("Part size in MiB", "100");
        if (raw == null) return;
        if (!int.TryParse(raw, out int size) || size <= 0)
        {
            MessageBox.Show(this, "Enter a positive whole number of MiB.", "Split file");
            return;
        }
        var save = new SaveFileDialog
        {
            Title = "Choose a base name for .001, .002 and later parts",
            FileName = Path.GetFileName(source) + ".part",
            InitialDirectory = Path.GetDirectoryName(source),
            AddExtension = false,
            OverwritePrompt = false
        };
        if (save.ShowDialog(this) != true) return;
        string prefix = save.FileName;
        await RunAsync("Splitting file", prefix, null, (_, progress, token) =>
        {
            string first = ArchiveEngine.SplitFile(source, prefix, size * 1048576L, progress, token);
            return () => ShowFileResult("First part", first);
        });
    }

    async void JoinFileClick(object sender, RoutedEventArgs e)
    {
        var select = new OpenFileDialog { Title = "Select the first part", Filter = "First part (*.001)|*.001" };
        if (select.ShowDialog(this) != true) return;
        await JoinFileAsync(select.FileName);
    }

    async Task JoinFileAsync(string first)
    {
        string name = Path.GetFileNameWithoutExtension(first);
        if (name.EndsWith(".part", StringComparison.OrdinalIgnoreCase)) name = name[..^5];
        var save = new SaveFileDialog
        {
            Title = "Save joined file under a new name",
            FileName = name,
            InitialDirectory = Path.GetDirectoryName(first),
            AddExtension = false,
            OverwritePrompt = false
        };
        if (save.ShowDialog(this) != true) return;
        string output = save.FileName;
        await RunAsync("Joining parts", output, null, (_, progress, token) =>
        {
            string joined = ArchiveEngine.JoinFile(first, output, progress, token);
            return () => ShowFileResult("Joined file", joined);
        });
    }

    void ShowFileResult(string title, string path)
    {
        if (browser == null) MessageBox.Show(this, path, title, MessageBoxButton.OK, MessageBoxImage.Information);
        else SetStatus(title + " · " + path, Path.GetDirectoryName(path));
    }

    async void MergeClick(object sender, RoutedEventArgs e)
    {
        if (blocked || browser == null || !ExtractButton.IsEnabled || sender is not MenuItem { Tag: string value } ||
            !Enum.TryParse<ConflictMode>(value == "Ask" ? "KeepBoth" : value, out var mode)) return;
        var choose = new OpenFolderDialog { Title = "Extract into this folder and merge matching folders" };
        if (choose.ShowDialog(this) != true) return;
        string destination = choose.FolderName;
        if (mode == ConflictMode.Overwrite && MessageBox.Show(this,
            $"Replace matching files in this folder and its subfolders?\n\n{destination}",
            "Overwrite files", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        await MergeToAsync(destination, mode, value == "Ask");
    }

    internal Task MergeToAsync(string destination, ConflictMode mode, bool ask = false)
    {
        if (blocked || browser == null) return Task.CompletedTask;
        var archive = browser.Archive;
        var ids = Files.SelectedItems.Count == 0 ? null : Browser.GetIds(Files.SelectedItems.Cast<Node>());
        return RunAsync("Merging files", archive.FilePath, password, (key, progress, token) =>
        {
            ArchiveEngine.Merge(archive, ids, destination, mode, key, progress, token, ask ? item => ConflictWindow.Show(this, item) : null);
            return () => SetStatus("Merged into " + destination, destination);
        });
    }
}

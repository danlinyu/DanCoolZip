using System.Diagnostics;
using System.IO;
using System.Windows;
using DanCoolZip.Core;
using Microsoft.Win32;

namespace DanCoolZip;

public partial class MainWindow
{
    async void ConvertClick(object sender, RoutedEventArgs e)
    {
        if (blocked || browser == null || job != null) return;
        var source = browser.Archive;
        var dialog = new SaveFileDialog
        {
            Title = "Convert all files to a new archive",
            FileName = Path.GetFileNameWithoutExtension(source.FilePath),
            Filter = string.Join('|', ArchiveFormats.Suffixes.Select(ext => $"{ext[1..].ToUpperInvariant()} (*{ext})|*{ext}")),
            FilterIndex = source.Format == "ZIP" ? 2 : 1,
            AddExtension = true
        };
        if (dialog.ShowDialog(this) != true) return;
        string target = dialog.FileName;
        await RunAsync("Converting archive", source.FilePath, password, (_, progress, token) =>
        {
            ArchiveEngine.ConvertArchive(source, target, CommandLine.OutputFormat(target), progress, token);
            var result = new Browser(ArchiveEngine.Open(target));
            return () => { Display(result, null); SetStatus("Converted to " + target, Path.GetDirectoryName(target)); };
        });
    }

    async void EditCopyClick(object sender, RoutedEventArgs e)
    {
        if (!CanChangeZip || Files.SelectedItems.Count != 1 || Files.SelectedItem is not Node { IsFolder: false, Item: not null } file) return;
        var archive = browser!.Archive;
        var picker = new OpenFolderDialog { Title = "Choose where to keep the working copy" };
        if (picker.ShowDialog(this) != true) return;
        string? copy = null;
        string parent = picker.FolderName;
        await RunAsync("Saving working copy", archive.FilePath, null, (_, progress, token) =>
        {
            var folder = ArchiveEngine.Extract(archive, [file.Item.Id], parent, progress: progress, token: token, preserveTree: true);
            return () => copy = Path.Combine(folder, file.Path);
        });
        if (copy == null) return;
        try
        {
            // Show the folder. Never launch an archive member or automate the editor.
            Process.Start(new ProcessStartInfo(Path.GetDirectoryName(copy)!) { UseShellExecute = true });
        }
        catch (Exception ex) { SetStatus(ex.Message); }
        var answer = MessageBox.Show(this,
            $"Edit and save this copy in your editor, then close the file.\n\n{copy}\n\nChoose OK to replace the ZIP entry. Cancel keeps the ZIP unchanged. Your copy stays on disk.",
            "Update " + file.Name, MessageBoxButton.OKCancel, MessageBoxImage.Information, MessageBoxResult.Cancel);
        if (answer == MessageBoxResult.OK && browser?.Archive == archive)
            await ChangeZipAsync("Update from working copy", (a, t) => ArchiveEngine.ReplaceZipFile(a, file.Path, copy, t));
    }
}

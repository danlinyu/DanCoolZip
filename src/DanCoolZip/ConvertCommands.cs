using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using DanCoolZip.Core;
using Microsoft.Win32;

namespace DanCoolZip;

public partial class MainWindow
{
    async void ProtectClick(object sender, RoutedEventArgs e)
    {
        if (blocked || job != null || browser == null) return;
        var source = browser.Archive;
        var save = new SaveFileDialog
        {
            Title = "Change password or encrypt a copy",
            FileName = Path.GetFileNameWithoutExtension(source.FilePath) + " - protected",
            Filter = "7z with encrypted names (*.7z)|*.7z|ZIP with visible names (*.zip)|*.zip",
            AddExtension = true,
            OverwritePrompt = false
        };
        if (save.ShowDialog(this) != true) return;
        bool disk = ArchiveEngine.NeedsCopyWorkspace(source);
        if (disk && MessageBox.Show(this, "This archive exceeds 256 MiB or has empty folders. Allow temporary unencrypted files in your Windows temp folder? DanCoolZip removes the folder after use. A crash could leave files behind.",
            "Temporary files", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        var next = Dialogs.NewPassword(this, save.FileName.EndsWith(".7z", StringComparison.OrdinalIgnoreCase));
        if (next == null) return;
        await ProtectAsync(save.FileName, next.Value.Password, disk, next.Value.Remember);
    }

    internal Task ProtectAsync(string destination, string newKey, bool disk, bool remember)
    {
        if (blocked || browser == null) return Task.CompletedTask;
        var source = browser.Archive;
        return RunAsync("Creating protected copy", source.FilePath, password, (key, progress, token) =>
        {
            ArchiveEngine.CreateProtectedCopy(source, destination, key, newKey, progress, token, disk);
            var result = new Browser(ArchiveEngine.Open(destination, newKey));
            return () =>
            {
                Display(result, newKey);
                SetStatus("Verified protected copy. Original unchanged.", Path.GetDirectoryName(destination));
                if (remember) PasswordWindow.Choose(this, false, Path.GetFileName(destination), newKey);
            };
        });
    }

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
        bool nested = Path.GetExtension(copy).Equals(".zip", StringComparison.OrdinalIgnoreCase);
        try
        {
            byte[] original = await FileDigest(copy);
            if (nested)
            {
                var child = new MainWindow(false) { Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner };
                child.Loaded += async (_, _) =>
                {
                    await child.OpenAsync(copy);
                    if (child.browser == null) child.Close();
                };
                child.ShowDialog();
            }
            else
            {
                // Leave the choice of editor to the user. Never launch an archive member.
                Process.Start(new ProcessStartInfo(Path.GetDirectoryName(copy)!) { UseShellExecute = true });
                if (MessageBox.Show(this, $"Edit and save the copy in your editor, then close the file.\n\n{copy}\n\nChoose OK to check for changes.",
                    "Working copy", MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK) return;
            }
            byte[] edited = await FileDigest(copy);
            if (original.AsSpan().SequenceEqual(edited))
            {
                SetStatus("Working copy unchanged. ZIP kept as is.", Path.GetDirectoryName(copy));
                return;
            }
            if (!CanChangeZip || browser?.Archive != archive) return;
            if (MessageBox.Show(this, $"Replace {file.Path} in {browser.Root.Name} with the edited copy?\n\n{copy}\n\nThe working copy stays on disk.",
                "Update ZIP", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
                await ImportWorkingCopyAsync(file.Path, copy, nested);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Working copy", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    static async Task<byte[]> FileDigest(string path)
    {
        await using var input = File.OpenRead(path);
        return await SHA256.HashDataAsync(input);
    }

    internal Task ImportWorkingCopyAsync(string name, string path, bool nested) =>
        ChangeZipAsync("Update from working copy", (archive, token) =>
        {
            using var guard = File.OpenRead(path);
            if (nested)
            {
                using var child = ArchiveEngine.Open(path, token: token);
                if (!child.CanEditZip) throw new InvalidDataException("The edited copy must be a single unencrypted ZIP.");
                ArchiveEngine.Test(child, token: token);
            }
            ArchiveEngine.ReplaceZipFile(archive, name, path, token);
        });
}

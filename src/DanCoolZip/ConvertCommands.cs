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
        if (!CanChangeArchive || Files.SelectedItems.Count != 1 || Files.SelectedItem is not Node { IsFolder: false, Item: not null } file) return;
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
        bool nested = IsEditableArchiveName(copy);
        try
        {
            byte[] original = await FileDigest(copy);
            byte[]? selectedDigest = null;
            if (nested)
            {
                var child = new MainWindow(false, options: preferences) { Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner };
                child.Loaded += async (_, _) =>
                {
                    await child.OpenAsync(copy);
                    if (child.browser == null) child.Close();
                };
                child.ShowDialog();
            }
            else
            {
                if (CanOpenInNotepad(copy))
                {
                    var choice = MessageBox.Show(this, $"Open this saved text copy in Windows Notepad?\n\n{copy}\n\nChoose No to edit it yourself.",
                        "Open in editor", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
                    if (choice == MessageBoxResult.Cancel) return;
                    if (choice == MessageBoxResult.Yes)
                    {
                        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "notepad.exe")) { UseShellExecute = false };
                        start.ArgumentList.Add(copy);
                        Process.Start(start);
                    }
                }
                var monitor = new WorkingCopyDialog(this, copy, original);
                if (monitor.ShowDialog() != true) return;
                selectedDigest = monitor.SelectedDigest;
            }
            byte[] edited = await FileDigest(copy);
            if (selectedDigest != null && !selectedDigest.AsSpan().SequenceEqual(edited))
                throw new IOException("The working copy changed again. Please start the update again.");
            if (original.AsSpan().SequenceEqual(edited))
            {
                SetStatus("Working copy unchanged. Archive kept as is.", Path.GetDirectoryName(copy));
                return;
            }
            if (!CanChangeArchive || browser?.Archive != archive) return;
            string rebuildNotice = ArchiveEngine.CanRepack(archive)
                ? "\n\nThe archive will be rebuilt. Compression settings and metadata can change. The original will be kept as a dated .bak copy."
                : "";
            if (MessageBox.Show(this, $"Replace {file.Path} in {browser.Root.Name} with the edited copy?\n\n{copy}\n\nThe working copy stays on disk.{rebuildNotice}",
                "Update archive", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
                await ImportWorkingCopyAsync(file.Path, copy, nested, edited);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Working copy", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    internal static bool CanOpenInNotepad(string path) => Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase);

    static bool IsEditableArchiveName(string path) =>
        new[] { ".zip", ".7z", ".tar", ".tgz", ".tbz2", ".txz", ".tar.gz", ".tar.bz2", ".tar.xz", ".tar.zst", ".tzst", ".bh", ".lzh", ".lha" }
            .Any(suffix => path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));

    static async Task<byte[]> FileDigest(string path)
    {
        await using var input = File.OpenRead(path);
        return await SHA256.HashDataAsync(input);
    }

    internal async Task ImportWorkingCopyAsync(string name, string path, bool nested, byte[]? expectedDigest = null)
    {
        if (!CanChangeArchive || browser == null) return;
        var archive = browser.Archive;
        var item = archive.Items.SingleOrDefault(x => !x.IsFolder && x.Path == name)
            ?? throw new InvalidDataException("The selected entry is no longer available.");
        using var guard = File.OpenRead(path);
        if (expectedDigest != null)
        {
            var latest = await SHA256.HashDataAsync(guard);
            if (!expectedDigest.AsSpan().SequenceEqual(latest))
                throw new IOException("The working copy changed after confirmation. The archive was left unchanged.");
            if (browser?.Archive != archive || !CanChangeArchive) return;
        }
        if (nested)
        {
            bool verified = false;
            await RunAsync("Testing nested archive", path, null, (_, progress, token) =>
            {
                try
                {
                    using var child = ArchiveEngine.Open(path, token: token);
                    if (!child.CanEditZip && !ArchiveEngine.CanRepack(child))
                        throw new InvalidDataException("The edited copy must be a single unencrypted editable archive.");
                    ArchiveEngine.Test(child, progress: progress, token: token);
                }
                catch (PasswordRequiredException ex)
                {
                    throw new InvalidDataException("The edited copy must be unencrypted.", ex);
                }
                return () => verified = true;
            });
            if (!verified || browser?.Archive != archive || !CanChangeArchive) return;
        }
        if (CanChangeZip)
            await ChangeZipAsync("Update from working copy", (a, t) => ArchiveEngine.ReplaceZipFile(a, name, path, t));
        else
            await EditAsync([], [], new(ArchiveEngine.RepackEditKind.ReplaceFile, item.Id, path), rebuildConfirmed: true);
    }
}

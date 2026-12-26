using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using DanCoolZip.Core;
using Microsoft.Win32;

namespace DanCoolZip;

public partial class MainWindow
{
    bool CanChangeArchive => !blocked && job == null && browser?.CanAddOrDelete == true;
    bool CanChangeZip => !blocked && job == null && browser?.Editable == true;

    string? ZipPrompt(string title, string initial, bool multiline = false, bool readOnly = false)
    {
        var input = new TextBox
        {
            Text = initial,
            Margin = new Thickness(16),
            MinWidth = 360,
            MinHeight = multiline ? 180 : 28,
            AcceptsReturn = multiline,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            IsReadOnly = readOnly
        };
        var ok = new Button { Content = readOnly ? "Close" : "Save", IsDefault = true, MinWidth = 80, Margin = new Thickness(4) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80, Margin = new Thickness(4) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(12) };
        buttons.Children.Add(ok); if (!readOnly) buttons.Children.Add(cancel);
        var panel = new DockPanel(); DockPanel.SetDock(buttons, Dock.Bottom); panel.Children.Add(buttons); panel.Children.Add(input);
        var window = new Window
        {
            Title = title,
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = multiline ? 700 : 450,
            Height = multiline ? 520 : 170,
            MinWidth = 420,
            Content = panel,
            Background = Background,
            Foreground = Foreground
        };
        ok.Click += (_, _) => window.DialogResult = true;
        return window.ShowDialog() == true ? input.Text : null;
    }

    internal static bool CanRecycle(ArchiveIndex archive)
    {
        if (archive.IsSplit || archive.Revision != null || archive.MissingBhChecksums ||
            !ArchiveFormats.Extensions.Contains(Path.GetExtension(archive.FilePath), StringComparer.OrdinalIgnoreCase) ||
            Path.GetExtension(archive.FilePath).ToLowerInvariant() is ".asar" or ".zpaq" or ".001" or ".z01") return false;
        try
        {
            var file = new FileInfo(archive.FilePath);
            if (file.FullName.StartsWith(@"\\", StringComparison.Ordinal) || new DriveInfo(file.Directory!.Root.FullName).DriveType != DriveType.Fixed ||
                !file.Exists || file.Length != archive.Length || file.LastWriteTimeUtc != archive.ModifiedUtc ||
                file.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
            for (var item = file.Directory; item != null; item = item.Parent)
                if (item.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    void RecycleClick(object sender, RoutedEventArgs e)
    {
        if (job == null && browser != null) OfferRecycle(browser.Archive);
    }

    void OfferRecycle(ArchiveIndex archive)
    {
        if (blocked || browser is not { ReadOnly: false } || browser.Archive != archive) return;
        if (!CanRecycle(archive)) { SetStatus("Kept the archive. Reopen it to check for changes."); return; }
        string path = archive.FilePath;
        if (MessageBox.Show(this, $"Move this archive to the Recycle Bin?\n\n{path}\n\nIf Windows offers permanent deletion, choose Cancel to keep the archive.",
            "Recycle archive", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        try
        {
            if (!CanRecycle(archive)) { SetStatus("Kept the archive because it changed."); return; }
            SendToRecycleBin(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException or ArgumentException)
        {
            if (File.Exists(path)) { SetStatus("Kept the original archive."); return; }
        }
        if (File.Exists(path)) return;
        try { recent.Forget(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SetStatus("Could not update recent archives."); }
        CloseArchive();
    }

    static void SendToRecycleBin(string path) =>
        Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path,
            Microsoft.VisualBasic.FileIO.UIOption.AllDialogs,
            Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin,
            Microsoft.VisualBasic.FileIO.UICancelOption.ThrowException);

    void OfferBackupToWindows(ArchiveIndex previous)
    {
        if (!preferences.RecycleZipBackup || previous.LastBackupPath is not string path || !File.Exists(path)) return;
        try
        {
            // The shell may not support recycling on remote or removable volumes.
            if (new DriveInfo(Path.GetPathRoot(path)!).DriveType == DriveType.Fixed)
            {
                SendToRecycleBin(path);
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException or ArgumentException)
        {
            if (!File.Exists(path)) return;
        }
        SetStatus("Backup kept at " + path, Path.GetDirectoryName(path));
    }

    Task ChangeZipAsync(string title, Action<ArchiveIndex, CancellationToken> action)
    {
        if (!CanChangeZip) return Task.CompletedTask;
        var archive = browser!.Archive; string folder = current?.Path ?? "";
        return RunAsync(title, archive.FilePath, null, (_, _, token) =>
        {
            action(archive, token);
            var next = new Browser(ArchiveEngine.Open(archive.FilePath, token: token, codePage: archive.CodePage));
            return () => { Display(next, null, folder); SetStatus(title + " complete"); OfferBackupToWindows(archive); };
        });
    }

    Task RepackChangeAsync(ArchiveEngine.RepackEdit edit) => EditAsync([], [], edit);

    Task ReplaceEntryAsync(Node node, string file) => CanChangeZip
        ? ChangeZipAsync("Replace file", (a, t) => ArchiveEngine.ReplaceZipFile(a, node.Path, file, t))
        : RepackChangeAsync(new(ArchiveEngine.RepackEditKind.ReplaceFile, node.Item!.Id, file));

    async void RenameClick(object sender, RoutedEventArgs e)
    {
        if (!CanChangeArchive || Files.SelectedItems.Count != 1 || Files.SelectedItem is not Node node) return;
        string? name = ZipPrompt("Rename", node.Name);
        if (name == null || name == node.Name) return;
        if (name.Length == 0 || name.Contains('/') || name.Contains('\\')) { MessageBox.Show(this, "Enter one file or folder name."); return; }
        string target = node.Parent?.Path is { Length: > 0 } parent ? parent + "/" + name : name;
        if (!CanChangeZip)
        {
            if (node.Item != null) await RepackChangeAsync(new(ArchiveEngine.RepackEditKind.Rename, node.Item.Id, name));
            else MessageBox.Show(this, "This folder has no separate archive entry. Rename its files individually.");
            return;
        }
        await ChangeZipAsync("Rename", (a, t) => ArchiveEngine.RenameZip(a, node.Path, target, t));
    }

    async void NewFolderClick(object sender, RoutedEventArgs e)
    {
        if (!CanChangeArchive || current == null) return;
        string? name = ZipPrompt("New folder", "New folder");
        if (name == null) return;
        if (name.Length == 0 || name.Contains('/') || name.Contains('\\')) { MessageBox.Show(this, "Enter one folder name."); return; }
        string path = current.Path == "" ? name : current.Path + "/" + name;
        if (!CanChangeZip)
        {
            await RepackChangeAsync(new(ArchiveEngine.RepackEditKind.CreateFolder, 0, path));
            return;
        }
        await ChangeZipAsync("Create folder", (a, t) => ArchiveEngine.CreateZipFolder(a, path, t));
    }

    async void ReplaceClick(object sender, RoutedEventArgs e)
    {
        if (!CanChangeArchive || Files.SelectedItems.Count != 1 || Files.SelectedItem is not Node { IsFolder: false } node) return;
        var picker = new OpenFileDialog { Title = "Replace " + node.Name };
        if (picker.ShowDialog(this) == true) await ReplaceEntryAsync(node, picker.FileName);
    }

    async void AddFolderClick(object sender, RoutedEventArgs e)
    {
        if (!CanChangeArchive || current == null) return;
        var picker = new OpenFolderDialog { Title = "Add folder" };
        if (picker.ShowDialog(this) == true) await EditAsync([picker.FolderName], []);
    }

    async void CommentClick(object sender, RoutedEventArgs e)
    {
        if (blocked || job != null || browser == null || Files.SelectedItems.Count > 1) return;
        var node = Files.SelectedItem as Node;
        if (node != null && node.Item == null) { MessageBox.Show(this, "This folder has no archive entry or comment."); return; }
        bool editable = CanChangeZip;
        string comment = node == null ? browser.Archive.Comment : node.Item!.Comment;
        string? updated = ZipPrompt((node == null ? "Archive comment" : "Entry comment") + (comment.Length == 0 ? " (empty)" : ""), comment, true, !editable);
        if (editable && updated != null && updated != comment)
            await ChangeZipAsync("Update comment", (a, t) => ArchiveEngine.SetZipComment(a, node?.Path, updated, t));
    }

    async void EditTextClick(object sender, RoutedEventArgs e)
    {
        if (blocked || job != null || browser == null || Files.SelectedItems.Count != 1 || Files.SelectedItem is not Node { IsFolder: false, Item: not null } node) return;
        if (node.Item.Size > 4 * 1024 * 1024) { MessageBox.Show(this, "Text files must be 4 MiB or smaller."); return; }
        var archive = browser.Archive; bool editable = CanChangeArchive;
        (string Text, bool Bom, string Ending)? loaded = null;
        await RunAsync("Open text", archive.FilePath, password, (key, _, token) =>
        {
            byte[] bytes = ArchiveEngine.Preview(archive, node.Item.Id, key, token);
            bool bom = bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf });
            string text = new UTF8Encoding(false, true).GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
            if (text.Any(c => char.IsControl(c) && c != '\r' && c != '\n' && c != '\t')) throw new InvalidDataException("This file is not plain UTF-8 text.");
            string stripped = text.Replace("\r\n", "");
            bool crlf = text.Contains("\r\n"), lf = stripped.Contains('\n'), cr = stripped.Contains('\r');
            if ((crlf ? 1 : 0) + (lf ? 1 : 0) + (cr ? 1 : 0) > 1) throw new InvalidDataException("Mixed line endings cannot be edited safely.");
            string ending = crlf ? "\r\n" : cr ? "\r" : "\n";
            return () => loaded = (text, bom, ending);
        });
        if (loaded is not { } value) return;
        string? result = ZipPrompt("Text: " + node.Name, value.Text, true, !editable);
        if (!editable || result == null || result == value.Text || !CanChangeArchive || browser?.Archive != archive) return;
        string normalized = result.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", value.Ending);
        byte[] content = new UTF8Encoding(value.Bom, true).GetPreamble().Concat(new UTF8Encoding(false, true).GetBytes(normalized)).ToArray();
        if (content.Length > 4 * 1024 * 1024) { MessageBox.Show(this, "Text files must be 4 MiB or smaller."); return; }
        await SaveTextAsync(archive, node, content);
    }

    async Task SaveTextAsync(ArchiveIndex archive, Node node, byte[] content)
    {
        string temp = Path.GetTempFileName();
        try { await File.WriteAllBytesAsync(temp, content); if (browser?.Archive == archive && CanChangeArchive) await ReplaceEntryAsync(node, temp); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { MessageBox.Show(this, ex.Message, "Save text"); }
        finally { File.Delete(temp); }
    }
}

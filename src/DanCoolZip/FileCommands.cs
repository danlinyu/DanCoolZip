using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DanCoolZip.Core;

namespace DanCoolZip;

public partial class MainWindow
{
    readonly List<DirectoryInfo> temporaryFiles = [];
    Point? dragOrigin;
    bool draggingOut;

    void CleanupTemporaryFiles()
    {
        foreach (var folder in temporaryFiles)
        {
            try { if (folder.Exists) folder.Delete(true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    internal async Task<string[]> ExportSelectionAsync()
    {
        if (blocked || browser == null || Files.SelectedItems.Count == 0 || job != null) return [];
        var archive = browser.Archive;
        var nodes = Files.SelectedItems.Cast<Node>().ToArray();
        var ids = Browser.GetIds(nodes);
        var names = nodes.Select(n => n.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var top = nodes.Where(n =>
        {
            for (var p = n.Parent; p != null; p = p.Parent)
                if (names.Contains(p.Path)) return false;
            return true;
        }).ToArray();
        string[] result = [];
        await RunAsync("Preparing selection", archive.FilePath, password, (key, progress, token) =>
        {
            var scratch = Directory.CreateTempSubdirectory("DanCoolZip-");
            try
            {
                string tree = ArchiveEngine.Extract(archive, ids, scratch.FullName, key, progress, token, preserveTree: true);
                var files = top.Select(n => Path.Combine(tree, n.Path.Replace('/', Path.DirectorySeparatorChar))).ToArray();
                return () => { temporaryFiles.Add(scratch); result = files; };
            }
            catch { scratch.Delete(true); throw; }
        });
        return result;
    }

    async void BeginFileDrag(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) { dragOrigin = null; return; }
        if (draggingOut || dragOrigin is not Point origin || job != null || blocked) return;
        var delta = e.GetPosition(Files) - origin;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        dragOrigin = null;
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            await DragFromMemoryAsync();
            return;
        }
        var paths = await ExportSelectionAsync();
        if (paths.Length == 0 || Mouse.LeftButton != MouseButtonState.Pressed) return;
        draggingOut = true;
        try { DragDrop.DoDragDrop(Files, new DataObject(DataFormats.FileDrop, paths), DragDropEffects.Copy); }
        catch (Exception ex) { SetStatus(ex.Message); }
        finally { draggingOut = false; }
    }

    async Task DragFromMemoryAsync()
    {
        if (browser == null || blocked || job != null) return;
        var archive = browser.Archive;
        var nodes = Files.SelectedItems.Cast<Node>().ToArray();
        if (nodes.Length == 0 || nodes.Length > 4096 || archive.IsSplit ||
            nodes.Any(n => n.IsFolder || n.Item == null || n.Item.Size < 0 || n.Item.Size > ArchiveEngine.PreviewLimit) ||
            nodes.Sum(n => n.Item!.Size) > ArchiveEngine.PreviewLimit)
        {
            SetStatus("Ctrl+drag supports files totaling up to 16 MiB from a single archive. Release Ctrl for ordinary drag.");
            return;
        }
        var files = new List<(string Name, byte[] Bytes)>();
        try
        {
            await RunAsync("Preparing files in memory", archive.FilePath, password, (key, _, token) =>
            {
                // RunAsync can retry after a password prompt in a mixed archive.
                foreach (var partial in files) System.Security.Cryptography.CryptographicOperations.ZeroMemory(partial.Bytes);
                files.Clear();
                using var guard = File.OpenRead(archive.FilePath);
                try
                {
                    using var zone = File.OpenRead(archive.FilePath + ":Zone.Identifier");
                    return () => SetStatus("Release Ctrl and drag again to preserve the download information.");
                }
                catch (FileNotFoundException) { }
                foreach (var node in nodes)
                    files.Add((node.Name, ArchiveEngine.Preview(archive, node.Item!.Id, key, token)));
                return () => { };
            });
            if (files.Count != nodes.Length || Mouse.LeftButton != MouseButtonState.Pressed || blocked || browser?.Archive != archive) return;
            draggingOut = true;
            if (!VirtualFile.Drag(files)) SetStatus("No file copied. For other apps, drag without Ctrl.");
        }
        catch (Exception ex) { SetStatus(ex.Message); }
        finally
        {
            draggingOut = false;
            foreach (var file in files) System.Security.Cryptography.CryptographicOperations.ZeroMemory(file.Bytes);
        }
    }

    async void CopyFilesClick(object sender, RoutedEventArgs e)
    {
        var paths = await ExportSelectionAsync();
        if (paths.Length == 0) return;
        try
        {
            var selection = new System.Collections.Specialized.StringCollection();
            selection.AddRange(paths);
            Clipboard.SetFileDropList(selection);
            SetStatus("Copied files. Paste them before closing this window.");
        }
        catch (Exception ex) { SetStatus(ex.Message); }
    }

    async void InsideClick(object sender, RoutedEventArgs e)
    {
        if (blocked || Files.SelectedItem is not Node { IsFolder: false } node || !ArchiveFormats.IsArchive(node.Name) ||
            Files.SelectedItems.Count != 1) return;
        var files = await ExportSelectionAsync();
        if (files.Length != 1) return;
        var child = new MainWindow(false, files[0], preferences) { Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        child.Show();
        await child.OpenAsync(files[0]);
        if (child.browser == null) child.Close();
    }

    void ShowBatch(IEnumerable<string> files, BatchAction action = BatchAction.Test)
    {
        if (job == null) new BatchWindow(files, action, preferences.ScanOnOpen) { Owner = this }.ShowDialog();
    }

    void BatchClick(object sender, RoutedEventArgs e) => ShowBatch(browser == null ? [] : [browser.Archive.FilePath]);

    void SettingsClick(object sender, RoutedEventArgs e)
    {
        var dialog = new SettingsWindow(preferences) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        preferences = dialog.Value;
        preferences.ApplyAccent();
        if (!preferences.RememberRecent) SaveRecent(null);
        if (browser != null) browser.Archive.BackupBeforeEdit = preferences.BackupZip;
        RefreshHome();
    }

    async void SmartClick(object sender, RoutedEventArgs e)
    {
        if (browser == null || blocked || browser.ReadOnly) return;
        await ExtractToAsync(Path.GetDirectoryName(browser.Archive.FilePath)!, true);
    }

    void ArchiveCommentClick(object sender, RoutedEventArgs e)
    {
        Files.UnselectAll();
        CommentClick(sender, e);
    }

    void InfoClick(object sender, RoutedEventArgs e)
    {
        if (browser == null) return;
        var archive = browser.Archive;
        var fields = new List<string>
        {
            archive.FilePath,
            $"{archive.Format}    ·    {Node.FormatSize(archive.Length)} packed    ·    {Node.FormatSize(browser.Size)} unpacked",
            $"{browser.FileCount:N0} files    ·    {browser.FolderCount:N0} folders",
            $"{archive.Items.Count(i => i.Encrypted)} encrypted entries"
        };
        if (archive.Revision is int version) fields.Add($"ZPAQ version {version}");
        if (archive.CodePage.HasValue) fields.Add($"Filename code page {archive.CodePage.Value}");
        if (Files.SelectedItems.Count == 1 && Files.SelectedItem is Node { Item: { } entry })
        {
            fields.Add("");
            fields.Add(entry.Path);
            fields.Add($"{entry.Size:N0} bytes    {entry.Method}");
            if (entry.Crc != 0) fields.Add($"CRC-32    {entry.Crc:X8}");
            if (entry.Comment.Length > 0) fields.Add(entry.Comment);
        }
        if (archive.Comment.Length > 0) fields.Add("\nArchive comment\n" + archive.Comment);
        ZipPrompt("Archive information", string.Join(Environment.NewLine, fields), true, true);
    }

    async void EncodingClick(object sender, RoutedEventArgs e)
    {
        if (browser == null || blocked) return;
        var source = browser.Archive;
        var choices = new (int? Code, string Name)[]
        {
            (null, "Automatic"), (65001, "UTF-8"), (936, "Chinese simplified · GBK"), (950, "Chinese traditional · Big5"),
            (932, "Japanese · Shift JIS"), (949, "Korean · EUC-KR"), (437, "OEM US · 437"), (850, "OEM Latin · 850"),
            (866, "OEM Cyrillic · 866"), (1252, "Western European · 1252"), (1251, "Cyrillic · 1251"), (1250, "Central European · 1250")
        };
        var selection = new ComboBox { ItemsSource = choices.Select(c => c.Name), SelectedIndex = Math.Max(0, Array.FindIndex(choices, c => c.Code == source.CodePage)), Height = 35, VerticalContentAlignment = VerticalAlignment.Center };
        var panel = new StackPanel { Margin = new Thickness(22) };
        panel.Children.Add(new TextBlock { Text = "Reopen filenames using", Margin = new Thickness(0, 0, 0, 10) });
        panel.Children.Add(selection);
        var window = new Window { Owner = this, Title = "Filename encoding", Style = (Style)FindResource("BaseWindow"), Content = panel, Width = 400, SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true });
        var apply = new Button { Content = "Reopen", IsDefault = true, Style = (Style)FindResource("Primary"), Margin = new Thickness(8, 0, 0, 0) };
        apply.Click += (_, _) => window.DialogResult = true;
        buttons.Children.Add(apply);
        panel.Children.Add(buttons);
        if (window.ShowDialog() == true && selection.SelectedIndex >= 0)
            await OpenAsync(source.FilePath, choices[selection.SelectedIndex].Code, password);
    }

    internal Task QuickCreateAsync(IReadOnlyList<string> sources, ArchiveKind? selected = null)
    {
        var paths = sources.Select(source => Path.TrimEndingDirectorySeparator(Path.GetFullPath(source)))
            .Distinct(StringComparer.Ordinal).ToArray();
        if (paths.Length == 0) throw new IOException("Select a file or folder.");
        var parent = Path.GetDirectoryName(paths[0]) ?? throw new IOException("Select a file or folder.");
        string name = paths.Length == 1
            ? (Directory.Exists(paths[0]) ? Path.GetFileName(paths[0]) : Path.GetFileNameWithoutExtension(paths[0]))
            : Path.GetFileName(Path.TrimEndingDirectorySeparator(parent));
        if (string.IsNullOrEmpty(name)) name = "Archive";
        var (filename, kind) = selected is ArchiveKind chosen
            ? (name + ArchiveFormats.Suffixes[(int)chosen], chosen)
            : CustomFilename.Expand(preferences.CustomNamePattern, name, DateTime.Now);
        string target = Path.Combine(parent, filename);
        for (int i = 1; Path.Exists(target); i++)
            target = Path.Combine(parent, $"{Path.GetFileNameWithoutExtension(filename)} ({i}){Path.GetExtension(filename)}");
        foreach (var path in paths.Where(Directory.Exists))
        {
            string relative = Path.GetRelativePath(path, target);
            if (!Path.IsPathRooted(relative) && relative != ".." &&
                !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new IOException("The archive cannot be created inside a selected folder.");
        }
        return RunAsync("Creating archive", target, null, (_, progress, token) =>
        {
            ArchiveEngine.Create(target, paths, kind, PackingLevel.Normal, progress: progress, token: token, threads: preferences.Threads);
            var created = new Browser(ArchiveEngine.Open(target));
            return () =>
            {
                Display(created, null);
                SetStatus("Created " + created.Root.Name, parent);
            };
        });
    }
}

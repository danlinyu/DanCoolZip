using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using DanCoolZip.Core;
using Microsoft.Win32;

namespace DanCoolZip;

public partial class MainWindow
{
    async Task RunAsync(string title, string path, string? key,
        Func<string?, IProgress<ArchiveProgress>, CancellationToken, Action> perform, Action<string?>? selectPeaKey = null)
    {
        if (job != null) return;
        preview?.Cancel();
        using var active = new CancellationTokenSource();
        job = active;
        ToolsButton.IsEnabled = Workspace.IsEnabled = Home.IsEnabled = false;
        Busy.Visibility = Visibility.Visible;
        JobTitle.Text = title;
        JobDetail.Text = Path.GetFileName(path);
        Meter.IsIndeterminate = true;
        CancelJob.IsEnabled = true;
        CancelJob.Focus();
        var progress = new Progress<ArchiveProgress>(update =>
        {
            if (active != job || active.IsCancellationRequested) return;
            JobDetail.Text = update.Message;
            Meter.IsIndeterminate = !update.Percent.HasValue;
            Meter.Value = update.Percent ?? 0;
        });
        try
        {
            while (true)
            {
                try
                {
                    await reader.WaitAsync(active.Token);
                    Action finish;
                    try { finish = await Task.Run(() => perform(key, progress, active.Token)); }
                    finally { reader.Release(); }
                    if (browser?.Archive.FilePath == path) password = key;
                    finish();
                    break;
                }
                catch (PasswordRequiredException)
                {
                    active.Token.ThrowIfCancellationRequested();
                    key = Dialogs.Password(this, path, key != null, selectPeaKey);
                    if (key == null) break;
                }
            }
        }
        catch (OperationCanceledException) { SetStatus("Operation canceled"); }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            job = null;
            Busy.Visibility = Visibility.Collapsed;
            ToolsButton.IsEnabled = Workspace.IsEnabled = Home.IsEnabled = true;
            if (browser != null)
            {
                Files.Focus();
                UpdateInspector();
            }
        }
    }

    void CancelClick(object sender, RoutedEventArgs e)
    {
        job?.Cancel();
        CancelJob.IsEnabled = false;
        JobDetail.Text = "Canceling after the current operation…";
    }

    async void NewClick(object sender, RoutedEventArgs e) => await NewAsync([]);

    async Task NewAsync(string[] inputs)
    {
        var dialog = new CreateWindow(inputs) { Owner = this };
        dialog.Format.SelectedIndex = (int)preferences.DefaultFormat;
        if (preferences.Threads.HasValue && dialog.Threads.IsEnabled)
            dialog.Threads.Text = preferences.Threads.Value.ToString();
        if (dialog.ShowDialog() != true) return;
        var paths = dialog.Inputs.ToArray();
        var destination = dialog.Destination;
        var format = dialog.Kind;
        var level = dialog.Level;
        var volume = dialog.VolumeBytes;
        var threads = dialog.ThreadLimit;
        var solid = dialog.SolidMode;
        bool span = format == ArchiveKind.Zip && dialog.Traditional.IsChecked == true;
        await RunAsync("Creating archive", destination, dialog.Password, (key, progress, token) =>
        {
            string first = destination;
            if (span)
                first = ArchiveEngine.CreateSpannedZip(destination, paths, level, volume, key, progress, token, threads);
            else if (volume > 0)
                first = ArchiveEngine.CreateSplit(destination, paths, format, level, volume, key, progress, token, threads, solid);
            else
                ArchiveEngine.Create(destination, paths, format, level, key, progress, token, threads, solid);
            var created = new Browser(ArchiveEngine.Open(first, key));
            return () =>
            {
                Display(created, key);
                SetStatus("Created " + created.Root.Name, Path.GetDirectoryName(destination));
                if (key != null && dialog.Remember.IsChecked == true) PasswordWindow.Choose(this, false, Path.GetFileName(destination), key);
            };
        });
    }

    async void ExtractClick(object sender, RoutedEventArgs e) => await ChooseExtractionAsync(false);

    async void ExtractAndRecycleClick(object sender, RoutedEventArgs e) => await ChooseExtractionAsync(true);

    async Task ChooseExtractionAsync(bool recycle)
    {
        if (browser == null || !ExtractButton.IsEnabled || blocked) return;
        var dialog = new OpenFolderDialog
        {
            Title = recycle ? "Extract every file before deciding whether to recycle the archive" : "Choose where to create the extracted folder",
            InitialDirectory = browser.ReadOnly ? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) : Path.GetDirectoryName(browser.Archive.FilePath)
        };
        if (dialog.ShowDialog(this) == true) await ExtractToAsync(dialog.FolderName, afterExtractAll: recycle ? OfferRecycle : null);
    }

    internal Task ExtractToAsync(string parent, bool? smart = null, Action<ArchiveIndex>? afterExtractAll = null)
    {
        if (blocked) return Task.CompletedTask;
        var archive = browser!.Archive;
        var ids = afterExtractAll != null || Files.SelectedItems.Count == 0 ? null : Browser.GetIds(Files.SelectedItems.Cast<Node>());
        return RunAsync("Extracting files", archive.FilePath, password, (key, progress, token) =>
        {
            var result = ArchiveEngine.Extract(archive, ids, parent, key, progress, token, smart ?? preferences.SmartExtract);
            return () =>
            {
                SetStatus("Extracted to " + result, Directory.Exists(result) ? result : parent);
                if (!token.IsCancellationRequested) afterExtractAll?.Invoke(archive);
            };
        });
    }

    async void TestClick(object sender, RoutedEventArgs e) => await TestAsync();

    internal Task TestAsync()
    {
        var archive = browser!.Archive;
        return RunAsync("Testing archive", archive.FilePath, password, (key, progress, token) =>
        {
            ArchiveEngine.Test(archive, key, progress, token);
            return () => SetStatus(archive.MissingBhChecksums
                ? "Decoded sizes match. FilZip omitted checksums." : "Archive test passed. No errors found.");
        });
    }

    async void AddClick(object sender, RoutedEventArgs e)
    {
        if (blocked || browser?.CanAddOrDelete != true) return;
        var picker = new OpenFileDialog { Title = "Add files to " + current!.Name, Multiselect = true };
        if (picker.ShowDialog(this) == true) await EditAsync(picker.FileNames, []);
    }

    async void DeleteClick(object sender, RoutedEventArgs e)
    {
        if (blocked || browser?.CanAddOrDelete != true || Files.SelectedItems.Count == 0) return;
        var ids = Browser.GetIds(Files.SelectedItems.Cast<Node>());
        string question = $"Remove {ids.Count:N0} {(ids.Count == 1 ? "entry" : "entries")} from {browser.Root.Name}?";
        if (MessageBox.Show(this, question, "Delete from archive", MessageBoxButton.YesNo,
            MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes)
            await EditAsync([], ids);
    }

    Task EditAsync(string[] paths, IReadOnlyCollection<int> remove, ArchiveEngine.RepackEdit? edit = null, bool rebuildConfirmed = false)
    {
        var archive = browser!.Archive;
        string folder = current!.Path;
        bool repack = ArchiveEngine.CanRepack(archive);
        if (repack && !rebuildConfirmed && MessageBox.Show(this,
            $"Rebuild {browser.Root.Name}? Compression settings and metadata can change. DanCoolZip checks every file and keeps the original as a dated .bak copy.",
            "Rebuild archive", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return Task.CompletedTask;
        return RunAsync("Updating archive", archive.FilePath, null, (_, progress, token) =>
        {
            if (edit != null) ArchiveEngine.RepackWithEdit(archive, edit, token);
            else if (repack) ArchiveEngine.Repack(archive, paths, remove, folder, token);
            else ArchiveEngine.EditZip(archive, paths, folder, remove, progress, token);
            // Rebuilt BH names are UTF-8 even if the original used a legacy code page.
            var next = new Browser(ArchiveEngine.Open(archive.FilePath, codePage: repack ? null : archive.CodePage));
            return () =>
            {
                Display(next, null, folder);
                SetStatus(repack ? "Archive rebuilt. Original saved beside it." : paths.Length == 0 ? "Deleted selection from ZIP" : "Added files to ZIP");
                if (!repack) OfferBackupToWindows(archive);
            };
        });
    }

    void PreviewClick(object sender, RoutedEventArgs e) => SetPreview(!Inspector.IsVisible);

    internal void SetPreview(bool enabled)
    {
        if (enabled && blocked) return;
        Inspector.Visibility = Visible(enabled);
        PreviewButton.Background = enabled ? (Brush)FindResource("Tint") : Brushes.Transparent;
        PreviewButton.Foreground = (Brush)FindResource(enabled ? "Accent" : "Ink");
        UpdateInspector();
    }

    void ResetInspector()
    {
        preview?.Cancel();
        Picture.Source = null;
        Document.Clear();
        Document.Visibility = Visibility.Collapsed;
        PreviewName.Text = "Preview";
        PreviewName.ToolTip = null;
        UnlockPreview.Content = "Enter password";
        PreviewInfo.Text = "";
        PreviewHint.Text = "Select one file to preview it.";
        UnlockPreview.Visibility = Visibility.Collapsed;
    }

    async void UpdateInspector()
    {
        ResetInspector();
        if (Inspector.Visibility != Visibility.Visible || job != null || browser == null ||
            Files.SelectedItems.Count != 1 || Files.SelectedItem is not Node node) return;
        PreviewName.Text = node.Name;
        PreviewName.ToolTip = node.Path;
        if (node.IsFolder)
        {
            PreviewHint.Text = $"{node.Contents.Count:N0} items in this folder";
            return;
        }
        PreviewInfo.Text = $"{node.Type}   ·   {node.SizeLabel}";
        if (!node.Text && !node.Image || node.Bytes > ArchiveEngine.PreviewLimit)
        {
            PreviewHint.Text = node.Bytes > ArchiveEngine.PreviewLimit ? "Preview is limited to 16 MB." : "No preview for this file type.";
            return;
        }
        if (node.Item!.Encrypted && password == null)
        {
            PreviewHint.Text = "";
            UnlockPreview.Visibility = Visibility.Visible;
            return;
        }

        var archive = browser.Archive;
        var key = password;
        using var request = new CancellationTokenSource();
        preview = request;
        PreviewHint.Text = "Loading…";
        try
        {
            await Task.Delay(125, request.Token);
            await reader.WaitAsync(request.Token);
            byte[] data;
            try { data = await Task.Run(() => ArchiveEngine.Preview(archive, node.Item.Id, key, request.Token)); }
            finally { reader.Release(); }
            request.Token.ThrowIfCancellationRequested();
            if (node.Image)
            {
                var image = await Task.Run(() => ImagePreview.Decode(data, 900));
                request.Token.ThrowIfCancellationRequested();
                Picture.Source = image;
            }
            else
            {
                using var text = new StreamReader(new MemoryStream(data));
                var chars = new char[65536];
                int count = text.ReadBlock(chars);
                Document.Text = new string(chars, 0, count);
                if (text.Peek() >= 0) PreviewInfo.Text += "   ·   First 65,536 characters";
                Document.ScrollToHome();
                Document.Visibility = Visibility.Visible;
            }
            PreviewHint.Text = "";
        }
        catch (OperationCanceledException) { }
        catch (PasswordRequiredException) when (!request.IsCancellationRequested)
        {
            password = null;
            PreviewHint.Text = "";
            UnlockPreview.Visibility = Visibility.Visible;
            UnlockPreview.Content = "Retry password";
        }
        catch (Exception ex)
        {
            if (!request.IsCancellationRequested) PreviewHint.Text = "Preview unavailable. " + ex.Message;
        }
        finally { if (preview == request) preview = null; }
    }

    void UnlockClick(object sender, RoutedEventArgs e)
    {
        password = Dialogs.Password(this, browser!.Archive.FilePath, false);
        if (password != null) UpdateInspector();
    }
}

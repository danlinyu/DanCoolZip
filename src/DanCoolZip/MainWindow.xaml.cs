using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using DanCoolZip.Core;
using Microsoft.Win32;

namespace DanCoolZip;

public partial class MainWindow : Window
{
    static string Extensions => ArchiveFormats.Filter;
    Preferences preferences = Preferences.Load();
    readonly RecentArchives recent;
    readonly Stack<Node> history = [];
    readonly SemaphoreSlim reader = new(1);
    Browser? browser;
    Node? current;
    string? password;
    string? extracted;
    CancellationTokenSource? job;
    CancellationTokenSource? preview;
    bool changingFolder;
    bool blocked;

    public MainWindow() : this(true) { }

    readonly string? nestedFile;

    internal MainWindow(bool remember, string? nestedFile = null, Preferences? options = null)
    {
        this.nestedFile = nestedFile;
        if (options != null) preferences = options;
        else if (!remember && nestedFile == null) preferences = new Preferences();
        recent = new RecentArchives(remember);
        preferences.ApplyAccent();
        InitializeComponent();
        RefreshHome();
        SizeChanged += (_, _) => FitPanels();
        StateChanged += (_, _) =>
        {
            bool zoomed = WindowState == WindowState.Maximized;
            MaximizeButton.Content = zoomed ? "\uE923" : "\uE922";
            Frame.Margin = new Thickness(zoomed ? 7 : 0);
        };
        if (remember)
            Loaded += async (_, _) =>
            {
                var paths = Environment.GetCommandLineArgs().Skip(1).ToArray();
                if (paths.Length > 0)
                {
                    try { await LaunchAsync(paths); }
                    catch (Exception ex) { MessageBox.Show(this, ex.Message, "DanCoolZip"); }
                }
            };
    }

    void RefreshHome()
    {
        Recents.ItemsSource = recent.Paths.Select(p => new FileInfo(p)).ToList();
        RecentPanel.Visibility = Visible(preferences.RememberRecent && recent.Paths.Count > 0);
        FitPanels();
    }

    void FitPanels()
    {
        bool small = ActualHeight < 610;
        ScanLabel.Visibility = PreviewLabel.Visibility = GalleryLabel.Visibility = Visible(ActualWidth >= 930);
        AddLabel.Visibility = DeleteLabel.Visibility = Visible(ActualWidth >= 815);
        HomeArt.Height = recent.Paths.Count == 0 ? (small ? 112 : 146) : (small ? 65 : 103);
        Recents.MaxHeight = small ? 42 : 126;
        Inspector.Width = Math.Clamp(ActualWidth * .27, 218, 360);
        if (ActualWidth < 940) TreeColumn.Width = new GridLength(160);
        else if (TreeColumn.Width.Value == 160) TreeColumn.Width = new GridLength(212);
    }

    static Visibility Visible(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
    void MinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void MaximizeClick(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    void CloseClick(object sender, RoutedEventArgs e) => Close();

    void OnClosing(object? sender, CancelEventArgs e)
    {
        preview?.Cancel();
        if (job == null)
        {
            browser?.Archive.Dispose();
            CleanupTemporaryFiles();
            return;
        }
        e.Cancel = true;
        CancelClick(this, new RoutedEventArgs());
    }

    void HomeClick(object sender, RoutedEventArgs e)
    {
        if (job != null) return;
        CloseArchive();
    }

    void CloseArchive()
    {
        preview?.Cancel();
        browser?.Archive.Dispose();
        browser = null;
        password = null;
        current = null;
        history.Clear();
        Tree.ItemsSource = null;
        Files.ItemsSource = null;
        Query.Clear();
        ResetInspector();
        SetPreview(false);
        Workspace.Visibility = Visibility.Collapsed;
        Home.Visibility = Visibility.Visible;
        Title = "DanCoolZip";
        Caption.Text = "";
        RefreshHome();
    }

    void SaveRecent(string? file)
    {
        if (file != null && (!preferences.RememberRecent || temporaryFiles.Any(p => file.StartsWith(p.FullName + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))) return;
        try { recent.Record(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "Could not update recent archives. " + ex.Message, "DanCoolZip");
        }
    }

    void ClearRecent(object sender, RoutedEventArgs e) { SaveRecent(null); RefreshHome(); }

    async void RecentClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: FileInfo file }) await OpenAsync(file.FullName);
    }

    async void OpenClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Open archive", Multiselect = true, Filter = $"Archives|{Extensions}|All files|*.*" };
        if (dialog.ShowDialog(this) != true) return;
        if (dialog.FileNames.Length > 1) ShowBatch(dialog.FileNames);
        else await OpenAsync(dialog.FileName);
    }

    private async void ZpaqVolumesClick(object sender, RoutedEventArgs e)
    {
        if (job != null) return;
        var choose = new OpenFileDialog
        {
            Title = "Select every numbered part of one ZPAQ backup, starting at 01 or 001",
            Filter = "ZPAQ backup volumes|*.zpaq",
            Multiselect = true
        };
        if (choose.ShowDialog(this) == true)
            await OpenZpaqSetAsync(choose.FileNames.Order(StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private Task OpenZpaqSetAsync(string[] parts, string? knownPassword = null) =>
        RunAsync("Reading ZPAQ volumes", parts[0], knownPassword, (key, progress, token) =>
            PrepareView(ArchiveEngine.OpenZpaqParts(parts, token, key), key, progress, token,
                $"Showing the latest files from {parts.Length} selected volumes. Check that you included the last update."));

    internal Task OpenAsync(string file, int? codePage = null, string? knownPassword = null)
    {
        string? keyFile = null;
        return RunAsync("Opening archive", file, knownPassword, (key, progress, token) =>
            PrepareView(ArchiveEngine.Open(file, key, token, codePage, keyFile), key, progress, token),
            file.EndsWith(".pea", StringComparison.OrdinalIgnoreCase) ? path => keyFile = path : null);
    }

    Action PrepareView(ArchiveIndex archive, string? key, IProgress<ArchiveProgress> progress,
        CancellationToken token, string? notice = null, string? resultFolder = null)
    {
        try
        {
            if (preferences.ScanOnOpen)
            {
                progress.Report(new("Scanning with Windows antivirus"));
                var scan = ArchiveEngine.Scan(archive, key, progress, token);
                if (scan.BlockedPath != null)
                {
                    archive.Dispose();
                    return () => ReportBlocked(archive.FilePath, scan);
                }
                notice ??= ScanSummary(scan);
            }
            token.ThrowIfCancellationRequested();
            var view = new Browser(archive);
            return () =>
            {
                Display(view, key);
                if (notice != null && !archive.MissingBhChecksums) SetStatus(notice, resultFolder);
            };
        }
        catch { archive.Dispose(); throw; }
    }

    void Display(Browser next, string? key, string folder = "")
    {
        if (browser?.Archive != next.Archive) browser?.Archive.Dispose();
        next.ReadOnly = string.Equals(next.Archive.FilePath, nestedFile, StringComparison.OrdinalIgnoreCase);
        next.Archive.BackupBeforeEdit = preferences.BackupZip;
        browser = next;
        blocked = false;
        password = key;
        current = null;
        history.Clear();
        Workspace.Visibility = Visibility.Visible;
        Home.Visibility = Visibility.Collapsed;
        Caption.Text = next.Root.Name + (next.Archive.Revision is int version ? $" · Version {version}" : "") + (next.ReadOnly ? " (read-only copy)" : "");
        Caption.ToolTip = next.Archive.FilePath;
        Title = Caption.Text + " · DanCoolZip";
        Tree.ItemsSource = new[] { next.Root };
        AddButton.IsEnabled = next.CanAddOrDelete;
        GalleryButton.IsEnabled = next.Images.Any();
        ScanButton.IsEnabled = next.FileCount > 0;
        PreviewButton.IsEnabled = true;
        Uncompressed.Text = $"{Node.FormatSize(next.Size)} unpacked";
        Compressed.Text = $"{next.Archive.Format}{(next.Archive.IsSplit ? " split" : "")}  ·  {Node.FormatSize(next.Archive.Length)}";
        Ratio.Value = next.Size == 0 ? 0 : Math.Min(100, next.Archive.Length * 100.0 / next.Size);
        Ratio.ToolTip = next.Size == 0 ? "Empty" : $"{1.0 - next.Archive.Length / (double)next.Size:P1} space saved";
        Totals.Text = $"{next.FileCount:N0} {(next.FileCount == 1 ? "file" : "files")}    {next.FolderCount:N0} {(next.FolderCount == 1 ? "folder" : "folders")}";
        Navigate(next.Folder(folder), false);
        if (next.Archive.MissingBhChecksums) SetStatus("FilZip omitted checksums. Only decoding and sizes can be checked.");
        if (next.Archive.ZpaqVolumes == null) SaveRecent(next.Archive.FilePath);
        Files.Focus();
    }

    void Navigate(Node target, bool remember = true)
    {
        if (browser == null || changingFolder) return;
        changingFolder = true;
        try
        {
            if (remember && current != null && target != current) history.Push(current);
            current = target;
            Query.Clear();
            var trail = new Stack<Node>();
            for (var n = target; n != null; n = n.Parent) trail.Push(n);
            Trail.Children.Clear();
            foreach (var n in trail)
            {
                n.Expanded = true;
                if (n.Parent != null)
                    Trail.Children.Add(new TextBlock
                    {
                        Style = (Style)FindResource("Glyph"),
                        FontSize = 11,
                        Foreground = (Brush)FindResource("Muted"),
                        Text = "\uE76C"
                    });
                var button = new Button
                {
                    Content = new TextBlock { Text = n.Name, TextTrimming = TextTrimming.CharacterEllipsis },
                    MaxWidth = 225,
                    ToolTip = n.Name,
                    Style = (Style)FindResource("Quiet"),
                    Padding = new Thickness(8, 2, 8, 2),
                    FontWeight = n == target ? FontWeights.SemiBold : FontWeights.Normal
                };
                button.Click += (_, _) => Navigate(n);
                Trail.Children.Add(button);
            }
            target.Selected = true;
            TrailScroll.ScrollToRightEnd();
            RefreshRows();
        }
        finally { changingFolder = false; }
    }

    void FolderChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is Node node && node != current) Navigate(node);
    }

    void BackClick(object sender, RoutedEventArgs e)
    {
        if (Query.Text.Length > 0) Query.Clear();
        else if (history.TryPop(out var previous)) Navigate(previous, false);
    }

    void UpClick(object sender, RoutedEventArgs e)
    {
        if (Query.Text.Length > 0) Query.Clear();
        else if (current?.Parent != null) Navigate(current.Parent);
    }

    void ClearQuery(object sender, RoutedEventArgs e) { Query.Clear(); Files.Focus(); }
    void QueryChanged(object sender, TextChangedEventArgs e)
    {
        QueryHint.Visibility = Visible(Query.Text.Length == 0);
        ClearButton.Visibility = Visible(Query.Text.Length > 0);
        if (!changingFolder) RefreshRows();
    }

    void ResizeColumns(object sender, SizeChangedEventArgs e) => FitColumns();

    void FitColumns()
    {
        double width = Files.ActualWidth;
        bool showPath = !string.IsNullOrWhiteSpace(Query.Text) && width >= 385;
        PathColumn.Visibility = Visible(showPath);
        double available = width - (showPath ? 126 : 0);
        TypeColumn.Visibility = Visible(available >= 540);
        DateColumn.Visibility = Visible(available >= 445);
    }

    void RefreshRows()
    {
        if (current == null || browser == null) return;
        var query = Query.Text.Trim();
        bool searching = query.Length != 0;
        var rows = searching ? browser.Search(query) : current.Contents;
        BackButton.IsEnabled = history.Count != 0 || searching;
        UpButton.IsEnabled = current.Parent != null || searching;
        FitColumns();
        Files.UnselectAll();
        Files.ItemsSource = rows;
        foreach (var column in Files.Columns) column.SortDirection = null;
        if (rows.Count > 0) Files.ScrollIntoView(rows[0]);
        NoRows.Text = rows.Count > 0 ? "" : searching ? "No matching files or folders" : "This folder is empty";
        RefreshSelection();
    }

    void SelectionChanged(object sender, SelectionChangedEventArgs e) => RefreshSelection();

    void RefreshSelection()
    {
        if (browser == null) return;
        int count = Files.SelectedItems.Count;
        DeleteButton.IsEnabled = !blocked && browser.CanAddOrDelete && count > 0;
        ExtractButton.IsEnabled = !blocked && browser.Archive.Items.Count > 0;
        ExtractLabel.Text = count == 0 ? "Extract all" : "Extract selected";
        SetStatus(count > 0 ? $"{count:N0} selected" : Query.Text.Length > 0
            ? $"{Files.Items.Count:N0} matches" : $"{Files.Items.Count:N0} {(Files.Items.Count == 1 ? "item" : "items")}");
        UpdateInspector();
    }

    void SetStatus(string text, string? path = null)
    {
        if (blocked && browser != null) { text = "Antivirus blocked this archive."; path = null; }
        extracted = path;
        ShowResult.Visibility = Visible(path != null);
        Status.Text = text;
        Status.ToolTip = text;
    }

    void CheckBlank(object sender, MouseButtonEventArgs e)
    {
        dragOrigin = e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(Files, source) is DataGridRow ? e.GetPosition(Files) : null;
        if (e.OriginalSource is DependencyObject obj && ItemsControl.ContainerFromElement(Files, obj) == null
            && obj is DataGrid or ScrollContentPresenter) Files.UnselectAll();
    }

    void ActivateRow(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject obj && ItemsControl.ContainerFromElement(Files, obj) is DataGridRow)
            ActivateClick(sender, e);
    }

    void ActivateClick(object sender, RoutedEventArgs e)
    {
        if (Files.SelectedItem is not Node n) return;
        if (n.IsFolder) Navigate(n);
        else if (ArchiveFormats.IsArchive(n.Name)) InsideClick(sender, e);
        else SetPreview(true);
    }

    void SelectContextRow(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject obj &&
            ItemsControl.ContainerFromElement(Files, obj) is DataGridRow row && !row.IsSelected)
            Files.SelectedItem = row.Item;
    }

    void ContextOpened(object sender, RoutedEventArgs e)
    {
        var menu = (ContextMenu)sender;
        foreach (var item in menu.Items.OfType<MenuItem>()) item.IsEnabled = Files.SelectedItems.Count > 0;
        bool one = Files.SelectedItems.Count == 1;
        var node = one ? Files.SelectedItem as Node : null;
        bool file = node is { IsFolder: false };
        ContextExtract.IsEnabled = !blocked && Files.SelectedItems.Count > 0;
        ContextCopy.IsEnabled = ContextExtract.IsEnabled;
        ContextComment.IsEnabled = !blocked && one && node?.Item != null;
        ContextRename.IsEnabled = one && CanChangeArchive;
        ContextFolder.IsEnabled = CanChangeArchive;
        ContextEditCopy.Header = file && IsEditableArchiveName(node!.Name)
            ? "Edit nested archive…" : "Edit a working copy…";
        ContextEditCopy.IsEnabled = file && CanChangeArchive;
        ContextReplace.IsEnabled = file && CanChangeArchive;
        ContextInside.IsEnabled = !blocked && file && ArchiveFormats.IsArchive(node!.Name);
        ContextText.IsEnabled = !blocked && file && node!.Text;
        ContextText.Header = CanChangeArchive ? "Edit text…" : "View text…";
        ContextDelete.IsEnabled = DeleteButton.IsEnabled;
    }

    void CopyPathClick(object sender, RoutedEventArgs e)
    {
        if (Files.SelectedItems.Count == 0) return;
        try { Clipboard.SetText(string.Join(Environment.NewLine, Files.SelectedItems.Cast<Node>().Select(n => n.Path))); }
        catch (System.Runtime.InteropServices.COMException) { SetStatus("Clipboard is busy. Try again."); }
    }

    void RevealClick(object sender, RoutedEventArgs e)
    {
        if (extracted == null) return;
        try { Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { extracted } }); }
        catch (Win32Exception ex) { SetStatus(ex.Message); }
    }

    void Keys(object sender, KeyEventArgs e)
    {
        if (job != null)
        {
            if (e.Key == Key.Escape) CancelClick(sender, e);
            return;
        }
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            switch (key)
            {
                case Key.B: BatchClick(sender, e); break;
                case Key.O: OpenClick(sender, e); break;
                case Key.N: NewClick(sender, e); break;
                case Key.W: HomeClick(sender, e); break;
                case Key.F when browser != null: Query.Focus(); Query.SelectAll(); break;
                case Key.E when browser != null && ExtractButton.IsEnabled: ExtractClick(sender, e); break;
                case Key.G when browser != null && GalleryButton.IsEnabled: GalleryClick(sender, e); break;
                case Key.T when browser != null: TestClick(sender, e); break;
                case Key.C when Files.IsKeyboardFocusWithin: CopyPathClick(sender, e); break;
                default: return;
            }
        }
        else if (Keyboard.Modifiers == ModifierKeys.Alt && key == Key.Enter && browser != null) InfoClick(sender, e);
        else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.C && browser != null) CopyFilesClick(sender, e);
        else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.N && CanChangeArchive) NewFolderClick(sender, e);
        else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.S && browser != null) ScanClick(sender, e);
        else if (Keyboard.Modifiers == ModifierKeys.Alt && key == Key.Left) BackClick(sender, e);
        else if (key == Key.F1) HelpClick(sender, e);
        else if (key == Key.Escape && browser != null)
        {
            if (Query.Text != "" || Query.IsKeyboardFocused) ClearQuery(sender, e);
            else if (Inspector.IsVisible) SetPreview(false);
            else Files.UnselectAll();
        }
        else if (browser != null && Keyboard.Modifiers == ModifierKeys.None && !Query.IsKeyboardFocused && !Document.IsKeyboardFocused)
        {
            switch (key)
            {
                case Key.Back: UpClick(sender, e); break;
                case Key.Space when Files.IsKeyboardFocusWithin: PreviewClick(sender, e); break;
                case Key.Enter when Files.IsKeyboardFocusWithin: ActivateClick(sender, e); break;
                case Key.Delete when DeleteButton.IsEnabled: DeleteClick(sender, e); break;
                case Key.Insert when AddButton.IsEnabled: AddClick(sender, e); break;
                case Key.F2 when CanChangeArchive: RenameClick(sender, e); break;
                case Key.F4: EditTextClick(sender, e); break;
                case Key.F5:
                    _ = browser.Archive.Revision is int revision
                        ? OpenRevisionAsync(browser.Archive.ZpaqVolumes ?? [browser.Archive.FilePath], revision)
                        : browser.Archive.ZpaqVolumes is { } parts ? OpenZpaqSetAsync(parts, password)
                        : OpenAsync(browser.Archive.FilePath, browser.Archive.CodePage, password);
                    break;
                default: return;
            }
        }
        else return;
        e.Handled = true;
    }

    static bool IsArchive(string[] paths) => paths.Length == 1 && !Directory.Exists(paths[0]) &&
        ArchiveFormats.IsArchive(paths[0]);

    void DragFiles(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Handled = true;
        if (draggingOut || job != null || e.Data.GetData(DataFormats.FileDrop) is not string[] paths)
        {
            e.Effects = DragDropEffects.None;
            return;
        }
        e.Effects = DragDropEffects.Copy;
        DropTitle.Text = !blocked && browser?.CanAddOrDelete == true && !IsArchive(paths) && (e.KeyStates & DragDropKeyStates.ControlKey) == 0
            ? "Add to archive" : IsArchive(paths) ? "Open archive" : "Create a new archive";
        DropCue.Visibility = Visibility.Visible;
    }

    void EndDrag(object sender, DragEventArgs e) => DropCue.Visibility = Visibility.Collapsed;

    async void DropFiles(object sender, DragEventArgs e)
    {
        EndDrag(sender, e);
        if (!draggingOut && job == null && e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            e.Handled = true;
            if (!blocked && browser?.CanAddOrDelete == true && !IsArchive(paths) && (e.KeyStates & DragDropKeyStates.ControlKey) == 0)
                await EditAsync(paths, []);
            else await ReceiveAsync(paths);
        }
    }

    Task ReceiveAsync(string[] paths) => IsArchive(paths) ? OpenAsync(paths[0]) : NewAsync(paths);
    void HelpClick(object sender, RoutedEventArgs e) => Dialogs.Shortcuts(this);
}

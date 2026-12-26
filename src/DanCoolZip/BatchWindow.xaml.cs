using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using DanCoolZip.Core;
using Microsoft.Win32;

namespace DanCoolZip;

public partial class BatchWindow : Window
{
    sealed class Row(string path) : INotifyPropertyChanged
    {
        public string Path { get; } = path;
        public string FileName => System.IO.Path.GetFileName(Path);
        const string Extracted = "Extracted to ";
        public string Summary => Result.StartsWith(Extracted, StringComparison.Ordinal) ?
            Extracted + System.IO.Path.GetFileName(Result[Extracted.Length..]) : Result;
        string result = "Waiting";
        public string Result { get => result; set { result = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Result))); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Summary))); } }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    readonly ObservableCollection<Row> rows = [];
    internal IEnumerable<string> Results => rows.Select(row => row.Result);
    CancellationTokenSource? active;
    bool closing;

    readonly bool scanBeforeExtract;

    internal BatchWindow(IEnumerable<string> paths, string action = "Test", bool scanBeforeExtract = false)
    {
        this.scanBeforeExtract = scanBeforeExtract;
        InitializeComponent();
        Sources.ItemsSource = rows;
        Add(paths);
        Action.SelectedIndex = action.Equals("Extract", StringComparison.OrdinalIgnoreCase) ? 1 : action.Equals("Scan", StringComparison.OrdinalIgnoreCase) ? 2 : 0;
        Folder.Text = rows.Count > 0 ? System.IO.Path.GetDirectoryName(rows[0].Path) ?? "" : "";
    }

    void Add(IEnumerable<string> paths)
    {
        if (active != null) return;
        foreach (var path in paths.Where(File.Exists))
        {
            var full = System.IO.Path.GetFullPath(path);
            if (!rows.Any(r => string.Equals(r.Path, full, StringComparison.OrdinalIgnoreCase))) rows.Add(new Row(full));
        }
    }
    void AddClick(object sender, RoutedEventArgs e) { var d = new OpenFileDialog { Multiselect = true, Filter = "All files (*.*)|*.*", Title = "Choose archives" }; if (d.ShowDialog(this) == true) Add(d.FileNames); }
    void RemoveClick(object sender, RoutedEventArgs e) { if (active == null) foreach (Row row in Sources.SelectedItems.Cast<Row>().ToArray()) rows.Remove(row); }
    void ClearClick(object sender, RoutedEventArgs e) { if (active == null) rows.Clear(); }
    void OnDrop(object sender, DragEventArgs e) { if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) Add(paths); }
    void BrowseClick(object sender, RoutedEventArgs e) { var d = new OpenFolderDialog { Title = "Choose extraction parent folder" }; if (d.ShowDialog(this) == true) Folder.Text = d.FolderName; }
    void ActionChanged(object sender, SelectionChangedEventArgs e) { if (Folder != null) Folder.IsEnabled = Browse.IsEnabled = Action.SelectedIndex == 1 && active == null; }
    void CancelClick(object sender, RoutedEventArgs e) { if (active == null) Close(); else { active.Cancel(); Cancel.IsEnabled = false; Status.Text = "Canceling…"; } }
    void OnClosing(object? sender, CancelEventArgs e) { if (active != null) { e.Cancel = true; closing = true; active.Cancel(); Status.Text = "Canceling…"; } }

    async void RunClick(object sender, RoutedEventArgs e)
    {
        if (active != null || rows.Count == 0) return;
        int action = Action.SelectedIndex;
        string parent = Folder.Text.Trim();
        if (action == 1 && !Directory.Exists(parent)) { MessageBox.Show(this, "Choose an existing extraction parent folder.", "Batch operations"); return; }
        using var cts = new CancellationTokenSource();
        active = cts;
        Run.IsEnabled = Action.IsEnabled = Folder.IsEnabled = Browse.IsEnabled = false;
        Cancel.Content = "Cancel";
        foreach (var row in rows) row.Result = "Waiting";
        int next = 0, completed = 0;
        Meter.Value = 0;
        using var prompt = new SemaphoreSlim(1);
        async Task Worker()
        {
            while (!cts.IsCancellationRequested && next < rows.Count)
            {
                var row = rows[next++];
                row.Result = "Working…";
                string? password = null;
                try
                {
                    while (true)
                    {
                        try
                        {
                            row.Result = await Task.Run(() => Process(row.Path, action, parent, password, cts.Token));
                            break;
                        }
                        catch (PasswordRequiredException)
                        {
                            cts.Token.ThrowIfCancellationRequested();
                            await prompt.WaitAsync(cts.Token);
                            try { password = Dialogs.Password(this, row.Path, password != null); }
                            finally { prompt.Release(); }
                            if (password == null) { row.Result = "Skipped: password not supplied"; break; }
                        }
                    }
                }
                catch (OperationCanceledException) { row.Result = "Canceled"; }
                catch (Exception ex) { row.Result = "Failed: " + ex.Message; }
                completed++;
                Meter.Value = 100.0 * completed / rows.Count;
                Status.Text = $"{completed} of {rows.Count} completed";
            }
        }
        try { await Task.WhenAll(Enumerable.Range(0, Math.Min(3, rows.Count)).Select(_ => Worker())); }
        finally
        {
            foreach (var row in rows.Where(r => r.Result == "Waiting")) row.Result = "Canceled";
            active = null; Run.IsEnabled = Action.IsEnabled = Cancel.IsEnabled = true;
            Folder.IsEnabled = Browse.IsEnabled = action == 1; Cancel.Content = "Close";
            if (cts.IsCancellationRequested) Status.Text = $"Canceled. {completed} of {rows.Count} processed.";
            if (closing) Close();
        }
    }

    string Process(string path, int action, string parent, string? password, CancellationToken token)
    {
        var archive = ArchiveEngine.Open(path, password, token);
        try
        {
            if (action == 1)
            {
                if (scanBeforeExtract)
                {
                    var scan = ArchiveEngine.Scan(archive, password, null, token);
                    if (scan.BlockedPath != null) return "Extraction blocked by antivirus. " + scan.BlockedPath;
                }
                return "Extracted to " + ArchiveEngine.Extract(archive, null, parent, password, null, token);
            }
            if (action == 0) { ArchiveEngine.Test(archive, password, null, token); return archive.MissingBhChecksums ? "Sizes match. No FilZip checksums." : "Test passed"; }
            var result = ArchiveEngine.Scan(archive, password, null, token);
            if (result.BlockedPath != null) return (result.BlockedByPolicy ? "Blocked by policy: " : "Threat detected: ") + result.BlockedPath;
            return result.FilesScanned == 0 ? "No nonempty files to scan" : $"No threats reported ({result.FilesScanned} files)";
        }
        finally { archive.Dispose(); }
    }
}

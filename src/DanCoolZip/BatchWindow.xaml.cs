using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using DanCoolZip.Core;
using Microsoft.Win32;

namespace DanCoolZip;

internal enum BatchAction { Test, Extract, Scan, ConvertZip, Convert7z }

public partial class BatchWindow : Window
{

    sealed class Row(string path) : INotifyPropertyChanged
    {
        public string Path { get; } = path;
        public string FileName => System.IO.Path.GetFileName(Path);
        public string Summary => Result switch
        {
            var s when s.StartsWith("Extracted to ", StringComparison.Ordinal) => "Extracted to " + System.IO.Path.GetFileName(s["Extracted to ".Length..]),
            var s when s.StartsWith("Converted to ", StringComparison.Ordinal) => "Converted to " + System.IO.Path.GetFileName(s["Converted to ".Length..]),
            _ => Result
        };
        string result = "Waiting";
        public string Result { get => result; set { result = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Result))); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Summary))); } }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    readonly ObservableCollection<Row> rows = [];
    internal IEnumerable<string> Results => rows.Select(row => row.Result);
    CancellationTokenSource? active;
    bool closing;

    readonly bool scanBeforeExtract;

    internal BatchWindow(IEnumerable<string> paths, BatchAction action = BatchAction.Test, bool scanBeforeExtract = false)
    {
        this.scanBeforeExtract = scanBeforeExtract;
        InitializeComponent();
        Sources.ItemsSource = rows;
        Add(paths);
        Action.SelectedIndex = (int)action;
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
    void BrowseClick(object sender, RoutedEventArgs e) { var d = new OpenFolderDialog { Title = "Choose destination folder" }; if (d.ShowDialog(this) == true) Folder.Text = d.FolderName; }
    static bool NeedsFolder(BatchAction action) => action is BatchAction.Extract or BatchAction.ConvertZip or BatchAction.Convert7z;
    void ActionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Folder != null) Folder.IsEnabled = Browse.IsEnabled = NeedsFolder((BatchAction)Action.SelectedIndex) && active == null;
    }
    void CancelClick(object sender, RoutedEventArgs e) { if (active == null) Close(); else { active.Cancel(); Cancel.IsEnabled = false; Status.Text = "Canceling…"; } }
    void OnClosing(object? sender, CancelEventArgs e) { if (active != null) { e.Cancel = true; closing = true; active.Cancel(); Status.Text = "Canceling…"; } }

    async void RunClick(object sender, RoutedEventArgs e)
    {
        if (active != null || rows.Count == 0) return;
        var action = (BatchAction)Action.SelectedIndex;
        string parent = Folder.Text.Trim();
        if (NeedsFolder(action) && !Directory.Exists(parent)) { MessageBox.Show(this, "Choose an existing destination folder.", "Batch operations"); return; }
        var destinations = new Dictionary<Row, string>();
        if (action is BatchAction.ConvertZip or BatchAction.Convert7z)
        {
            var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var extension = action == BatchAction.ConvertZip ? ".zip" : ".7z";
            foreach (var row in rows)
            {
                var stem = System.IO.Path.GetFileNameWithoutExtension(row.Path);
                string destination = System.IO.Path.Combine(parent, stem + extension);
                for (int suffix = 1; System.IO.Path.Exists(destination) || !reserved.Add(destination); suffix++)
                    destination = System.IO.Path.Combine(parent, $"{stem} ({suffix}){extension}");
                destinations.Add(row, destination);
            }
        }
        using var cts = new CancellationTokenSource();
        active = cts;
        Run.IsEnabled = Action.IsEnabled = Folder.IsEnabled = Browse.IsEnabled = false;
        Cancel.Content = "Cancel";
        foreach (var row in rows) row.Result = "Waiting";
        int next = 0, completed = 0, unsuccessful = 0;
        Meter.Value = 0;
        using var prompt = new SemaphoreSlim(1);
        async Task Worker()
        {
            while (!cts.IsCancellationRequested && next < rows.Count)
            {
                var row = rows[next++];
                row.Result = "Working…";
                string? password = null;
                bool success = false;
                try
                {
                    while (true)
                    {
                        try
                        {
                            (row.Result, success) = await Task.Run(() => Process(row.Path, action, parent, destinations.GetValueOrDefault(row), password, cts.Token));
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
                if (!success && !cts.IsCancellationRequested) unsuccessful++;
                completed++;
                Meter.Value = 100.0 * completed / rows.Count;
                Status.Text = $"{completed} of {rows.Count} processed" + (unsuccessful == 0 ? "" : $". {unsuccessful} failed, skipped or blocked.");
            }
        }
        try { await Task.WhenAll(Enumerable.Range(0, Math.Min(3, rows.Count)).Select(_ => Worker())); }
        finally
        {
            foreach (var row in rows.Where(r => r.Result == "Waiting")) row.Result = "Canceled";
            active = null; Run.IsEnabled = Action.IsEnabled = Cancel.IsEnabled = true;
            Folder.IsEnabled = Browse.IsEnabled = NeedsFolder(action);
            Cancel.Content = "Close";
            if (cts.IsCancellationRequested) Status.Text = $"Canceled. {completed} of {rows.Count} processed.";
            if (closing) Close();
        }
    }

    (string Message, bool Success) Process(string path, BatchAction action, string parent, string? destination, string? password, CancellationToken token)
    {
        using var archive = ArchiveEngine.Open(path, password, token);
        if (destination != null && archive.Items.Any(i => i.Encrypted))
            return ("Failed: conversion would remove encryption.", false);
        if (scanBeforeExtract && NeedsFolder(action))
        {
            var scan = ArchiveEngine.Scan(archive, password, null, token);
            if (scan.BlockedPath != null) return ("Blocked by antivirus. " + scan.BlockedPath, false);
        }
        if (action == BatchAction.Extract)
            return ("Extracted to " + ArchiveEngine.Extract(archive, null, parent, password, null, token), true);
        if (destination != null)
        {
            var format = action == BatchAction.ConvertZip ? ArchiveKind.Zip : ArchiveKind.SevenZip;
            ArchiveEngine.ConvertArchive(archive, destination, format, token: token);
            return ("Converted to " + destination, true);
        }
        if (action == BatchAction.Test)
        {
            ArchiveEngine.Test(archive, password, null, token);
            return (archive.MissingBhChecksums ? "Sizes match. No FilZip checksums." : "Test passed", true);
        }
        var result = ArchiveEngine.Scan(archive, password, null, token);
        if (result.BlockedPath != null) return ((result.BlockedByPolicy ? "Blocked by policy: " : "Threat detected: ") + result.BlockedPath, false);
        return (result.FilesScanned == 0 ? "No nonempty files to scan" : $"No threats reported ({result.FilesScanned} files)", true);
    }
}

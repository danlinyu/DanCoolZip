using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using DanCoolZip.Core;
using Microsoft.Win32;

namespace DanCoolZip;

public partial class CreateWindow : Window
{
    public ObservableCollection<string> Inputs { get; } = [];
    public string Destination { get; private set; } = "";
    public ArchiveKind Kind => (ArchiveKind)Format.SelectedIndex;
    public PackingLevel Level => Kind == ArchiveKind.Tar ? PackingLevel.Store : (PackingLevel)Compression.SelectedIndex;
    public int? ThreadLimit { get; private set; }
    public long VolumeBytes { get; private set; }
    public string? Password => Protect.IsChecked == true ? First.Password : null;

    public CreateWindow(IEnumerable<string> initial)
    {
        InitializeComponent();
        Format.SelectedIndex = 0;
        Sources.ItemsSource = Inputs;
        Folder.Text = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        Add(initial);
    }

    void Add(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            if (Inputs.Contains(path, StringComparer.OrdinalIgnoreCase)) continue;
            if (Inputs.Count == 0)
            {
                var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
                string name = Directory.Exists(full) ? Path.GetFileName(full) : Path.GetFileNameWithoutExtension(full);
                if (FileName.Text == "Archive" && name != "") FileName.Text = name;
                Folder.Text = Path.GetDirectoryName(full) ?? Folder.Text;
            }
            Inputs.Add(path);
        }
        Summary.Text = Inputs.Count == 0 ? "Contents" : $"Contents ({Inputs.Count})";
        EmptySources.Visibility = Inputs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Error.Text = "";
    }

    void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            Add(paths);
            e.Handled = true;
        }
    }

    void AddFilesClick(object sender, RoutedEventArgs e)
    {
        var choose = new OpenFileDialog { Title = "Add files", Multiselect = true };
        if (choose.ShowDialog(this) == true) Add(choose.FileNames);
    }

    void AddFolderClick(object sender, RoutedEventArgs e)
    {
        var choose = new OpenFolderDialog { Title = "Add folders", Multiselect = true };
        if (choose.ShowDialog(this) == true) Add(choose.FolderNames);
    }

    void BrowseClick(object sender, RoutedEventArgs e)
    {
        var choose = new OpenFolderDialog { Title = "Save archive in", InitialDirectory = Folder.Text };
        if (choose.ShowDialog(this) == true) Folder.Text = choose.FolderName;
    }

    void SourceSelection(object sender, SelectionChangedEventArgs e) => RemoveButton.IsEnabled = Sources.SelectedItems.Count > 0;

    void RemoveClick(object sender, RoutedEventArgs e)
    {
        foreach (var item in Sources.SelectedItems.Cast<string>().ToArray()) Inputs.Remove(item);
        Add([]);
    }

    void FormatChanged(object sender, SelectionChangedEventArgs e)
    {
        Protect.IsEnabled = Compression.IsEnabled = Split.IsEnabled = Threads.IsEnabled = Kind != ArchiveKind.Tar;
        SplitNote.Visibility = Split.IsEnabled ? Visibility.Visible : Visibility.Hidden;
        if (!Split.IsEnabled) Split.SelectedIndex = Threads.SelectedIndex = 0;
        if (!Protect.IsEnabled) Protect.IsChecked = false;
        ProtectionChanged(sender, e);
    }

    void ProtectionChanged(object sender, RoutedEventArgs e)
    {
        bool enabled = Protect.IsChecked == true;
        Credentials.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        if (enabled) First.Focus();
        SecurityNote.Text = (Kind, enabled) switch
        {
            (ArchiveKind.Tar, _) => "TAR stores files without compression or a password.",
            (ArchiveKind.SevenZip, true) => "Enter the password twice. File names will also be encrypted.",
            (ArchiveKind.Zip, true) => "Enter the password twice. File names stay visible.",
            (ArchiveKind.SevenZip, false) => "A password protects the files and their names.",
            _ => "Use a password to encrypt file contents."
        };
    }

    void SavedClick(object sender, RoutedEventArgs e)
    {
        if (PasswordWindow.Choose(this) is string password)
            First.Password = Second.Password = password;
    }

    internal bool ReadLimits()
    {
        VolumeBytes = 0;
        ThreadLimit = null;
        if (Kind == ArchiveKind.Tar) return true;
        if (!string.Equals(Split.Text.Trim(), "None", StringComparison.OrdinalIgnoreCase))
        {
            if (!int.TryParse(Split.Text.Trim(), out int size) || size < 1)
            {
                Error.Text = "Enter a whole number of MiB or select None.";
                return false;
            }
            VolumeBytes = size * 1048576L;
        }
        if (!string.Equals(Threads.Text.Trim(), "Auto", StringComparison.OrdinalIgnoreCase))
        {
            if (!int.TryParse(Threads.Text.Trim(), out int threads) || threads is < 1 or > 64)
            {
                Error.Text = "Choose Auto or enter a thread limit from 1 to 64.";
                return false;
            }
            ThreadLimit = threads;
        }
        return true;
    }

    void CreateClick(object sender, RoutedEventArgs e)
    {
        string name = FileName.Text.Trim();
        string extension = Kind switch { ArchiveKind.Zip => ".zip", ArchiveKind.SevenZip => ".7z", _ => ".tar" };
        if (Inputs.Count == 0) Error.Text = "Add at least one file or folder.";
        else if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith('.'))
            Error.Text = "Choose a valid file name.";
        else if (!Path.IsPathFullyQualified(Folder.Text) || !Directory.Exists(Folder.Text))
            Error.Text = "Choose an existing destination folder.";
        else if (Protect.IsChecked == true && (First.Password.Length == 0 || First.Password != Second.Password))
            Error.Text = "Enter the same password twice.";
        else
        {
            if (!ReadLimits()) return;
            if (!name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) name += extension;
            Destination = Path.Combine(Folder.Text, name);
            if (File.Exists(Destination) || Directory.Exists(Destination)) Error.Text = "That name already exists. Choose another.";
            else DialogResult = true;
        }
    }
}

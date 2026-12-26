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
    public bool? SolidMode => Kind is ArchiveKind.SevenZip or ArchiveKind.Sfx ? Solid.IsChecked : null;
    public PackingLevel Level => Kind is ArchiveKind.Tar or ArchiveKind.Iso ? PackingLevel.Store : (PackingLevel)Compression.SelectedIndex;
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
        Traditional.Visibility = Kind == ArchiveKind.Zip ? Visibility.Visible : Visibility.Collapsed;
        Solid.Visibility = Kind is ArchiveKind.SevenZip or ArchiveKind.Sfx ? Visibility.Visible : Visibility.Collapsed;
        Protect.IsEnabled = ArchiveFormats.SupportsPassword(Kind);
        Split.IsEnabled = ArchiveFormats.SupportsSplit(Kind);
        Compression.IsEnabled = Kind is not (ArchiveKind.Tar or ArchiveKind.Iso);
        Threads.IsEnabled = Compression.IsEnabled && Kind is not (ArchiveKind.Lzh or ArchiveKind.Bh);
        if (!Split.IsEnabled) Split.SelectedIndex = 0;
        if (!Threads.IsEnabled) Threads.SelectedIndex = 0;
        SplitNote.Text = Kind switch
        {
            ArchiveKind.Zip => "Keep parts together. Open .001 for numbered parts or .zip for WinZip parts.",
            ArchiveKind.SevenZip => "Keep split files together. Open the first part (.001) to read them.",
            ArchiveKind.Sfx => "Windows self-extracting archive. The recipient can choose a folder.",
            ArchiveKind.Lzh => "LH7 compression with stored fallback. Use short ASCII names.",
            ArchiveKind.Bh => "Use Normal for Deflate. Maximum uses BZip2, which some readers reject.",
            ArchiveKind.Iso => "Make a Joliet disc image from files or folders.",
            ArchiveKind.ZipX => "XZ compression. For 4 GiB or more choose ZIP or 7z.",
            _ when ArchiveFormats.OneFile(Kind) => "Choose one file. For folders, select TGZ, TBZ2 or TXZ.",
            _ => "Combine files and folders into one archive."
        };
        if (Inputs.Count == 1 && !Directory.Exists(Inputs[0]))
        {
            string current = FileName.Text;
            if (current == Path.GetFileNameWithoutExtension(Inputs[0]) || current == Path.GetFileName(Inputs[0]))
                FileName.Text = ArchiveFormats.OneFile(Kind) ? Path.GetFileName(Inputs[0]) : Path.GetFileNameWithoutExtension(Inputs[0]);
        }
        if (!Protect.IsEnabled) Protect.IsChecked = false;
        ProtectionChanged(sender, e);
    }

    void ProtectionChanged(object sender, RoutedEventArgs e)
    {
        bool enabled = Protect.IsChecked == true;
        Credentials.Visibility = Remember.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        if (!enabled) Remember.IsChecked = false;
        if (enabled) First.Focus();
        SecurityNote.Text = (Kind, enabled) switch
        {
            _ when !Protect.IsEnabled => "Choose ZIP or 7z for password protection.",
            (ArchiveKind.Sfx, true) or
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
        Error.Text = "";
        VolumeBytes = 0;
        ThreadLimit = null;
        if (!Threads.IsEnabled && !Split.IsEnabled) return true;
        if (Split.IsEnabled && !string.Equals(Split.Text.Trim(), "None", StringComparison.OrdinalIgnoreCase))
        {
            if (!int.TryParse(Split.Text.Trim(), out int size) || size < 1)
            {
                Error.Text = "Enter a whole number of MiB or select None.";
                return false;
            }
            VolumeBytes = size * 1048576L;
        }
        if (Kind == ArchiveKind.Zip && Traditional.IsChecked == true && VolumeBytes == 0)
        {
            Error.Text = "Enter a split size to make WinZip parts.";
            return false;
        }
        if (Threads.IsEnabled && !string.Equals(Threads.Text.Trim(), "Auto", StringComparison.OrdinalIgnoreCase))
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
        string extension = ArchiveFormats.Suffixes[(int)Kind];
        if (Inputs.Count == 0) Error.Text = "Add at least one file or folder.";
        else if (ArchiveFormats.OneFile(Kind) && (Inputs.Count != 1 || !File.Exists(Inputs[0])))
            Error.Text = "Select one file, or choose a TAR format for folders.";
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

using System.IO;
using System.Text.Json;
using System.Windows;
using DanCoolZip.Core;
using Microsoft.Win32;

namespace DanCoolZip;

public partial class SettingsWindow : Window
{
    internal Preferences Value { get; private set; }

    internal SettingsWindow(Preferences current)
    {
        InitializeComponent();
        AccentChoice.ItemsSource = new[] { "Blue", "Teal", "Plum", "Green", "Amber" };
        Format.ItemsSource = ArchiveFormats.Suffixes.Select(x => x[1..].ToUpperInvariant()).ToArray();
        Threads.ItemsSource = new[] { "Auto", "1", "2", "4", "8", "16", "32", "64" };
        Value = current;
        ShowValue(current);
    }

    private void ShowValue(Preferences value)
    {
        AccentChoice.SelectedItem = value.Accent;
        Remember.IsChecked = value.RememberRecent;
        ScanOnOpen.IsChecked = value.ScanOnOpen;
        Smart.IsChecked = value.SmartExtract;
        Backup.IsChecked = value.BackupZip;
        Recycle.IsChecked = value.RecycleZipBackup;
        Format.SelectedIndex = (int)value.DefaultFormat;
        Threads.Text = value.Threads?.ToString() ?? "Auto";
        CustomPattern.Text = value.CustomNamePattern;
    }

    private Preferences ReadValue()
    {
        int? threads = null;
        var text = Threads.Text.Trim();
        if (!text.Equals("Auto", StringComparison.OrdinalIgnoreCase))
        {
            if (!int.TryParse(text, out var count) || count is < 1 or > 64)
                throw new InvalidDataException("Enter Auto or a thread limit from 1 to 64.");
            threads = count;
        }
        return new Preferences
        {
            Accent = (string)AccentChoice.SelectedItem,
            RememberRecent = Remember.IsChecked == true,
            ScanOnOpen = ScanOnOpen.IsChecked == true,
            SmartExtract = Smart.IsChecked == true,
            BackupZip = Backup.IsChecked == true,
            RecycleZipBackup = Backup.IsChecked == true && Recycle.IsChecked == true,
            DefaultFormat = (ArchiveKind)Format.SelectedIndex,
            Threads = threads,
            CustomNamePattern = CustomPattern.Text
        };
    }

    private void PatternChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (PatternExample == null) return;
        try { PatternExample.Text = "Example: " + CustomFilename.Expand(CustomPattern.Text, "Example", DateTime.Now).Name; }
        catch (InvalidDataException ex) { PatternExample.Text = ex.Message; }
    }

    private void SaveClick(object sender, RoutedEventArgs e)
    {
        try { var value = ReadValue(); value.Save(); Value = value; DialogResult = true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        { MessageBox.Show(this, ex.Message, "Settings", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void ImportClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "JSON files (*.json)|*.json", Title = "Import preferences" };
        if (dialog.ShowDialog(this) != true) return;
        try { ShowValue(Preferences.Read(dialog.FileName)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or NotSupportedException)
        { MessageBox.Show(this, ex.Message, "Import preferences", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void ExportClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var value = ReadValue();
            var dialog = new SaveFileDialog { Filter = "JSON files (*.json)|*.json", FileName = "DanCoolZip-preferences.json", Title = "Export preferences" };
            if (dialog.ShowDialog(this) == true) value.Write(dialog.FileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        { MessageBox.Show(this, ex.Message, "Export preferences", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
}

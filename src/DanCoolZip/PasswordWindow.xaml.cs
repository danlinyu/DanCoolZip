using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;

namespace DanCoolZip;

public partial class PasswordWindow : Window
{
    private readonly PasswordVault vault;
    private readonly bool recovering;
    private string? chosen;
    private readonly DispatcherTimer hide = new() { Interval = TimeSpan.FromSeconds(15) };
    private static string VaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DanCoolZip", "passwords.dat");
    private const string Filter = "DanCoolZip password backup (*.dczkeys)|*.dczkeys";

    internal PasswordWindow(PasswordVault vault, bool choose, IReadOnlyList<SavedPassword>? recovered = null)
    {
        this.vault = vault;
        InitializeComponent();
        hide.Tick += (_, _) => HideSecret();
        Deactivated += (_, _) => HideSecret();
        Closed += (_, _) => { HideSecret(); Secret.Clear(); };
        Use.Visibility = choose ? Visibility.Visible : Visibility.Collapsed;
        recovering = recovered != null;
        if (recovered == null) Refresh(vault.Entries.Count > 0 ? 0 : -1);
        else
        {
            Title = TitleText.Text = "Passwords from backup";
            Master.Visibility = Backup.Visibility = Add.Visibility = EditHint.Visibility = Visibility.Collapsed;
            Save.Visibility = Remove.Visibility = Up.Visibility = Down.Visibility = Empty.Visibility = Visibility.Collapsed;
            Protection.Text = "View an entry or restore the entire list with a new master password.";
            Label.IsReadOnly = true;
            Secret.IsEnabled = false;
            Use.Content = "Restore list…";
            Names.ItemsSource = recovered;
            Names.SelectedIndex = 0;
        }
    }

    internal static string? Choose(Window owner, bool choose = true, string? label = null, string? value = null)
    {
        try
        {
            var vault = new PasswordVault(VaultPath);
            var master = vault.Protected ? Dialogs.Master(owner, false, false) : null;
            if (vault.Protected && master == null) return null;
            vault.Unlock(master);
            var window = new PasswordWindow(vault, choose) { Owner = owner };
            if (label != null && value != null)
            {
                window.Names.SelectedIndex = -1;
                window.Label.Text = label[..Math.Min(label.Length, 120)];
                window.Secret.Password = value;
            }
            return window.ShowDialog() == true ? window.chosen : null;
        }
        catch (Exception ex)
        {
            var message = ex is CryptographicException ? "Could not unlock saved passwords. Check the master password and Windows account." : ex.Message;
            MessageBox.Show(owner, message, "Saved passwords", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
    }

    private void Refresh(int index)
    {
        Backup.IsEnabled = vault.Entries.Count != 0;
        Protection.Text = vault.Protected ? "Protected by Windows and your master password." : "Encrypted for your Windows account.";
        Master.Content = vault.Protected ? "Change master password…" : "Set master password…";
        Empty.Visibility = vault.Entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Names.ItemsSource = vault.Entries;
        Names.SelectedIndex = index;
        ShowEntry();
    }

    private void SelectEntry(object sender, SelectionChangedEventArgs e) => ShowEntry();

    private void ShowEntry()
    {
        HideSecret();
        var item = Names.SelectedItem as SavedPassword;
        Label.Text = item?.Name ?? "";
        Secret.Password = item?.Value ?? "";
        Status.Text = "";
        Up.IsEnabled = Names.SelectedIndex > 0;
        Down.IsEnabled = item != null && Names.SelectedIndex < vault.Entries.Count - 1;
        Remove.IsEnabled = Use.IsEnabled = item != null;
        Save.Content = item == null ? "Save password" : "Save changes";
    }

    private void HideSecret()
    {
        hide.Stop();
        Revealed.Clear();
        Revealed.Visibility = Visibility.Collapsed;
        Secret.Visibility = Visibility.Visible;
        Reveal.Content = "Show for 15 seconds";
    }

    private void RevealClick(object sender, RoutedEventArgs e)
    {
        if (hide.IsEnabled) { HideSecret(); return; }
        if (Secret.Password.Length == 0) return;
        Revealed.Text = Secret.Password;
        Revealed.Visibility = Visibility.Visible;
        Secret.Visibility = Visibility.Collapsed;
        Reveal.Content = "Hide password";
        hide.Start();
    }

    private void BackupClick(object sender, RoutedEventArgs e)
    {
        var picker = new SaveFileDialog
        {
            Title = "Back up saved passwords",
            Filter = Filter,
            DefaultExt = ".dczkeys",
            FileName = $"DanCoolZip-{DateTime.Today:yyyy-MM-dd}",
            OverwritePrompt = false
        };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            string code = PasswordBackup.Export(picker.FileName, vault.Entries);
            Dialogs.ShowRecoveryCode(this, code);
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }

    internal static void Recover(Window owner)
    {
        var file = new OpenFileDialog { Title = "Recover saved passwords", Filter = Filter };
        if (file.ShowDialog(owner) != true) return;
        try
        {
            var code = Dialogs.RecoveryCode(owner);
            if (code == null) return;
            var entries = PasswordBackup.Read(file.FileName, code);
            var vault = new PasswordVault(VaultPath, restoring: true);
            var view = new PasswordWindow(vault, true, entries) { Owner = owner };
            if (view.ShowDialog() != true) return;
            string warning = File.Exists(VaultPath)
                ? "The current password list will move to a separate encrypted backup. Restoring replaces the list."
                : "This creates a new password list for your Windows account.";
            if (MessageBox.Show(owner, $"Restore {entries.Count} saved entries? {warning}\n\nSet a new master password next. Your archives stay unchanged.",
                "Restore saved passwords", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
            var next = Dialogs.Master(owner, true, false);
            if (next == null) return;
            string? previous = vault.Restore(file.FileName, code, next, entries);
            if (previous != null) MessageBox.Show(owner, "Your previous list is saved at\n" + previous, "Passwords restored");
            new PasswordWindow(vault, false) { Owner = owner }.ShowDialog();
        }
        catch (Exception ex) { MessageBox.Show(owner, ex.Message, "Recover saved passwords", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void AddClick(object sender, RoutedEventArgs e)
    {
        Names.SelectedIndex = -1;
        ShowEntry();
        Label.Focus();
    }

    private void UseClick(object sender, RoutedEventArgs e)
    {
        if (Names.SelectedItem is not SavedPassword entry) return;
        if (!recovering) chosen = entry.Value;
        DialogResult = true;
    }

    private void Update(Action action, int index)
    {
        if (recovering) return;
        try { action(); Refresh(index); }
        catch (Exception ex) { Status.Text = ex.Message; }
    }

    private void SaveClick(object sender, RoutedEventArgs e)
    {
        if (recovering) return;
        int index = Names.SelectedIndex;
        string name = Label.Text.Trim();
        var list = vault.Entries.ToList();
        if (name.Length == 0 || Secret.Password.Length == 0) { Status.Text = "Enter a label and password."; return; }
        if (list.Where((_, i) => i != index).Any(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        { Status.Text = "Choose a different label."; return; }
        var entry = new SavedPassword(name, Secret.Password);
        if (index < 0) { index = list.Count; list.Add(entry); }
        else list[index] = entry;
        Update(() => vault.Save(list), index);
    }

    private void MoveClick(object sender, RoutedEventArgs e)
    {
        int index = Names.SelectedIndex, target = index + (sender == Up ? -1 : 1);
        var list = vault.Entries.ToList();
        (list[index], list[target]) = (list[target], list[index]);
        Update(() => vault.Save(list), target);
    }

    private void RemoveClick(object sender, RoutedEventArgs e)
    {
        if (Names.SelectedItem is not SavedPassword entry ||
            MessageBox.Show(this, $"Delete the password for {entry.Name}?", Title, MessageBoxButton.YesNo,
                MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        var list = vault.Entries.ToList();
        list.RemoveAt(Names.SelectedIndex);
        Update(() => vault.Save(list), Math.Min(list.Count - 1, Names.SelectedIndex));
    }

    private void MasterClick(object sender, RoutedEventArgs e)
    {
        var next = Dialogs.Master(this, true, vault.Protected);
        if (next != null) Update(() => vault.SetMaster(next), Names.SelectedIndex);
    }
}

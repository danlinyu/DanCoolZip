using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;

namespace DanCoolZip;

public partial class PasswordWindow : Window
{
    private readonly PasswordVault vault;
    private string? chosen;

    internal PasswordWindow(PasswordVault vault, bool choose)
    {
        this.vault = vault;
        InitializeComponent();
        Use.Visibility = choose ? Visibility.Visible : Visibility.Collapsed;
        Refresh(vault.Entries.Count > 0 ? 0 : -1);
    }

    internal static string? Choose(Window owner, bool choose = true)
    {
        try
        {
            var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DanCoolZip", "passwords.dat");
            var vault = new PasswordVault(file);
            var master = vault.Protected ? Dialogs.Master(owner, false, false) : null;
            if (vault.Protected && master == null) return null;
            vault.Unlock(master);
            var window = new PasswordWindow(vault, choose) { Owner = owner };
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
        var item = Names.SelectedItem as SavedPassword;
        Label.Text = item?.Name ?? "";
        Secret.Password = item?.Value ?? "";
        Status.Text = "";
        Up.IsEnabled = Names.SelectedIndex > 0;
        Down.IsEnabled = item != null && Names.SelectedIndex < vault.Entries.Count - 1;
        Remove.IsEnabled = Use.IsEnabled = item != null;
        Save.Content = item == null ? "Save password" : "Save changes";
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
        chosen = entry.Value;
        DialogResult = true;
    }

    private void Update(Action action, int index)
    {
        try { action(); Refresh(index); }
        catch (Exception ex) { Status.Text = ex.Message; }
    }

    private void SaveClick(object sender, RoutedEventArgs e)
    {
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

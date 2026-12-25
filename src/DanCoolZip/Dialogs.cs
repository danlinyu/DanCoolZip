using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace DanCoolZip;

internal static class Dialogs
{
    static Window Dialog(Window owner, string title, StackPanel content)
    {
        content.Margin = new Thickness(24, 18, 24, 22);
        return new Window
        {
            Owner = owner,
            Title = title,
            Content = content,
            ShowInTaskbar = false,
            Width = 425,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Style = (Style)owner.FindResource("BaseWindow")
        };
    }

    public static string? Password(Window owner, string path, bool retry)
    {
        var panel = new StackPanel();
        var window = Dialog(owner, "Unlock archive", panel);
        panel.Children.Add(new TextBlock
        {
            Text = Path.GetFileName(path),
            TextWrapping = TextWrapping.Wrap,
            FontSize = 18,
            FontWeight = FontWeights.SemiBold
        });
        panel.Children.Add(new TextBlock
        {
            Margin = new Thickness(0, 12, 0, 8),
            TextWrapping = TextWrapping.Wrap,
            Text = retry ? "Could not read the archive. Check the password or cancel to stop." : "Enter the archive password."
        });
        var entry = new PasswordBox();
        panel.Children.Add(entry);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 20, 0, 0)
        };
        var saved = new Button { Content = "Saved…", Margin = new Thickness(0, 0, 8, 0) };
        saved.Click += (_, _) =>
        {
            if (PasswordWindow.Choose(window) is string value) entry.Password = value;
        };
        buttons.Children.Add(saved);
        buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(0, 0, 8, 0) });
        var submit = new Button { Content = "Unlock", Style = (Style)owner.FindResource("Primary"), IsDefault = true };
        submit.Click += (_, _) => { if (entry.Password.Length > 0) window.DialogResult = true; };
        buttons.Children.Add(submit);
        panel.Children.Add(buttons);
        window.Loaded += (_, _) => entry.Focus();
        return window.ShowDialog() == true ? entry.Password : null;
    }

    public static string? Master(Window owner, bool set, bool canRemove)
    {
        var panel = new StackPanel();
        var window = Dialog(owner, "Master password", panel);
        panel.Children.Add(new TextBlock
        {
            Text = set ? "Enter a new master password twice. If you forget it, you lose access to the saved passwords." : "Enter your master password to unlock saved passwords.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        });
        var first = new PasswordBox { ToolTip = "Master password" };
        var second = new PasswordBox { ToolTip = "Repeat password", Margin = new Thickness(0, 10, 0, 0) };
        panel.Children.Add(first);
        if (set) panel.Children.Add(second);
        var error = new TextBlock { Margin = new Thickness(0, 8, 0, 8) };
        panel.Children.Add(error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        if (canRemove)
        {
            var remove = new Button { Content = "Remove master", Margin = new Thickness(0, 0, 8, 0) };
            remove.Click += (_, _) =>
            {
                if (MessageBox.Show(window, "Keep Windows account protection only?", window.Title,
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                first.Clear();
                window.DialogResult = true;
            };
            buttons.Children.Add(remove);
        }
        buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(0, 0, 8, 0) });
        var ok = new Button { Content = set ? "Save" : "Unlock", Style = (Style)owner.FindResource("Primary"), IsDefault = true };
        ok.Click += (_, _) =>
        {
            if (first.Password.Length == 0) error.Text = "Enter a master password.";
            else if (set && first.Password != second.Password) error.Text = "The two passwords differ.";
            else window.DialogResult = true;
        };
        buttons.Children.Add(ok);
        panel.Children.Add(buttons);
        window.Loaded += (_, _) => first.Focus();
        return window.ShowDialog() == true ? first.Password : null;
    }

    public static void Shortcuts(Window owner)
    {
        var panel = new StackPanel();
        var window = Dialog(owner, "DanCoolZip", panel);
        panel.Children.Add(new TextBlock
        {
            Text = "Keyboard shortcuts",
            FontSize = 21,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 12)
        });
        window.MaxHeight = Math.Min(780, SystemParameters.WorkArea.Height - 32);
        window.Content = null;
        window.Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        (string, string)[] commands = [
            ("Open archive", "Ctrl + O"), ("New archive", "Ctrl + N"), ("Extract selection or all", "Ctrl + E"),
            ("Search all folders", "Ctrl + F"), ("Preview", "Space"), ("Open folder or preview", "Enter"),
            ("Test archive", "Ctrl + T"), ("Scan archive", "Ctrl + Shift + S"), ("Image gallery", "Ctrl + G"), ("Add files to ZIP", "Insert"), ("Delete from ZIP", "Delete"),
            ("Batch operations", "Ctrl + B"), ("Archive information", "Alt + Enter"), ("Copy files", "Ctrl + Shift + C"),
            ("Rename in ZIP", "F2"), ("View or edit text", "F4"), ("New ZIP folder", "Ctrl + Shift + N"),
            ("Copy path", "Ctrl + C"), ("Up one folder", "Backspace"), ("Go back", "Alt + Left"),
            ("Reload archive", "F5"), ("Close archive", "Ctrl + W"), ("Cancel or clear selection", "Esc") ];
        foreach (var (label, keys) in commands)
        {
            var line = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            line.Children.Add(new TextBlock { Text = label });
            line.Children.Add(new TextBlock
            {
                Text = keys,
                HorizontalAlignment = HorizontalAlignment.Right,
                FontWeight = FontWeights.SemiBold
            });
            panel.Children.Add(line);
        }
        panel.Children.Add(new Button
        {
            Content = "Close",
            IsCancel = true,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 20, 0, 0)
        });
        window.ShowDialog();
    }
}

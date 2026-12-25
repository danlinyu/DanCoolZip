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
        buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(0, 0, 8, 0) });
        var submit = new Button { Content = "Unlock", Style = (Style)owner.FindResource("Primary"), IsDefault = true };
        submit.Click += (_, _) => { if (entry.Password.Length > 0) window.DialogResult = true; };
        buttons.Children.Add(submit);
        panel.Children.Add(buttons);
        window.Loaded += (_, _) => entry.Focus();
        return window.ShowDialog() == true ? entry.Password : null;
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
        (string, string)[] commands = [
            ("Open archive", "Ctrl + O"), ("New archive", "Ctrl + N"), ("Extract selection or all", "Ctrl + E"),
            ("Search all folders", "Ctrl + F"), ("Preview", "Space"), ("Open folder or preview", "Enter"),
            ("Test archive", "Ctrl + T"), ("Add files to ZIP", "Insert"), ("Delete from ZIP", "Delete"),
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

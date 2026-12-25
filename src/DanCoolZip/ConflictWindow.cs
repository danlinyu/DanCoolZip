using System.Windows;
using System.Windows.Controls;
using DanCoolZip.Core;

namespace DanCoolZip;

internal sealed class ConflictWindow : Window
{
    private readonly CheckBox apply = new() { Content = "Apply to remaining conflicts", Margin = new Thickness(0, 12, 0, 12) };
    private ConflictDecision decision = new(ConflictChoice.Cancel);

    private ConflictWindow(ConflictItem item)
    {
        Title = "File already exists";
        Style = (Style)FindResource("BaseWindow");
        ShowInTaskbar = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        var content = new StackPanel { Margin = new Thickness(20), Width = 520 };
        content.Children.Add(new TextBlock { Text = "An item with this name already exists.", Margin = new Thickness(0, 0, 0, 8) });
        content.Children.Add(new TextBlock { Text = item.DestinationPath, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold });
        content.Children.Add(new TextBlock { Text = $"Archive   {Details(item.SourceIsDirectory, item.SourceSize, item.SourceModifiedUtc)}\nOn disk   {Details(item.DestinationIsDirectory, item.DestinationSize, item.DestinationModifiedUtc)}", Margin = new Thickness(0, 10, 0, 0) });
        content.Children.Add(apply);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var (label, choice) in new[] { ("Keep both", ConflictChoice.KeepBoth), ("Skip", ConflictChoice.Skip), ("Overwrite", ConflictChoice.Overwrite), ("Cancel", ConflictChoice.Cancel) })
        {
            var button = new Button { Content = label, MinWidth = 80, Margin = new Thickness(4, 0, 0, 0), Padding = new Thickness(6) };
            if (choice == ConflictChoice.Overwrite && (item.SourceIsDirectory || item.DestinationIsDirectory)) button.IsEnabled = false;
            if (choice == ConflictChoice.Cancel) button.IsCancel = true;
            if (choice == ConflictChoice.KeepBoth) button.Style = (Style)FindResource("Primary");
            button.Click += (_, _) => { decision = new(choice, apply.IsChecked == true); Close(); };
            buttons.Children.Add(button);
        }
        content.Children.Add(buttons);
        Content = content;
    }

    private static string Details(bool directory, long? size, DateTime modified) =>
        $"{(directory ? "Folder" : $"{size:N0} bytes")} · {modified.ToLocalTime():g}";

    public static ConflictDecision Show(Window owner, ConflictItem item)
    {
        if (!owner.Dispatcher.CheckAccess()) return owner.Dispatcher.Invoke(() => Show(owner, item));
        var dialog = new ConflictWindow(item) { Owner = owner };
        dialog.ShowDialog();
        return dialog.decision;
    }
}

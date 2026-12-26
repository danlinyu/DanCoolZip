using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace DanCoolZip;

internal sealed class WorkingCopyDialog : Window
{
    readonly string path;
    readonly byte[] original;
    readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 14, 0, 16) };
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly CancellationTokenSource closed = new();
    internal Button ContinueButton { get; } = new() { Content = "Review change", IsEnabled = false, Margin = new Thickness(0, 0, 8, 0) };
    internal byte[]? SelectedDigest { get; private set; }
    byte[]? previous;
    (long Size, DateTime Modified)? stable;
    bool checking;

    internal WorkingCopyDialog(Window owner, string path, byte[] original)
    {
        Owner = owner;
        Title = "Edit working copy";
        Style = (Style)FindResource("BaseWindow");
        ShowInTaskbar = false;
        Width = 520;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        this.path = path;
        this.original = original;
        var panel = new StackPanel { Margin = new Thickness(22) };
        panel.Children.Add(new TextBlock { Text = "Edit this copy in your editor and save it.", Style = (Style)FindResource("Heading") });
        panel.Children.Add(new TextBox { Text = path, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) });
        panel.Children.Add(status);
        var buttons = new DockPanel { LastChildFill = false };
        var folder = new Button { Content = "Open folder" };
        folder.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(Path.GetDirectoryName(path)!) { UseShellExecute = true }); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning); }
        };
        buttons.Children.Add(folder);
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        DockPanel.SetDock(cancel, Dock.Right);
        buttons.Children.Add(cancel);
        ContinueButton.Style = (Style)FindResource("Primary");
        DockPanel.SetDock(ContinueButton, Dock.Right);
        buttons.Children.Add(ContinueButton);
        panel.Children.Add(buttons);
        Content = panel;
        ContinueButton.Click += (_, _) => { SelectedDigest = previous; DialogResult = true; };
        timer.Tick += async (_, _) => await CheckAsync();
        Loaded += async (_, _) => { timer.Start(); await CheckAsync(); };
        Closed += (_, _) => { timer.Stop(); closed.Cancel(); closed.Dispose(); };
        status.Text = "Waiting for a saved change.";
    }

    async Task CheckAsync()
    {
        if (checking) return;
        checking = true;
        var token = closed.Token;
        try
        {
            // Poll the path again after each save. Many editors replace the file by renaming a new one.
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var stamp = (stream.Length, File.GetLastWriteTimeUtc(stream.SafeFileHandle));
            if (stamp == stable) return;
            ContinueButton.IsEnabled = false;
            stable = null;
            var digest = await SHA256.HashDataAsync(stream, token);
            token.ThrowIfCancellationRequested();
            if (digest.AsSpan().SequenceEqual(original))
            {
                status.Text = "Waiting for a saved change.";
                stable = stamp;
            }
            else if (previous != null && digest.AsSpan().SequenceEqual(previous))
            {
                status.Text = "Saved change detected. Review it before updating the archive.";
                ContinueButton.IsEnabled = true;
                stable = stamp;
            }
            else status.Text = "Change detected. Checking that the save has finished…";
            previous = digest;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            stable = null;
            previous = null;
            ContinueButton.IsEnabled = false;
            status.Text = "The file is unavailable or in use. Retrying…";
        }
        finally { checking = false; }
    }
}

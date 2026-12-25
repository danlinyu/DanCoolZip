using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using DanCoolZip.Core;

namespace DanCoolZip;

public partial class MainWindow
{
    private void GalleryClick(object sender, RoutedEventArgs e)
    {
        if (browser == null || blocked || job != null) return;
        preview?.Cancel();
        var gallery = new GalleryWindow(browser, password, reader) { Owner = this };
        gallery.ShowDialog();
        password = gallery.KeyValue;
        UpdateInspector();
    }
}

public partial class GalleryWindow : Window
{
    const int PageSize = 12;
    readonly Browser browser;
    readonly Node[] images;
    readonly SemaphoreSlim reader;
    readonly CancellationTokenSource closing = new();
    int index;
    int? zoom;
    bool loading;
    internal string? KeyValue { get; private set; }

    internal GalleryWindow(Browser browser, string? password, SemaphoreSlim reader)
    {
        this.browser = browser;
        this.reader = reader;
        images = browser.Images.ToArray();
        KeyValue = password;
        InitializeComponent();
        Loaded += async (_, _) => await FillAsync();
        Closed += (_, _) => closing.Cancel();
    }

    private async Task<BitmapImage?> ReadAsync(Node node)
    {
        if (node.Bytes > ArchiveEngine.PreviewLimit) return null;
        var token = closing.Token;
        while (!token.IsCancellationRequested)
        {
            if (node.Item!.Encrypted && KeyValue == null)
            {
                KeyValue = Dialogs.Password(this, browser.Archive.FilePath, false);
                if (KeyValue == null) throw new OperationCanceledException();
            }
            try
            {
                await reader.WaitAsync(token);
                try
                {
                    return await Task.Run(() =>
                    {
                        var data = ArchiveEngine.Preview(browser.Archive, node.Item.Id, KeyValue, token);
                        return ImagePreview.Decode(data, zoom == null ? 280 : 1600);
                    }, token);
                }
                finally { reader.Release(); }
            }
            catch (PasswordRequiredException) when (!token.IsCancellationRequested)
            {
                KeyValue = Dialogs.Password(this, browser.Archive.FilePath, true);
                if (KeyValue == null) throw new OperationCanceledException();
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { return null; }
        }
        throw new OperationCanceledException();
    }

    private async Task FillAsync()
    {
        if (loading) return;
        loading = true;
        Next.IsEnabled = Previous.IsEnabled = Back.IsEnabled = false;
        Zoom.Source = null;
        Zoom.Visibility = Back.Visibility = zoom.HasValue ? Visibility.Visible : Visibility.Collapsed;
        Tiles.Visibility = zoom.HasValue ? Visibility.Collapsed : Visibility.Visible;
        int end = Math.Min(images.Length, index + PageSize);
        try
        {
            if (zoom is int selected)
            {
                Heading.Text = images[selected].Path;
                Information.Text = "Loading…";
                Zoom.Source = await ReadAsync(images[selected]);
                Information.Text = Zoom.Source == null ? "Preview unavailable" : $"Image {selected + 1} of {images.Length}    ·    {images[selected].SizeLabel}";
                return;
            }
            Heading.Text = browser.Root.Name;
            Tiles.Children.Clear();
            for (int i = index; i < end; i++)
            {
                closing.Token.ThrowIfCancellationRequested();
                var node = images[i];
                Information.Text = $"Loading image {i + 1} of {images.Length}";
                var picture = await ReadAsync(node);
                var content = new DockPanel();
                var caption = new TextBlock { Text = node.Name, TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 5, 0, 0) };
                DockPanel.SetDock(caption, Dock.Bottom);
                content.Children.Add(caption);
                if (picture != null) content.Children.Add(new Image { Source = picture });
                else content.Children.Add(new TextBlock { Text = node.Bytes > ArchiveEngine.PreviewLimit ? "Over 16 MiB" : "No preview", Style = (Style)FindResource("Hint"), TextAlignment = TextAlignment.Center });
                var tile = new Button
                {
                    Content = content,
                    Tag = i,
                    ToolTip = node.Path,
                    Margin = new Thickness(5),
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    VerticalContentAlignment = VerticalAlignment.Stretch,
                    IsEnabled = picture != null
                };
                tile.Click += ZoomClick;
                Tiles.Children.Add(tile);
            }
            Information.Text = $"{index + 1}–{end} of {images.Length} images";
        }
        catch (OperationCanceledException) { if (IsLoaded) Close(); }
        finally
        {
            loading = false;
            Previous.IsEnabled = (zoom ?? index) > 0;
            Next.IsEnabled = (zoom + 1 ?? end) < images.Length;
            Back.IsEnabled = true;
        }
    }

    private async void ZoomClick(object sender, RoutedEventArgs e)
    {
        if (loading) return;
        zoom = (int)((Button)sender).Tag;
        await FillAsync();
    }

    private async void PageClick(object sender, RoutedEventArgs e)
    {
        if (loading) return;
        int direction = sender == Next ? 1 : -1;
        if (zoom != null) zoom += direction;
        else index += direction * PageSize;
        await FillAsync();
    }

    private async void BackClick(object sender, RoutedEventArgs e)
    {
        if (loading || zoom == null) return;
        index = zoom.Value / PageSize * PageSize;
        zoom = null;
        await FillAsync();
    }

    private void CloseClick(object sender, RoutedEventArgs e) => Close();

    private void Keys(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && zoom != null && !loading) BackClick(sender, e);
        else if (e.Key == Key.Escape) Close();
        else if (e.Key == Key.Right && Next.IsEnabled) PageClick(Next, e);
        else if (e.Key == Key.Left && Previous.IsEnabled) PageClick(Previous, e);
        else return;
        e.Handled = true;
    }
}

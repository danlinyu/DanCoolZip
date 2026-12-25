using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DanCoolZip.Core;

namespace DanCoolZip.Smoke;

static class Program
{
    static readonly string Output = Path.GetFullPath("artifacts/screens");
    static int checks;

    [STAThread]
    static int Main()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        foreach (var name in new[] { "Theme", "Artwork" })
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"/DanCoolZip;component/{name}.xaml", UriKind.Relative) });
        app.Startup += async (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(Output);
                await Exercise();
                Console.WriteLine($"{checks} desktop checks passed");
                app.Shutdown(0);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                app.Shutdown(1);
            }
        };
        return app.Run();
    }

    static void Check(bool success, string label)
    {
        if (!success) throw new Exception("Failed: " + label);
        Console.WriteLine("PASS " + label);
        checks++;
    }

    static void Show(Window window)
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = window.Top = -14000;
        window.ShowInTaskbar = false;
        window.ShowActivated = false;
        window.Show();
    }

    static async Task Capture(Window window, string name)
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
        var bmp = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var file = File.Create(Path.Combine(Output, name + ".png"));
        encoder.Save(file);
    }

    static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    static async Task Exercise()
    {
        var temp = Directory.CreateTempSubdirectory("dcz-smoke-");
        var main = new MainWindow(false);
        try
        {
            Show(main);
            await Capture(main, "home");
            Check(main.Home.IsVisible && !main.Workspace.IsVisible, "Start screen");

            string source = temp.CreateSubdirectory("Field notes").FullName;
            Directory.CreateDirectory(Path.Combine(source, "Maps"));
            Directory.CreateDirectory(Path.Combine(source, "Photos"));
            Directory.CreateDirectory(Path.Combine(source, "Tables"));
            const string text = "Field log\n\nStation 14\nThe path follows the north bank.\n\nStation 15\nSee the notes in the Tables folder.";
            File.WriteAllText(Path.Combine(source, "Observations.txt"), text);
            File.WriteAllText(Path.Combine(source, "Tables", "Stations.csv"), "number,name\n14,North\n15,South\n");
            File.WriteAllText(Path.Combine(source, "Survey.csv"), "station,elevation\n14,500\n");
            File.WriteAllText(Path.Combine(source, "Readme.md"), "# Field notes");
            var picture = (DrawingImage)main.FindResource("WelcomeArt");
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen()) dc.DrawImage(picture, new Rect(0, 0, 220, 120));
            var bmp = new RenderTargetBitmap(220, 120, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(visual);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            using (var PNG = File.Create(Path.Combine(source, "Folder.png"))) encoder.Save(PNG);

            var dialog = new CreateWindow([source]);
            Show(dialog);
            await Capture(dialog, "create");
            Check(dialog.Inputs.Count == 1 && dialog.Kind == ArchiveKind.Zip, "Create dialog accepts folder");
            dialog.Format.SelectedIndex = 1;
            dialog.Protect.IsChecked = true;
            Check(dialog.Credentials.IsVisible, "7z password fields");
            dialog.Format.SelectedIndex = 2;
            Check(!dialog.Protect.IsEnabled && dialog.Password == null, "TAR protection off");
            dialog.Close();

            string path = Path.Combine(temp.FullName, "Survey.zip");
            ArchiveEngine.Create(path, [source], ArchiveKind.Zip, PackingLevel.Normal);
            await main.OpenAsync(path);
            Check(main.Files.Items.Count == 1 && main.Workspace.IsVisible, "Open archive");
            main.Files.SelectedIndex = 0;
            var tree = (Node)main.Files.SelectedItem;
            tree.Selected = true;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(main.Files.Items.Count == 7, "Browse folder");
            main.Files.SelectedItem = main.Files.Items.Cast<Node>().Single(n => n.Name == "Observations.txt");
            Click(main.PreviewButton);
            await WaitFor(() => main.Document.Text == text);
            Check(main.Document.Text == text, "Text preview");
            await Capture(main, "archive");
            main.Files.SelectedItem = main.Files.Items.Cast<Node>().Single(n => n.Name == "Folder.png");
            await WaitFor(() => main.Picture.Source != null);
            Check(main.Picture.Source is BitmapSource { PixelWidth: 220, PixelHeight: 120 }, "Image preview");
            main.Query.Text = "stations";
            Check(main.Files.Items.Count == 1 && ((Node)main.Files.Items[0]).ParentPath == "Field notes/Tables", "Search nested file");
            main.Files.SelectedIndex = 0;
            await main.ExtractToAsync(temp.FullName);
            var selected = Path.Combine(temp.FullName, "Field notes (1)");
            var extracted = Directory.GetFiles(selected, "*", SearchOption.AllDirectories);
            Check(extracted.Length == 1 && File.ReadAllBytes(extracted[0]).SequenceEqual(
                File.ReadAllBytes(Path.Combine(source, "Tables", "Stations.csv"))), "Extract selected bytes only");
            await main.TestAsync();
            Check(main.Status.Text.Contains("passed"), "Integrity status");
            main.Width = main.MinWidth;
            main.Height = main.MinHeight;
            await WaitFor(() => main.Document.Text.Contains("North"));
            await Capture(main, "narrow");
            Check(main.Files.Columns.Where(c => c.Visibility == Visibility.Visible).All(c => c.ActualWidth >= 78),
                "Visible column headings stay legible");
            Check(main.Files.ActualWidth > 240 && main.PreviewButton.IsVisible, "Narrow viewport");
            Click(main.ClearButton);
            Click(main.UpButton);
            Check(main.Files.Items.Count == 1, "Return to root");
            Click(main.HomeButton);
            await Capture(main, "recent");
            Check(main.Home.IsVisible && main.Recents.Items.Count == 1, "Home shows the recent archive");
            await main.OpenAsync(path);
            Check(main.Query.Text == "" && main.Files.Items.Count == 1, "Open after returning home");
        }
        finally
        {
            main.Close();
            temp.Delete(true);
        }
    }

    static async Task WaitFor(Func<bool> condition)
    {
        for (int i = 0; i < 100 && !condition(); i++) await Task.Delay(50);
    }
}

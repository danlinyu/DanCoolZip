using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DanCoolZip.Core;

namespace DanCoolZip.Smoke;

static partial class Program
{
    static readonly string Output = Path.GetFullPath("artifacts/screens");
    static int checks;

    [STAThread]
    static int Main(string[] args)
    {
        if (args is ["--registration-only"])
        {
            Registration();
            Console.WriteLine($"{checks} registration checks passed");
            return 0;
        }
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
        CustomNameChecks();
        await BatchConversionChecks();
        var temp = Directory.CreateTempSubdirectory("dcz-smoke-");
        var main = new MainWindow(false);
        try
        {
            Show(main);
            await Capture(main, "home");
            Check(main.Home.IsVisible && !main.Workspace.IsVisible, "Start screen");

            Click(main.ToolsButton);
            Check(main.ToolsMenu.IsOpen && !main.GalleryItem.IsEnabled && !main.ScanItem.IsEnabled, "Tools menu on Home");
            main.ToolsMenu.IsOpen = false;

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
            dialog.Split.Text = "25";
            dialog.Threads.Text = "64";
            Check(dialog.ReadLimits() && dialog.ThreadLimit == 64 && dialog.VolumeBytes == 25 * 1048576L, "Custom volumes and thread limit");
            await Capture(dialog, "create-split");
            dialog.Threads.Text = "65";
            Check(!dialog.ReadLimits(), "Thread limit checked");
            dialog.Format.SelectedIndex = 2;
            Check(dialog.ReadLimits() && !dialog.Split.IsEnabled && dialog.VolumeBytes == 0 && dialog.ThreadLimit == null, "TAR skips unsupported split options");
            Check(!dialog.Protect.IsEnabled && dialog.Password == null, "TAR protection off");
            dialog.Close();

            string path = Path.Combine(temp.FullName, "Survey.zip");
            ArchiveEngine.Create(path, [source], ArchiveKind.Zip, PackingLevel.Normal);
            await main.OpenAsync(path);
            Check(main.Files.Items.Count == 1 && main.Workspace.IsVisible, "Open archive");
            Click(main.ToolsButton);
            Check(main.ToolsMenu.IsOpen && main.GalleryItem.IsEnabled && main.ScanItem.IsEnabled, "Tools menu on a ZIP with pictures");
            main.ToolsMenu.IsOpen = false;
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
            var all = Directory.CreateDirectory(Path.Combine(temp.FullName, "all"));
            bool offered = false;
            await main.ExtractToAsync(all.FullName, afterExtractAll: archive =>
            {
                offered = MainWindow.CanRecycle(archive);
                Check(Directory.GetFiles(all.FullName, "*", SearchOption.AllDirectories).Length ==
                    Directory.GetFiles(source, "*", SearchOption.AllDirectories).Length, "Recycle offer follows a full extraction despite selection");
            });
            Check(offered && File.Exists(path), "Declining the recycle offer keeps the archive");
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
            await main.LaunchAsync(["--test", path]);
            Check(main.Status.Text.Contains("passed"), "Explorer test action");
            await main.LaunchAsync(["--extract", path]);
            Check(File.ReadAllText(Path.Combine(temp.FullName, "Field notes (2)", "Observations.txt")) == text, "Explorer extraction action");
            var damaged = Path.Combine(temp.FullName, "damaged.zip");
            var bytes = File.ReadAllBytes(path);
            int start = bytes.AsSpan().IndexOf(new byte[] { 0x50, 0x4b, 1, 2 });
            File.WriteAllBytes(damaged, bytes[..start]);
            await main.RepairAsync(damaged, Path.Combine(temp.FullName, "new.zip"));
            Check(main.Status.Text.Contains("Recovered") && main.GalleryButton.IsEnabled, "Display recovered ZIP");
            var split = ArchiveEngine.CreateSplit(Path.Combine(temp.FullName, "Parts.zip"), [source], ArchiveKind.Zip, PackingLevel.Store, 1000);
            await main.LaunchAsync(["--open", split]);
            Check(main.Compressed.Text.Contains("split") && !main.AddButton.IsEnabled, "Read-only split archive");
            Registration();
            await Vault(temp.FullName);
            await Gallery(temp, Path.Combine(source, "Folder.png"));
            await Workflows(temp, main);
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

using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Controls;
using DanCoolZip.Core;
using ImageMagick;
using Microsoft.Win32;

namespace DanCoolZip.Smoke;

static partial class Program
{
    static void Registration()
    {
        string name = @"Software\DanCoolZip.Test." + Guid.NewGuid();
        const string exe = @"C:\Program Files\DanCoolZip\DanCoolZip.exe";
        try
        {
            using var root = Registry.CurrentUser.CreateSubKey(name);
            ExplorerIntegration.Install(root, exe);
            ExplorerIntegration.Install(root, exe);
            Check(ExplorerIntegration.IsInstalled(root, exe) && !ExplorerIntegration.IsInstalled(root, @"C:\Different.exe"), "Per-user Explorer registration and update");
            using (var command = root.OpenSubKey(@"Software\Classes\*\shell\DanCoolZip\shell\03Extract\command"))
                Check(command?.GetValue("") as string == $"\"{exe}\" --extract \"%1\"", "Quoted extract command");
            using (var caps = root.OpenSubKey(@"Software\DanCoolZip\Capabilities\FileAssociations"))
                Check(caps?.GetValue(".bh") as string == "DanCoolZip.Archive", "BlakHole available in Open With");
            using (var command = root.OpenSubKey(@"Software\Classes\*\shell\DanCoolZip\shell\10JoinFile\command"))
                Check(command?.GetValue("") as string == $"\"{exe}\" --join-file \"%1\"", "Explorer join command");
            ExplorerIntegration.Remove(root);
            ExplorerIntegration.Remove(root);
            Check(!ExplorerIntegration.IsInstalled(root, exe), "Explorer integration removed");
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(name, false); }
    }

    static async Task Vault(string root)
    {
        var path = Path.Combine(root, "test.dat");
        string key = Guid.NewGuid().ToString();
        var vault = new PasswordVault(path);
        vault.Save([new("Fieldwork", key), new("Photo archive", Guid.NewGuid().ToString())]);
        Check(vault.Entries[0].ToString() == "Fieldwork", "Password list exposes only the label as text");
        string raw = Encoding.UTF8.GetString(File.ReadAllBytes(path));
        Check(!raw.Contains(key) && !raw.Contains("Fieldwork"), "Passwords and labels hidden on disk");
        var other = new PasswordVault(path);
        other.Unlock(null);
        Check(other.Entries[0].Value == key, "Windows account password round trip");
        vault.SetMaster("test master");
        bool stale = false;
        try { other.Save([]); } catch (IOException) { stale = true; }
        Check(stale, "Stale vault write refused");
        var locked = new PasswordVault(path);
        bool rejected = false;
        try { locked.Unlock("different"); } catch (CryptographicException) { rejected = true; }
        Check(locked.Protected && rejected && locked.Entries.Count == 0, "Master password required");
        locked.Unlock("test master");
        Check(locked.Entries[0].Value == key, "Master password unlock");
        var manager = new PasswordWindow(locked, true);
        Show(manager);
        Click(manager.Down);
        Check(locked.Entries[1].Name == "Fieldwork" && manager.Secret.Password == key, "Reorder saved passwords");
        manager.Label.Text = "Field archive";
        Click(manager.Save);
        Check(locked.Entries[1].Name == "Field archive", "Rename saved password");
        await Capture(manager, "passwords");
        manager.Close();
        locked.SetMaster(null);
        var reopened = new PasswordVault(path);
        reopened.Unlock(null);
        Check(!reopened.Protected && reopened.Entries[1].Value == key, "Remove optional master password");
    }

    static async Task Gallery(DirectoryInfo temp, string png)
    {
        var images = temp.CreateSubdirectory("Images");
        using var sample = new MagickImage(File.ReadAllBytes(png));
        var formats = new[] { MagickFormat.Jpeg, MagickFormat.Gif, MagickFormat.Bmp, MagickFormat.WebP, MagickFormat.Tiff, MagickFormat.Psd, MagickFormat.Png };
        foreach (var format in formats)
        {
            var data = sample.ToByteArray(format);
            var image = ImagePreview.Decode(data, 900);
            Check(image.PixelWidth == 220 && image.PixelHeight == 120, $"Decode {format} image");
            File.WriteAllBytes(Path.Combine(images.FullName, $"Map.{format.ToString().ToLowerInvariant()}"), data);
        }
        for (int i = 1; i <= 6; i++) File.Copy(png, Path.Combine(images.FullName, $"Survey {i}.png"));
        string path = Path.Combine(temp.FullName, "Maps.zip");
        ArchiveEngine.Create(path, [images.FullName], ArchiveKind.Zip, PackingLevel.Fast);
        using var reader = new SemaphoreSlim(1);
        var gallery = new GalleryWindow(new Browser(ArchiveEngine.Open(path)), null, reader);
        Show(gallery);
        await WaitFor(() => gallery.Next.IsEnabled);
        Check(gallery.Tiles.Children.Count == 12 && gallery.Tiles.Children.Cast<Button>().All(x => x.IsEnabled), "Gallery thumbnails");
        await Capture(gallery, "gallery");
        Click((Button)gallery.Tiles.Children[0]);
        await WaitFor(() => gallery.Back.IsEnabled);
        Check(gallery.Zoom.Source != null && gallery.Zoom.IsVisible, "Enlarge image");
        Click(gallery.Back);
        await WaitFor(() => gallery.Next.IsEnabled);
        Click(gallery.Next);
        await WaitFor(() => gallery.Previous.IsEnabled);
        Check(gallery.Tiles.Children.Count == 1 && !gallery.Next.IsEnabled, "Next gallery page");
        gallery.Close();
    }
}

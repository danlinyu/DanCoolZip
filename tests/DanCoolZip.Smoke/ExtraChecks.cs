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
            using (var repair = root.OpenSubKey(@"Software\Classes\*\shell\DanCoolZip\shell\06Repair"))
                Check(repair?.GetValue("AppliesTo") is string filter && filter.Contains("System.FileName:~>\".zip.001\""),
                    "Static menu offers repair for the first numbered ZIP volume");
            using (var caps = root.OpenSubKey(@"Software\DanCoolZip\Capabilities\FileAssociations"))
                Check(caps?.GetValue(".bh") as string == "DanCoolZip.Archive", "BlakHole available in Open With");
            using (var command = root.OpenSubKey(@"Software\Classes\*\shell\DanCoolZip\shell\10JoinFile\command"))
                Check(command?.GetValue("") as string == $"\"{exe}\" --join-file \"%1\"", "Explorer join command");
            var folder = Directory.CreateTempSubdirectory("dcz-menu-");
            try
            {
                var localExe = Path.Combine(folder.FullName, "DanCoolZip.exe");
                var library = Path.Combine(folder.FullName, "DanCoolZip.Shell.dll");
                File.WriteAllBytes(library, []);
                const string files = @"Software\Classes\*\shellex\ContextMenuHandlers\DanCoolZip";
                const string folders = @"Software\Classes\Directory\shellex\ContextMenuHandlers\DanCoolZip";
                string? Read(string key, string value = "")
                {
                    using var sub = root.OpenSubKey(key);
                    return sub?.GetValue(value) as string;
                }
                ExplorerIntegration.Install(root, localExe);
                ExplorerIntegration.Install(root, localExe);
                var id = Read(files);
                var server = $@"Software\Classes\CLSID\{id}\InprocServer32";
                Check(Guid.TryParse(id, out _) && Read(folders) == id && Read(server) == library &&
                    Read(server, "ThreadingModel") == "Apartment" && ExplorerIntegration.IsInstalled(root, localExe),
                    "Explorer and Everypane share one file and folder handler");
                Check(Read(@"Software\Classes\*\shell\DanCoolZip", "MUIVerb") == null &&
                    Read(@"Software\Classes\Directory\shell\DanCoolZip", "MUIVerb") == null,
                    "Upgrading removes both old submenus");
                ExplorerIntegration.Install(root, exe);
                Check(Read(files) == null && Read(folders) == null && Read(server) == null &&
                    ExplorerIntegration.IsInstalled(root, exe), "Builds without a shell DLL restore the static menu");
                ExplorerIntegration.Install(root, localExe);
                ExplorerIntegration.Remove(root);
                Check(Read(files) == null && Read(folders) == null && Read(server) == null,
                    "Unregister removes the handler and both menu entries");
            }
            finally { folder.Delete(true); }
            ExplorerIntegration.Remove(root);
            ExplorerIntegration.Remove(root);
            Check(!ExplorerIntegration.IsInstalled(root, exe), "Explorer integration removed");
            PreviewRegistration(root);
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(name, false); }
    }

    static void PreviewRegistration(RegistryKey root)
    {
        const string classes = @"Software\Classes\";
        string Handler(string association) => association + @"\shellex\" + ExplorerPreview.HandlerId;
        string? Read(string path, string name = "")
        {
            using var key = root.OpenSubKey(path);
            return key?.GetValue(name) as string;
        }
        void Write(string path, string name, string value)
        {
            using var key = root.CreateSubKey(path);
            key.SetValue(name, value);
        }
        const string other = "{E04B3028-A428-4AD4-AFE6-9A61876645AD}";
        string server = classes + @"CLSID\" + ExplorerPreview.ClassId;
        const string handlers = @"Software\Microsoft\Windows\CurrentVersion\PreviewHandlers";
        var folder = Directory.CreateTempSubdirectory("dcz-preview-");
        try
        {
            var first = folder.CreateSubdirectory("First");
            var upgrade = folder.CreateSubdirectory("Upgrade");
            string Exe(DirectoryInfo directory) => Path.Combine(directory.FullName, "DanCoolZip.exe");
            string cache = folder.CreateSubdirectory("Preview").FullName;
            var unrelated = Directory.CreateDirectory(Path.Combine(cache, new string('A', 64)));
            string untouched = Path.Combine(unrelated.FullName, "DanCoolZip.Preview.dll");
            File.WriteAllText(untouched, "unrelated");
            foreach (var directory in new[] { first, upgrade })
            {
                File.WriteAllText(Path.Combine(directory.FullName, "DanCoolZip.Preview.dll"), "reader");
                File.WriteAllText(Path.Combine(directory.CreateSubdirectory("x64").FullName, "7z.dll"), directory.Name);
            }
            using var machine = root.CreateSubKey("MachineClasses");
            Write(classes + ".zip", "", "Existing.Zip.App");
            Write(handlers, other, "Other preview");
            Write(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "ShowPreviewHandlers", "0");
            ExplorerIntegration.Install(root, Exe(first), machine, cache);
            string? staged = Read(server + @"\InprocServer32");
            ExplorerIntegration.Install(root, Exe(first), machine, cache);
            Check(ExplorerPreview.Extensions.All(extension => Read(classes + Handler(extension)) == ExplorerPreview.ClassId),
                "Preview registers every supported container alias without changing file defaults");
            Check(Read(server + @"\InprocServer32") == staged &&
                Read(server + @"\InprocServer32", "ThreadingModel") == "Apartment" &&
                Read(server, "AppID") == "{6D2B5079-2F0B-48DD-AB7F-97CEC514D30B}" &&
                Read(handlers, ExplorerPreview.ClassId) == "DanCoolZip archive preview" &&
                ExplorerIntegration.IsInstalled(root, Exe(first), machine, cache), "Preview uses the native 64-bit Prevhost registration");
            Check(staged != null && Path.GetDirectoryName(Path.GetDirectoryName(staged)) == cache &&
                File.ReadAllText(staged) == "reader" &&
                File.ReadAllText(Path.Combine(Path.GetDirectoryName(staged)!, "x64", "7z.dll")) == "First",
                "Preview stages a private copy outside the menu package and reuses it on repeat registration");
            using (var key = machine.CreateSubKey(Handler(".rar"))) key.SetValue("", other);
            using (var key = machine.CreateSubKey(".cab")) key.SetValue("", "Machine.Cab");
            using (var key = machine.CreateSubKey(Handler("Machine.Cab"))) key.SetValue("", other);
            Write(@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.tar\UserChoice", "ProgId", "Chosen.Tar");
            Write(classes + Handler("Chosen.Tar"), "", other);
            Write(classes + ".cbz", "PerceivedType", "archive");
            Write(classes + Handler(@"SystemFileAssociations\archive"), "", other);
            Write(classes + Handler(".cb7"), "", other);
            Write(classes + Handler(@"SystemFileAssociations\.zipx"), "", other);
            ExplorerIntegration.Install(root, Exe(upgrade), machine, cache);
            string? updated = Read(server + @"\InprocServer32");
            Check(updated != null && updated != staged && !File.Exists(staged) &&
                File.ReadAllText(Path.Combine(Path.GetDirectoryName(updated)!, "x64", "7z.dll")) == "Upgrade" &&
                ExplorerIntegration.IsInstalled(root, Exe(upgrade), machine, cache), "Preview upgrade updates the DLL path");
            Check(new[] { ".rar", ".cab", ".tar", ".cbz", ".zipx" }.All(extension => Read(classes + Handler(extension)) == null) &&
                Read(classes + Handler(".cb7")) == other, "Preview preserves machine, ProgID, user choice and fallback handlers");
            Check(Read(classes + ".zip") == "Existing.Zip.App" && Read(handlers, other) == "Other preview" &&
                Read(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "ShowPreviewHandlers") == "0",
                "Preview does not change default applications, other handlers or preview settings");
            File.Delete(Path.Combine(upgrade.FullName, "DanCoolZip.Preview.dll"));
            ExplorerIntegration.Install(root, Exe(upgrade), machine, cache);
            Check(Read(server + @"\InprocServer32") == null && Read(handlers, ExplorerPreview.ClassId) == null &&
                !File.Exists(updated) && Read(classes + Handler(".zip")) == null && ExplorerIntegration.IsInstalled(root, Exe(upgrade), machine, cache),
                "A missing preview DLL removes stale preview registration and preserves the menu fallback");
            ExplorerIntegration.Install(root, Exe(first), machine, cache);
            Write(classes + Handler(".zip"), "", other);
            ExplorerIntegration.Remove(root, cache);
            ExplorerIntegration.Remove(root, cache);
            Check(File.ReadAllText(untouched) == "unrelated", "Preview cleanup leaves unrelated files untouched");
            Check(Read(server + @"\InprocServer32") == null && Read(handlers, ExplorerPreview.ClassId) == null &&
                !File.Exists(staged) && Read(classes + Handler(".zip")) == other && Read(classes + Handler(".cb7")) == other &&
                Read(handlers, other) == "Other preview" && Read(classes + ".zip") == "Existing.Zip.App",
                "Preview uninstall preserves replacement handlers and file defaults");
        }
        finally { folder.Delete(true); }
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
        Click(manager.Reveal);
        Check(manager.Revealed.Text == key && manager.Revealed.IsVisible && !manager.Secret.IsVisible, "Reveal a single saved password");
        Click(manager.Reveal);
        Check(manager.Revealed.Text.Length == 0 && !manager.Revealed.IsVisible && manager.Secret.IsVisible, "Hide removes the displayed password");
        Click(manager.Reveal);
        Click(manager.Down);
        Check(manager.Revealed.Text.Length == 0 && !manager.Revealed.IsVisible, "Changing selection hides the revealed value");
        Check(locked.Entries[1].Name == "Fieldwork" && manager.Secret.Password == key, "Reorder saved passwords");
        manager.Label.Text = "Field archive";
        Click(manager.Save);
        Check(locked.Entries[1].Name == "Field archive", "Rename saved password");
        await Capture(manager, "passwords");
        manager.Close();
        await Recovery(root, locked, key);
        locked.SetMaster(null);
        var reopened = new PasswordVault(path);
        reopened.Unlock(null);
        Check(!reopened.Protected && reopened.Entries[1].Value == key, "Remove optional master password");
    }

    static async Task Recovery(string root, PasswordVault original, string key)
    {
        static bool Refuses<T>(Action action) where T : Exception
        {
            try { action(); return false; }
            catch (T) { return true; }
        }

        string backup = Path.Combine(root, "recovery.dczkeys");
        string code = PasswordBackup.Export(backup, original.Entries);
        var encrypted = File.ReadAllBytes(backup);
        Check(!Encoding.UTF8.GetString(encrypted).Contains(key) && !Encoding.UTF8.GetString(encrypted).Contains("Field archive"),
            "Backup hides labels and values");
        Check(PasswordBackup.Read(backup, code.ToLowerInvariant()).SequenceEqual(original.Entries), "Restore saved entries with backup and code");
        Check(Refuses<IOException>(() => PasswordBackup.Export(backup, original.Entries)) && File.ReadAllBytes(backup).SequenceEqual(encrypted),
            "A second backup never overwrites an existing recovery file");
        string path = Path.Combine(root, "locked.dat");
        var existing = new PasswordVault(path);
        existing.Save([new("Other archive", "existing value")]);
        existing.SetMaster("old master");
        var bytes = File.ReadAllBytes(path);
        var locked = new PasswordVault(path);
        Check(Refuses<InvalidOperationException>(() => locked.SetMaster(null)), "A locked list cannot be cleared by a master change");
        var badCode = (code[0] == '0' ? "1" : "0") + code[1..];
        var reviewed = PasswordBackup.Read(backup, code);
        Check(Refuses<InvalidDataException>(() => locked.Restore(backup, badCode, "new master", reviewed)), "Reject a wrong recovery code");
        Check(Refuses<IOException>(() => locked.Restore(backup, code, "new master", reviewed.Take(1).ToList())) &&
            File.ReadAllBytes(path).SequenceEqual(bytes), "Reject a backup that differs from the reviewed list");
        var damaged = Path.Combine(root, "corrupt.dczkeys");
        encrypted[^1] ^= 1;
        File.WriteAllBytes(damaged, encrypted);
        Check(Refuses<InvalidDataException>(() => locked.Restore(damaged, code, "new master", reviewed)) && File.ReadAllBytes(path).SequenceEqual(bytes),
            "Damaged backup leaves the existing password list unchanged");
        var savedView = new PasswordWindow(locked, true, reviewed);
        Show(savedView);
        savedView.Names.SelectedIndex = 1;
        Click(savedView.Reveal);
        Check(savedView.Revealed.Text == key && !savedView.Save.IsVisible && !savedView.Remove.IsVisible &&
            !savedView.Secret.IsEnabled && savedView.Label.IsReadOnly, "View one recovered entry without changing the current password list");
        Click(savedView.Reveal);
        await Capture(savedView, "recovery");
        savedView.Close();
        var stale = new PasswordVault(path);
        string? previous = locked.Restore(backup, code, "new master", reviewed);
        Check(previous != null && File.ReadAllBytes(previous).SequenceEqual(bytes), "Recover without the old master and keep its original encrypted list");
        Check(Refuses<IOException>(() => stale.Restore(backup, code, "another master", reviewed)), "Reject a restore started before another window changed the list");
        var restored = new PasswordVault(path);
        Check(Refuses<CryptographicException>(() => restored.Unlock("old master")), "Old master cannot unlock the new list");
        restored.Unlock("new master");
        Check(restored.Entries.SequenceEqual(original.Entries), "New master opens all recovered entries after restart");
        File.WriteAllText(path, "damaged");
        var broken = new PasswordVault(path, restoring: true);
        string? retained = broken.Restore(backup, code, "fresh master", reviewed);
        Check(retained != null && File.ReadAllText(retained) == "damaged" && broken.Entries.SequenceEqual(original.Entries),
            "A damaged password list can be replaced from a verified backup");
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

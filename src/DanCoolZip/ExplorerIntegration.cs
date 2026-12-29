using System.IO;
using DanCoolZip.Core;
using Microsoft.Win32;
using System.Runtime.InteropServices;

namespace DanCoolZip;

internal static class ExplorerIntegration
{
    private const string ProgId = "DanCoolZip.Archive";
    private const string Capabilities = @"Software\DanCoolZip\Capabilities";
    private const string Registered = @"Software\RegisteredApplications";
    private const string Classes = @"Software\Classes\";
    private const string MenuClass = "{B6634C9A-51F3-41C4-A829-9E3538EDF763}";
    private const string MenuServer = Classes + @"CLSID\" + MenuClass;
    private static readonly string[] StaticMenus = [Classes + @"*\shell\DanCoolZip", Classes + @"Directory\shell\DanCoolZip"];
    private static readonly string[] Handlers =
    [
        Classes + @"*\shellex\ContextMenuHandlers\DanCoolZip",
        Classes + @"Directory\shellex\ContextMenuHandlers\DanCoolZip"
    ];
    private static string[] Extensions => ArchiveFormats.Extensions;
    private static string PreviewFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DanCoolZip", "Preview");

    internal static string? Install(string exePath)
    {
        using var machineClasses = Registry.LocalMachine.OpenSubKey(@"Software\Classes");
        Install(Registry.CurrentUser, exePath, machineClasses, PreviewFolder);
        SendToShortcut(exePath);
        string? notice = NativeExplorer.Update(exePath);
        NotifyAssociationsChanged();
        return notice;
    }

    internal static string? Remove()
    {
        Remove(Registry.CurrentUser, PreviewFolder);
        SendToShortcut(null);
        string? notice = NativeExplorer.Update(null);
        NotifyAssociationsChanged();
        return notice;
    }

    internal static bool IsInstalled(string exePath)
    {
        using var machineClasses = Registry.LocalMachine.OpenSubKey(@"Software\Classes");
        return IsInstalled(Registry.CurrentUser, exePath, machineClasses, PreviewFolder);
    }

    // A Send To shortcut passes the whole selection to one Create window.
    private static void SendToShortcut(string? exePath)
    {
        string folder = Environment.GetFolderPath(Environment.SpecialFolder.SendTo);
        if (string.IsNullOrEmpty(folder)) return;
        string path = Path.Combine(folder, "DanCoolZip.lnk");
        var type = Type.GetTypeFromProgID("WScript.Shell");
        if (type == null) return;
        dynamic shell = Activator.CreateInstance(type)!;
        dynamic link = shell.CreateShortcut(path);
        if (File.Exists(path) && (string)link.Description != "Compress with DanCoolZip") return;
        if (exePath == null)
        {
            File.Delete(path);
            return;
        }
        link.TargetPath = exePath;
        link.Description = "Compress with DanCoolZip";
        link.Arguments = "--compress";
        link.WorkingDirectory = Path.GetDirectoryName(exePath);
        link.IconLocation = exePath + ",0";
        link.Save();
    }

    // root is HKCU in production; tests can supply a temporary key instead.
    internal static void Install(RegistryKey root, string exePath, RegistryKey? machineClasses = null, string? previewFolder = null)
    {
        var library = MenuLibrary(exePath);
        foreach (var entry in RegistryPlan(exePath, library))
        {
            using var key = root.CreateSubKey(entry.Path);
            key.SetValue(entry.Name, entry.Value, RegistryValueKind.String);
        }
        // Explorer combines both registrations for multiple items. Keep just one.
        RemoveMenu(root, handler: library == null);
        if (previewFolder != null) ExplorerPreview.Install(root, exePath, machineClasses, previewFolder);
    }

    private static string? MenuLibrary(string exePath)
    {
        if (!Environment.Is64BitProcess || !Path.IsPathFullyQualified(exePath) ||
            exePath.StartsWith(@"\\") || new DriveInfo(Path.GetPathRoot(exePath)!).DriveType != DriveType.Fixed)
            return null;
        var dll = Path.Combine(Path.GetDirectoryName(exePath)!, "DanCoolZip.Shell.dll");
        return File.Exists(dll) ? dll : null;
    }

    private static void RemoveMenu(RegistryKey root, bool handler)
    {
        foreach (var key in handler ? Handlers : StaticMenus)
            root.DeleteSubKeyTree(key, false);
        if (handler) root.DeleteSubKeyTree(MenuServer, false);
    }

    internal static bool IsInstalled(RegistryKey root, string exePath, RegistryKey? machineClasses = null, string? previewFolder = null)
    {
        foreach (var entry in RegistryPlan(exePath, MenuLibrary(exePath)))
        {
            using var key = root.OpenSubKey(entry.Path);
            if (key?.GetValue(entry.Name) is not string value || value != entry.Value)
                return false;
        }
        return previewFolder == null || ExplorerPreview.IsInstalled(root, exePath, machineClasses, previewFolder);
    }

    internal static void Remove(RegistryKey root, string? previewFolder = null)
    {
        if (previewFolder != null) ExplorerPreview.Remove(root, previewFolder);
        RemoveMenu(root, handler: true);
        RemoveMenu(root, handler: false);
        foreach (var path in new[] { Classes + ProgId, Capabilities })
            root.DeleteSubKeyTree(path, false);
        using (var registered = root.OpenSubKey(Registered, true))
            registered?.DeleteValue("DanCoolZip", false);
        foreach (var extension in Extensions)
        {
            using var key = root.OpenSubKey(Classes + extension + @"\OpenWithProgids", true);
            key?.DeleteValue(ProgId, false);
        }
    }

    internal static IReadOnlyList<(string Path, string Name, string Value)> RegistryPlan(string exePath, string? library = null)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !Path.IsPathFullyQualified(exePath) || exePath.Contains('"'))
            throw new ArgumentException("An absolute executable path without quotes is required.", nameof(exePath));
        var entries = new List<(string Path, string Name, string Value)>();
        void Add(string path, string name, string value) => entries.Add((path, name, value));
        string Command(string action) => $"\"{exePath}\" {action} \"%1\"";
        var archiveFilter = string.Join(" OR ", Extensions.Select(e => $"System.FileExtension:=\"{e}\""));
        void Menu(string menu, bool folder)
        {
            Add(menu, "MUIVerb", "DanCoolZip");
            Add(menu, "Icon", $"\"{exePath}\",0");
            Add(menu, "SubCommands", "");
            void Verb(string id, string label, string action, string? filter = null)
            {
                var path = menu + @"\shell\" + id;
                Add(path, "MUIVerb", label);
                Add(path, "MultiSelectModel", "Single");
                if (filter != null) Add(path, "AppliesTo", filter);
                Add(path + @"\command", "", Command(action));
            }
            Verb("01Compress", "Compress with DanCoolZip", "--compress");
            Verb("07Custom", "Compress with custom name", "--quick-custom");
            Verb("07Zip", "Create ZIP here", "--quick-zip");
            Verb("08SevenZip", "Create 7z here", "--quick-7z");
            if (folder) return;
            Verb("02Open", "Open archive", "--open", archiveFilter);
            Verb("03Extract", "Extract archive", "--extract", archiveFilter);
            Verb("03Smart", "Extract here (smart)", "--smart", archiveFilter);
            Verb("04Test", "Test archive", "--test", archiveFilter);
            Verb("05Scan", "Scan archive", "--scan", archiveFilter);
            Verb("06Repair", "Repair ZIP archive", "--repair", "System.FileExtension:=\".zip\" OR System.FileExtension:=\".zipx\" OR System.FileExtension:=\".z01\" OR System.FileName:~>\".zip.001\"");
            Verb("06RepairBh", "Recover BH files to ZIP", "--repair", "System.FileExtension:=\".bh\"");
            Verb("09SplitFile", "Split file", "--split-file");
            Verb("10JoinFile", "Join parts", "--join-file", "System.FileExtension:=\".001\"");
        }
        if (library != null)
        {
            Add(MenuServer, "", "DanCoolZip");
            Add(MenuServer + @"\InprocServer32", "", library);
            Add(MenuServer + @"\InprocServer32", "ThreadingModel", "Apartment");
            foreach (var key in Handlers) Add(key, "", MenuClass);
        }
        else
        {
            Menu(StaticMenus[0], false);
            Menu(StaticMenus[1], true);
        }
        Add(Classes + ProgId, "", "DanCoolZip archive");
        Add(Classes + ProgId + @"\DefaultIcon", "", $"\"{exePath}\",0");
        Add(Classes + ProgId + @"\shell\open\command", "", Command("--open"));
        Add(Capabilities, "ApplicationName", "DanCoolZip");
        Add(Capabilities, "ApplicationDescription", "Open and manage archives with DanCoolZip.");
        Add(Capabilities, "ApplicationIcon", $"\"{exePath}\",0");
        Add(Registered, "DanCoolZip", Capabilities);
        foreach (var extension in Extensions)
        {
            Add(Capabilities + @"\FileAssociations", extension, ProgId);
            Add(Classes + extension + @"\OpenWithProgids", ProgId, "");
        }
        return entries;
    }

    private static void NotifyAssociationsChanged() => SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(uint eventId, uint flags, IntPtr item1, IntPtr item2);
}

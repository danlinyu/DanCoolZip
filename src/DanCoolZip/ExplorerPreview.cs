using System.IO;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace DanCoolZip;

internal static class ExplorerPreview
{
    internal const string ClassId = "{E5DC09B0-FB3D-4C96-AF4D-13908AC13761}";
    internal const string HandlerId = "{8895B1C6-B41F-4C1C-A562-0D564250836F}";
    private const string Classes = @"Software\Classes\";
    private const string Server = Classes + @"CLSID\" + ClassId;
    private const string Handlers = @"Software\Microsoft\Windows\CurrentVersion\PreviewHandlers";
    private const string Description = "DanCoolZip archive preview";
    private const string Dll = "DanCoolZip.Preview.dll";
    private const string Engine = @"x64\7z.dll";
    internal static readonly string[] Extensions =
    [
        ".zip", ".zipx", ".7z", ".rar", ".tar", ".cab", ".cbz", ".cbr", ".cb7",
        ".jar", ".apk", ".war", ".nupkg", ".xpi", ".bh", ".lzh", ".lha", ".arj",
        ".cpio", ".ar", ".deb", ".iso", ".udf", ".wim"
    ];

    private static string? Read(RegistryKey? root, string path, string name = "")
    {
        using var key = root?.OpenSubKey(path);
        return key?.GetValue(name) as string;
    }

    private static bool Ours(string? value) => string.Equals(value, ClassId, StringComparison.OrdinalIgnoreCase);
    private static string Handler(string association) => association + @"\shellex\" + HandlerId;

    private static bool Available(string folder) =>
        File.Exists(Path.Combine(folder, Dll)) && File.Exists(Path.Combine(folder, Engine));

    private static string? Source(string exePath)
    {
        if (!Environment.Is64BitProcess || !Path.IsPathFullyQualified(exePath) || exePath.StartsWith(@"\\") ||
            new DriveInfo(Path.GetPathRoot(exePath)!).DriveType != DriveType.Fixed)
            return null;
        string folder = Path.GetDirectoryName(exePath)!;
        return Available(folder) ? folder : null;
    }

    private static string Version(string path)
    {
        static byte[] Hash(string file)
        {
            using var stream = File.OpenRead(file);
            return SHA256.HashData(stream);
        }
        return Convert.ToHexString(SHA256.HashData(
            [.. Hash(Path.Combine(path, Dll)), .. Hash(Path.Combine(path, Engine))]));
    }

    // Registering the Windows 11 menu package changes access to its external location.
    // The low-integrity preview host needs a separate copy of just these two binaries.
    private static string Stage(string source, string folder)
    {
        string version = Version(source);
        string destination = Path.Combine(folder, version);
        if (!Directory.Exists(destination))
        {
            string pending = Path.Combine(folder, Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(Path.Combine(pending, "x64"));
                foreach (string file in new[] { Dll, Engine })
                    File.Copy(Path.Combine(source, file), Path.Combine(pending, file));
                if (Version(pending) != version) throw new IOException("The preview files changed during registration.");
                Directory.Move(pending, destination);
            }
            finally
            {
                if (Directory.Exists(pending)) Directory.Delete(pending, true);
            }
        }
        else if (Version(destination) != version)
            throw new IOException("The existing preview files do not match this build.");
        return Path.Combine(destination, Dll);
    }

    private static bool IsVersion(string path) => Path.GetFileName(path) is { Length: 64 } name && name.All(char.IsAsciiHexDigit);

    private static void Clean(string folder, string? keep = null)
    {
        if (!Directory.Exists(folder)) return;
        foreach (string path in Directory.GetDirectories(folder))
        {
            if (path == keep || !IsVersion(path)) continue;
            try
            {
                string engineFolder = Path.Combine(path, "x64");
                if (new DirectoryInfo(path).LinkTarget != null || new DirectoryInfo(engineFolder).LinkTarget != null ||
                    !Available(path) || Path.GetFileName(path) != Version(path)) continue;
                File.Delete(Path.Combine(path, Dll));
                File.Delete(Path.Combine(path, Engine));
                if (Directory.Exists(engineFolder)) Directory.Delete(engineFolder);
                Directory.Delete(path);
            }
            // Explorer can still have the previous version loaded. Retry on the next update.
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static bool HasOtherHandler(RegistryKey root, RegistryKey? machineClasses, string extension)
    {
        string? Merged(string path, string name = "") => Read(root, Classes + path, name) ?? Read(machineClasses, path, name);
        bool Other(string association)
        {
            var path = Handler(association);
            return new[] { Read(root, Classes + path), Read(machineClasses, path) }
                .Any(value => !string.IsNullOrEmpty(value) && !Ours(value));
        }
        var associations = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            extension, @"SystemFileAssociations\" + extension, "*", "AllFilesystemObjects"
        };
        foreach (var progId in new[]
        {
            Read(root, Classes + extension), Read(machineClasses, extension),
            Read(root, @"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\" + extension + @"\UserChoice", "ProgId")
        })
            if (!string.IsNullOrEmpty(progId)) associations.Add(progId);
        string? perceived = Merged(extension, "PerceivedType");
        if (!string.IsNullOrEmpty(perceived)) associations.Add(@"SystemFileAssociations\" + perceived);
        return associations.Any(Other);
    }

    private static IEnumerable<(string Path, string Name, string Value)> Plan(string library)
    {
        yield return (Server, "", Description);
        yield return (Server, "AppID", "{6D2B5079-2F0B-48DD-AB7F-97CEC514D30B}");
        yield return (Server + @"\InprocServer32", "", library);
        yield return (Server + @"\InprocServer32", "ThreadingModel", "Apartment");
        yield return (Handlers, ClassId, Description);
    }

    internal static void Install(RegistryKey root, string exePath, RegistryKey? machineClasses, string folder)
    {
        string? source = Source(exePath);
        if (source == null)
        {
            Remove(root, folder);
            return;
        }
        string library = Stage(source, folder);
        foreach (var entry in Plan(library))
        {
            using var key = root.CreateSubKey(entry.Path);
            key.SetValue(entry.Name, entry.Value, RegistryValueKind.String);
        }
        foreach (var extension in Extensions)
        {
            string path = Classes + Handler(extension);
            if (HasOtherHandler(root, machineClasses, extension))
            {
                RemoveMapping(root, path);
                continue;
            }
            using var key = root.CreateSubKey(path);
            key.SetValue("", ClassId, RegistryValueKind.String);
        }
        Clean(folder, Path.GetDirectoryName(library));
    }

    internal static bool IsInstalled(RegistryKey root, string exePath, RegistryKey? machineClasses, string folder)
    {
        string? library = Read(root, Server + @"\InprocServer32");
        if (Source(exePath) == null) return library == null;
        string? location = Path.GetDirectoryName(library);
        if (library == null || location == null || Path.GetFileName(library) != Dll ||
            Path.GetDirectoryName(location) != folder || !IsVersion(location) || !Available(location)) return false;
        if (Plan(library).Any(entry => Read(root, entry.Path, entry.Name) != entry.Value)) return false;
        return Extensions.All(extension => HasOtherHandler(root, machineClasses, extension)
            ? !Ours(Read(root, Classes + Handler(extension)))
            : Ours(Read(root, Classes + Handler(extension))));
    }

    private static void RemoveMapping(RegistryKey root, string path)
    {
        bool empty;
        using (var key = root.OpenSubKey(path, true))
        {
            if (key == null || !Ours(key.GetValue("") as string)) return;
            key.DeleteValue("", false);
            empty = key.ValueCount == 0 && key.SubKeyCount == 0;
        }
        if (empty) root.DeleteSubKey(path, false);
    }

    internal static void Remove(RegistryKey root, string folder)
    {
        foreach (var extension in Extensions) RemoveMapping(root, Classes + Handler(extension));
        root.DeleteSubKeyTree(Server, false);
        using var handlers = root.OpenSubKey(Handlers, true);
        if (handlers?.GetValue(ClassId) as string == Description) handlers.DeleteValue(ClassId, false);
        Clean(folder);
    }
}

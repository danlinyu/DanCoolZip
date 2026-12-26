using System.ComponentModel;
using System.IO;
using System.Text.Json;
using DanCoolZip.Core;

namespace DanCoolZip;

internal sealed class Browser
{
    public ArchiveIndex Archive { get; }
    public Node Root { get; }
    public int FileCount { get; }
    public int FolderCount => folders.Count - 1;
    public long Size { get; }
    public bool ReadOnly { get; set; }
    public bool CanAddOrDelete => !ReadOnly && (Archive.CanEditZip || ArchiveEngine.CanRepack(Archive));
    public bool Editable => !ReadOnly && Archive.CanEditZip;

    readonly Dictionary<string, Node> folders = new(StringComparer.OrdinalIgnoreCase);
    readonly List<Node> all = [];

    public Browser(ArchiveIndex archive)
    {
        Archive = archive;
        Root = new Node(Path.GetFileName(archive.FilePath), null, null) { Expanded = true };
        folders.Add("", Root);
        foreach (var item in archive.Items)
        {
            var current = Root;
            var names = item.Path.Split('/');
            for (int i = 0; i < names.Length; i++)
            {
                bool leaf = i == names.Length - 1;
                string key = current.Path == "" ? names[i] : current.Path + "/" + names[i];
                if (!folders.TryGetValue(key, out var node))
                {
                    node = new Node(names[i], current, leaf ? item : null);
                    all.Add(node);
                    current.Contents.Add(node);
                    if (node.IsFolder) folders.Add(key, node);
                }
                else if (leaf)
                    node.Item = item;
                current = node;
            }
            if (!item.IsFolder)
            {
                FileCount++;
                Size = checked(Size + item.Size);
            }
        }
        foreach (var folder in folders.Values)
            folder.Contents.Sort(Node.Compare);
    }

    public IEnumerable<Node> Images => all.Where(n => n.Image);

    public Node Folder(string path) => folders.GetValueOrDefault(path, Root);

    public List<Node> Search(string term) =>
        all.Where(n => n.Name.Contains(term, StringComparison.OrdinalIgnoreCase)).OrderBy(n => n.Name).ToList();

    public static HashSet<int> GetIds(IEnumerable<Node> selected)
    {
        var result = new HashSet<int>();
        var pending = new Stack<Node>(selected);
        var seen = new HashSet<Node>();
        while (pending.TryPop(out var n))
        {
            if (!seen.Add(n)) continue;
            if (n.Item != null) result.Add(n.Item.Id);
            if (n.IsFolder)
                foreach (var child in n.Contents) pending.Push(child);
        }
        return result;
    }
}

internal sealed class Node(string name, Node? parent, ArchiveItem? item) : INotifyPropertyChanged
{
    public Node? Parent => parent;
    public string Name => name;
    public string Path { get; } = parent == null ? "" : parent.Path == "" ? name : parent.Path + "/" + name;
    public string ParentPath => parent?.Path is null or "" ? "/" : parent.Path;
    public ArchiveItem? Item { get; set; } = item;
    public bool IsFolder => Item?.IsFolder ?? true;
    public List<Node> Contents { get; } = [];
    public IEnumerable<Node> Children => Contents.Where(x => x.IsFolder);
    public long Bytes => Item?.Size ?? 0;
    public DateTime? Modified => Item?.Modified;
    public string DateLabel => Modified?.Year > 1601 ? Modified.Value.ToString("g") : "";
    public string SizeLabel => IsFolder ? "" : FormatSize(Bytes);
    public string Lock => Item?.Encrypted == true ? "\uE72E" : "";
    string Extension => System.IO.Path.GetExtension(name).TrimStart('.').ToLowerInvariant();
    public bool Image => !IsFolder && Extension is "jpg" or "jpeg" or "gif" or "png" or "bmp" or "tif" or "tiff" or "webp" or "psd";
    public bool Text => !IsFolder && (Extension is "txt" or "md" or "csv" or "tsv" or "json" or "yaml" or "yml" or "log"
        or "cs" or "py" or "c" or "cpp" or "h" or "r" or "sh" or "js" or "ts" or "ps1" or "rs" or "ini" or "sql"
        or "xml" or "html" or "css" or "toml" or "tex" or "rtf" or "svg" || name is "LICENSE" or "README");
    public string Type => IsFolder ? "Folder" : Extension == "" ? "File" : Extension.ToUpperInvariant();
    public string Symbol => parent == null ? "\uE7B8" : IsFolder ? "\uE8B7" : Image ? "\uEB9F" : Extension switch
    {
        "zip" or "7z" or "rar" or "tar" => "\uE7B8",
        "mp3" or "wav" or "flac" => "\uE8D6",
        "mov" or "mp4" => "\uE714",
        "csv" or "xlsx" or "xls" => "\uE80A",
        "pdf" => "\uEA90",
        _ => "\uE8A5"
    };
    public string Color => parent == null ? "#1A63D2" : IsFolder ? "#D58C0A" : Image ? "#8552C2" : Extension switch
    {
        "csv" or "xlsx" or "xls" => "#168166",
        "pdf" or "pptx" => "#DB5841",
        _ => "#3678C9"
    };

    public static int Compare(Node a, Node b) => a.IsFolder == b.IsFolder
        ? StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name) : a.IsFolder ? -1 : 1;

    public static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB", "PB", "EB"];
        double value = bytes;
        int i = 0;
        while (value >= 1024 && i < units.Length - 1) { value /= 1024; i++; }
        return $"{value:0.##} {units[i]}";
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public bool Expanded
    {
        get;
        set { field = value; PropertyChanged?.Invoke(this, new(nameof(Expanded))); }
    }
    public bool Selected
    {
        get;
        set { field = value; PropertyChanged?.Invoke(this, new(nameof(Selected))); }
    }
}

internal sealed class RecentArchives
{
    readonly string location = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DanCoolZip", "recent.json");
    public List<string> Paths { get; private set; } = [];

    public RecentArchives(bool remember)
    {
        if (!remember) { location = ""; return; }
        try
        {
            if (File.Exists(location))
                Paths = (JsonSerializer.Deserialize<string[]>(File.ReadAllText(location)) ?? [])
                    .Where(p => !string.IsNullOrWhiteSpace(p) && Path.IsPathFullyQualified(p)).Take(10).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
    }

    public void Record(string? path)
    {
        if (path == null) Paths.Clear();
        else
        {
            Paths.RemoveAll(name => name.Equals(path, StringComparison.OrdinalIgnoreCase));
            Paths.Insert(0, path);
            if (Paths.Count > 10) Paths.RemoveAt(10);
        }
        Save();
    }

    public void Forget(string path)
    {
        if (Paths.RemoveAll(p => p.Equals(path, StringComparison.OrdinalIgnoreCase)) != 0) Save();
    }

    private void Save()
    {
        if (location.Length == 0) return;
        Directory.CreateDirectory(Path.GetDirectoryName(location)!);
        File.WriteAllText(location, JsonSerializer.Serialize(Paths));
    }
}

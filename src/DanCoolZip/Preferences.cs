using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Media;
using DanCoolZip.Core;

namespace DanCoolZip;

internal sealed record Preferences
{
    public string Accent { get; init; } = "Blue";
    public bool RememberRecent { get; init; } = true;
    public bool ScanOnOpen { get; init; }
    public bool SmartExtract { get; init; }
    public bool BackupZip { get; init; }
    public bool RecycleZipBackup { get; init; }
    public ArchiveKind DefaultFormat { get; init; } = ArchiveKind.Zip;
    public int? Threads { get; init; }
    public string CustomNamePattern { get; init; } = CustomFilename.Default;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter<ArchiveKind>(allowIntegerValues: false) }
    };
    private static string SettingsPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DanCoolZip", "preferences.json");

    private void Validate()
    {
        if (CustomNamePattern is null) throw new InvalidDataException("Invalid filename pattern.");
        CustomFilename.Expand(CustomNamePattern, "Example", DateTime.Now);
        if (Accent is not ("Blue" or "Teal" or "Plum" or "Green" or "Amber") ||
            !Enum.IsDefined(DefaultFormat) ||
            Threads is < 1 or > 64)
            throw new InvalidDataException("The preferences contain an unsupported value.");
    }

    internal static Preferences Read(string path)
    {
        if (new FileInfo(path).Length > 16384) throw new InvalidDataException("The preferences file is too large.");
        var value = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(path), JsonOptions)
            ?? throw new InvalidDataException("The preferences file is empty.");
        value.Validate();
        return value;
    }

    internal void Write(string path)
    {
        Validate();
        File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
    }

    public static Preferences Load()
    {
        try { return Read(SettingsPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or NotSupportedException) { return new(); }
    }

    internal void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        Write(SettingsPath);
    }

    public void ApplyAccent()
    {
        Validate();
        var (accent, tint) = Accent switch
        {
            "Teal" => ("#087E83", "#E5F5F4"),
            "Plum" => ("#804BA4", "#F4EBF9"),
            "Green" => ("#398056", "#EAF5ED"),
            "Amber" => ("#A66000", "#FFF3DF"),
            _ => ("#1E63DB", "#EAF2FF")
        };
        var resources = Application.Current?.Resources;
        if (resources is null) return;
        SetBrush(resources, "Accent", accent);
        SetBrush(resources, "Tint", tint);
    }

    private static void SetBrush(ResourceDictionary resources, string name, string color)
    {
        var value = (Color)ColorConverter.ConvertFromString(color);
        if (resources[name] is SolidColorBrush brush && !brush.IsFrozen) brush.Color = value;
        else resources[name] = new SolidColorBrush(value);
    }
}

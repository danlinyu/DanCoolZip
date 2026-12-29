using System.Globalization;
using System.IO;
using System.Text;
using DanCoolZip.Core;

namespace DanCoolZip;

internal static class CustomFilename
{
    internal const string Default = "${NAME}_%Y%m%d.zip";

    internal static (string Name, ArchiveKind Kind) Expand(string? pattern, string name, DateTime time)
    {
        pattern = string.IsNullOrEmpty(pattern) ? Default : pattern;
        if (pattern.Length > 255) throw new InvalidDataException("Use at most 255 characters in the filename pattern.");
        var result = new StringBuilder();
        for (int i = 0; i < pattern.Length; i++)
        {
            if (pattern.AsSpan(i).StartsWith("${NAME}")) { result.Append(name); i += 6; continue; }
            if (pattern[i] == '%')
            {
                if (++i >= pattern.Length) throw new InvalidDataException("Unknown filename token.");
                string format = pattern[i] switch { 'Y' => "yyyy", 'y' => "yy", 'm' => "MM", 'd' => "dd", 'H' => "HH", 'M' => "mm", 'S' => "ss", _ => throw new InvalidDataException("Unknown filename token.") };
                result.Append(time.ToString(format, CultureInfo.InvariantCulture));
            }
            else if (pattern[i] is '$' or '{' or '}') throw new InvalidDataException("Unknown filename token.");
            else result.Append(pattern[i]);
        }
        string file = result.ToString();
        ArchiveEngine.ValidateFileName(file);
        if (string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(file)))
            throw new InvalidDataException("Enter a filename before the extension.");
        var extension = file.EndsWith(".tar.zst", StringComparison.OrdinalIgnoreCase) ? ".tar.zst" : Path.GetExtension(file);
        var kind = (ArchiveKind)Array.FindIndex(ArchiveFormats.Suffixes, suffix => suffix.Equals(extension, StringComparison.OrdinalIgnoreCase));
        if ((int)kind < 0 || kind == ArchiveKind.Sfx || ArchiveFormats.OneFile(kind))
            throw new InvalidDataException("End the pattern with .zip, .7z, .tar, .tar.zst, .tgz, .tbz2, .txz, .iso, .zipx, .lzh or .bh.");
        return (file, kind);
    }
}

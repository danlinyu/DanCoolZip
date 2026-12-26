using System.Buffers.Binary;
using System.Text.RegularExpressions;
using SharpSevenZip.Exceptions;

namespace DanCoolZip.Core;

public static partial class ArchiveEngine
{
    private static string FirstRarVolume(string path, string? password)
    {
        var match = Regex.Match(path, @"^(.*\.part)([0-9]+)(\.rar)$", RegexOptions.IgnoreCase);
        string? first = match.Success && match.Groups[2].Value.TrimStart('0') != "1"
            ? match.Groups[1].Value + 1.ToString("D" + match.Groups[2].Length) + match.Groups[3].Value
            : Regex.IsMatch(path, @"\.r[0-9]{2}$", RegexOptions.IgnoreCase) ? Path.ChangeExtension(path, ".rar") : null;
        if (first == null) return path;
        // Unpadded sets grow from .part9 to .part10.
        if (match.Success && !match.Groups[2].Value.StartsWith('0') && !File.Exists(first))
            first = match.Groups[1].Value + "1" + match.Groups[3].Value;
        using (var stream = File.OpenRead(path))
        {
            Span<byte> signature = stackalloc byte[7];
            if (stream.Read(signature) != 7 || !signature.SequenceEqual("Rar!\x1a\x07\0"u8) && !signature.SequenceEqual("Rar!\x1a\x07\x01"u8)) return path;
        }
        try
        {
            using var selected = Reader(path, password);
            if (!selected.ArchiveProperties.Any(p => p.Name == "IsVolume" && p.Value is true)) return path;
            if (!File.Exists(first)) throw new InvalidDataException("The first RAR volume is missing.");
            using var original = Reader(first, password);
            if (!original.ArchiveProperties.Any(p => p.Name == "IsVolume" && p.Value is true))
                throw new InvalidDataException("The first RAR volume is invalid.");
            if (!original.VolumeFileNames.Any(p => Path.GetFullPath(p).Equals(path, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("The selected RAR volume does not belong to the first volume.");
            return first;
        }
        catch (SharpSevenZipException ex) when (ex.Message.Contains("password", StringComparison.OrdinalIgnoreCase))
        {
            throw new PasswordRequiredException("The archive may be encrypted or damaged.", ex);
        }
    }

    internal static bool CheckRarVolumes(IEnumerable<string> paths)
    {
        var files = paths.ToArray();
        Span<byte> marker = stackalloc byte[8];
        bool validated = true;
        foreach (var path in files)
        {
            using var input = File.OpenRead(path);
            int read = input.Read(marker);
            if (read < 7) throw new InvalidDataException("Incomplete RAR volume.");
            if (marker[..7].SequenceEqual("Rar!\x1a\x07\0"u8)) { input.Position = 7; validated &= CheckRar4Volume(input, path, path == files[^1]); }
            else if (read == 8 && marker.SequenceEqual("Rar!\x1a\x07\x01\0"u8)) { input.Position = 8; validated &= CheckRar5Volume(input, path, path == files[^1]); }
            else validated = false;
        }
        return validated;
    }

    private static bool CheckRar4Volume(Stream input, string path, bool last)
    {
        bool continuation = false;
        Span<byte> h = stackalloc byte[7];
        while (input.Position < input.Length)
        {
            input.ReadExactly(h);
            byte type = h[2];
            ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(h[3..]);
            int size = BinaryPrimitives.ReadUInt16LittleEndian(h[5..]);
            if (size < 7 || size - 7 > input.Length - input.Position) throw new InvalidDataException("Invalid RAR header.");
            byte[] rest = new byte[size - 7];
            input.ReadExactly(rest);
            if (type == 0x73 && (flags & 0x80) != 0) return false;
            ulong packed = 0;
            if ((flags & 0x8000) != 0)
            {
                if (rest.Length < 4) throw new InvalidDataException("Invalid RAR data size.");
                packed = BinaryPrimitives.ReadUInt32LittleEndian(rest);
                if (type == 0x74 && (flags & 0x100) != 0)
                {
                    if (rest.Length < 29) throw new InvalidDataException("Invalid RAR large file header.");
                    packed |= (ulong)BinaryPrimitives.ReadUInt32LittleEndian(rest.AsSpan(25)) << 32;
                }
            }
            if (packed > (ulong)(input.Length - input.Position)) throw new InvalidDataException("Incomplete RAR volume data.");
            input.Position += (long)packed;
            if (type == 0x74) continuation = (flags & 2) != 0;
            if (type == 0x7b) { continuation |= (flags & 1) != 0; break; }
        }
        if (last && continuation) throw new InvalidDataException($"RAR volume is missing after {Path.GetFileName(path)}.");
        return true;
    }

    private static ulong RarVint(Stream stream)
    {
        ulong value = 0;
        for (int shift = 0; shift < 64; shift += 7)
        {
            int b = stream.ReadByte();
            if (b < 0 || shift == 63 && (b & 0xfe) != 0) throw new InvalidDataException("Invalid RAR header integer.");
            value |= (ulong)(b & 127) << shift;
            if ((b & 128) == 0) return value;
        }
        throw new InvalidDataException("Invalid RAR header integer.");
    }

    private static bool CheckRar5Volume(Stream input, string path, bool last)
    {
        bool continuation = false;
        Span<byte> crc = stackalloc byte[4];
        while (input.Position < input.Length)
        {
            input.ReadExactly(crc);
            ulong size = RarVint(input);
            if (size > (ulong)(input.Length - input.Position)) throw new InvalidDataException("Invalid RAR header size.");
            long end = input.Position + (long)size;
            ulong type = RarVint(input), flags = RarVint(input);
            if ((flags & 1) != 0) RarVint(input);
            ulong data = (flags & 2) != 0 ? RarVint(input) : 0;
            if (type == 4) return false;
            if (type == 2) continuation = (flags & 0x10) != 0;
            if (type == 5) continuation |= (RarVint(input) & 1) != 0;
            if (input.Position > end || data > (ulong)(input.Length - end)) throw new InvalidDataException("Incomplete RAR volume data.");
            input.Position = end + (long)data;
            if (type == 5) break;
        }
        if (last && continuation) throw new InvalidDataException($"RAR volume is missing after {Path.GetFileName(path)}.");
        return true;
    }
}

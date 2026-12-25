using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace DanCoolZip;

internal static class PasswordBackup
{
    private static ReadOnlySpan<byte> Magic => "DCZKEY01"u8;
    private const int Limit = 16 * 1024 * 1024;
    private const int Header = 8 + 12 + 16;

    public static string Export(string path, IReadOnlyList<SavedPassword> entries)
    {
        if (entries.Count == 0) throw new InvalidOperationException("Save at least one password first.");
        var clear = JsonSerializer.SerializeToUtf8Bytes(entries);
        byte[] key = RandomNumberGenerator.GetBytes(32);
        try
        {
            if (clear.Length > Limit) throw new InvalidDataException("The backup exceeds 16 MiB.");
            var data = new byte[Header + clear.Length];
            Magic.CopyTo(data);
            var nonce = data.AsSpan(8, 12);
            RandomNumberGenerator.Fill(nonce);
            using var aes = new AesGcm(key, 16);
            aes.Encrypt(nonce, clear, data.AsSpan(Header), data.AsSpan(20, 16), Magic);
            var code = Convert.ToHexString(key);
            string temp = path + "." + Guid.NewGuid().ToString("N");
            try
            {
                using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    output.Write(data);
                    output.Flush(true);
                }
                if (!Read(temp, code).SequenceEqual(entries)) throw new IOException("Could not verify the backup.");
                File.Move(temp, path, false);
            }
            finally { File.Delete(temp); }
            return string.Join("-", Enumerable.Range(0, 8).Select(i => code.Substring(i * 8, 8)));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clear);
            CryptographicOperations.ZeroMemory(key);
        }
    }

    public static List<SavedPassword> Read(string path, string code)
    {
        using var input = File.OpenRead(path);
        if (input.Length is <= Header or > Header + Limit) throw new InvalidDataException("Invalid backup size.");
        var data = new byte[input.Length];
        input.ReadExactly(data);
        if (!data.AsSpan(0, 8).SequenceEqual(Magic)) throw new InvalidDataException("Choose a DanCoolZip password backup.");
        string hex = string.Concat(code.Where(c => !char.IsWhiteSpace(c) && c != '-'));
        if (hex.Length != 64 || !hex.All(char.IsAsciiHexDigit))
            throw new FormatException("Enter all eight groups of the recovery code.");
        var key = Convert.FromHexString(hex);
        var clear = new byte[data.Length - Header];
        try
        {
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(data.AsSpan(8, 12), data.AsSpan(Header), data.AsSpan(20, 16), clear, Magic);
            var entries = JsonSerializer.Deserialize<List<SavedPassword>>(clear);
            if (entries == null || entries.Count == 0 ||
                entries.Any(e => e == null || string.IsNullOrWhiteSpace(e.Name) || e.Name.Length > 120 || string.IsNullOrEmpty(e.Value)) ||
                entries.Select(e => e.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != entries.Count)
                throw new InvalidDataException("Invalid password backup.");
            return entries;
        }
        catch (AuthenticationTagMismatchException)
        {
            throw new InvalidDataException("The recovery code does not match this backup, or the file was damaged.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(clear);
        }
    }
}

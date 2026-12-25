using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DanCoolZip;

internal sealed record SavedPassword(string Name, string Value)
{
    public override string ToString() => Name;
}

internal sealed class PasswordVault
{
    private sealed record Envelope(int Version, byte[] Salt, byte[] Data);
    private readonly string path;
    private byte[]? snapshot;
    private Envelope? record;
    private string? master;
    private bool unlocked;
    public List<SavedPassword> Entries { get; private set; } = [];
    public bool Protected => record?.Salt.Length > 0;

    internal PasswordVault(string path, bool restoring = false)
    {
        this.path = path;
        if (!File.Exists(path)) { unlocked = true; return; }
        snapshot = File.ReadAllBytes(path);
        if (restoring) return;
        record = JsonSerializer.Deserialize<Envelope>(snapshot);
        if (record is not { Version: 1, Salt.Length: 0 or 16, Data.Length: > 0 })
            throw new InvalidDataException("Unrecognized password file.");
    }

    private static byte[]? Entropy(string? passphrase, byte[] salt)
    {
        if (salt.Length == 0) return null;
        if (string.IsNullOrEmpty(passphrase)) throw new CryptographicException("Enter the master password.");
        var bytes = Encoding.UTF8.GetBytes(passphrase);
        try { return Rfc2898DeriveBytes.Pbkdf2(bytes, salt, 600_000, HashAlgorithmName.SHA256, 32); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public void Unlock(string? passphrase)
    {
        if (record == null) return;
        var entropy = Entropy(passphrase, record.Salt);
        byte[]? clear = null;
        try
        {
            clear = ProtectedData.Unprotect(record.Data, entropy, DataProtectionScope.CurrentUser);
            Entries = JsonSerializer.Deserialize<List<SavedPassword>>(clear) ?? throw new InvalidDataException();
            master = Protected ? passphrase : null;
            unlocked = true;
        }
        finally
        {
            if (entropy != null) CryptographicOperations.ZeroMemory(entropy);
            if (clear != null) CryptographicOperations.ZeroMemory(clear);
        }
    }

    public void Save(IEnumerable<SavedPassword> entries) => Write(entries.ToList(), master);
    public void SetMaster(string? passphrase) => Write(Entries, passphrase);

    public string? Restore(string backup, string code, string newMaster, IReadOnlyList<SavedPassword> reviewed)
    {
        ArgumentException.ThrowIfNullOrEmpty(newMaster);
        var entries = PasswordBackup.Read(backup, code);
        if (!entries.SequenceEqual(reviewed))
            throw new IOException("The backup changed. Reopen it and review the saved passwords again.");
        var previous = snapshot == null ? null : path + "." + Guid.NewGuid().ToString("N") + ".bak";
        Write(entries, newMaster, previous);
        return previous;
    }

    private void Write(List<SavedPassword> entries, string? passphrase, string? previous = null)
    {
        if (!unlocked && previous == null) throw new InvalidOperationException("Unlock saved passwords first.");
        var salt = string.IsNullOrEmpty(passphrase) ? [] : RandomNumberGenerator.GetBytes(16);
        var entropy = Entropy(passphrase, salt);
        var clear = JsonSerializer.SerializeToUtf8Bytes(entries);
        try
        {
            var next = new Envelope(1, salt, ProtectedData.Protect(clear, entropy, DataProtectionScope.CurrentUser));
            var bytes = JsonSerializer.SerializeToUtf8Bytes(next);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            // Two open application windows must never silently overwrite each other's vaults.
            using var sync = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None,
                4096, FileOptions.DeleteOnClose);
            if (File.Exists(path) != (snapshot != null) || snapshot != null && !File.ReadAllBytes(path).SequenceEqual(snapshot))
                throw new IOException("Saved passwords changed in another window. Reopen the password manager.");
            var temp = path + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllBytes(temp, bytes);
                if (previous != null) File.Replace(temp, path, previous);
                else File.Move(temp, path, true);
            }
            finally { File.Delete(temp); }
            snapshot = bytes;
            record = next;
            master = passphrase;
            unlocked = true;
            Entries = entries;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clear);
            if (entropy != null) CryptographicOperations.ZeroMemory(entropy);
        }
    }
}

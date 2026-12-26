using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;

namespace DanCoolZip.Core;

public static partial class ArchiveEngine
{
    private static byte[] DecryptPea(byte[] header, byte[] payload, string password, string? keyFile, CancellationToken token)
    {
        if (payload.Length < 32) throw new InvalidDataException("Incomplete encrypted PEA stream.");
        token.ThrowIfCancellationRequested();
        // PeaZip appends up to 2 KiB from the user-selected key file after both headers.
        using var source = keyFile == null ? null : File.OpenRead(keyFile);
        int length = (int)Math.Min(source?.Length ?? 0, 2048);
        int prefix = Encoding.UTF8.GetByteCount(password);
        byte[] material = new byte[checked(prefix + 22 + length)];
        try
        {
            Encoding.UTF8.GetBytes(password, material);
            header.CopyTo(material, prefix);
            payload.AsSpan(0, 2).CopyTo(material.AsSpan(prefix + 20));
            source?.ReadExactly(material.AsSpan(prefix + 22));
            return header[18] >= 68
                ? DecryptPeaCascade(header, payload, material, token)
                : DecryptPeaSingle(header, payload, material, token);
        }
        finally { CryptographicOperations.ZeroMemory(material); }
    }

    private static byte[] DecryptPeaSingle(byte[] header, byte[] payload, byte[] material, CancellationToken token)
    {
        byte[]? key = null;
        byte[]? result = null;
        bool success = false;
        try
        {
            int keySize = header[18] < 65 ? 16 : 32;
            var generator = new Pkcs5S2ParametersGenerator(keySize == 16 ? new Sha1Digest() : new WhirlpoolDigest());
            generator.Init(material, payload.AsSpan(2, 12).ToArray(), 1000);
            key = ((KeyParameter)generator.GenerateDerivedMacParameters((2 * keySize + 2) * 8)).GetKey();
            if (!CryptographicOperations.FixedTimeEquals(key.AsSpan(2 * keySize, 2), payload.AsSpan(14, 2)))
                throw new PasswordRequiredException("Incorrect password or damaged PEA archive.");
            if (header[18] == 48) return DecryptPeaHmac(key, payload, token);
            IBlockCipher cipher = header[18] switch
            {
                49 or 65 => new AesEngine(),
                50 or 66 => new TwofishEngine(),
                51 or 67 => new SerpentEngine(),
                _ => throw new NotSupportedException()
            };
            var eax = new EaxBlockCipher(cipher);
            eax.Init(false, new AeadParameters(new KeyParameter(key, 0, keySize), 128, key.AsSpan(keySize, keySize).ToArray()));
            result = new byte[eax.GetOutputSize(payload.Length - 16)];
            int count = 0;
            for (int offset = 16; offset < payload.Length; offset += 65536)
            {
                token.ThrowIfCancellationRequested();
                count += eax.ProcessBytes(payload, offset, Math.Min(65536, payload.Length - offset), result, count);
            }
            count += eax.DoFinal(result, count);
            if (count != result.Length) throw new InvalidDataException("Invalid PEA plaintext length.");
            success = true;
            return result;
        }
        catch (InvalidCipherTextException ex)
        {
            throw new InvalidDataException("PEA authentication failed.", ex);
        }
        finally
        {
            if (key != null) CryptographicOperations.ZeroMemory(key);
            if (!success && result != null) CryptographicOperations.ZeroMemory(result);
        }
    }
}

using System.Security.Cryptography;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Macs;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;

namespace DanCoolZip.Core;

public static partial class ArchiveEngine
{
    // PEA 1.6 stores three EAX headers, one encrypted stream, and SHA3-384 of
    // the three authentication tags in encryption order. Verify before parsing.
    private static byte[] DecryptPeaCascade(byte[] header, byte[] payload, byte[] input, CancellationToken token)
    {
        if (payload.Length <= 96) throw new InvalidDataException("Incomplete PEA cascade.");
        int scheme = header[18] - 68;
        string order = (scheme % 3) switch { 0 => "ATS", 1 => "TSA", _ => "SAT" };
        int cost = header[9];
        if (cost > 7 || (scheme >= 3 && cost > 2))
            throw new NotSupportedException("This PEA key derivation exceeds the supported work or memory limit.");

        byte[] body = payload[48..^48];
        byte[] tags = new byte[48];
        Span<byte> verifier = stackalloc byte[2];
        verifier.Clear();
        try
        {
            for (int i = 2; i >= 0; --i)
            {
                token.ThrowIfCancellationRequested();
                byte[] key = PeaLayerKey(input, order[i], i, scheme / 3, cost, payload.AsSpan(i * 16 + 2, 12).ToArray());
                try
                {
                    verifier[0] ^= key[64];
                    verifier[1] ^= key[65];
                    DecryptPeaLayer(order[i], key, body, tags.AsSpan(i * 16, 16), token);
                }
                finally { CryptographicOperations.ZeroMemory(key); }
            }
            if (!CryptographicOperations.FixedTimeEquals(verifier, payload.AsSpan(46, 2)))
                throw new PasswordRequiredException("Incorrect password or damaged PEA archive.");
            var hash = new Sha3Digest(384);
            hash.BlockUpdate(tags, 0, tags.Length);
            hash.DoFinal(tags, 0);
            if (!CryptographicOperations.FixedTimeEquals(tags, payload.AsSpan(payload.Length - 48)))
                throw new InvalidDataException("PEA authentication failed.");
            int skip = body[0] + 1;
            if (skip >= body.Length) throw new InvalidDataException("Incomplete PEA padding.");
            return body[skip..];
        }
        finally
        {
            CryptographicOperations.ZeroMemory(tags);
            CryptographicOperations.ZeroMemory(body);
        }
    }

    private static byte[] PeaLayerKey(byte[] input, char cipher, int layer, int family, int cost, byte[] salt)
    {
        byte[] material = (byte[])input.Clone();
        try
        {
            // PeaZip binds each layer to its position and cipher letter.
            if (layer > 0)
                for (int i = 0; i < material.Length; i++)
                    material[i] ^= (byte)(cipher ^ (layer == 1 ? material.Length + i : material.Length ^ i));

            if (family == 1 || (family == 2 && cipher != 'S'))
            {
                bool wide = family == 2 && cipher == 'T';
                return SCrypt.Generate(material, salt, (wide ? 32768 : 65536) << cost, wide ? 16 : 8, 1, 66);
            }

            int iterations = cost * 100000 + (cipher switch { 'A' => 25000, 'T' => 50000, _ => 75000 });
            if (family == 2) iterations = cost switch { 1 => 275000, 2 => 575000, _ => 75000 };
            if (cipher == 'T')
                return Rfc2898DeriveBytes.Pbkdf2(material, salt, iterations, HashAlgorithmName.SHA512, 66);
            var generator = new Pkcs5S2ParametersGenerator(cipher == 'A' ? new WhirlpoolDigest() : new Sha3Digest(512));
            generator.Init(material, salt, iterations);
            return ((KeyParameter)generator.GenerateDerivedMacParameters(528)).GetKey();
        }
        finally { CryptographicOperations.ZeroMemory(material); }
    }

    // The format supplies one digest instead of separate EAX tags. Use the
    // standard EAX domains for nonce, empty associated data and ciphertext.
    private static void DecryptPeaLayer(char name, byte[] derived, byte[] data, Span<byte> tag, CancellationToken token)
    {
        IBlockCipher cipher = name switch { 'A' => new AesEngine(), 'T' => new TwofishEngine(), _ => new SerpentEngine() };
        var key = new KeyParameter(derived, 0, 32);
        var mac = new CMac(cipher);
        mac.Init(key);
        Span<byte> domain = stackalloc byte[16];
        domain.Clear();
        Span<byte> nonce = stackalloc byte[16];
        Span<byte> associated = stackalloc byte[16];
        mac.BlockUpdate(domain);
        mac.BlockUpdate(derived.AsSpan(32, 32));
        mac.DoFinal(nonce);
        domain[15] = 1;
        mac.BlockUpdate(domain);
        mac.DoFinal(associated);
        domain[15] = 2;
        mac.BlockUpdate(domain);
        for (int i = 0; i < data.Length; i += 65536)
        {
            token.ThrowIfCancellationRequested();
            mac.BlockUpdate(data.AsSpan(i, Math.Min(65536, data.Length - i)));
        }
        mac.DoFinal(tag);
        for (int i = 0; i < 16; i++) tag[i] ^= (byte)(nonce[i] ^ associated[i]);

        TransformPeaCtr(cipher, key, nonce.ToArray(), data, token);
    }

    private static byte[] DecryptPeaHmac(byte[] key, byte[] payload, CancellationToken token)
    {
        // The legacy PEA AES-CTR format authenticates ciphertext with a 16-byte HMAC-SHA1 tag.
        byte[] mac = HMACSHA1.HashData(key.AsSpan(16, 16), payload.AsSpan(16, payload.Length - 32));
        if (!CryptographicOperations.FixedTimeEquals(mac.AsSpan(0, 16), payload.AsSpan(payload.Length - 16)))
            throw new InvalidDataException("PEA authentication failed.");
        byte[] body = payload[16..^16];
        try
        {
            TransformPeaCtr(new AesEngine(), new KeyParameter(key, 0, 16), new byte[16], body, token);
            return body;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(body);
            throw;
        }
    }

    private static void TransformPeaCtr(IBlockCipher cipher, KeyParameter key, byte[] nonce, byte[] data, CancellationToken token)
    {
        var ctr = new SicBlockCipher(cipher);
        ctr.Init(false, new ParametersWithIV(key, nonce));
        Span<byte> last = stackalloc byte[16];
        for (int i = 0; i < data.Length; i += 16)
        {
            if ((i & 65535) == 0) token.ThrowIfCancellationRequested();
            var block = data.AsSpan(i, Math.Min(16, data.Length - i));
            if (block.Length == 16) ctr.ProcessBlock(block, block);
            else
            {
                last.Clear();
                block.CopyTo(last);
                ctr.ProcessBlock(last, last);
                last[..block.Length].CopyTo(block);
                CryptographicOperations.ZeroMemory(last);
            }
        }
    }
}

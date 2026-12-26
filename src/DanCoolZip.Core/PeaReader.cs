using System.Buffers.Binary;
using System.IO.Compression;
using System.IO.Hashing;
using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Digests;

namespace DanCoolZip.Core;

public static partial class ArchiveEngine
{
    // A PEA volume ends with its own tag, which can interrupt any field of the logical stream.
    private static void ReadPea(VolumeStream input, ZipArchive zip, CancellationToken token, string? password = null, string? keyFile = null)
    {
        byte[] header = new byte[20];
        input.ReadExactly(header.AsSpan(0, 4));
        if (header[0] != 0xEA || header[1] != 1 || header[2] > 6)
            throw new InvalidDataException("Expected a PEA 1.x header.");
        using var volume = new PeaChecksum(header[3]);
        input.Position = 0;
        int disk = 1;

        void FinishVolume()
        {
            byte[] expected = volume.GetHashAndReset();
            Span<byte> stored = stackalloc byte[expected.Length];
            input.ReadExactly(stored);
            if (!stored.SequenceEqual(expected)) throw new InvalidDataException($"PEA volume {disk} checksum mismatch.");
        }

        void ReadPayload(Span<byte> buffer)
        {
            while (!buffer.IsEmpty)
            {
                token.ThrowIfCancellationRequested();
                long remaining = input.Offsets[disk] - input.Position - volume.TagSize;
                if (remaining < 0 || remaining == 0 && input.Position == input.Offsets[disk - 1])
                    throw new InvalidDataException($"Incomplete PEA volume {disk}.");
                if (remaining == 0)
                {
                    FinishVolume();
                    if (++disk >= input.Offsets.Length) throw new InvalidDataException("Missing PEA data or volume.");
                    continue;
                }
                int count = (int)Math.Min(remaining, buffer.Length);
                input.ReadExactly(buffer[..count]);
                volume.Add(buffer[..count]);
                buffer = buffer[count..];
            }
        }

        ReadPayload(header);
        if (header[4] != 0 || header[7] > 1 || header[8] >= 128 || !header.AsSpan(10, 6).SequenceEqual("\0\0POD\0"u8) ||
            header[16] > 3 || header[17] != 0)
            throw new NotSupportedException("Expected a little-endian PEA 1.x archive using stored data or PCOMPRESS.");
        bool encrypted = header[18] is >= 48 and <= 51 or >= 65 and <= 76;
        byte[]? plain = null;
        int plainPosition = 0;
        if (encrypted)
        {
            if (password == null) throw new PasswordRequiredException("This PEA archive requires a password.");
            long payloadLength = input.Length - 20 - (long)volume.TagSize * (input.Offsets.Length - 1);
            if (payloadLength < 0 || payloadLength > 128 * 1024 * 1024)
                throw new NotSupportedException("This encrypted PEA archive exceeds the supported size.");
            byte[] payload = new byte[(int)payloadLength];
            ReadPayload(payload);
            FinishVolume();
            plain = DecryptPea(header, payload, password, keyFile, token);
        }
        try
        {
            using var stream = new PeaChecksum(encrypted ? (byte)0 : header[18]);
            using var item = new PeaChecksum(header[19]);
            stream.Add(header);

            void Read(Span<byte> buffer, bool member = false)
            {
                if (plain != null)
                {
                    if (buffer.Length > plain.Length - plainPosition) throw new InvalidDataException("Incomplete PEA data.");
                    plain.AsSpan(plainPosition, buffer.Length).CopyTo(buffer);
                    plainPosition += buffer.Length;
                }
                else ReadPayload(buffer);
                stream.Add(buffer);
                if (member) item.Add(buffer);
            }

            void CheckTag(PeaChecksum checksum, bool member)
            {
                byte[] expected = checksum.GetHashAndReset();
                Span<byte> stored = stackalloc byte[expected.Length];
                if (member) Read(stored);
                else ReadPayload(stored);
                if (!stored.SequenceEqual(expected)) throw new InvalidDataException("PEA checksum mismatch.");
            }

            Span<byte> field = stackalloc byte[8];
            int block = 131072;
            bool compressed = header[16] != 0;
            if (compressed)
            {
                Read(field[..4]);
                block = BinaryPrimitives.ReadInt32LittleEndian(field);
                if (block is < 1 or > 16777216) throw new InvalidDataException("Invalid PEA block size.");
            }
            byte[] raw = new byte[block], packed = new byte[block];
            var utf8 = new UTF8Encoding(false, true);
            while (true)
            {
                Read(field[..2]);
                int length = BinaryPrimitives.ReadUInt16LittleEndian(field);
                if (length == 0)
                {
                    Read(field[..4]);
                    if (!field[..4].SequenceEqual("EOA\0"u8)) throw new InvalidDataException("Invalid PEA end marker.");
                    break;
                }

                item.Add(field[..2]);
                var encoded = new byte[length];
                Read(encoded, true);
                var path = utf8.GetString(encoded).Replace('\\', '/');
                bool directory = path.EndsWith('/');
                if (path.Length > 2 && char.IsAsciiLetter(path[0]) && path[1..3] == ":/") path = path[3..];
                else if (path.StartsWith('/')) path = path[1..];
                var name = SafeName(path);
                Read(field, true);
                uint attributes = BinaryPrimitives.ReadUInt32LittleEndian(field[4..]);
                if ((attributes & (uint)FileAttributes.ReparsePoint) != 0 || ((attributes & 16) != 0) != directory)
                    throw new InvalidDataException("Unsupported PEA attributes.");
                var entry = zip.CreateEntry(name + (directory ? "/" : ""), CompressionLevel.NoCompression);
                if (!directory)
                {
                    Read(field, true);
                    long size = BinaryPrimitives.ReadInt64LittleEndian(field);
                    if (size < 0) throw new InvalidDataException("Invalid PEA file size.");
                    using var target = entry.Open();
                    int last = 0;
                    while (size > 0)
                    {
                        last = (int)Math.Min(size, block);
                        if (compressed)
                        {
                            Read(field[..4], true);
                            int count = BinaryPrimitives.ReadInt32LittleEndian(field);
                            if (count <= 0 || count > last) throw new InvalidDataException("Invalid PCOMPRESS size.");
                            if (count == last) Read(raw.AsSpan(0, last));
                            else
                            {
                                Read(packed.AsSpan(0, count));
                                using var part = new MemoryStream(packed, 0, count, false);
                                using var data = new ZLibStream(part, CompressionMode.Decompress);
                                data.ReadExactly(raw, 0, last);
                                if (data.ReadByte() != -1) throw new InvalidDataException("PEA block exceeds the declared size.");
                            }
                        }
                        else Read(raw.AsSpan(0, last));
                        item.Add(raw.AsSpan(0, last));
                        target.Write(raw, 0, last);
                        size -= last;
                    }
                    if (compressed && last != 0)
                    {
                        Read(field[..4], true);
                        if (BinaryPrimitives.ReadInt32LittleEndian(field) != last)
                            throw new InvalidDataException("Incorrect PEA final block length.");
                    }
                }
                CheckTag(item, true);
            }
            CheckTag(stream, false);
            if (plain != null)
            {
                if (plainPosition != plain.Length) throw new InvalidDataException("Unexpected PEA data.");
                return;
            }
            if (disk != input.Offsets.Length - 1 || input.Length - input.Position != volume.TagSize)
                throw new InvalidDataException("Unexpected PEA volume data.");
            FinishVolume();
        }
        finally { if (plain != null) CryptographicOperations.ZeroMemory(plain); }
    }

    private sealed class PeaChecksum : IDisposable
    {
        private readonly Crc32? crc;
        private readonly bool adler;
        private readonly bool crc64;
        private ulong crc64Value = ulong.MaxValue;
        private readonly IDigest? digest;

        // PEA uses CRC-64/WE, with the ECMA polynomial and all-ones initial and final masks.
        private static readonly ulong[] Crc64Table = Enumerable.Range(0, 256).Select(index =>
        {
            ulong n = (ulong)index << 56;
            for (int i = 0; i < 8; i++) n = (n << 1) ^ ((n >> 63) * 0x42F0E1EBA9EA3693UL);
            return n;
        }).ToArray();

        private uint adlerA = 1, adlerB;
        private readonly IncrementalHash? hash;

        public PeaChecksum(byte algorithm)
        {
            switch (algorithm)
            {
                case 0: break;
                case 1: adler = true; break;
                case 2: crc = new Crc32(); break;
                case 3: crc64 = true; break;
                case 16: hash = IncrementalHash.CreateHash(HashAlgorithmName.MD5); break;
                case 17: digest = new RipeMD160Digest(); break;
                case 18: hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA1); break;
                case 19: hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256); break;
                case 20: hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA512); break;
                case 21: digest = new WhirlpoolDigest(); break;
                case 22: digest = new Sha3Digest(256); break;
                case 23: digest = new Sha3Digest(512); break;
                case 24: digest = new Blake2sDigest(256); break;
                case 25: digest = new Blake2bDigest(512); break;
                default: throw new NotSupportedException("Encrypted PEA streams and other checksum schemes are unsupported.");
            }
        }

        public void Add(ReadOnlySpan<byte> data)
        {
            if (adler)
            {
                foreach (byte value in data)
                {
                    adlerA = (adlerA + value) % 65521;
                    adlerB = (adlerB + adlerA) % 65521;
                }
            }
            if (crc64)
                foreach (byte value in data)
                    crc64Value = (crc64Value << 8) ^ Crc64Table[(crc64Value >> 56) ^ value];
            digest?.BlockUpdate(data);
            crc?.Append(data);
            hash?.AppendData(data);
        }

        public int TagSize => crc != null || adler ? 4 : crc64 ? 8 : digest?.GetDigestSize() ?? hash?.HashLengthInBytes ?? 0;

        public byte[] GetHashAndReset()
        {
            byte[] tag = crc?.GetHashAndReset() ?? hash?.GetHashAndReset() ?? [];
            if (adler)
            {
                tag = new byte[4];
                BinaryPrimitives.WriteUInt32LittleEndian(tag, (adlerB << 16) | adlerA);
                adlerA = 1;
                adlerB = 0;
            }
            else if (crc64)
            {
                tag = new byte[8];
                BinaryPrimitives.WriteUInt64LittleEndian(tag, ~crc64Value);
                crc64Value = ulong.MaxValue;
            }
            else if (digest != null)
            {
                tag = new byte[digest.GetDigestSize()];
                digest.DoFinal(tag, 0);
            }
            return tag;
        }

        public void Dispose() => hash?.Dispose();
    }
}

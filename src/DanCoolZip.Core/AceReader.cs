using System.Buffers.Binary;
using System.IO.Compression;
using System.Diagnostics;
using System.Text;

namespace DanCoolZip.Core;

public static partial class ArchiveEngine
{
    internal static string AceDecoder => Path.Combine(AppContext.BaseDirectory, "x64", "DanCoolZip.Ace.exe");

    internal static void ConvertAce(string source, string destination, CancellationToken token, int? codePage = null)
    {
        if (File.Exists(ExtendedAce)) ReadExtendedAce(source, null, token, codePage, null, true);
        try { ConvertBasicAce(source, destination, token, codePage); }
        catch (PasswordRequiredException ex) when (!File.Exists(ExtendedAce))
        {
            throw new NotSupportedException("Protected ACE files require the optional extended ACE reader.", ex);
        }
        catch (AceFilterRequiredException) when (File.Exists(ExtendedAce))
        {
            ConvertExtendedAce(source, destination, codePage, token);
        }
    }

    private sealed class AceFilterRequiredException() : NotSupportedException("This archive requires the extended ACE reader.");

    private static bool AceDirectory(ReadOnlySpan<byte> header)
    {
        uint attributes = BinaryPrimitives.ReadUInt32LittleEndian(header[15..]);
        if ((attributes & (uint)(FileAttributes.ReparsePoint | FileAttributes.Device)) != 0 ||
            (attributes >> 16 & 0xf000) == 0xa000)
            throw new InvalidDataException("ACE links and devices are not supported.");
        return (attributes & (uint)FileAttributes.Directory) != 0;
    }

    private static void ConvertBasicAce(string source, string destination, CancellationToken token, int? codePage)
    {
        using (var probe = File.OpenRead(source))
        using (var r = new BinaryReader(probe))
        {
            if (probe.Length >= 7)
            {
                r.ReadUInt16();
                int n = r.ReadUInt16();
                byte[] h = r.ReadBytes(n);
                if (h.Length >= 26 && h[0] == 0 && h.AsSpan(3, 7).SequenceEqual("**ACE**"u8) &&
                    (h[2] & 0x80) != 0 && File.Exists(ExtendedAce)) throw new AceFilterRequiredException();
                if (h.Length >= 14 && h[0] == 0 && (BinaryPrimitives.ReadUInt16LittleEndian(h.AsSpan(1)) & 0x800) != 0)
                {
                    ConvertSplitAce(source, destination, token, codePage);
                    return;
                }
            }
        }
        bool created = false;
        try
        {
            using var input = File.OpenRead(source);
            using var reader = new BinaryReader(input);
            using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write);
            created = true;
            using var zip = new ZipArchive(output, ZipArchiveMode.Create);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool main = false, solid = false, previousData = false;
            while (input.Position < input.Length)
            {
                token.ThrowIfCancellationRequested();
                ushort expected = reader.ReadUInt16();
                int length = reader.ReadUInt16();
                byte[] h = reader.ReadBytes(length);
                if (h.Length != length || length < 3) throw new InvalidDataException("Truncated ACE header.");
                if ((ushort)AceCrc(0xffffffff, h) != expected) throw new InvalidDataException("ACE header checksum mismatch.");
                ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(h.AsSpan(1));
                if (!main)
                {
                    if (h[0] != 0 || length < 26 || !h.AsSpan(3, 7).SequenceEqual("**ACE**"u8) || (flags & 1) != 0)
                        throw new InvalidDataException("Invalid ACE main header.");
                    if ((flags & 0x800) != 0 || h[13] != 0) throw new NotSupportedException("Multi-volume ACE archives are not supported.");
                    solid = (flags & 0x8000) != 0;
                    main = true;
                    continue;
                }
                if (h[0] != 1) throw new NotSupportedException("Unsupported ACE header type.");
                if ((flags & 0x4000) != 0) throw new PasswordRequiredException("Enter the ACE password.");
                if ((flags & 0x3080) != 0) throw new NotSupportedException("Split ACE entries are not supported.");
                if ((flags & 1) == 0 || length < 31) throw new InvalidDataException("Invalid ACE file header.");
                uint packed = BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(3));
                uint size = BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(7));
                bool directory = AceDirectory(h);
                uint crcExpected = BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(19));
                bool compressed = h[23] != 0;
                if (h[23] > 2 || compressed && (!File.Exists(AceDecoder) || solid && previousData))
                    throw new NotSupportedException("Unsupported ACE method, solid history or missing ACE decoder.");
                int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(h.AsSpan(29));
                if (nameLength == 0 || nameLength > length - 31) throw new InvalidDataException("Invalid ACE filename.");
                var rawName = h.AsSpan(31, nameLength);
                string name = DecodeAceName(rawName, codePage).Replace('\\', '/');
                name = directory ? name.TrimEnd('/') : name;
                if (SafeName(name) != name || !names.Add(name)) throw new InvalidDataException("Unsafe or duplicate ACE name.");
                if (!directory) files.Add(name);
                if (!compressed && packed != size || packed > input.Length - input.Position || directory && (compressed || size != 0))
                    throw new InvalidDataException("Invalid ACE entry size.");
                previousData |= size > 0;
                using var target = zip.CreateEntry(directory ? name + "/" : name).Open();
                if (compressed)
                {
                    ReadAceMember(input, target, packed, size, h[25] & 15, crcExpected, token);
                    continue;
                }
                byte[] buffer = new byte[65536];
                uint remaining = size, crc = 0xffffffff;
                while (remaining != 0)
                {
                    token.ThrowIfCancellationRequested();
                    int count = input.Read(buffer, 0, (int)Math.Min(remaining, (uint)buffer.Length));
                    if (count == 0) throw new EndOfStreamException();
                    crc = AceCrc(crc, buffer.AsSpan(0, count));
                    target.Write(buffer, 0, count);
                    remaining -= (uint)count;
                }
                if (crc != crcExpected) throw new InvalidDataException("ACE data checksum mismatch.");
            }
            if (!main) throw new InvalidDataException("Missing ACE main header.");
            RejectFileParents(names, files);
        }
        catch
        {
            if (created) File.Delete(destination);
            throw;
        }
    }

    private static string DecodeAceName(ReadOnlySpan<byte> name, int? codePage)
    {
        foreach (byte b in name)
            if (b < 32 || b == 127) throw new InvalidDataException("Invalid ACE filename.");
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(codePage ?? 437, EncoderFallback.ExceptionFallback,
            DecoderFallback.ExceptionFallback).GetString(name);
    }

    private static void ConvertSplitAce(string source, string destination, CancellationToken token, int? codePage)
    {
        if (!Path.GetExtension(source).Equals(".ace", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("Open the first .ace volume.");
        bool created = false;
        FileStream? input = null;
        BinaryReader? reader = null;
        try
        {
            using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write);
            created = true;
            using var zip = new ZipArchive(output, ZipArchiveMode.Create);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool solid = false, previousData = false;
            int volume = -1;
            string VolumePath(int index) => index == 0 ? source : Path.ChangeExtension(source, $"c{index - 1:D2}");
            byte[] ReadHeader()
            {
                ushort checksum = reader!.ReadUInt16();
                int length = reader.ReadUInt16();
                byte[] h = reader.ReadBytes(length);
                if (h.Length != length || length < 3 || (ushort)AceCrc(0xffffffff, h) != checksum)
                    throw new InvalidDataException("Invalid ACE volume header.");
                return h;
            }
            void NextVolume()
            {
                reader?.Dispose();
                input?.Dispose();
                volume++;
                if (volume > 99) throw new NotSupportedException("Too many ACE volumes.");
                input = File.OpenRead(VolumePath(volume));
                reader = new BinaryReader(input);
                byte[] main = ReadHeader();
                if (main.Length < 26 || main[0] != 0 || !main.AsSpan(3, 7).SequenceEqual("**ACE**"u8) ||
                    (BinaryPrimitives.ReadUInt16LittleEndian(main.AsSpan(1)) & 0x801) != 0x800 || main[13] != volume)
                    throw new InvalidDataException("Invalid ACE volume sequence.");
                bool thisSolid = (BinaryPrimitives.ReadUInt16LittleEndian(main.AsSpan(1)) & 0x8000) != 0;
                if (volume == 0) solid = thisSolid;
                else if (solid != thisSolid) throw new InvalidDataException("Inconsistent ACE volume flags.");
            }
            NextVolume();
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (input!.Position == input.Length)
                {
                    if (volume >= 99 || !File.Exists(VolumePath(volume + 1))) break;
                    NextVolume();
                    continue;
                }
                byte[] firstName = [];
                uint size = 0, expectedCrc = 0;
                byte method = 0, bits = 0;
                bool directory = false, continuation = false;
                using var packedData = new MemoryStream();
                while (true)
                {
                    byte[] h = ReadHeader();
                    if (h.Length < 31 || h[0] != 1) throw new NotSupportedException("Unsupported ACE header type.");
                    ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(h.AsSpan(1));
                    if ((flags & 0x4000) != 0) throw new PasswordRequiredException("Enter the ACE password.");
                    if ((flags & 0x84) != 0) throw new NotSupportedException("64-bit ACE entries are not supported.");
                    if ((flags & 1) == 0 || ((flags & 0x1000) != 0) != continuation)
                        throw new InvalidDataException("Invalid ACE continuation.");
                    uint packed = BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(3));
                    uint entrySize = BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(7));
                    bool isDirectory = AceDirectory(h);
                    int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(h.AsSpan(29));
                    if (nameLength == 0 || nameLength > h.Length - 31) throw new InvalidDataException("Invalid ACE filename.");
                    byte[] name = h.AsSpan(31, nameLength).ToArray();
                    if (!continuation)
                    {
                        firstName = name; size = entrySize; method = h[23]; bits = (byte)(h[25] & 15); directory = isDirectory;
                        if (method > 2 || method != 0 && solid && previousData)
                            throw new NotSupportedException("Unsupported ACE method or solid history.");
                    }
                    else if (!name.AsSpan().SequenceEqual(firstName) || entrySize != size || h[23] != method ||
                             (h[25] & 15) != bits || isDirectory != directory)
                        throw new InvalidDataException("Inconsistent ACE continuation.");
                    if (packedData.Length + packed > 256 * 1024 * 1024 || size > 256 * 1024 * 1024)
                        throw new NotSupportedException("ACE members are limited to 256 MiB.");
                    if (packed > input!.Length - input.Position) throw new InvalidDataException("Invalid ACE entry size.");
                    using (var segment = new LegacyBoundedStream(input, packed)) segment.CopyTo(packedData);
                    expectedCrc = BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(19));
                    if ((flags & 0x2000) == 0) break;
                    if (input.Position != input.Length) throw new InvalidDataException("Invalid ACE volume boundary.");
                    NextVolume();
                    continuation = true;
                }
                string nameString = DecodeAceName(firstName, codePage).Replace('\\', '/');
                if (directory) nameString = nameString.TrimEnd('/');
                if (SafeName(nameString) != nameString || !names.Add(nameString))
                    throw new InvalidDataException("Unsafe or duplicate ACE name.");
                if (!directory) files.Add(nameString);
                if (directory && (method != 0 || size != 0) || method == 0 && packedData.Length != size)
                    throw new InvalidDataException("Invalid ACE entry size.");
                previousData |= size > 0;
                using var target = zip.CreateEntry(directory ? nameString + "/" : nameString).Open();
                packedData.Position = 0;
                if (method != 0) ReadAceMember(packedData, target, (uint)packedData.Length, size, bits, expectedCrc, token);
                else
                {
                    byte[] data = packedData.ToArray();
                    if (AceCrc(0xffffffff, data) != expectedCrc) throw new InvalidDataException("ACE data checksum mismatch.");
                    target.Write(data);
                }
            }
            RejectFileParents(names, files);
        }
        catch { if (created) File.Delete(destination); throw; }
        finally { reader?.Dispose(); input?.Dispose(); }
    }

    private static void ReadAceMember(Stream input, Stream target, uint packed, uint size, int bits,
        uint expectedCrc, CancellationToken token)
    {
        if (packed > 256 * 1024 * 1024 || size > 256 * 1024 * 1024)
            throw new NotSupportedException("Compressed ACE entries are limited to 256 MiB.");
        if (!File.Exists(AceDecoder)) throw new NotSupportedException("This build does not include the ACE decoder.");
        using var process = Process.Start(new ProcessStartInfo(AceDecoder)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(AceDecoder)!,
            ArgumentList = { packed.ToString(), size.ToString(), bits.ToString() }
        }) ?? throw new IOException("Could not start the ACE decoder.");
        void Stop() { try { if (!process.HasExited) process.Kill(); } catch (InvalidOperationException) { } }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        using var cancel = timeout.Token.Register(Stop);
        var error = process.StandardError.ReadToEndAsync();
        try
        {
            using var member = new LegacyBoundedStream(input, packed);
            using (var pipe = process.StandardInput.BaseStream)
                member.CopyTo(pipe);
            var crc = new System.IO.Hashing.Crc32();
            var buffer = new byte[65536];
            using var bounded = new LimitedStream(target, size, token);
            int n;
            while ((n = process.StandardOutput.BaseStream.Read(buffer)) != 0)
            {
                crc.Append(buffer.AsSpan(0, n));
                bounded.Write(buffer, 0, n);
            }
            process.WaitForExit();
            token.ThrowIfCancellationRequested();
            if (timeout.IsCancellationRequested) throw new TimeoutException("ACE decoding took over five minutes.");
            if (process.ExitCode != 0 || bounded.Length != size || ~crc.GetCurrentHashAsUInt32() != expectedCrc)
            {
                if (error.GetAwaiter().GetResult().Contains("unsupported filter", StringComparison.Ordinal))
                    throw new AceFilterRequiredException();
                throw new InvalidDataException("Corrupt or unsupported ACE entry.");
            }
        }
        catch (Exception) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
        finally { Stop(); }
    }

    private static uint AceCrc(uint crc, ReadOnlySpan<byte> bytes)
    {
        foreach (byte value in bytes)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0u : 0xedb88320u);
        }
        return crc;
    }
}

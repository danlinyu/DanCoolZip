using System.IO.Compression;
using K4os.Compression.LZ4.Streams;
using SharpCompress.Compressors.BZip2;
using SharpCompress.Compressors.LZMA;
using SharpCompress.Compressors.Lzw;
using SharpCompress.Compressors.Xz;
using SharpSevenZip;
using CompressionMode = System.IO.Compression.CompressionMode;
using DecoderMode = SharpCompress.Compressors.CompressionMode;

namespace DanCoolZip.Core;

public static class ArchiveFormats
{
    internal static string ZpaqHelper => Path.Combine(AppContext.BaseDirectory, "x64", "DanCoolZip.Zpaq.exe");

    // Keep enum order stable for the creation dialog and the command line.
    public static readonly string[] Suffixes = [".zip", ".7z", ".tar", ".gz", ".xz", ".tgz", ".bz2", ".tbz2", ".txz", ".iso", ".zipx", ".lzh", ".exe", ".bh", ".tar.zst"];
    public static readonly string[] Extensions = [
        ".zip", ".7z", ".rar", ".tar", ".gz", ".tgz", ".xz", ".bz2", ".cab", ".iso", ".jar", ".apk", ".wim", ".zipx", ".001", ".z01",
        ".arj", ".br", ".bz", ".bzip2", ".gzip", ".deb", ".egg", ".alz", ".lha", ".lzh", ".lz", ".lzma", ".tbz", ".tbz2", ".tlz",
        ".txz", ".udf", ".xpi", ".z", ".uu", ".uue", ".xxe", ".asar", ".zst", ".zstd", ".lz4", ".aes", ".taz", ".tzst", ".cpio",
        .. (File.Exists(ZpaqHelper) ? new[] { ".zpaq" } : Array.Empty<string>()), ".pea", ".bh", ".daa", ".isz",
#if DISC_READER
        ".gbi",
#endif
         ".ace", ".pma", ".rpm", ".xar", ".cbz", ".cbr", ".cb7", ".war", ".nupkg", ".dmg", ".esd", ".ar", ".img", ".tz", ".nsis"
    ];
    // These can also be programs, installer packages or unrelated data. Do not register them as defaults.
    public static readonly string[] OpenOnly = [".bin", ".msi", ".msp", ".exe", ".vhd", ".vhdx", ".vmdk", ".vdi", ".chm", ".c00", ".i01", .. Enumerable.Range(0, 100).Select(n => $".r{n:00}")];
    public static readonly string Filter = string.Join(';', Extensions.Concat(OpenOnly).Select(ext => "*" + ext));

    public static bool IsArchive(string file) => Extensions.Concat(OpenOnly).Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase);
    public static bool OneFile(ArchiveKind kind) => kind is ArchiveKind.GZip or ArchiveKind.Xz or ArchiveKind.BZip2;
    public static bool SupportsPassword(ArchiveKind kind) => kind is ArchiveKind.Zip or ArchiveKind.SevenZip or ArchiveKind.Sfx;
    public static bool SupportsSplit(ArchiveKind kind) => kind is ArchiveKind.Zip or ArchiveKind.SevenZip;

    internal static string Stem(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        if (name.EndsWith(".tar", StringComparison.OrdinalIgnoreCase) || ArchiveEngine.IsNumbered(path) ||
            path.EndsWith(".000001.pea", StringComparison.OrdinalIgnoreCase))
            name = Path.GetFileNameWithoutExtension(name);
        return name;
    }
}

public static partial class ArchiveEngine
{
    private static (string Codec, bool Tar) StreamFormat(string path)
    {
        string format = Path.GetExtension(path).ToLowerInvariant();
        string codec = format switch
        {
            ".tgz" or ".gz" or ".gzip" => "GZ",
            ".txz" or ".xz" => "XZ",
            ".tbz" or ".tbz2" or ".bz2" or ".bz" or ".bzip2" => "BZ2",
            ".tlz" or ".lz" => "LZ",
            ".lzma" => "LZMA",
            ".taz" or ".tz" or ".z" => "Z",
            ".tzst" or ".zst" or ".zstd" => "ZSTD",
            ".br" => "BR",
            ".lz4" => "LZ4",
            ".aes" => "AES",
            _ => ""
        };
        return (codec, format is ".tgz" or ".tbz" or ".tbz2" or ".txz" or ".tlz" or ".tzst" or ".taz" or ".tz" ||
            codec is not ("" or "AES") && Path.GetFileNameWithoutExtension(path).EndsWith(".tar", StringComparison.OrdinalIgnoreCase));
    }

    private static void Decode(string path, string codec, string? password, Stream output, CancellationToken token)
    {
        using var input = File.OpenRead(path);
        if (input.Length == 0) throw new InvalidDataException("The compressed file is empty.");
        if (codec == "BZ") { LegacyBzip.Decode(input, output, token); return; }
        if (codec == "AES")
        {
            if (string.IsNullOrEmpty(password)) throw new PasswordRequiredException("An AES Crypt password is required.");
            try { SharpAESCrypt.AESCrypt.Decrypt(password, input, output, new(LeaveOpen: true)); }
            catch (SharpAESCrypt.WrongPasswordException ex) { throw new PasswordRequiredException("Check the supplied password.", ex); }
            return;
        }
        if (codec == "LZ" && !IsLzip(input) && Path.GetExtension(path).Equals(".tlz", StringComparison.OrdinalIgnoreCase))
            codec = "LZMA";
        using Stream decoded = codec switch
        {
            "GZ" => new GZipStream(input, CompressionMode.Decompress),
            "BZ2" => BZip2Stream.Create(input, DecoderMode.Decompress, false),
            "XZ" => new XZStream(input),
            "BR" => new BrotliStream(input, CompressionMode.Decompress),
            "LZ4" => LZ4Stream.Decode(input),
            "LZ" => LZipStream.Create(input, DecoderMode.Decompress, false),
            "LZMA" => LzmaDecoder(input),
            "Z" => new LzwStream(input),
            "ZSTD" => new ZstdSharp.DecompressionStream(input, checkEndOfStream: true),
            _ => throw new NotSupportedException("Unsupported compression method.")
        };
        byte[] bytes = new byte[131072];
        int read;
        while ((read = decoded.Read(bytes)) != 0)
        {
            token.ThrowIfCancellationRequested();
            output.Write(bytes, 0, read);
        }
    }

    private static bool IsLzip(Stream stream)
    {
        Span<byte> signature = stackalloc byte[4];
        stream.ReadExactly(signature);
        stream.Position = 0;
        return signature.SequenceEqual("LZIP"u8);
    }

    private static Stream LzmaDecoder(Stream stream)
    {
        var props = new byte[5];
        stream.ReadExactly(props);
        Span<byte> header = stackalloc byte[8];
        stream.ReadExactly(header);
        long length = System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(header);
        if (length < -1 || System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(props.AsSpan(1)) > 512 * 1024 * 1024)
            throw new InvalidDataException("Invalid LZMA length or dictionary larger than 512 MiB.");
        return LzmaStream.Create(props, stream, stream.Length - stream.Position, length, false);
    }

    private static ArchiveIndex OpenStreamFile(FileInfo file, string codec, string? password, CancellationToken token)
    {
        using var counter = new LimitedStream(Stream.Null, long.MaxValue, token);
        Decode(file.FullName, codec, password, counter, token);
        string name = Path.GetFileNameWithoutExtension(file.Name);
        if (string.IsNullOrEmpty(name)) name = "Contents";
        return new ArchiveIndex(file, codec, [new ArchiveItem(0, SafeName(name), false, counter.Length,
            file.LastWriteTime, codec == "AES")])
        { IsStream = true };
    }

    // Hold a private temporary file until this archive view closes. Each operation gets its own read position.
    private static FileStream? PrepareContainer(FileInfo file, VolumeStream guard, string codec, CancellationToken token, int? codePage)
    {
        var extension = file.Extension.ToLowerInvariant();
        bool legacy = extension is ".bh" or ".zpaq" or ".pea" or ".deb" or ".egg" or ".alz" or ".asar" or ".uu" or ".uue" or ".xxe";
        bool uncommon = extension is ".pma" or ".ace";
        bool packedDisc = extension is ".daa" or ".isz" or ".gbi";
        bool disc = packedDisc || extension == ".bin" && file.Length % 2352 == 0;
        if (!disc && !uncommon && !legacy && codec.Length == 0) return null;
        var path = Path.Combine(Path.GetTempPath(), "dancoolzip-" + Guid.NewGuid().ToString("N") + (disc ? ".iso" : legacy || uncommon ? ".zip" : ".tar"));
        try
        {
            if (packedDisc) ExpandDisc(file.FullName, path, extension != ".isz", token);
            else if (disc) ConvertDiscImage(file.FullName, path, token);
            else if (extension == ".ace") ConvertAce(file.FullName, path, token, codePage);
            else if (uncommon) ConvertUncommon(file.FullName, path, token);
            else if (extension == ".pea")
            {
                using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                using var zip = new ZipArchive(output, ZipArchiveMode.Create);
                ReadPea(guard, zip, token);
            }
            else if (legacy) ConvertLegacy(file.FullName, path, token, codePage);
            else
            {
                using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                Decode(file.FullName, codec, null, output, token);
            }
            token.ThrowIfCancellationRequested();
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 4096, FileOptions.DeleteOnClose);
        }
        catch { if (File.Exists(path)) File.Delete(path); throw; }
    }

    private static InArchiveFormat DiscFileSystem(Stream stream, bool verify = false)
    {
        // Hybrid discs can expose only short DOS aliases in their ISO directory.
        bool iso = false;
        Span<byte> identifier = stackalloc byte[5];
        for (int sector = 16; sector < 32 && stream.Length >= sector * 2048 + 6; sector++)
        {
            stream.Position = sector * 2048 + 1;
            stream.ReadExactly(identifier);
            if (identifier.SequenceEqual("CD001"u8)) iso = true;
            if (identifier.SequenceEqual("NSR02"u8) || identifier.SequenceEqual("NSR03"u8))
            {
                stream.Position = 0;
                return InArchiveFormat.Udf;
            }
        }
        stream.Position = 0;
        if (verify && !iso) throw new PasswordRequiredException("Check the image password or the image contents.");
        return InArchiveFormat.Iso;
    }

    private static SharpSevenZipExtractor ContainerReader(FileStream container)
    {
        var stream = new FileStream(container.Name, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        try { return new(stream, false, Path.GetExtension(container.Name) switch { ".iso" => DiscFileSystem(stream), ".tar" => InArchiveFormat.Tar, _ => InArchiveFormat.Zip }); }
        catch { stream.Dispose(); throw; }
    }
}

using System.Buffers.Binary;
using System.Text;
using System.IO.Hashing;
using UtfUnknown;

namespace DanCoolZip.Core;

// Read names separately from the native extractor. Its entry indices still determine which bytes to read.
internal sealed class ZipNames
{
    public int? CodePage { get; init; }
    internal string ArchiveComment { get; private set; } = "";
    internal Dictionary<int, string> Names { get; } = [];
    internal Dictionary<int, string> Comments { get; } = [];

    static ZipNames() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    internal static Encoding? EncodingFor(int? page) => page == null ? null :
        Encoding.GetEncoding(page.Value, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);

    internal static ZipNames? Read(string file, int? requested)
    {
        using var input = File.OpenRead(file);
        return Read(input, requested);
    }

    internal static ReadOnlySpan<byte> EndRecord(Stream input)
    {
        int length = (int)Math.Min(input.Length, 65557);
        input.Position = input.Length - length;
        var tail = new byte[length];
        input.ReadExactly(tail);
        int end = tail.AsSpan().LastIndexOf("PK\x05\x06"u8);
        if (end < 0 || end > length - 22) return [];
        var eocd = tail.AsSpan(end);
        return BinaryPrimitives.ReadUInt16LittleEndian(eocd[20..]) == eocd.Length - 22 ? eocd : [];
    }

    internal static ZipNames? Read(Stream input, int? requested, long[]? diskOffsets = null,
        Func<int, ZipNames?>? readDisks = null)
    {
        if (input.Length < 22) return null;
        bool startsWithZip = input.ReadByte() == 'P' && input.ReadByte() == 'K';
        var eocd = EndRecord(input);
        if (eocd.IsEmpty) return null;
        int disk = BinaryPrimitives.ReadUInt16LittleEndian(eocd[4..]);
        int directoryDisk = BinaryPrimitives.ReadUInt16LittleEndian(eocd[6..]);
        if (disk == 0 && !startsWithZip || directoryDisk > disk) return null;
        if (disk != 0 && diskOffsets == null) return readDisks?.Invoke(disk);
        if (disk != 0 && diskOffsets?.Length != disk + 2) return null;
        long count = BinaryPrimitives.ReadUInt16LittleEndian(eocd[10..]);
        long offset = BinaryPrimitives.ReadUInt32LittleEndian(eocd[16..]);
        if (count == ushort.MaxValue || offset == uint.MaxValue || BinaryPrimitives.ReadUInt32LittleEndian(eocd[12..]) == uint.MaxValue)
        {
            if (disk != 0) return null;
            long endPosition = input.Length - eocd.Length;
            if (endPosition < 20) return null;
            Span<byte> locator = stackalloc byte[20];
            input.Position = endPosition - 20;
            input.ReadExactly(locator);
            if (BinaryPrimitives.ReadUInt32LittleEndian(locator) != 0x07064b50 ||
                BinaryPrimitives.ReadUInt32LittleEndian(locator[4..]) != 0 ||
                BinaryPrimitives.ReadUInt32LittleEndian(locator[16..]) != 1) return null;
            ulong zip64Offset = BinaryPrimitives.ReadUInt64LittleEndian(locator[8..]);
            if (zip64Offset > (ulong)(input.Length - 56)) return null;
            Span<byte> record = stackalloc byte[56];
            input.Position = (long)zip64Offset;
            input.ReadExactly(record);
            if (BinaryPrimitives.ReadUInt32LittleEndian(record) != 0x06064b50 ||
                BinaryPrimitives.ReadUInt64LittleEndian(record[4..]) < 44 ||
                BinaryPrimitives.ReadUInt32LittleEndian(record[16..]) != 0 ||
                BinaryPrimitives.ReadUInt32LittleEndian(record[20..]) != 0) return null;
            ulong total = BinaryPrimitives.ReadUInt64LittleEndian(record[32..]);
            ulong start = BinaryPrimitives.ReadUInt64LittleEndian(record[48..]);
            if (total > int.MaxValue || start >= (ulong)input.Length) return null;
            count = (long)total;
            offset = (long)start;
        }
        if (diskOffsets != null && disk != 0)
        {
            if (offset >= diskOffsets[directoryDisk + 1] - diskOffsets[directoryDisk]) return null;
            offset = checked(diskOffsets[directoryDisk] + offset);
        }
        if (offset >= input.Length) return null;
        input.Position = offset;
        var raw = new List<(int Id, byte[] Name, byte[] Comment, bool Utf8, string? UnicodeName, string? UnicodeComment)>();
        using var sample = new MemoryStream();
        Span<byte> header = stackalloc byte[46];
        for (int i = 0; i < count; i++)
        {
            if (input.Length - input.Position < 46) return null;
            input.ReadExactly(header);
            if (BinaryPrimitives.ReadUInt32LittleEndian(header) != 0x02014b50) return null;
            bool utf8 = (header[9] & 8) != 0;
            int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(header[28..]);
            int extra = BinaryPrimitives.ReadUInt16LittleEndian(header[30..]);
            int commentLength = BinaryPrimitives.ReadUInt16LittleEndian(header[32..]);
            if (nameLength + extra + commentLength > input.Length - input.Position) return null;
            var name = new byte[nameLength];
            input.ReadExactly(name);
            var extras = new byte[extra];
            input.ReadExactly(extras);
            var comment = new byte[commentLength];
            input.ReadExactly(comment);
            if (!utf8 && name.AsSpan().ContainsAnyInRange((byte)128, byte.MaxValue) && sample.Length < 65536)
            {
                sample.Write(name);
                sample.WriteByte(10);
            }
            if (!utf8 || commentLength != 0) raw.Add((i, name, comment, utf8, UnicodeExtra(extras, 0x7075, name), UnicodeExtra(extras, 0x6375, comment)));
        }

        int? page = requested;
        if (!page.HasValue && sample.Length != 0)
        {
            var bytes = sample.ToArray();
            try { _ = new UTF8Encoding(false, true).GetString(bytes); page = 65001; }
            catch (DecoderFallbackException)
            {
                var guess = CharsetDetector.DetectFromBytes(bytes).Detected;
                if (guess?.Confidence >= .75f && guess.Encoding != null) page = guess.Encoding.CodePage;
            }
        }
        var info = new ZipNames { CodePage = page };
        var legacy = EncodingFor(page);
        info.ArchiveComment = DecodeComment(eocd[22..], legacy);
        foreach (var entry in raw)
        {
            if (!entry.Utf8 && entry.UnicodeName != null && !requested.HasValue)
                info.Names.Add(entry.Id, entry.UnicodeName);
            else if (!entry.Utf8 && legacy != null)
            {
                try { info.Names.Add(entry.Id, legacy.GetString(entry.Name)); }
                catch (DecoderFallbackException) when (!requested.HasValue) { }
            }
            if (entry.Comment.Length > 0) info.Comments.Add(entry.Id, !requested.HasValue && !entry.Utf8 && entry.UnicodeComment != null ? entry.UnicodeComment : DecodeComment(entry.Comment, entry.Utf8 ? new UTF8Encoding(false, true) : legacy));
        }
        return info;
    }

    private static string? UnicodeExtra(ReadOnlySpan<byte> extras, ushort id, byte[] original)
    {
        while (extras.Length >= 4)
        {
            ushort tag = BinaryPrimitives.ReadUInt16LittleEndian(extras);
            int length = BinaryPrimitives.ReadUInt16LittleEndian(extras[2..]);
            extras = extras[4..];
            if (length > extras.Length) return null;
            var field = extras[..length];
            if (tag == id && length >= 5 && field[0] == 1 &&
                BinaryPrimitives.ReadUInt32LittleEndian(field[1..]) == Crc32.HashToUInt32(original))
            {
                try { return new UTF8Encoding(false, true).GetString(field[5..]); }
                catch (DecoderFallbackException) { return null; }
            }
            extras = extras[length..];
        }
        return null;
    }

    private static string DecodeComment(ReadOnlySpan<byte> bytes, Encoding? fallback)
    {
        if (fallback != null) return fallback.GetString(bytes);
        try { return new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException) { return Encoding.GetEncoding(437).GetString(bytes); }
    }
}

using System.Buffers.Binary;
using System.Text;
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
        if (input.Length < 22 || input.ReadByte() != 'P' || input.ReadByte() != 'K') return null;
        // A split or ZIP64 central directory may start elsewhere. Let the native reader handle those.
        int length = (int)Math.Min(input.Length, 65557);
        input.Position = input.Length - length;
        var tail = new byte[length];
        input.ReadExactly(tail);
        int end = tail.AsSpan().LastIndexOf("PK\x05\x06"u8);
        if (end < 0 || end > length - 22) return null;
        var eocd = tail.AsSpan(end);
        if (BinaryPrimitives.ReadUInt32LittleEndian(eocd[4..]) != 0 || BinaryPrimitives.ReadUInt16LittleEndian(eocd[20..]) != eocd.Length - 22) return null;
        var count = BinaryPrimitives.ReadUInt16LittleEndian(eocd[10..]);
        var offset = BinaryPrimitives.ReadUInt32LittleEndian(eocd[16..]);
        if (count == ushort.MaxValue || offset >= input.Length) return null;
        input.Position = offset;
        var raw = new List<(int Id, byte[] Name, byte[] Comment, bool Utf8)>();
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
            input.Position += extra;
            var comment = new byte[commentLength];
            input.ReadExactly(comment);
            if (!utf8 && name.AsSpan().ContainsAnyInRange((byte)128, byte.MaxValue) && sample.Length < 65536)
            {
                sample.Write(name);
                sample.WriteByte(10);
            }
            if (!utf8 || commentLength != 0) raw.Add((i, name, comment, utf8));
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
            if (!entry.Utf8 && legacy != null)
            {
                try { info.Names.Add(entry.Id, legacy.GetString(entry.Name)); }
                catch (DecoderFallbackException) when (!requested.HasValue) { }
            }
            if (entry.Comment.Length > 0) info.Comments.Add(entry.Id, DecodeComment(entry.Comment, legacy));
        }
        return info;
    }

    private static string DecodeComment(ReadOnlySpan<byte> bytes, Encoding? fallback)
    {
        try { return new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException) { return Encoding.GetEncoding(fallback?.CodePage ?? 437).GetString(bytes); }
    }
}

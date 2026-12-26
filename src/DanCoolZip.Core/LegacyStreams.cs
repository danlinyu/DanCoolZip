using System.IO.Hashing;
using System.Buffers.Binary;
using System.IO.Compression;
using SharpCompress.Compressors.BZip2;
using SharpCompress.Compressors.LZMA;

namespace DanCoolZip.Core;

public static partial class ArchiveEngine
{
    private static Stream CreateEggDecoder(byte method, LegacyBoundedStream input, uint size)
    {
        if (method == 0) return input;
        if (method == 1) return new DeflateStream(input, CompressionMode.Decompress, true);
        if (method == 2) return BZip2Stream.Create(input, SharpCompress.Compressors.CompressionMode.Decompress, true);
        Span<byte> header = stackalloc byte[9];
        input.ReadExactly(header);
        byte[] props = header[4..].ToArray();
        if (BinaryPrimitives.ReadUInt32LittleEndian(props.AsSpan(1)) > 512 * 1024 * 1024)
            throw new InvalidDataException("EGG LZMA dictionary exceeds 512 MiB.");
        return LzmaStream.Create(props, input, input.Remaining, size, false);
    }

    private static void CopyLegacyBlock(Stream decoded, LegacyBoundedStream compressed, Stream target,
        ulong length, uint? expectedCrc, string format, CancellationToken token)
    {
        var check = new Crc32();
        byte[] buffer = new byte[65536];
        ulong total = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            int n = decoded.Read(buffer, 0, buffer.Length);
            if (n == 0) break;
            total += (uint)n;
            if (total > length) throw new InvalidDataException($"{format} data exceeds the declared size.");
            check.Append(buffer.AsSpan(0, n));
            target.Write(buffer, 0, n);
        }
        if (compressed.Remaining != 0 || total != length || expectedCrc.HasValue && check.GetCurrentHashAsUInt32() != expectedCrc.Value)
            throw new InvalidDataException($"{format} size or checksum mismatch.");
    }

    private sealed class LegacyBoundedStream : Stream
    {
        private readonly Stream input;
        public long Remaining { get; private set; }
        public bool RequireEndMarker { get; init; }
        public LegacyBoundedStream(Stream input, long length)
        {
            if (length < 0 || length > input.Length - input.Position) throw new EndOfStreamException();
            this.input = input;
            Remaining = length;
        }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            if (Remaining == 0 && RequireEndMarker && !buffer.IsEmpty)
                throw new InvalidDataException("Missing end of Deflate data.");
            if (Remaining == 0) return 0;
            int count = input.Read(buffer[..(int)Math.Min(buffer.Length, Remaining)]);
            if (count == 0 && buffer.Length != 0) throw new EndOfStreamException();
            Remaining -= count;
            return count;
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

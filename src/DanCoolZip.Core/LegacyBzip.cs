namespace DanCoolZip.Core;

// The original BZip format (BZ0) uses arithmetic coding instead of BZip2's Huffman tables.
internal static class LegacyBzip
{
    internal static bool Matches(Stream stream)
    {
        Span<byte> signature = stackalloc byte[3];
        if (stream.Length < signature.Length) return false;
        stream.ReadExactly(signature);
        stream.Position = 0;
        return signature.SequenceEqual("BZ0"u8);
    }

    internal static void Decode(Stream input, Stream output, CancellationToken token)
    {
        Span<byte> header = stackalloc byte[4];
        input.ReadExactly(header);
        int scale = header[3] - '0';
        if (!header[..3].SequenceEqual("BZ0"u8) || scale is < 1 or > 9)
            throw new InvalidDataException("Invalid BZip header.");
        var decoder = new RangeDecoder(input);
        var column = new byte[scale * 100_000];
        var next = new int[column.Length];
        var buffer = new byte[65536];
        uint crc = uint.MaxValue;
        bool final;
        do
        {
            token.ThrowIfCancellationRequested();
            int pointer = (int)decoder.Word();
            final = pointer < 0;
            long row = Math.Abs((long)pointer) - 1;
            int count = ReadColumn(decoder, column, token);
            if (row < 0 || row >= count) throw new InvalidDataException("Invalid BZip block pointer.");
            Invert(column.AsSpan(0, count), next, (int)row, final, buffer, output, ref crc, token);
        } while (!final);
        if (decoder.Word() != ~crc) throw new InvalidDataException("BZip checksum mismatch.");
    }

    private static int ReadColumn(RangeDecoder decoder, Span<byte> column, CancellationToken token)
    {
        // The first alphabet selects a run, a rank group or the end of the block.
        // Each subsequent alphabet encodes the low bits of one group of move-to-front ranks.
        Model[] groups = [new(11, 12), new(2, 4), new(4, 3), new(8, 3), new(16, 3), new(32, 3), new(64, 2), new(128, 1)];
        Span<byte> alphabet = stackalloc byte[256];
        for (int i = 0; i < alphabet.Length; i++) alphabet[i] = (byte)i;
        int used = 0, run = 0;
        while (true)
        {
            if ((used & 0x1fff) == 0) token.ThrowIfCancellationRequested();
            int symbol = groups[0].Read(decoder);
            if (symbol < 2)
            {
                run = 2 * run + (2 - symbol);
                if (run > column.Length - used) throw new InvalidDataException("BZip run exceeds the block size.");
                continue;
            }
            column.Slice(used, run).Fill(alphabet[0]);
            used += run;
            run = 0;
            if (symbol == 10) return used;
            if (used == column.Length) throw new InvalidDataException("BZip block is too large.");
            int group = symbol - 2;
            int rank = group == 0 ? 1 : (1 << group) + groups[group].Read(decoder);
            byte value = alphabet[rank];
            alphabet[..rank].CopyTo(alphabet[1..]);
            alphabet[0] = value;
            column[used++] = value;
        }
    }

    private static void Invert(ReadOnlySpan<byte> column, int[] next, int row, bool final, byte[] buffer,
        Stream output, ref uint crc, CancellationToken token)
    {
        // Invert the Burrows-Wheeler transform in forward order so the runs can stream to disk.
        Span<int> offsets = stackalloc int[257];
        offsets.Clear();
        foreach (byte value in column) offsets[value + 1]++;
        for (int i = 1; i < offsets.Length; i++) offsets[i] += offsets[i - 1];
        for (int i = 0; i < column.Length; i++) next[offsets[column[i]]++] = i;
        ReadOnlySpan<int> steps = [4, 5, 9, 2, 6, 7, 3, 1];
        int spot = 8000, step = 0, previous = -1, repeated = 0, written = 0;
        for (int i = 0; i < column.Length; i++)
        {
            row = next[row];
            byte value = column[row];
            if (i == spot && i < column.Length - 1)
            {
                value = unchecked((byte)(value - 1));
                spot += 8000 + 17 * (steps[step++ % steps.Length] - 5);
            }
            if (final && i == column.Length - 1)
            {
                if (value != 42) throw new InvalidDataException("Missing BZip end marker.");
                break;
            }
            int copies = 1;
            if (repeated == 4)
            {
                copies = value;
                value = (byte)previous;
                repeated = 0;
            }
            else
            {
                repeated = previous == value ? repeated + 1 : 1;
                previous = value;
            }
            while (copies-- > 0)
            {
                crc = (crc << 8) ^ CrcTable[(crc >> 24) ^ value];
                buffer[written++] = value;
                if (written != buffer.Length) continue;
                token.ThrowIfCancellationRequested();
                output.Write(buffer, 0, written);
                written = 0;
            }
        }
        if (repeated == 4) throw new InvalidDataException("Missing BZip run length.");
        output.Write(buffer, 0, written);
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(index =>
    {
        uint value = (uint)index << 24;
        for (int i = 0; i < 8; i++) value = (value << 1) ^ ((value >> 31) * 0x04c11db7u);
        return value;
    }).ToArray();

    private sealed class Model(int size, int increment)
    {
        private readonly int[] weights = Enumerable.Repeat(increment, size).ToArray();
        private int total = increment * size;

        internal int Read(RangeDecoder decoder)
        {
            int target = decoder.Index(total);
            int symbol = 0, low = 0;
            while (low + weights[symbol] <= target) low += weights[symbol++];
            decoder.Consume(low, weights[symbol], total);
            weights[symbol] += increment;
            total += increment;
            if (total > 1000)
            {
                total = 0;
                for (int i = 0; i < weights.Length; i++) total += weights[i] = (weights[i] + 1) / 2;
            }
            return symbol;
        }
    }

    private sealed class RangeDecoder
    {
        private readonly Stream input;
        private int width = 1 << 25, offset, bits, pending;

        internal RangeDecoder(Stream stream)
        {
            input = stream;
            for (int i = 0; i < 26; i++) Shift();
            if (offset >= width) throw new InvalidDataException("Invalid BZip coding interval.");
        }

        private void Shift()
        {
            if (pending == 0)
            {
                bits = input.ReadByte();
                if (bits < 0) throw new EndOfStreamException("Truncated BZip stream.");
                pending = 8;
            }
            offset = (offset << 1) | ((bits >> --pending) & 1);
        }

        internal uint Word()
        {
            uint word = 0;
            for (int i = 0; i < 4; i++)
            {
                int value = Index(256);
                Consume(value, 1, 256);
                word = (word << 8) | (uint)value;
            }
            return word;
        }

        internal int Index(int total) => Math.Min(offset / (width / total), total - 1);

        internal void Consume(int low, int weight, int total)
        {
            int unit = width / total;
            offset -= low * unit;
            width = low + weight == total ? width - low * unit : weight * unit;
            while (width <= 1 << 24)
            {
                width *= 2;
                Shift();
            }
        }
    }
}

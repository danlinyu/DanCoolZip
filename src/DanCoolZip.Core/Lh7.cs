namespace DanCoolZip.Core;

internal sealed class Lh7Encoder(Stream output)
{
    private uint bits;
    private int bitCount;

    private void Put(int value, int count)
    {
        for (int i = count - 1; i >= 0; i--)
        {
            bits = (bits << 1) | (uint)((value >> i) & 1);
            if (++bitCount == 8) { output.WriteByte((byte)bits); bits = 0; bitCount = 0; }
        }
    }

    public void WriteBlock(byte[] data, int count)
    {
        var heads = new int[65536];
        Array.Fill(heads, -1);
        var tokens = new List<(int Symbol, int Position)>();
        int Hash(int p) => ((data[p] * 251 + data[p + 1]) * 251 + data[p + 2]) & 65535;
        for (int p = 0; p < count;)
        {
            int length = 0, distance = 0;
            if (p + 2 < count)
            {
                int prior = heads[Hash(p)];
                if (prior >= 0)
                {
                    int limit = Math.Min(256, count - p);
                    while (length < limit && data[prior + length] == data[p + length]) length++;
                    if (length >= 3) distance = p - prior;
                }
            }
            int advance = distance == 0 ? 1 : length;
            tokens.Add(distance == 0 ? (data[p], 0) : (length + 253, distance - 1));
            for (int j = 0; j < advance && p + j + 2 < count; j++) heads[Hash(p + j)] = p + j;
            p += advance;
        }
        Put(tokens.Count, 16);
        Put(12, 5);
        for (int i = 0; i < 12; i++) { Put(i >= 10 ? 1 : 0, 3); if (i == 2) Put(0, 2); }
        Put(510, 9);
        for (int i = 0; i < 510; i++) Put(i < 2 ? 0 : 1, 1);
        Put(17, 5);
        for (int i = 0; i < 17; i++) Put(i < 15 ? 4 : 5, 3);
        foreach (var (symbol, position) in tokens)
        {
            if (symbol < 2) Put(symbol, 8); else Put(symbol + 2, 9);
            if (symbol >= 256)
            {
                int slot = 0;
                for (int v = position; v != 0; v >>= 1) slot++;
                if (slot < 15) Put(slot, 4); else Put(slot + 15, 5);
                if (slot > 1) Put(position & ((1 << (slot - 1)) - 1), slot - 1);
            }
        }
    }

    public void Finish() { if (bitCount != 0) Put(0, 8 - bitCount); }
}

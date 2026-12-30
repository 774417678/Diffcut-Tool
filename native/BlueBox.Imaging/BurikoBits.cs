using System.Buffers.Binary;

namespace BlueBox.Core;

internal ref struct BurikoBits(ReadOnlySpan<byte> source)
{
    private readonly ReadOnlySpan<byte> data = source;
    private int bit;
    internal int Take(int count)
    {
        if (count < 0 || count > 24 || (long)bit + count > (long)data.Length * 8)
            throw new InvalidDataException("位流截断。");
        int value = 0;
        while (count > 0)
        {
            int shift = bit & 7;
            int n = Math.Min(count, 8 - shift);
            value = (value << n) | ((data[bit >> 3] >> (8 - shift - n)) & ((1 << n) - 1));
            bit += n; count -= n;
        }
        return value;
    }
    internal int Consumed => bit;
    internal long Remaining => (long)data.Length*8-bit;
    internal void Align() => bit = (bit + 7) & ~7;
}

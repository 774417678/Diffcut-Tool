namespace BlueBox.Core;

internal static class LegacyCompression
{
    internal const int MaxOutput = 128 * 1024 * 1024;

    internal static byte[] Lzss(ReadOnlySpan<byte> source, CancellationToken token, int? expected = null,
        byte fill = 0, int ringStart = 0xFEE, int budget = MaxOutput, bool positionThenLength = false, int windowSize = 4096,
        bool stopAtExpected = false, ReadOnlySpan<byte> preset = default, bool completeStream = false)
    {
        if (expected is <= 0 || expected > budget || windowSize is <32 or >65536 || !System.Numerics.BitOperations.IsPow2(windowSize) ||
            ringStart<0 || ringStart>=windowSize)
            throw new InvalidDataException("LZSS 展开长度或字典起点不正确");
        byte[] window = new byte[windowSize];
        int windowMask=windowSize-1;
        if (!preset.IsEmpty)
        {
            if (preset.Length != window.Length)
                throw new InvalidDataException("LZSS 预置字典长度与窗口不同。");
            preset.CopyTo(window);
        }
        else if (fill != 0) Array.Fill(window, fill);
        using var output = new MemoryStream(expected ?? Math.Min(source.Length, 65536));
        int input = 0;
        while (input < source.Length && !ReachedExpected())
        {
            token.ThrowIfCancellationRequested();
            int flags = source[input++];
            if (completeStream && input == source.Length) throw new InvalidDataException("LZSS 标志字节没有后续数据。");
            for (int bit = 0; bit < 8 && input < source.Length && !ReachedExpected(); bit++)
            {
                if ((flags & (1 << bit)) != 0)
                {
                    Write(source[input++]);
                    continue;
                }
                if (source.Length - input < 2) throw new InvalidDataException("LZSS 回引被截断");
                int lo = source[input++], hi = source[input++];
                int position = ((positionThenLength ? hi & 15 : hi >> 4) << 8) | lo;
                int length = 3 + (positionThenLength ? hi >> 4 : hi & 15);
                if (completeStream && length > (expected ?? budget) - output.Length)
                    throw new InvalidDataException("LZSS 回引会超过预期长度或输出上限。");
                for (int i = 0; i < length && !ReachedExpected(); i++) Write(window[(position + i) & windowMask]);
            }
        }
        if (completeStream && input != source.Length)
            throw new InvalidDataException("LZSS 达到预期长度后仍有未解压的数据。");
        if (expected.HasValue && output.Length != expected.Value)
            throw new InvalidDataException("LZSS 展开长度与格式字段不符");
        return output.ToArray();

        bool ReachedExpected() => stopAtExpected && expected.HasValue && output.Length == expected.Value;

        void Write(byte value)
        {
            if (output.Length >= (expected ?? budget))
                throw new InvalidDataException("LZSS 输出超过声明长度或处理预算");
            output.WriteByte(value);
            window[ringStart++ & windowMask] = value;
        }
    }

}

namespace HlcExtractor.Core;

public static class GreenleafDecoder
{
    public static byte[] Decompress(ReadOnlySpan<byte> data, int level, int expectedSize)
    {
        if (level is < 0 or > 4 || expectedSize < 0 || expectedSize == int.MaxValue)
            throw new InvalidDataException("Invalid compression level or output size.");
        var reader = new BitReader(data);
        var output = new byte[expectedSize + 1];
        var window = new byte[1 << (10 + level)];
        int written = 0, pos = 0, remaining = 0;
        Huffman? symbols = null, positions = null;
        while (true)
        {
            if (remaining == 0)
            {
                remaining = reader.Read(16);
                if (remaining == 0) remaining = 65536;
                var lengths = ReadSmallTable(ref reader, 19, true);
                symbols = ReadSymbolTable(ref reader, lengths);
                positions = ReadSmallTable(ref reader, 15, false);
            }
            remaining--;
            int symbol = symbols!.Decode(ref reader);
            if (symbol == 510) break;
            if (symbol < 256)
            {
                if (written == output.Length) throw new InvalidDataException("Decompressed data exceeds its size limit.");
                output[written++] = window[pos] = (byte)symbol;
                pos = (pos + 1) & (window.Length - 1);
            }
            else
            {
                int length = symbol - 256 + 3;
                int p = positions!.Decode(ref reader);
                int distance = p == 0 ? 1 : (1 << (p - 1)) + reader.Read(p - 1) + 1;
                if (length > output.Length - written || distance > window.Length)
                    throw new InvalidDataException("Invalid compressed run.");
                int from = (pos - distance) & (window.Length - 1);
                for (int i = 0; i < length; i++)
                {
                    byte value = window[from];
                    from = (from + 1) & (window.Length - 1);
                    output[written++] = window[pos] = value;
                    pos = (pos + 1) & (window.Length - 1);
                }
            }
        }
        return output.AsSpan(0, written).ToArray();
    }

    private static Huffman ReadSmallTable(ref BitReader reader, int size, bool pad)
    {
        int count = reader.Read(5);
        if (count == 0) return Huffman.Constant(reader.Read(5), size);
        if (count > size) throw new InvalidDataException("Invalid Huffman table size.");
        var lengths = new int[size];
        int i = 0;
        while (i < count)
        {
            int length = reader.Read(3);
            if (length == 7)
                while (reader.Read(1) != 0)
                    if (++length > 16) throw new InvalidDataException("Invalid Huffman code length.");
            lengths[i++] = length;
            if (pad && i == 3)
            {
                int skip = reader.Read(2);
                if (i + skip > size) throw new InvalidDataException("Invalid Huffman padding.");
                i += skip;
            }
        }
        return new Huffman(lengths);
    }

    private static Huffman ReadSymbolTable(ref BitReader reader, Huffman lengthsTable)
    {
        int count = reader.Read(9);
        if (count == 0) return Huffman.Constant(reader.Read(9), 511);
        if (count > 511) throw new InvalidDataException("Invalid symbol table size.");
        var lengths = new int[511];
        int i = 0;
        while (i < count)
        {
            int code = lengthsTable.Decode(ref reader);
            if (code <= 2)
            {
                int skip = code == 0 ? 1 : code == 1 ? reader.Read(4) + 3 : reader.Read(9) + 20;
                if (skip > lengths.Length - i) throw new InvalidDataException("Invalid symbol table padding.");
                i += skip;
            }
            else lengths[i++] = code - 2;
        }
        return new Huffman(lengths);
    }

    private ref struct BitReader
    {
        private readonly ReadOnlySpan<byte> data;
        private int index, bits;
        private uint buffer;
        public BitReader(ReadOnlySpan<byte> data) { this.data = data; }
        public int Peek(int count)
        {
            while (bits < count && index < data.Length)
            {
                buffer = (buffer << 8) | data[index++];
                bits += 8;
            }
            return bits >= count ? (int)((buffer >> (bits - count)) & ((1u << count) - 1))
                : (int)((buffer << (count - bits)) & ((1u << count) - 1));
        }
        public int Read(int count)
        {
            if (count == 0) return 0;
            int value = Peek(count);
            if (bits < count) throw new InvalidDataException("Truncated compressed data.");
            bits -= count;
            return value;
        }
    }

    private sealed class Huffman
    {
        private readonly int[] lookup = new int[4096];
        private readonly int[] first = new int[17], counts = new int[17], starts = new int[17];
        private readonly int[] ordered;
        private readonly int constant;
        private Huffman(int symbol) { constant = symbol; ordered = []; }
        public static Huffman Constant(int symbol, int size) => symbol < size ? new(symbol) : throw new InvalidDataException("Invalid constant Huffman symbol.");
        public Huffman(int[] lengths)
        {
            constant = -1;
            foreach (int length in lengths)
            {
                if (length is < 0 or > 16) throw new InvalidDataException("Invalid Huffman code length.");
                if (length != 0) counts[length]++;
            }
            int code = 0, total = 0;
            for (int n = 1; n <= 16; n++)
            {
                code = (code + counts[n - 1]) << 1;
                first[n] = code;
                starts[n] = total;
                total += counts[n];
                if (code + counts[n] > (1 << n)) throw new InvalidDataException("Oversubscribed Huffman tree.");
            }
            if (code + counts[16] != 65536) throw new InvalidDataException("Incomplete Huffman tree.");
            ordered = new int[total];
            var next = (int[])starts.Clone();
            for (int symbol = 0; symbol < lengths.Length; symbol++)
            {
                int len = lengths[symbol];
                if (len == 0) continue;
                int ordinal = next[len]++;
                ordered[ordinal] = symbol;
                if (len <= 12)
                {
                    int start = (first[len] + ordinal - starts[len]) << (12 - len);
                    int end = start + (1 << (12 - len));
                    for (int j = start; j < end; j++) lookup[j] = (symbol << 5) | len;
                }
            }
        }
        public int Decode(ref BitReader reader)
        {
            if (constant >= 0) return constant;
            int value = lookup[reader.Peek(12)];
            int length = value & 31;
            if (length != 0) { reader.Read(length); return value >> 5; }
            int bits = reader.Peek(16);
            for (int n = 13; n <= 16; n++)
            {
                int index = (bits >> (16 - n)) - first[n];
                if ((uint)index < (uint)counts[n]) { reader.Read(n); return ordered[starts[n] + index]; }
            }
            throw new InvalidDataException("Invalid Huffman code.");
        }
    }
}


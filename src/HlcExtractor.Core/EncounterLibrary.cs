using System.Buffers.Binary;
using System.Collections.ObjectModel;
using System.Text;

namespace HlcExtractor.Core;

public sealed record LibraryEntry
{
    public string Name { get; }
    public string RelativePath { get; }
    public int Size { get; }
    public int CompressedSize { get; }
    internal byte Method { get; }
    internal ushort Level { get; }
    internal uint Crc { get; }
    internal uint Offset { get; }

    internal LibraryEntry(string name, int size, int compressedSize, byte method, ushort level, uint crc, uint offset)
    {
        Name = name;
        RelativePath = EncounterLibrary.SafePath(name);
        Size = size;
        CompressedSize = compressedSize;
        Method = method;
        Level = level;
        Crc = crc;
        Offset = offset;
    }
}

public sealed class EncounterLibrary : IDisposable
{
    private const uint MaxFile = 64 * 1024 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly FileStream stream;
    private readonly ReadOnlyCollection<LibraryEntry> entries;
    public IReadOnlyList<LibraryEntry> Entries => entries;

    private EncounterLibrary(FileStream stream, List<LibraryEntry> entries)
    {
        this.stream = stream;
        this.entries = entries.AsReadOnly();
    }

    public static EncounterLibrary Open(string path)
    {
        var stream = File.OpenRead(path);
        try
        {
            uint directory = U32(stream);
            if (directory < 4 || directory >= stream.Length) throw new InvalidDataException("Invalid directory offset.");
            stream.Position = directory;
            if (U16(stream) != 0x100) throw new InvalidDataException("Unsupported archive version.");
            Bytes(stream); Bytes(stream);
            var entries = new List<LibraryEntry>();
            int count = 0;
            while (true)
            {
                byte[] nameBytes = Bytes(stream);
                if (nameBytes.Length == 0) break;
                string name;
                try { name = StrictUtf8.GetString(nameBytes); }
                catch (DecoderFallbackException e) { throw new InvalidDataException("Encounter path is not UTF-8.", e); }
                byte method = U8(stream);
                byte[] engine = Bytes(stream);
                ushort level = engine.Length == 2 ? BinaryPrimitives.ReadUInt16BigEndian(engine) : ushort.MaxValue;
                byte storage = U8(stream);
                Bytes(stream);
                uint size = U32(stream), compressedSize = U32(stream), crc = U32(stream), offset = U32(stream);
                Bytes(stream); U32(stream); U16(stream);
                if (storage != 1 || size > MaxFile || compressedSize > MaxFile || (ulong)offset + compressedSize > directory)
                    throw new InvalidDataException($"Invalid entry metadata: {name}");
                if (++count > 100_000) throw new InvalidDataException("Too many directory entries.");
                if (name.EndsWith(".por", StringComparison.OrdinalIgnoreCase))
                    entries.Add(new LibraryEntry(name, (int)size, (int)compressedSize, method, level, crc, offset));
            }
            return new EncounterLibrary(stream, entries);
        }
        catch (EndOfStreamException e) { stream.Dispose(); throw new InvalidDataException("Truncated library directory.", e); }
        catch { stream.Dispose(); throw; }
    }

    public byte[] Extract(LibraryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!entries.Any(e => ReferenceEquals(e, entry))) throw new ArgumentException("Entry does not belong to this library.", nameof(entry));
        byte[] data = new byte[entry.CompressedSize];
        lock (stream)
        {
            stream.Position = entry.Offset;
            try { stream.ReadExactly(data); }
            catch (EndOfStreamException e) { throw new InvalidDataException("Truncated entry.", e); }
        }
        byte[] result = entry.Method switch
        {
            0 => data,
            1 => GreenleafDecoder.Decompress(data, entry.Level, entry.Size),
            _ => throw new InvalidDataException("Unsupported compression method.")
        };
        // Greenleaf stores the unfinalized (complemented) IEEE CRC-32 value.
        if (result.Length != entry.Size || ~Crc32(result) != entry.Crc)
            throw new InvalidDataException("Extracted data failed size or CRC verification.");
        if (!result.AsSpan().StartsWith("PK\u0003\u0004"u8)) throw new InvalidDataException("Portfolio is not a ZIP archive.");
        return result;
    }

    internal static uint Crc32(ReadOnlySpan<byte> bytes)
    {
        uint crc = uint.MaxValue;
        foreach (byte value in bytes)
        {
            crc ^= value;
            for (int i = 0; i < 8; i++) crc = (crc >> 1) ^ (0xedb88320u & (0u - (crc & 1)));
        }
        return ~crc;
    }

    internal static string SafePath(string name)
    {
        string[] components = name.Split('\\', '/');
        foreach (string part in components)
        {
            if (part.Length == 0 || part is "." or ".." || part.EndsWith('.') || part.EndsWith(' ') ||
                part.Any(c => c < ' ' || "<>:\"|?*".Contains(c)))
                throw new InvalidDataException($"Unsafe encounter path: {name}");
            string stem = string.Concat(part.Split('.')[0].Select(c => c is >= 'a' and <= 'z' ? (char)(c - 32) : c));
            bool reserved = stem.Equals("CON", StringComparison.Ordinal) || stem.Equals("PRN", StringComparison.Ordinal) ||
                stem.Equals("AUX", StringComparison.Ordinal) || stem.Equals("NUL", StringComparison.Ordinal) ||
                (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) && stem[3] is >= '1' and <= '9');
            if (reserved) throw new InvalidDataException($"Reserved encounter path: {name}");
        }
        return Path.Combine(components);
    }

    private static byte U8(Stream stream)
    {
        int value = stream.ReadByte();
        if (value < 0) throw new EndOfStreamException();
        return (byte)value;
    }
    private static ushort U16(Stream stream) { Span<byte> data = stackalloc byte[2]; stream.ReadExactly(data); return BinaryPrimitives.ReadUInt16BigEndian(data); }
    private static uint U32(Stream stream) { Span<byte> data = stackalloc byte[4]; stream.ReadExactly(data); return BinaryPrimitives.ReadUInt32BigEndian(data); }
    private static byte[] Bytes(Stream stream) { var data = new byte[U16(stream)]; stream.ReadExactly(data); return data; }
    public void Dispose() => stream.Dispose();
}



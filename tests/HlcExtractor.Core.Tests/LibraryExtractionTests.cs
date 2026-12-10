using System.Buffers.Binary;
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using HlcExtractor.Core;

namespace HlcExtractor.Core.Tests;

public class LibraryExtractionTests
{
    [Fact]
    public void ExtractsLibraryAndMatchesReference()
    {
        string? path = Environment.GetEnvironmentVariable("HLC_TEST_LIBRARY");
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
        string? reference = Environment.GetEnvironmentVariable("HLC_REFERENCE_DIR");
        var watch = Stopwatch.StartNew();
        using var library = EncounterLibrary.Open(path);
        int count = 0;
        foreach (var entry in library.Entries)
        {
            byte[] result = library.Extract(entry);
            if (!string.IsNullOrEmpty(reference))
                Assert.Equal(SHA256.HashData(File.ReadAllBytes(Path.Combine(reference, entry.RelativePath))), SHA256.HashData(result));
            count++;
        }
        if (!string.IsNullOrEmpty(reference)) Assert.Equal(430, count);
        Console.WriteLine($"Extracted and verified {count} portfolios in {watch.Elapsed.TotalSeconds:F2}s.");
    }

    [Theory]
    [InlineData("../bad.por")]
    [InlineData("folder//bad.por")]
    [InlineData("C:/bad.por")]
    [InlineData("folder/bad .por/CON.txt.por")]
    [InlineData("a/LPT9.por")]
    [InlineData("a/COM1.txt.por")]
    [InlineData("a/name./bad.por")]
    [InlineData("a/name /bad.por")]
    [InlineData("a/bad?.por")]
    public void RejectsUnsafePaths(string name)
    {
        WithArchive(name, "PK\u0003\u0004"u8.ToArray(), 0, path => Assert.Throws<InvalidDataException>(() => EncounterLibrary.Open(path)));
    }

    [Fact]
    public void StoredEntryChecksCrcAndZipSignature()
    {
        byte[] zip = "PK\u0003\u0004123456789"u8.ToArray();
        // Precomputed IEEE CRC-32 of the payload, inverted as stored by Greenleaf.
        WithArchive("Folder\\COM10.por", zip, 0x05047601, path =>
        {
            using var library = EncounterLibrary.Open(path);
            Assert.Equal(Path.Combine("Folder", "COM10.por"), library.Entries[0].RelativePath);
            Assert.Equal(zip, library.Extract(library.Entries[0]));
        });
        WithArchive("test.por", zip, 0, path =>
        {
            using var library = EncounterLibrary.Open(path);
            Assert.Throws<InvalidDataException>(() => library.Extract(library.Entries[0]));
        });
        WithArchive("test.por", "123456789"u8.ToArray(), ~0xcbf43926u, path =>
        {
            using var library = EncounterLibrary.Open(path);
            Assert.Contains("ZIP", Assert.Throws<InvalidDataException>(() => library.Extract(library.Entries[0])).Message);
        });
    }

    [Fact]
    public void DecodesKnownBlockAndRejectsTruncationAndOverrun()
    {
        byte[] data = [0x00, 0x03, 0x20, 0x04, 0x3f, 0xf0, 0x1a, 0xe7, 0xc0, 0x02];
        for (int level = 0; level <= 4; level++)
            Assert.Equal(new byte[] { 26, 26 }, GreenleafDecoder.Decompress(data, level, 2));
        Assert.Throws<InvalidDataException>(() => GreenleafDecoder.Decompress(data.AsSpan(0, 4), 0, 2));
        Assert.Throws<InvalidDataException>(() => GreenleafDecoder.Decompress(data, 0, 0));
    }

    [Fact]
    public void RejectsTruncatedAndBitFlippedRealEntry()
    {
        string? path = Environment.GetEnvironmentVariable("HLC_TEST_LIBRARY");
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
        using var library = EncounterLibrary.Open(path);
        var entry = library.Entries.First(e => GetMetadata<byte>(e, "Method") == 1 && e.CompressedSize > 100);
        byte[] compressed = new byte[entry.CompressedSize];
        using (var stream = File.OpenRead(path))
        {
            stream.Position = GetMetadata<uint>(entry, "Offset");
            stream.ReadExactly(compressed);
        }
        ushort level = GetMetadata<ushort>(entry, "Level");
        uint crc = GetMetadata<uint>(entry, "Crc");
        byte[] truncated = compressed[..(compressed.Length / 2)];
        byte[] corrupted = (byte[])compressed.Clone();
        corrupted[corrupted.Length / 2] ^= 0x40;
        foreach (byte[] payload in new[] { truncated, corrupted })
            WithArchive("damaged.por", payload, crc, fixture =>
            {
                using var damaged = EncounterLibrary.Open(fixture);
                Assert.Throws<InvalidDataException>(() => damaged.Extract(damaged.Entries[0]));
            }, 1, level, entry.Size);
    }

    private static T GetMetadata<T>(LibraryEntry entry, string name) =>
        (T)typeof(LibraryEntry).GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(entry)!;
    private static void WithArchive(string name, byte[] payload, uint crc, Action<string> action, byte method = 0, ushort level = 0, int? size = null)
    {
        string path = Path.Combine(AppContext.BaseDirectory, $"test-{Guid.NewGuid():N}.hl");
        try
        {
            using (var stream = File.Create(path))
            {
                WriteU32(stream, (uint)(4 + payload.Length));
                stream.Write(payload);
                WriteU16(stream, 0x100); WriteBytes(stream, []); WriteBytes(stream, []);
                WriteBytes(stream, Encoding.UTF8.GetBytes(name));
                stream.WriteByte(method); WriteBytes(stream, method == 1 ? [(byte)(level >> 8), (byte)level] : []); stream.WriteByte(1); WriteBytes(stream, []);
                WriteU32(stream, (uint)(size ?? payload.Length)); WriteU32(stream, (uint)payload.Length); WriteU32(stream, crc); WriteU32(stream, 4);
                WriteBytes(stream, []); WriteU32(stream, 0); WriteU16(stream, 0); WriteBytes(stream, []);
            }
            action(path);
        }
        finally { File.Delete(path); }
    }
    private static void WriteBytes(Stream stream, byte[] bytes) { WriteU16(stream, (ushort)bytes.Length); stream.Write(bytes); }
    private static void WriteU16(Stream stream, ushort value) { Span<byte> data = stackalloc byte[2]; BinaryPrimitives.WriteUInt16BigEndian(data, value); stream.Write(data); }
    private static void WriteU32(Stream stream, uint value) { Span<byte> data = stackalloc byte[4]; BinaryPrimitives.WriteUInt32BigEndian(data, value); stream.Write(data); }
}




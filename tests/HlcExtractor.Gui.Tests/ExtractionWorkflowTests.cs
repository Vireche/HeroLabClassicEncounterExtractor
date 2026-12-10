using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using HlcExtractor;
using HlcExtractor.Core;

namespace HlcExtractor.Gui.Tests;

public class ExtractionWorkflowTests
{
    [Fact]
    public void ExtractsAndRefusesExistingDestination()
    {
        string parent = Path.Combine(Path.GetTempPath(), "hlc-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(parent);
        try
        {
            byte[] zip;
            using (var buffer = new MemoryStream())
            {
                using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, true))
                using (var stream = archive.CreateEntry("hello.txt").Open()) stream.WriteByte(42);
                zip = buffer.ToArray();
            }
            string input = Path.Combine(parent, "test.hl");
            string output = Path.Combine(parent, "out");
            WriteLibrary(input, zip);
            Form1.ExtractLibrary(input, output, false, new Progress<string>());
            Assert.Equal(zip, File.ReadAllBytes(Path.Combine(output, "Folder", "Test.por")));
            Assert.Contains("Failed: 0", File.ReadAllText(Path.Combine(output, "conversion-report.txt")));
            Assert.Throws<IOException>(() => Form1.ExtractLibrary(input, output, false, new Progress<string>()));
        }
        finally { Directory.Delete(parent, true); }
    }

    [Fact]
    public void ReportsDamagedPortfolioWithoutCreatingOutput()
    {
        string parent = Path.Combine(Path.GetTempPath(), "hlc-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(parent);
        try
        {
            string input = Path.Combine(parent, "test.hl");
            string output = Path.Combine(parent, "out");
            WriteLibrary(input, "bad"u8.ToArray());
            Assert.Throws<InvalidOperationException>(() => Form1.ExtractLibrary(input, output, false, new Progress<string>()));
            Assert.False(File.Exists(Path.Combine(output, "Folder", "Test.por")));
            Assert.Contains("Failed: 1", File.ReadAllText(Path.Combine(output, "conversion-report.txt")));
        }
        finally { Directory.Delete(parent, true); }
    }

    [Fact]
    public void ConvertsProtectedPortfolioFromLibrary()
    {
        string? libraryPath = Environment.GetEnvironmentVariable("HLC_CONVERSION_TEST_LIBRARY");
        if (string.IsNullOrEmpty(libraryPath)) return;
        string? entryName = Environment.GetEnvironmentVariable("HLC_CONVERSION_TEST_ENTRY");
        if (string.IsNullOrEmpty(entryName))
            throw new InvalidOperationException("Set HLC_CONVERSION_TEST_ENTRY to a protected portfolio's library path.");
        using var library = EncounterLibrary.Open(libraryPath);
        var entry = Assert.Single(library.Entries.Where(e => string.Equals(e.Name, entryName, StringComparison.OrdinalIgnoreCase)));
        byte[] portfolio = library.Extract(entry);
        using (var archive = new ZipArchive(new MemoryStream(portfolio), ZipArchiveMode.Read))
        using (var reader = new StreamReader(archive.GetEntry("herolab/portfolio.xml")!.Open()))
            Assert.Contains("issecure=\"yes\"", reader.ReadToEnd());

        string parent = Path.Combine(Path.GetTempPath(), "hlc-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(parent);
        try
        {
            string input = Path.Combine(parent, "test.hl");
            string output = Path.Combine(parent, "out");
            WriteLibrary(input, portfolio);
            Form1.ExtractLibrary(input, output, true, new Progress<string>());
            using var converted = ZipFile.OpenRead(Path.Combine(output, "Folder", "Test.por"));
            using var reader = new StreamReader(converted.GetEntry("herolab/portfolio.xml")!.Open());
            Assert.DoesNotContain("issecure=\"yes\"", reader.ReadToEnd());
            Assert.Contains("Failed: 0", File.ReadAllText(Path.Combine(output, "conversion-report.txt")));
        }
        finally { Directory.Delete(parent, true); }
    }

    private static void WriteLibrary(string path, byte[] payload)
    {
        uint crc = uint.MaxValue;
        foreach (byte value in payload)
        {
            crc ^= value;
            for (int i = 0; i < 8; i++) crc = (crc >> 1) ^ (0xedb88320u & (0u - (crc & 1)));
        }
        using var s = File.Create(path);
        void U16(ushort n) { Span<byte> b = stackalloc byte[2]; BinaryPrimitives.WriteUInt16BigEndian(b, n); s.Write(b); }
        void U32(uint n) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32BigEndian(b, n); s.Write(b); }
        void Bytes(byte[] b) { U16((ushort)b.Length); s.Write(b); }
        U32((uint)(4 + payload.Length)); s.Write(payload);
        U16(0x100); Bytes([]); Bytes([]);
        Bytes(Encoding.UTF8.GetBytes("Folder\\Test.por"));
        s.WriteByte(0); Bytes([]); s.WriteByte(1); Bytes([]);
        U32((uint)payload.Length); U32((uint)payload.Length); U32(crc); U32(4);
        Bytes([]); U32(0); U16(0); Bytes([]);
    }
}

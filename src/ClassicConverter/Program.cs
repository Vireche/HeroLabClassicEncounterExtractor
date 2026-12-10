using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Xml;

internal static class Program
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int processId);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(IntPtr process, IntPtr address, byte[] buffer, int size, out IntPtr read);
    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    private const string Verified64 = "307F6CD05FAB73411495ACB96F6AD20578E78B2913F5EEB0CBDC15BF83D749C6";
    private static readonly string Helper = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Decoder32.exe");

    private static int Main(string[] args)
    {
        bool interactive = args.Length == 0;
        try
        {
            if (args.Length > 2) throw new ArgumentException("Usage: HlcConvert.exe input.por [output.por]");
            string input;
            if (interactive)
            {
                Console.Write("Portfolio path: ");
                input = (Console.ReadLine() ?? "").Trim().Trim('"');
            }
            else input = args[0];
            if (String.IsNullOrWhiteSpace(input)) throw new ArgumentException("A portfolio path is required.");
            input = Path.GetFullPath(input);
            string output = args.Length == 2 ? Path.GetFullPath(args[1]) :
                Path.Combine(Path.GetDirectoryName(input), Path.GetFileNameWithoutExtension(input) + "-HLO.por");
            if (String.Equals(input, output, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Input and output must be different files.");
            if (File.Exists(output)) throw new IOException("Output already exists: " + output);
            ConvertPortfolio(input, output);
            Console.WriteLine("Created: " + output);
            Console.WriteLine("Import the new portfolio into Hero Lab Online to verify it.");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("Error: " + error.Message);
            return 1;
        }
        finally
        {
            if (interactive) { Console.Write("Press Enter to close."); Console.ReadLine(); }
        }
    }

    private static byte[] ReadEntry(ZipArchive archive, string name)
    {
        ZipArchiveEntry entry = archive.GetEntry(name);
        if (entry == null) throw new InvalidDataException("Missing portfolio entry: " + name);
        if (entry.Length > 64L * 1024 * 1024) throw new InvalidDataException("Entry exceeds 64 MB: " + name);
        using (Stream stream = entry.Open())
        using (MemoryStream result = new MemoryStream()) { stream.CopyTo(result); return result.ToArray(); }
    }

    private static XmlDocument LoadXml(byte[] bytes, string name)
    {
        try
        {
            XmlDocument document = new XmlDocument();
            document.PreserveWhitespace = true;
            document.XmlResolver = null;
            XmlReaderSettings settings = new XmlReaderSettings();
            settings.DtdProcessing = DtdProcessing.Prohibit;
            settings.XmlResolver = null;
            using (MemoryStream memory = new MemoryStream(bytes))
            using (XmlReader reader = XmlReader.Create(memory, settings)) document.Load(reader);
            return document;
        }
        catch (XmlException error) { throw new InvalidDataException("Invalid XML in " + name + ": " + error.Message); }
    }

    private static byte[] SaveXml(XmlDocument document)
    {
        using (MemoryStream memory = new MemoryStream())
        {
            XmlWriterSettings settings = new XmlWriterSettings();
            settings.Encoding = new UTF8Encoding(false);
            settings.NewLineHandling = NewLineHandling.None;
            using (XmlWriter writer = XmlWriter.Create(memory, settings)) document.Save(writer);
            return memory.ToArray();
        }
    }

    private static int RemoveCreatureIds(XmlDocument document)
    {
        XmlNodeList nodes = document.SelectNodes("//creatureids");
        List<XmlNode> removed = new List<XmlNode>();
        foreach (XmlNode node in nodes) removed.Add(node);
        foreach (XmlNode node in removed) node.ParentNode.RemoveChild(node);
        return removed.Count;
    }

    private static void ConvertPortfolio(string input, string output)
    {
        Dictionary<string, byte[]> replacements = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        using (ZipArchive archive = ZipFile.OpenRead(input))
        {
            HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
            foreach (ZipArchiveEntry entry in archive.Entries)
                if (!names.Add(entry.FullName)) throw new InvalidDataException("Duplicate archive entry: " + entry.FullName);
            XmlDocument portfolio = LoadXml(ReadEntry(archive, "herolab/portfolio.xml"), "herolab/portfolio.xml");
            if (portfolio.DocumentElement == null || portfolio.DocumentElement.GetAttribute("signature") != "Hero Lab Portfolio Index")
                throw new InvalidDataException("Not a supported Hero Lab portfolio index.");
            XmlDocument index = LoadXml(ReadEntry(archive, "index.xml"), "index.xml");
            XmlNodeList heroes = portfolio.SelectNodes("/document/portfolio/hero");
            if (heroes.Count == 0) throw new InvalidDataException("No characters found in portfolio.");
            bool needsKey = false;
            foreach (XmlElement hero in heroes)
            {
                if (hero.GetAttribute("issecure") == "yes")
                {
                    needsKey = true;
                }
            }
            Dictionary<string, Process> mixers = new Dictionary<string, Process>(StringComparer.Ordinal);
            byte[] fallbackKey = null;
            byte[] packageTable = null;
            string licenseNumber = null;
            string classicPath = null;
            try
            {
                if (needsKey)
                {
                    fallbackKey = ReadFallbackKey(out classicPath);
                    if (!File.Exists(Helper)) throw new FileNotFoundException("Decoder32.exe is missing.");
                }
                int decrypted = 0;
                int removed = RemoveCreatureIds(index) + RemoveCreatureIds(portfolio);
                foreach (XmlElement hero in heroes)
                {
                    string leadFile = hero.GetAttribute("leadfile");
                    if (String.IsNullOrEmpty(leadFile) || leadFile.IndexOfAny(new char[] { '/', '\\', ':' }) >= 0 || leadFile == "." || leadFile == "..")
                        throw new InvalidDataException("Invalid lead filename.");
                    string name = "herolab/" + leadFile;
                    if (replacements.ContainsKey(name)) throw new InvalidDataException("Multiple characters reference the same lead file.");
                    byte[] data = ReadEntry(archive, name);
                    if (hero.GetAttribute("issecure") == "yes")
                    {
                        string packageId = hero.GetAttribute("packageid");
                        Process mixer;
                        if (!mixers.TryGetValue(packageId, out mixer))
                        {
                            byte[] sourceKey = fallbackKey;
                            if (packageId.Length != 0)
                            {
                                if (packageTable == null) packageTable = ReadPackageTable(out licenseNumber);
                                sourceKey = ResolvePackageKey(classicPath, licenseNumber, packageTable, packageId);
                            }
                            try { mixer = StartMixer(classicPath, sourceKey); }
                            finally { if (packageId.Length != 0) Array.Clear(sourceKey, 0, sourceKey.Length); }
                            mixers.Add(packageId, mixer);
                        }
                        byte[] nonce = Convert.FromBase64String(hero.GetAttribute("nonce"));
                        if (nonce.Length != 16) throw new InvalidDataException("Invalid nonce for " + name);
                        mixer.StandardInput.WriteLine(Convert.ToBase64String(nonce));
                        mixer.StandardInput.Flush();
                        string response = mixer.StandardOutput.ReadLine();
                        if (response == null) throw new InvalidDataException("Key mixer failed: " + mixer.StandardError.ReadToEnd());
                        byte[] key = Convert.FromBase64String(response);
                        try { Transform(data, key); } finally { Array.Clear(key, 0, key.Length); }
                        hero.RemoveAttribute("issecure");
                        hero.RemoveAttribute("nonce");
                        hero.RemoveAttribute("packageid");
                        decrypted++;
                    }
                    XmlDocument lead = LoadXml(data, name);
                    if (lead.DocumentElement == null || lead.DocumentElement.GetAttribute("signature") != "Hero Lab Lead")
                        throw new InvalidDataException("Decryption did not produce a valid Hero Lab lead: " + name);
                    XmlElement leadHero = lead.SelectSingleNode("/document/hero") as XmlElement;
                    if (leadHero == null) throw new InvalidDataException("Missing character in " + name);
                    leadHero.RemoveAttribute("issecure");
                    leadHero.RemoveAttribute("nonce");
                    leadHero.RemoveAttribute("packageid");
                    removed += RemoveCreatureIds(lead);
                    replacements.Add(name, SaveXml(lead));
                }
                foreach (Process mixer in mixers.Values)
                {
                    mixer.StandardInput.Close();
                    mixer.WaitForExit();
                    if (mixer.ExitCode != 0) throw new InvalidDataException("Key mixer failed: " + mixer.StandardError.ReadToEnd());
                }
                replacements.Add("index.xml", SaveXml(index));
                replacements.Add("herolab/portfolio.xml", SaveXml(portfolio));
                WriteArchive(archive, replacements, output);
                Console.WriteLine("Characters: {0}; decrypted: {1}; creature-ID blocks removed: {2}.", heroes.Count, decrypted, removed);
            }
            finally
            {
                if (fallbackKey != null) Array.Clear(fallbackKey, 0, fallbackKey.Length);
                if (packageTable != null) Array.Clear(packageTable, 0, packageTable.Length);
                foreach (Process mixer in mixers.Values)
                {
                    if (!mixer.HasExited) { mixer.StandardInput.Close(); mixer.WaitForExit(); }
                    mixer.Dispose();
                }
            }
        }
    }

    private static Process StartHelper(string classicPath, bool packageMode)
    {
        ProcessStartInfo start = new ProcessStartInfo(Helper, "\"" + classicPath + "\"" + (packageMode ? " --package" : ""));
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.RedirectStandardInput = true;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        return Process.Start(start);
    }

    private static Process StartMixer(string classicPath, byte[] key)
    {
        Process mixer = StartHelper(classicPath, false);
        try
        {
            mixer.StandardInput.WriteLine(Convert.ToBase64String(key));
            mixer.StandardInput.Flush();
            return mixer;
        }
        catch { mixer.Dispose(); throw; }
    }

    private static byte[] ResolvePackageKey(string classicPath, string licenseNumber, byte[] table, string packageId)
    {
        using (Process helper = StartHelper(classicPath, true))
        {
            helper.StandardInput.WriteLine(licenseNumber);
            helper.StandardInput.WriteLine(Convert.ToBase64String(table));
            helper.StandardInput.WriteLine(packageId);
            helper.StandardInput.Close();
            string result = helper.StandardOutput.ReadLine();
            string error = helper.StandardError.ReadToEnd();
            helper.WaitForExit();
            if (helper.ExitCode != 0 || result == null) throw new InvalidDataException("Package key lookup failed for " + packageId + ": " + error);
            byte[] key = Convert.FromBase64String(result);
            if (key.Length != 16) throw new InvalidDataException("Invalid package key length.");
            return key;
        }
    }

    private static byte[] ReadPackageTable(out string licenseNumber)
    {
        string preferences = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Hero Lab", "herolab.prefs");
        XmlDocument settings = LoadXml(File.ReadAllBytes(preferences), "Classic preferences");
        XmlElement licenseSetting = settings.SelectSingleNode("//*[@name='License Number']") as XmlElement;
        if (licenseSetting == null) throw new InvalidDataException("Classic license configuration is unavailable.");
        licenseNumber = licenseSetting.GetAttribute("value");
        if (licenseNumber.Length != 15) throw new InvalidDataException("Classic license configuration has an unsupported format.");
        Process[] processes = Process.GetProcessesByName("HeroLab64");
        if (processes.Length == 0) throw new InvalidOperationException("Start Hero Lab Classic with the licensed game system loaded.");
        try
        {
            Process process = processes[0];
            IntPtr handle = OpenProcess(0x410, false, process.Id);
            if (handle == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                long moduleBase = process.MainModule.BaseAddress.ToInt64();
                if (ReadMemory(handle, moduleBase + 0x6afc08, 1)[0] != 0) throw new NotSupportedException("Thread-local license contexts are not supported.");
                long context = BitConverter.ToInt64(ReadMemory(handle, moduleBase + 0x6afc00, 8), 0);
                if (context == 0) throw new InvalidOperationException("Classic license context is unavailable.");
                long license = BitConverter.ToInt64(ReadMemory(handle, context + 0x198, 8), 0);
                if (license == 0) throw new InvalidOperationException("Classic license context is unavailable.");
                return ReadMemory(handle, license + 0x14d0, 5418);
            }
            finally { CloseHandle(handle); }
        }
        finally { foreach (Process process in processes) process.Dispose(); }
    }

    private static void WriteArchive(ZipArchive source, Dictionary<string, byte[]> replacements, string output)
    {
        string temporary = Path.Combine(Path.GetDirectoryName(output), ".hlc-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (FileStream file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            using (ZipArchive archive = new ZipArchive(file, ZipArchiveMode.Create))
            {
                foreach (ZipArchiveEntry entry in source.Entries)
                {
                    ZipArchiveEntry target = archive.CreateEntry(entry.FullName, CompressionLevel.Optimal);
                    target.LastWriteTime = entry.LastWriteTime;
                    using (Stream destination = target.Open())
                    {
                        byte[] replacement;
                        if (replacements.TryGetValue(entry.FullName, out replacement)) destination.Write(replacement, 0, replacement.Length);
                        else using (Stream original = entry.Open()) original.CopyTo(destination);
                    }
                }
            }
            File.Move(temporary, output);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static void Transform(byte[] data, byte[] key)
    {
        if (key.Length != 16) throw new InvalidDataException("Invalid derived key length.");
        byte[] state = new byte[256];
        for (int index = 0; index < state.Length; index++) state[index] = (byte)index;
        int second = 0;
        for (int index = 0; index < state.Length; index++)
        {
            second = (second + state[index] + key[index % key.Length]) & 255;
            byte value = state[index]; state[index] = state[second]; state[second] = value;
        }
        for (int phase = 0; phase < 2; phase++)
        {
            int first = 0; second = 0;
            int count = phase == 0 ? 1536 : data.Length;
            for (int index = 0; index < count; index++)
            {
                first = (first + 1) & 255;
                second = (second + state[first]) & 255;
                byte value = state[first]; state[first] = state[second]; state[second] = value;
                if (phase == 1) data[index] ^= state[(state[first] + state[second]) & 255];
            }
        }
        Array.Clear(state, 0, state.Length);
    }

    private static byte[] ReadMemory(IntPtr process, long address, int length)
    {
        byte[] bytes = new byte[length];
        IntPtr count;
        if (!ReadProcessMemory(process, new IntPtr(address), bytes, length, out count) || count.ToInt64() != length)
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "Could not read the running Hero Lab context.");
        return bytes;
    }

    private static byte[] ReadFallbackKey(out string classicPath)
    {
        Process[] processes = Process.GetProcessesByName("HeroLab64");
        if (processes.Length == 0) throw new InvalidOperationException("Start a licensed Hero Lab Classic 64-bit instance with Pathfinder loaded.");
        classicPath = null;
        byte[] selectedKey = null;
        try
        {
            foreach (Process process in processes)
            {
                string candidatePath;
                byte[] candidateKey = ReadProcessFallbackKey(process, out candidatePath);
                if (selectedKey == null)
                {
                    selectedKey = candidateKey;
                    classicPath = candidatePath;
                }
                else
                {
                    bool matches = true;
                    for (int index = 0; index < selectedKey.Length; index++)
                        matches &= selectedKey[index] == candidateKey[index];
                    Array.Clear(candidateKey, 0, candidateKey.Length);
                    if (!matches)
                        throw new InvalidOperationException("Open Hero Lab instances use different license keys. Close all but the instance used to save this portfolio.");
                }
            }
            byte[] result = selectedKey;
            selectedKey = null;
            return result;
        }
        finally
        {
            if (selectedKey != null) Array.Clear(selectedKey, 0, selectedKey.Length);
            foreach (Process process in processes) process.Dispose();
        }
    }

    private static byte[] ReadProcessFallbackKey(Process process, out string classicPath)
    {
        string path = process.MainModule.FileName;
        using (SHA256 hash = SHA256.Create())
        using (FileStream file = File.OpenRead(path))
            if (BitConverter.ToString(hash.ComputeHash(file)).Replace("-", "") != Verified64)
                throw new NotSupportedException("Unsupported HeroLab64.exe version. The verified Classic 8.9h build is required.");
        classicPath = Path.Combine(Path.GetDirectoryName(path), "HeroLab.exe");
        IntPtr handle = OpenProcess(0x410, false, process.Id);
        if (handle == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "Could not open Hero Lab. Run both programs as the same Windows user.");
        try
        {
            long moduleBase = process.MainModule.BaseAddress.ToInt64();
            if (ReadMemory(handle, moduleBase + 0x6afc08, 1)[0] != 0)
                throw new NotSupportedException("Thread-local license contexts are not supported.");
            long context = BitConverter.ToInt64(ReadMemory(handle, moduleBase + 0x6afc00, 8), 0);
            if (context == 0) throw new InvalidOperationException("Hero Lab license context is unavailable.");
            long license = BitConverter.ToInt64(ReadMemory(handle, context + 0x198, 8), 0);
            if (license == 0 || BitConverter.ToUInt16(ReadMemory(handle, license + 0x2a1a, 2), 0) != 0)
                throw new InvalidOperationException("Hero Lab's fallback key is unavailable. Check that the license is active.");
            return ReadMemory(handle, license + 0x2a08, 8);
        }
        finally { CloseHandle(handle); }
    }
}
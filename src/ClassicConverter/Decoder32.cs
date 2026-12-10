using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

internal static class Decoder32
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr VirtualAlloc(IntPtr address, uint size, uint allocationType, uint protection);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void Mix(IntPtr input, int length, IntPtr output);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void Decode(IntPtr input, int length, IntPtr key);

    private static byte[] PackageIdentifier(string name)
    {
        const string alphabet = "?ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_";
        if (name.Length == 0 || name.Length > 20) throw new InvalidDataException("Invalid package ID length.");
        ulong upper = 0, lower = 0;
        for (int index = 0; index < 20; index++)
        {
            int value = index < name.Length ? alphabet.IndexOf(name[index]) : 0;
            if (value <= 0 && index < name.Length) throw new InvalidDataException("Invalid package ID character.");
            upper = unchecked((upper << 6) | (lower >> 58));
            lower = unchecked((lower << 6) | (uint)value);
        }
        byte[] result = new byte[16];
        Array.Copy(BitConverter.GetBytes(upper), 0, result, 0, 8);
        Array.Copy(BitConverter.GetBytes(lower), 0, result, 8, 8);
        return result;
    }

    private static ushort PackageChecksum(byte[] bytes)
    {
        uint value = 0;
        foreach (byte item in bytes)
        {
            uint first = ((value ^ item) & 15) * 0x1081 ^ (value >> 4);
            value = ((((uint)item >> 4) ^ first) & 15) * 0x1081 ^ (first >> 4);
        }
        return (ushort)value;
    }

    private static ulong LicenseHash(string license)
    {
        if (license == null || license.Length < 3) throw new InvalidDataException("Classic license number is unavailable.");
        ulong hash = 0;
        foreach (char source in license.Substring(2))
        {
            char character = Char.ToUpperInvariant(source);
            if (character >= '0' && character <= '9') hash = unchecked(hash * 31 + (ulong)(character - '0'));
            else if (character >= 'A' && character <= 'Z')
            {
                if (character == 'I' || character == 'L' || character == 'O' || character == 'S' || character == 'Z')
                    throw new InvalidDataException("Classic license number has an unsupported format.");
                if (character == 'V') character = 'I';
                else if (character == 'W') character = 'L';
                else if (character == 'X') character = 'O';
                else if (character == 'Y') character = 'S';
                hash = unchecked(hash * 31 + (ulong)(character - '7'));
            }
            else throw new InvalidDataException("Classic license number has an unsupported format.");
        }
        return hash;
    }

    private static void ResolvePackage(byte[] executable)
    {
        string license = Console.ReadLine();
        byte[] table = Convert.FromBase64String(Console.ReadLine());
        string package = Console.ReadLine();
        if (table.Length != 5418) throw new InvalidDataException("Invalid package key table.");
        byte[] transform = new byte[0x484];
        Array.Copy(executable, 0x54a5e0 - 0x400c00, transform, 0, transform.Length);
        IntPtr code = VirtualAlloc(IntPtr.Zero, 4096, 0x3000, 0x40);
        if (code == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
        IntPtr buffer = Marshal.AllocHGlobal(table.Length);
        IntPtr key = Marshal.AllocHGlobal(8);
        byte[] packageKey = new byte[16];
        try
        {
            Marshal.Copy(transform, 0, code, transform.Length);
            Marshal.Copy(table, 0, buffer, table.Length);
            Marshal.Copy(BitConverter.GetBytes(LicenseHash(license)), 0, key, 8);
            ((Decode)Marshal.GetDelegateForFunctionPointer(code, typeof(Decode)))(buffer, table.Length, key);
            Marshal.Copy(buffer, table, 0, table.Length);
            ushort identifier = PackageChecksum(PackageIdentifier(package));
            int matches = 0;
            for (int index = 0; index < 300; index++)
            {
                int position = 18 + index * 18;
                if (position + 18 > table.Length) break;
                if (BitConverter.ToUInt16(table, position) == identifier)
                {
                    Array.Copy(table, position + 2, packageKey, 0, 16);
                    matches++;
                }
            }
            if (matches != 1) throw new InvalidDataException("Package key not uniquely available in the active license.");
            Console.WriteLine(Convert.ToBase64String(packageKey));
        }
        finally
        {
            Array.Clear(table, 0, table.Length);
            Array.Clear(packageKey, 0, packageKey.Length);
            Marshal.FreeHGlobal(buffer);
            Marshal.FreeHGlobal(key);
        }
    }

    private static int Main(string[] args)
    {
        byte[] sourceKey = null;
        try
        {
            if (args.Length < 1 || args.Length > 2 || (args.Length == 2 && args[1] != "--package")) throw new ArgumentException("Expected the HeroLab.exe path.");
            byte[] executable = File.ReadAllBytes(args[0]);
            using (SHA256 hash = SHA256.Create())
            {
                string actual = BitConverter.ToString(hash.ComputeHash(executable)).Replace("-", "");
                if (actual != "89CFA814ADEE6B05B597FFD19099529E0D514D0ACBA30580EEC411F27C4C6FEE")
                    throw new InvalidDataException("Unsupported HeroLab.exe version. This tool supports the verified 8.9h installation only.");
            }
            if (args.Length == 2)
            {
                ResolvePackage(executable);
                return 0;
            }
            byte[] mixBytes = new byte[0x8f0];
            Array.Copy(executable, 0x54a650 - 0x400c00, mixBytes, 0, mixBytes.Length);
            IntPtr state = VirtualAlloc(IntPtr.Zero, 4096, 0x3000, 0x04);
            IntPtr code = VirtualAlloc(IntPtr.Zero, 4096, 0x3000, 0x40);
            if (state == IntPtr.Zero || code == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
            int replacements = 0;
            for (int position = 0; position < mixBytes.Length - 3; position++)
            {
                uint value = BitConverter.ToUInt32(mixBytes, position);
                if (value >= 0x95a504 && value <= 0x95a518)
                {
                    byte[] replacement = BitConverter.GetBytes(state.ToInt32() + (int)(value - 0x95a504));
                    Array.Copy(replacement, 0, mixBytes, position, 4);
                    position += 3;
                    replacements++;
                }
            }
            if (replacements != 31) throw new InvalidDataException("Unexpected mixing routine layout.");
            Marshal.Copy(mixBytes, 0, code, mixBytes.Length);
            Mix mix = (Mix)Marshal.GetDelegateForFunctionPointer(code, typeof(Mix));
            IntPtr input = Marshal.AllocHGlobal(16);
            IntPtr output = Marshal.AllocHGlobal(8);
            try
            {
                sourceKey = Convert.FromBase64String(Console.ReadLine());
                if (sourceKey.Length != 8 && sourceKey.Length != 16) throw new InvalidDataException("Invalid key length.");
                string nonceText;
                while ((nonceText = Console.ReadLine()) != null)
                {
                    byte[] nonce = Convert.FromBase64String(nonceText);
                    if (nonce.Length != 16) throw new InvalidDataException("Invalid nonce length.");
                    byte[] key = new byte[16];
                    byte[] combined = new byte[16];
                    try
                    {
                        for (int block = 0; block < 2; block++)
                        {
                            Array.Copy(sourceKey, sourceKey.Length == 16 ? block * 8 : 0, combined, 0, 8);
                            Array.Copy(nonce, block * 8, combined, 8, 8);
                            Marshal.Copy(combined, 0, input, 16);
                            mix(input, 16, output);
                            Marshal.Copy(output, key, block * 8, 8);
                        }
                        Console.WriteLine(Convert.ToBase64String(key));
                    }
                    finally
                    {
                        Array.Clear(key, 0, key.Length);
                        Array.Clear(combined, 0, combined.Length);
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(input);
                Marshal.FreeHGlobal(output);
            }
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
        finally
        {
            if (sourceKey != null) Array.Clear(sourceKey, 0, sourceKey.Length);
        }
    }
}
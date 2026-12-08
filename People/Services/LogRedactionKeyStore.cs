using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace People.Services;

/// <summary>
/// Holds the per-install HMAC key for log redaction (SEC-LOG-04). The key is random, wrapped
/// with DPAPI for the current user with fixed entropy plus the package family name (SEC-DATA-07),
/// and kept outside the logs folder so sharing logs never shares the key.
/// Called from the composition root only, before DI is built.
/// </summary>
internal static class LogRedactionKeyStore
{
    private const int KeyBytes = 32;
    private const uint CRYPTPROTECT_UI_FORBIDDEN = 0x1;
    private static readonly byte[] EntropyPrefix = Encoding.UTF8.GetBytes("People.LogRedaction.v1|");

    /// <summary>
    /// Returns the stored key, or creates and stores a new one. Returns null if DPAPI or the
    /// file system fails; the caller then uses a per-session key (correlation only within one run).
    /// </summary>
    public static byte[]? LoadOrCreate(string keyFilePath)
    {
        try
        {
            var entropy = BuildEntropy();
            if (File.Exists(keyFilePath))
            {
                var key = Unprotect(File.ReadAllBytes(keyFilePath), entropy);
                if (key.Length == KeyBytes)
                {
                    return key;
                }
            }

            var fresh = RandomNumberGenerator.GetBytes(KeyBytes);
            Directory.CreateDirectory(Path.GetDirectoryName(keyFilePath)!);
            File.WriteAllBytes(keyFilePath, Protect(fresh, entropy));
            return fresh;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or CryptographicException)
        {
            return null;
        }
    }

    private static byte[] BuildEntropy()
    {
        string family;
        try
        {
            family = Windows.ApplicationModel.Package.Current.Id.FamilyName;
        }
        catch (InvalidOperationException)
        {
            family = "unpackaged";
        }
        return [.. EntropyPrefix, .. Encoding.UTF8.GetBytes(family)];
    }

    private static byte[] Protect(byte[] data, byte[] entropy) => Transform(data, entropy, protect: true);

    private static byte[] Unprotect(byte[] data, byte[] entropy) => Transform(data, entropy, protect: false);

    private static byte[] Transform(byte[] data, byte[] entropy, bool protect)
    {
        var dataHandle = GCHandle.Alloc(data, GCHandleType.Pinned);
        var entropyHandle = GCHandle.Alloc(entropy, GCHandleType.Pinned);
        var output = default(DATA_BLOB);
        try
        {
            var input = new DATA_BLOB { cbData = (uint)data.Length, pbData = dataHandle.AddrOfPinnedObject() };
            var entropyBlob = new DATA_BLOB { cbData = (uint)entropy.Length, pbData = entropyHandle.AddrOfPinnedObject() };

            // CurrentUser scope: no CRYPTPROTECT_LOCAL_MACHINE flag (SEC-DATA-07).
            bool ok = protect
                ? CryptProtectData(ref input, null, ref entropyBlob, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out output)
                : CryptUnprotectData(ref input, IntPtr.Zero, ref entropyBlob, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out output);
            if (!ok)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }

            var result = new byte[output.cbData];
            Marshal.Copy(output.pbData, result, 0, result.Length);
            return result;
        }
        finally
        {
            if (output.pbData != IntPtr.Zero)
            {
                if (!protect)
                {
                    // Clear the plaintext key copy before handing the buffer back.
                    for (int i = 0; i < output.cbData; i++) Marshal.WriteByte(output.pbData, i, 0);
                }
                LocalFree(output.pbData);
            }
            dataHandle.Free();
            entropyHandle.Free();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DATA_BLOB
    {
        public uint cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(ref DATA_BLOB pDataIn, string? szDataDescr, ref DATA_BLOB pOptionalEntropy,
        IntPtr pvReserved, IntPtr pPromptStruct, uint dwFlags, out DATA_BLOB pDataOut);

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(ref DATA_BLOB pDataIn, IntPtr ppszDataDescr, ref DATA_BLOB pOptionalEntropy,
        IntPtr pvReserved, IntPtr pPromptStruct, uint dwFlags, out DATA_BLOB pDataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);
}

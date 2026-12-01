using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Kroki.Storage;

public static class DataProtection
{
    private static readonly byte[] Header = Encoding.ASCII.GetBytes("KROKIDP1");

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Size;
        public IntPtr Data;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(
        ref DataBlob input,
        string? description,
        IntPtr optionalEntropy,
        IntPtr reserved,
        IntPtr prompt,
        uint flags,
        out DataBlob output);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(
        ref DataBlob input,
        out IntPtr description,
        IntPtr optionalEntropy,
        IntPtr reserved,
        IntPtr prompt,
        uint flags,
        out DataBlob output);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);

    public static byte[] Protect(byte[] data, string purpose)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);
        var protectedData = Transform(data, purpose, true);
        var result = new byte[Header.Length + protectedData.Length];
        Buffer.BlockCopy(Header, 0, result, 0, Header.Length);
        Buffer.BlockCopy(protectedData, 0, result, Header.Length, protectedData.Length);
        return result;
    }

    public static bool IsProtected(ReadOnlySpan<byte> data)
    {
        return data.Length >= Header.Length && data[..Header.Length].SequenceEqual(Header);
    }

    public static byte[] Unprotect(byte[] data, string purpose)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);
        if (!IsProtected(data))
            return data;
        return Transform(data.AsSpan(Header.Length).ToArray(), purpose, false);
    }

    private static byte[] Transform(byte[] data, string purpose, bool protect)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Windows Data Protection is required");

        var entropy = Encoding.UTF8.GetBytes("KROKI|" + purpose + "|v1");
        GCHandle inputHandle = default;
        GCHandle entropyHandle = default;
        IntPtr entropyPointer = IntPtr.Zero;
        byte[] inputData = data.Length == 0 ? new byte[1] : data;
        DataBlob output = default;
        IntPtr description = IntPtr.Zero;
        try
        {
            inputHandle = GCHandle.Alloc(inputData, GCHandleType.Pinned);
            entropyHandle = GCHandle.Alloc(entropy, GCHandleType.Pinned);
            var input = new DataBlob { Size = data.Length, Data = inputHandle.AddrOfPinnedObject() };
            var entropyBlob = new DataBlob { Size = entropy.Length, Data = entropyHandle.AddrOfPinnedObject() };
            entropyPointer = Marshal.AllocHGlobal(Marshal.SizeOf<DataBlob>());
            Marshal.StructureToPtr(entropyBlob, entropyPointer, false);

            bool success = protect
                ? CryptProtectData(ref input, "KROKI", entropyPointer, IntPtr.Zero, IntPtr.Zero, 1, out output)
                : CryptUnprotectData(ref input, out description, entropyPointer, IntPtr.Zero, IntPtr.Zero, 1, out output);
            if (!success)
                throw new Win32Exception(Marshal.GetLastWin32Error());

            var result = new byte[output.Size];
            if (output.Size > 0)
                Marshal.Copy(output.Data, result, 0, output.Size);
            return result;
        }
        finally
        {
            if (output.Data != IntPtr.Zero)
                LocalFree(output.Data);
            if (description != IntPtr.Zero)
                LocalFree(description);
            if (entropyPointer != IntPtr.Zero)
                Marshal.FreeHGlobal(entropyPointer);
            if (inputHandle.IsAllocated)
                inputHandle.Free();
            if (entropyHandle.IsAllocated)
                entropyHandle.Free();
            CryptographicOperations.ZeroMemory(entropy);
        }
    }
}

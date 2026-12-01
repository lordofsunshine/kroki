using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Kroki.Storage;

public static class SecureStore
{
    private const int CredTypeGeneric = 1;
    private const int CredPersistLocalMachine = 2;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public int Flags;
        public int Type;
        public IntPtr TargetName;
        public IntPtr Comment;
        public long LastWritten;
        public int CredentialBlobSize;
        public IntPtr CredentialBlob;
        public int Persist;
        public int AttributeCount;
        public IntPtr Attributes;
        public IntPtr TargetAlias;
        public IntPtr UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref Credential credential, int flags);

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, int type, int reserved, out IntPtr credential);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, int type, int reserved);

    [DllImport("advapi32.dll", EntryPoint = "CredFree", SetLastError = true)]
    private static extern void CredFree(IntPtr buffer);

    public static void SaveKey(string provider, string baseUrl, string key)
    {
        string target = GetTarget(provider, baseUrl);
        if (string.IsNullOrEmpty(key))
        {
            Delete(target);
            return;
        }

        var bytes = Encoding.UTF8.GetBytes(key);
        IntPtr blob = Marshal.AllocHGlobal(bytes.Length);
        IntPtr targetName = Marshal.StringToCoTaskMemUni(target);
        IntPtr userName = Marshal.StringToCoTaskMemUni(provider);
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var credential = new Credential
            {
                Type = CredTypeGeneric,
                TargetName = targetName,
                CredentialBlob = blob,
                CredentialBlobSize = bytes.Length,
                Persist = CredPersistLocalMachine,
                UserName = userName
            };
            if (!CredWrite(ref credential, 0))
                throw new InvalidOperationException("credential write failed: " + Marshal.GetLastWin32Error());
        }
        finally
        {
            Marshal.Copy(new byte[bytes.Length], 0, blob, bytes.Length);
            Marshal.FreeHGlobal(blob);
            Marshal.FreeCoTaskMem(targetName);
            Marshal.FreeCoTaskMem(userName);
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    public static string? LoadKey(string provider, string baseUrl)
    {
        string target = GetTarget(provider, baseUrl);
        if (!CredRead(target, CredTypeGeneric, 0, out IntPtr handle))
            return null;
        try
        {
            var credential = Marshal.PtrToStructure<Credential>(handle);
            if (credential.CredentialBlob == IntPtr.Zero || credential.CredentialBlobSize <= 0 || credential.CredentialBlobSize > 65536)
                return null;
            var bytes = new byte[credential.CredentialBlobSize];
            try
            {
                Marshal.Copy(credential.CredentialBlob, bytes, 0, bytes.Length);
                return Encoding.UTF8.GetString(bytes);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
            }
        }
        finally
        {
            CredFree(handle);
        }
    }

    public static bool HasKey(string provider, string baseUrl) => !string.IsNullOrWhiteSpace(LoadKey(provider, baseUrl));

    private static string GetTarget(string provider, string baseUrl)
    {
        var normalizedProvider = (provider ?? "custom").Trim().ToLowerInvariant();
        var normalizedUrl = NormalizeBaseUrl(baseUrl);
        var identity = normalizedProvider + "\n" + normalizedUrl;
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        return "Kroki:provider:" + hash;
    }

    private static string NormalizeBaseUrl(string baseUrl)
    {
        if (!Uri.TryCreate((baseUrl ?? "").Trim(), UriKind.Absolute, out var uri))
            return (baseUrl ?? "").Trim().TrimEnd('/').ToLowerInvariant();
        var builder = new UriBuilder(uri)
        {
            Host = uri.Host.ToLowerInvariant(),
            Path = uri.AbsolutePath.TrimEnd('/')
        };
        return builder.Uri.AbsoluteUri.TrimEnd('/');
    }

    private static void Delete(string target)
    {
        CredDelete(target, CredTypeGeneric, 0);
    }
}

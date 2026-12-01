using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.ComponentModel;
using Microsoft.Win32.SafeHandles;

namespace Kroki.Agent;

public sealed class SandboxException : Exception
{
    public SandboxException(string message) : base(message)
    {
    }
}

public static class Sandbox
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetLongPathNameW")]
    private static extern uint GetLongPathName(string shortPath, System.Text.StringBuilder longPath, uint bufferLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
    private static extern SafeFileHandle CreateFileHandle(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        IntPtr securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(
        SafeFileHandle file,
        int fileInformationClass,
        out FileStandardInfo information,
        uint bufferSize);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetFinalPathNameByHandleW")]
    private static extern uint GetFinalPathNameByHandle(
        SafeFileHandle file,
        System.Text.StringBuilder path,
        uint bufferLength,
        uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct FileStandardInfo
    {
        public long AllocationSize;
        public long EndOfFile;
        public uint NumberOfLinks;
        public byte DeletePending;
        public byte Directory;
    }

    private const uint GenericRead = 0x80000000;
    private const uint FileShareRead = 0x00000001;
    private const uint OpenExisting = 3;
    private const uint FileAttributeNormal = 0x00000080;
    private const int FileStandardInfoClass = 1;


    public static string Root(string workspace)
    {
        if (string.IsNullOrWhiteSpace(workspace))
            throw new SandboxException("workspace is empty");

        string full = Path.TrimEndingDirectorySeparator(GetLongPath(Path.GetFullPath(workspace)));
        if (!Directory.Exists(full))
            throw new SandboxException("workspace does not exist");

        string volumeRoot = Path.GetPathRoot(full)
            ?? throw new SandboxException("workspace root is invalid");
        string current = volumeRoot;
        string relative = Path.GetRelativePath(volumeRoot, full);
        foreach (var segment in relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate = Path.Combine(current, segment);
            FileAttributes attributes;
            try
            {
                attributes = File.GetAttributes(candidate);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new SandboxException("cannot inspect workspace path: " + candidate);
            }

            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                FileSystemInfo info = (attributes & FileAttributes.Directory) != 0
                    ? new DirectoryInfo(candidate)
                    : new FileInfo(candidate);
                var target = info.ResolveLinkTarget(true)
                    ?? throw new SandboxException("cannot resolve workspace link: " + candidate);
                current = Path.GetFullPath(target.FullName);
            }
            else
            {
                current = candidate;
            }
        }

        full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(current));
        if (!Directory.Exists(full))
            throw new SandboxException("resolved workspace does not exist");
        return full;
    }

    public static string Resolve(string workspace, string relative)
    {
        var root = Root(workspace);
        if (relative.IndexOf('\0') >= 0)
            throw new SandboxException("path contains an invalid character");

        string candidate;
        if (string.IsNullOrWhiteSpace(relative))
        {
            candidate = root;
        }
        else if (Path.IsPathRooted(relative))
        {
            candidate = GetLongPath(Path.GetFullPath(relative));
        }
        else
        {
            if (relative.Contains(':'))
                throw new SandboxException("path contains an invalid character");
            candidate = GetLongPath(Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar))));
        }

        if (candidate.StartsWith("\\\\?\\", StringComparison.Ordinal) ||
            candidate.StartsWith("\\\\.\\", StringComparison.Ordinal) ||
            !IsInside(root, candidate))
            throw new SandboxException("path outside workspace: " + relative);

        var relativeCandidate = Path.GetRelativePath(root, candidate);
        if (relativeCandidate.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries).Any(part => part.Contains(':')))
            throw new SandboxException("path contains an invalid character");

        var resolved = ResolveExistingComponents(root, candidate);
        if (!IsInside(root, resolved))
            throw new SandboxException("link outside workspace: " + relative);

        return resolved;
    }

    public static string ResolveUserPath(string workspace, string relative)
    {
        var full = Resolve(workspace, relative);
        var root = Root(workspace);
        var path = Path.GetRelativePath(root, full).Replace(Path.DirectorySeparatorChar, '/');
        if (path.Equals(".kroki", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(".kroki/", StringComparison.OrdinalIgnoreCase))
            throw new SandboxException("the internal KROKI data directory is reserved");
        return full;
    }

    public static byte[] ReadVerifiedBytes(string workspace, string relative, long maxBytes, out string fullPath)
    {
        fullPath = ResolveUserPath(workspace, relative);
        var handle = CreateFileHandle(ToExtendedPath(fullPath), GenericRead, FileShareRead, IntPtr.Zero,
            OpenExisting, FileAttributeNormal, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new IOException("cannot open workspace file", new Win32Exception(error));
        }

        try
        {
            VerifyFileHandle(handle, Root(workspace), fullPath, maxBytes);
            using var stream = new FileStream(handle, FileAccess.Read, 81920, false);
            if (stream.Length > maxBytes)
                throw new IOException("the file exceeds the read size limit");
            using var output = new MemoryStream((int)Math.Min(stream.Length, maxBytes));
            var buffer = new byte[81920];
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (output.Length + read > maxBytes)
                    throw new IOException("the file exceeds the read size limit");
                output.Write(buffer, 0, read);
            }
            return output.ToArray();
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    public static string WriteVerifiedBytes(
        string workspace,
        string relative,
        bool expectedExists,
        string expectedHash,
        byte[] content,
        byte[]? rollbackContent = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.LongLength > 250L * 1024 * 1024)
            throw new IOException("the new file exceeds the allowed size");
        if (expectedExists && rollbackContent == null)
            throw new IOException("the original content is required for a safe file replacement");
        if (expectedExists && !IsHash(expectedHash))
            throw new IOException("the expected file hash is invalid");

        string root = Root(workspace);
        string fullPath = ResolveUserPath(workspace, relative);
        string directory = Path.GetDirectoryName(fullPath)
            ?? throw new IOException("the destination directory is unavailable");
        string temporary = Path.Combine(directory, ".kroki-" + Guid.NewGuid().ToString("N") + ".tmp");
        bool replaced = false;
        bool created = false;

        try
        {
            if (expectedExists)
            {
                using var handle = CreateFileHandle(ToExtendedPath(fullPath), GenericRead, FileShareRead,
                    IntPtr.Zero, OpenExisting, FileAttributeNormal, IntPtr.Zero);
                if (handle.IsInvalid)
                    throw new IOException("cannot open destination file", new Win32Exception(Marshal.GetLastWin32Error()));
                VerifyFileHandle(handle, root, fullPath, 250L * 1024 * 1024);
                using var stream = new FileStream(handle, FileAccess.Read, 81920, false);
                string actualHash = Convert.ToHexString(SHA256.HashData(stream));
                if (!CryptographicOperations.FixedTimeEquals(
                        Convert.FromHexString(actualHash), Convert.FromHexString(expectedHash)))
                    throw new IOException("the target file changed before writing");
            }
            else if (File.Exists(fullPath) || Directory.Exists(fullPath))
            {
                throw new IOException("the destination already exists");
            }

            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                       81920, FileOptions.WriteThrough))
            {
                output.Write(content, 0, content.Length);
                output.Flush(true);
            }

            string currentPath = ResolveUserPath(workspace, relative);
            if (!string.Equals(currentPath, fullPath, StringComparison.OrdinalIgnoreCase))
                throw new SandboxException("the destination path changed during writing");

            if (expectedExists)
            {
                string currentHash;
                using (var current = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                    currentHash = Convert.ToHexString(SHA256.HashData(current));
                if (!CryptographicOperations.FixedTimeEquals(
                        Convert.FromHexString(currentHash), Convert.FromHexString(expectedHash)))
                    throw new IOException("the target file changed before replacement");
                try
                {
                    File.Replace(temporary, fullPath, null, true);
                }
                catch (PlatformNotSupportedException)
                {
                    File.Move(temporary, fullPath, true);
                }
                replaced = true;
            }
            else
            {
                if (File.Exists(fullPath) || Directory.Exists(fullPath))
                    throw new IOException("the destination already exists");
                File.Move(temporary, fullPath);
                created = true;
            }

            using var verified = CreateFileHandle(ToExtendedPath(fullPath), GenericRead, FileShareRead,
                IntPtr.Zero, OpenExisting, FileAttributeNormal, IntPtr.Zero);
            if (verified.IsInvalid)
                throw new IOException("cannot verify the written file", new Win32Exception(Marshal.GetLastWin32Error()));
            VerifyFileHandle(verified, root, fullPath, 250L * 1024 * 1024);
            using var verifyStream = new FileStream(verified, FileAccess.Read, 81920, false);
            string writtenHash = Convert.ToHexString(SHA256.HashData(verifyStream));
            string expectedWrittenHash = Convert.ToHexString(SHA256.HashData(content));
            if (!CryptographicOperations.FixedTimeEquals(
                    Convert.FromHexString(writtenHash), Convert.FromHexString(expectedWrittenHash)))
                throw new IOException("the written file does not match the requested content");

            return fullPath;
        }
        catch (Exception writeError)
        {
            if (replaced && rollbackContent != null)
            {
                try
                {
                    Kroki.Storage.AtomicFile.WriteAllBytes(fullPath, rollbackContent);
                }
                catch (Exception restoreError)
                {
                    throw new IOException("file replacement failed and the original content could not be restored",
                        new AggregateException(writeError, restoreError));
                }
            }
            else if (created)
            {
                try
                {
                    File.Delete(fullPath);
                }
                catch (Exception cleanupError)
                {
                    throw new IOException("file creation failed and the incomplete file could not be removed",
                        new AggregateException(writeError, cleanupError));
                }
            }
            throw;
        }
        finally
        {
            try
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static bool IsHash(string value)
    {
        return value.Length == 64 && value.All(Uri.IsHexDigit);
    }

    private static void VerifyFileHandle(SafeFileHandle handle, string root, string expectedPath, long maxBytes)
    {
        if (!GetFileInformationByHandleEx(handle, FileStandardInfoClass, out var information,
                (uint)Marshal.SizeOf<FileStandardInfo>()))
            throw new IOException("cannot inspect opened file", new Win32Exception(Marshal.GetLastWin32Error()));
        if (information.Directory != 0)
            throw new SandboxException("a file path resolved to a directory");
        if (information.NumberOfLinks != 1)
            throw new SandboxException("hard-linked files are not allowed in the workspace");
        if (information.EndOfFile < 0 || information.EndOfFile > maxBytes)
            throw new IOException("the file exceeds the allowed size");

        var buffer = new System.Text.StringBuilder(32768);
        uint length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, 0);
        if (length == 0 || length >= buffer.Capacity)
            throw new IOException("cannot resolve opened file path", new Win32Exception(Marshal.GetLastWin32Error()));
        string finalPath = NormalizeHandlePath(buffer.ToString());
        string expected = Path.GetFullPath(expectedPath);
        if (!IsInside(root, finalPath) || !string.Equals(finalPath, expected, StringComparison.OrdinalIgnoreCase))
            throw new SandboxException("opened file no longer resolves to its approved workspace path");
    }


    private static string ToExtendedPath(string path)
    {
        if (path.StartsWith(@"\\?\", StringComparison.OrdinalIgnoreCase))
            return path;
        if (path.StartsWith(@"\\", StringComparison.Ordinal))
            return @"\\?\UNC\" + path[2..];
        return @"\\?\" + path;
    }

    private static string NormalizeHandlePath(string path)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            return @"\\" + path[8..];
        if (path.StartsWith(@"\\?\", StringComparison.OrdinalIgnoreCase))
            return path[4..];
        return Path.GetFullPath(path);
    }

    public static string Relative(string workspace, string full)
    {
        var root = Root(workspace);
        var resolved = Resolve(workspace, full);
        if (!IsInside(root, resolved))
            throw new SandboxException("path outside workspace");
        var relative = Path.GetRelativePath(root, resolved);
        return relative == "." ? "." : relative.Replace(Path.DirectorySeparatorChar, '/');
    }

    public static bool RequiresElevatedApproval(string relativePath)
    {
        var normalized = relativePath.Replace('\\', '/').TrimStart('/');
        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            return false;
        if (segments.Any(segment => segment.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
                                    segment.Equals(".husky", StringComparison.OrdinalIgnoreCase)))
            return true;
        if (segments.Any(segment => segment.Equals("package.json", StringComparison.OrdinalIgnoreCase)))
            return true;
        if (normalized.StartsWith(".github/workflows/", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("/.github/workflows/", StringComparison.OrdinalIgnoreCase) ||
            normalized.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) ||
            normalized.EndsWith(".props", StringComparison.OrdinalIgnoreCase) ||
            normalized.EndsWith(".targets", StringComparison.OrdinalIgnoreCase) ||
            normalized.EndsWith(".bat", StringComparison.OrdinalIgnoreCase) ||
            normalized.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ||
            normalized.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase) ||
            normalized.EndsWith(".psm1", StringComparison.OrdinalIgnoreCase) ||
            normalized.EndsWith(".sh", StringComparison.OrdinalIgnoreCase) ||
            normalized.EndsWith(".npmrc", StringComparison.OrdinalIgnoreCase) ||
            normalized.EndsWith(".yarnrc", StringComparison.OrdinalIgnoreCase) ||
            normalized.EndsWith("nuget.config", StringComparison.OrdinalIgnoreCase) ||
            normalized.EndsWith("global.json", StringComparison.OrdinalIgnoreCase) ||
            normalized.EndsWith("makefile", StringComparison.OrdinalIgnoreCase) ||
            normalized.EndsWith("justfile", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("Directory.Build.props", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("Directory.Build.targets", StringComparison.OrdinalIgnoreCase))
            return true;
        if (segments.Length >= 2 &&
            ((segments[^2].Equals(".vscode", StringComparison.OrdinalIgnoreCase) &&
              segments[^1].Equals("tasks.json", StringComparison.OrdinalIgnoreCase)) ||
             (segments[^2].Equals(".github", StringComparison.OrdinalIgnoreCase) &&
              segments[^1].Equals("workflows", StringComparison.OrdinalIgnoreCase))))
            return true;
        return normalized.Contains("/.github/workflows/", StringComparison.OrdinalIgnoreCase);
    }

    private static string GetLongPath(string path)
    {
        var probe = path;
        while (!string.IsNullOrWhiteSpace(probe))
        {
            var buffer = new System.Text.StringBuilder(32768);
            uint length = GetLongPathName(probe, buffer, (uint)buffer.Capacity);
            if (length > 0 && length < buffer.Capacity)
            {
                string expanded = buffer.ToString();
                string remainder = Path.GetRelativePath(probe, path);
                return remainder == "." ? expanded : Path.GetFullPath(Path.Combine(expanded, remainder));
            }
            var parent = Path.GetDirectoryName(probe);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, probe, StringComparison.OrdinalIgnoreCase))
                break;
            probe = parent;
        }
        return Path.GetFullPath(path);
    }

    private static string ResolveExistingComponents(string root, string full)
    {
        var relative = Path.GetRelativePath(root, full);
        if (relative == ".")
            return root;

        string current = root;
        foreach (var segment in relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate = Path.Combine(current, segment);
            FileAttributes attributes;
            try
            {
                attributes = File.GetAttributes(candidate);
            }
            catch (FileNotFoundException)
            {
                current = candidate;
                continue;
            }
            catch (DirectoryNotFoundException)
            {
                current = candidate;
                continue;
            }

            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                FileSystemInfo info = (attributes & FileAttributes.Directory) != 0
                    ? new DirectoryInfo(candidate)
                    : new FileInfo(candidate);
                var target = info.ResolveLinkTarget(true)
                    ?? throw new SandboxException("cannot resolve path link: " + candidate);
                current = Path.GetFullPath(target.FullName);
                if (!IsInside(root, current))
                    throw new SandboxException("link outside workspace: " + candidate);
            }
            else
            {
                current = candidate;
            }
        }

        return Path.GetFullPath(current);
    }

    private static bool IsInside(string root, string full)
    {
        var relative = Path.GetRelativePath(root, full);
        return relative == "." ||
               (!Path.IsPathRooted(relative) && relative != ".." &&
                !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal));
    }
}

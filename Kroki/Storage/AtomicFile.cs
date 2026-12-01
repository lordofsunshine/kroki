using System.Collections.Concurrent;
using System.IO;
using System.Text;

namespace Kroki.Storage;

public static class AtomicFile
{
    private static readonly ConcurrentDictionary<string, byte> CleanedDirectories = new(StringComparer.OrdinalIgnoreCase);

    public static void WriteAllText(string path, string content)
    {
        WriteAllBytes(path, new UTF8Encoding(false).GetBytes(content));
    }

    public static void WriteAllBytes(string path, byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        string fullPath = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(fullPath)
            ?? throw new IOException("destination directory is unavailable");
        Directory.CreateDirectory(directory);
        if (CleanedDirectories.TryAdd(directory, 0))
            CleanupStaleTemps(directory);
        string temporary = Path.Combine(directory, ".kroki-" + Guid.NewGuid().ToString("N") + ".tmp");

        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.WriteThrough))
            {
                stream.Write(content);
                stream.Flush(true);
            }

            if (!File.Exists(fullPath))
            {
                File.Move(temporary, fullPath);
                return;
            }

            IOException? lastError = null;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                try
                {
                    File.Replace(temporary, fullPath, null, true);
                    return;
                }
                catch (PlatformNotSupportedException)
                {
                    File.Move(temporary, fullPath, true);
                    return;
                }
                catch (IOException ex) when (attempt < 3)
                {
                    lastError = ex;
                    Thread.Sleep(40 * (attempt + 1));
                }
            }

            throw new IOException("destination file could not be replaced because it is in use", lastError);
        }
        finally
        {
            TryDelete(temporary);
        }
    }

    private static void CleanupStaleTemps(string directory)
    {
        try
        {
            var cutoff = DateTime.UtcNow.AddDays(-1);
            foreach (var path in Directory.EnumerateFiles(directory, ".kroki-*.tmp", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    string name = Path.GetFileName(path);
                    if (name.Length == 43 && Guid.TryParseExact(name[7..^4], "N", out _) &&
                        File.GetLastWriteTimeUtc(path) < cutoff)
                        File.Delete(path);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

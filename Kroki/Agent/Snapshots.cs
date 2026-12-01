using System.IO;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Kroki.Storage;

namespace Kroki.Agent;

public sealed class SnapshotEntry
{
    public bool Existed { get; set; }
    public bool IsDirectory { get; set; }
    public string Relative { get; set; } = "";
    public string BeforeHash { get; set; } = "";
    public string AfterHash { get; set; } = "";
}

public sealed class Snapshots
{
    private const string DeletedState = "deleted";
    private const int MaxEntriesPerGroup = 1000;
    private const int MaxGroups = 30;
    private const long MaxStoreBytes = 250L * 1024 * 1024;
    private static readonly TimeSpan Retention = TimeSpan.FromDays(30);
    private static readonly string StoreRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kroki", "Snapshots");
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly byte[] ProtectionHeader = Encoding.ASCII.GetBytes("KROKIDP1");
    private static readonly ConcurrentDictionary<string, long> StoreSizes = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, object> StoreLocks = new(StringComparer.OrdinalIgnoreCase);

    private readonly string _root;
    private readonly string _store;
    private readonly object _storeLock;
    private readonly List<SnapshotEntry> _entries = new();
    private readonly HashSet<string> _captured = new(StringComparer.OrdinalIgnoreCase);
    private string? _group;
    private long _storeSize;

    public Snapshots(string workspace)
    {
        _root = Sandbox.Root(workspace);
        string identity = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(_root.ToUpperInvariant())));
        _store = Path.Combine(StoreRoot, identity);
        _storeLock = StoreLocks.GetOrAdd(_store, static _ => new object());
        lock (_storeLock)
        {
            Directory.CreateDirectory(_store);
            EnsureStorePath(_store);
            MigrateLegacyStore(_store);
            _storeSize = StoreSizes.GetOrAdd(_store, static path => CalculateDirectorySize(path));
            Prune();
            StoreSizes[_store] = _storeSize;
        }
    }

    public void BeginGroup()
    {
        _group = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff") + "-" + Guid.NewGuid().ToString("N")[..8];
        _entries.Clear();
        _captured.Clear();
    }

    public void Capture(string fullPath, byte[]? originalBytes, string beforeHash)
    {
        lock (_storeLock)
        {
            _storeSize = StoreSizes.GetOrAdd(_store, _ => CalculateDirectorySize(_store));
            CaptureCore(fullPath, originalBytes, beforeHash);
            StoreSizes[_store] = _storeSize;
        }
    }

    private void CaptureCore(string fullPath, byte[]? originalBytes, string beforeHash)
    {
        if (_group == null)
            BeginGroup();

        var safePath = Sandbox.Resolve(_root, fullPath);
        var relative = Sandbox.Relative(_root, safePath);
        if (!IsSafeRelative(relative) || _captured.Contains(relative))
            return;
        if (_entries.Count >= MaxEntriesPerGroup)
            throw new IOException("snapshot entry limit reached");

        bool existed = originalBytes != null;
        if (existed && originalBytes!.LongLength > MaxStoreBytes)
            throw new IOException("snapshot storage limit would be exceeded");

        if (existed && _storeSize + originalBytes!.LongLength + 512 > MaxStoreBytes)
        {
            Prune();
            if (_storeSize + originalBytes.LongLength + 512 > MaxStoreBytes)
                throw new IOException("snapshot storage limit would be exceeded");
        }

        var additions = CollectMissingDirectories(Path.GetDirectoryName(safePath) ?? _root);
        string? snapshotFile = null;
        if (existed)
        {
            snapshotFile = GetSnapshotFilePath(_group!, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(snapshotFile)!);
            EnsureStorePath(Path.GetDirectoryName(snapshotFile)!);
            WriteSnapshot(snapshotFile, originalBytes!);
            _storeSize += new FileInfo(snapshotFile).Length;
        }

        additions.Add(new SnapshotEntry
        {
            Existed = existed,
            Relative = relative,
            BeforeHash = existed ? beforeHash : ""
        });
        if (_entries.Count + additions.Count > MaxEntriesPerGroup)
        {
            if (snapshotFile != null && File.Exists(snapshotFile))
            {
                _storeSize -= new FileInfo(snapshotFile).Length;
                File.Delete(snapshotFile);
            }
            throw new IOException("snapshot entry limit reached");
        }

        _entries.AddRange(additions);
        try
        {
            SaveManifest();
            foreach (var entry in additions)
                _captured.Add(entry.Relative);
        }
        catch
        {
            foreach (var entry in additions)
                _entries.Remove(entry);
            if (snapshotFile != null && File.Exists(snapshotFile))
            {
                _storeSize -= new FileInfo(snapshotFile).Length;
                File.Delete(snapshotFile);
            }
            throw;
        }
    }

    public void MarkWritten(string fullPath, string afterHash)
    {
        lock (_storeLock)
            MarkWrittenCore(fullPath, afterHash);
    }

    private void MarkWrittenCore(string fullPath, string afterHash)
    {
        if (_group == null)
            return;
        var relative = Sandbox.Relative(_root, fullPath);
        var entry = _entries.FirstOrDefault(item => !item.IsDirectory &&
            item.Relative.Equals(relative, StringComparison.OrdinalIgnoreCase));
        if (entry == null)
            throw new InvalidOperationException("snapshot entry was not captured");
        entry.AfterHash = afterHash;
        SaveManifest();
    }

    public void MarkDeleted(string fullPath)
    {
        lock (_storeLock)
        {
            if (_group == null)
                throw new InvalidOperationException("snapshot group is not active");
            var relative = Sandbox.Relative(_root, fullPath);
            var entry = _entries.FirstOrDefault(item => !item.IsDirectory &&
                item.Relative.Equals(relative, StringComparison.OrdinalIgnoreCase));
            if (entry == null || (!entry.Existed && !IsHash(entry.AfterHash)))
                throw new InvalidOperationException("snapshot entry was not captured or has no completed write state");
            entry.AfterHash = DeletedState + ":" + entry.AfterHash;
            SaveManifest();
        }
    }

    public int RollbackLast(out string message)
    {
        lock (_storeLock)
        {
            _storeSize = StoreSizes.GetOrAdd(_store, _ => CalculateDirectorySize(_store));
            int restored = RollbackLastCore(out message);
            StoreSizes[_store] = _storeSize;
            return restored;
        }
    }

    private int RollbackLastCore(out string message)
    {
        message = "";
        try
        {
            EnsureStorePath(_store);
            if (!Directory.Exists(_store))
                return 0;

            foreach (var group in EnumerateGroupsNewestFirst())
            {
                var manifest = Path.Combine(group, "manifest.json");
                if (!File.Exists(manifest))
                    continue;
                EnsureStorePath(manifest);
                if (new FileInfo(manifest).Length > 2_000_000)
                    throw new InvalidDataException("snapshot manifest is too large");

                var storedManifest = File.ReadAllBytes(manifest);
                bool manifestProtected = DataProtection.IsProtected(storedManifest);
                var manifestBytes = DataProtection.Unprotect(storedManifest, "snapshot-manifest");
                var manifestText = new System.Text.UTF8Encoding(false, true).GetString(manifestBytes);
                var entries = JsonSerializer.Deserialize<List<SnapshotEntry>>(manifestText, JsonOptions)
                    ?? throw new InvalidDataException("snapshot manifest is invalid");
                if (entries.Count > MaxEntriesPerGroup || entries.Any(entry => entry == null))
                    throw new InvalidDataException("snapshot contains invalid entries");
                if (!manifestProtected)
                {
                    byte[] protectedManifest = DataProtection.Protect(manifestBytes, "snapshot-manifest");
                    AtomicFile.WriteAllBytes(manifest, protectedManifest);
                    _storeSize += protectedManifest.LongLength - storedManifest.LongLength;
                }

                var ordered = entries
                    .OrderBy(entry => entry.IsDirectory)
                    .ThenByDescending(entry => entry.IsDirectory ? entry.Relative.Count(character => character == '/') : 0)
                    .ToList();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var actions = new List<(SnapshotEntry Entry, string Destination, byte[]? Original, bool Skip)>();
                var failures = new List<string>();

                foreach (var entry in ordered)
                {
                    try
                    {
                        if (!IsSafeRelative(entry.Relative) || entry.Relative.Length > 4096 || !seen.Add(entry.Relative) ||
                            (entry.IsDirectory && entry.Existed))
                            throw new InvalidDataException("snapshot contains an invalid path");

                        var destination = ResolveManifestPath(entry.Relative);
                        if (entry.IsDirectory)
                        {
                            actions.Add((entry, destination, null, !Directory.Exists(destination)));
                            continue;
                        }

                        bool currentExists = File.Exists(destination);
                        if (entry.Existed)
                        {
                            var source = GetSnapshotFilePath(Path.GetFileName(group), entry.Relative);
                            if (!File.Exists(source))
                                throw new FileNotFoundException("snapshot copy is missing", source);
                            if (new FileInfo(source).Length > MaxStoreBytes)
                                throw new InvalidDataException("snapshot copy is too large");
                            var storedSnapshot = File.ReadAllBytes(source);
                            bool snapshotProtected = DataProtection.IsProtected(storedSnapshot);
                            byte[] original = DataProtection.Unprotect(storedSnapshot, "snapshot-file");
                            if (original.LongLength > MaxStoreBytes)
                                throw new InvalidDataException("snapshot copy is too large");
                            if (!snapshotProtected)
                            {
                                byte[] protectedSnapshot = DataProtection.Protect(original, "snapshot-file");
                                AtomicFile.WriteAllBytes(source, protectedSnapshot);
                                _storeSize += protectedSnapshot.LongLength - storedSnapshot.LongLength;
                            }
                            string originalHash = Convert.ToHexString(SHA256.HashData(original));
                            if (!IsHash(entry.BeforeHash) || !CryptographicOperations.FixedTimeEquals(
                                    Convert.FromHexString(originalHash), Convert.FromHexString(entry.BeforeHash)))
                                throw new InvalidDataException("snapshot copy hash does not match its manifest");

                            if (!currentExists)
                            {
                                if (IsDeletedState(entry.AfterHash))
                                {
                                    actions.Add((entry, destination, original, false));
                                    continue;
                                }
                                throw new IOException("the target file no longer exists; snapshot kept");
                            }

                            string currentHash = HashFile(destination);
                            if (CryptographicOperations.FixedTimeEquals(
                                    Convert.FromHexString(currentHash), Convert.FromHexString(entry.BeforeHash)))
                            {
                                actions.Add((entry, destination, null, true));
                                continue;
                            }

                            string expectedAfterHash = ExpectedAfterHash(entry.AfterHash);
                            if (!IsHash(expectedAfterHash) || !CryptographicOperations.FixedTimeEquals(
                                    Convert.FromHexString(currentHash), Convert.FromHexString(expectedAfterHash)))
                                throw new IOException("the file changed after the agent operation; snapshot kept");

                            actions.Add((entry, destination, original, false));
                        }
                        else
                        {
                            if (!currentExists)
                            {
                                actions.Add((entry, destination, null, true));
                                continue;
                            }
                            string expectedAfterHash = ExpectedAfterHash(entry.AfterHash);
                            if (!IsHash(expectedAfterHash))
                                throw new IOException("the file state after creation is unknown; snapshot kept");
                            string currentHash = HashFile(destination);
                            if (!CryptographicOperations.FixedTimeEquals(
                                    Convert.FromHexString(currentHash), Convert.FromHexString(expectedAfterHash)))
                                throw new IOException("the file changed after the agent operation; snapshot kept");
                            actions.Add((entry, destination, null, false));
                        }
                    }
                    catch (Exception ex)
                    {
                        failures.Add(entry.Relative + ": " + ex.Message);
                    }
                }

                if (actions.Count == 0)
                {
                    message = "rollback conflicts " + failures.Count + "; no safe files could be restored; snapshot kept";
                    return 0;
                }

                int restored = 0;
                bool restoreFailed = false;
                var compensation = new List<(string Path, byte[]? Content, bool Directory, bool Existed)>();
                foreach (var action in actions)
                {
                    if (action.Skip)
                        continue;
                    try
                    {
                        string destination = ResolveManifestPath(action.Entry.Relative);
                        if (!string.Equals(destination, action.Destination, StringComparison.OrdinalIgnoreCase))
                            throw new IOException("the target path changed during rollback");

                        if (action.Entry.IsDirectory)
                        {
                            if (Directory.Exists(destination))
                            {
                                compensation.Add((destination, null, true, true));
                                Directory.Delete(destination, false);
                            }
                            continue;
                        }

                        if (!File.Exists(destination))
                        {
                            if (!action.Entry.Existed || !IsDeletedState(action.Entry.AfterHash))
                                throw new IOException("the target file disappeared during rollback");
                            compensation.Add((destination, null, false, false));
                            AtomicFile.WriteAllBytes(destination, action.Original!);
                            restored++;
                            continue;
                        }
                        string currentHash = HashFile(destination);
                        string expectedAfterHash = ExpectedAfterHash(action.Entry.AfterHash);
                        if (!IsHash(expectedAfterHash) || !CryptographicOperations.FixedTimeEquals(
                                Convert.FromHexString(currentHash), Convert.FromHexString(expectedAfterHash)))
                            throw new IOException("the target file changed during rollback");

                        var currentContent = File.ReadAllBytes(destination);
                        compensation.Add((destination, currentContent, false, true));
                        if (action.Entry.Existed)
                            AtomicFile.WriteAllBytes(destination, action.Original!);
                        else
                            File.Delete(destination);
                        restored++;
                    }
                    catch (Exception ex)
                    {
                        failures.Add(action.Entry.Relative + ": " + ex.Message);
                        restoreFailed = true;
                        break;
                    }
                }

                if (restoreFailed)
                {
                    for (int i = compensation.Count - 1; i >= 0; i--)
                    {
                        var item = compensation[i];
                        try
                        {
                            if (item.Directory)
                            {
                                if (item.Existed)
                                    Directory.CreateDirectory(item.Path);
                                else if (Directory.Exists(item.Path))
                                    Directory.Delete(item.Path, false);
                            }
                            else if (item.Existed)
                            {
                                AtomicFile.WriteAllBytes(item.Path, item.Content!);
                            }
                            else if (File.Exists(item.Path))
                            {
                                File.Delete(item.Path);
                            }
                        }
                        catch (Exception ex)
                        {
                            failures.Add(item.Path + " compensation: " + ex.Message);
                        }
                    }
                    message = failures.Count == 1
                        ? "rollback failed; original workspace state restored; snapshot kept"
                        : "rollback failed; compensation errors " + (failures.Count - 1) + "; snapshot kept";
                    return 0;
                }

                if (failures.Count == 0)
                {
                    long groupSize = CalculateDirectorySize(group);
                    Directory.Delete(group, true);
                    _storeSize = Math.Max(0, _storeSize - groupSize);
                }
                else
                {
                    message = "restored " + restored + "; conflicts " + failures.Count + "; unresolved snapshots retained for another rollback attempt";
                    return restored;
                }
                message = "restored " + restored + "; shell and external side effects are not included";
                return restored;
            }
        }
        catch (Exception ex)
        {
            message = ex.Message;
        }

        return 0;
    }

    private static bool IsDeletedState(string value)
    {
        return value.StartsWith(DeletedState + ":", StringComparison.Ordinal);
    }

    private static string ExpectedAfterHash(string value)
    {
        return IsDeletedState(value) ? value[(DeletedState.Length + 1)..] : value;
    }

    private static bool IsHash(string value)
    {
        return value.Length == 64 && value.All(Uri.IsHexDigit);
    }

    private List<SnapshotEntry> CollectMissingDirectories(string parentDirectory)
    {
        var missing = new List<SnapshotEntry>();
        var current = Path.GetFullPath(parentDirectory);
        while (IsInsideRoot(current) && !string.Equals(current, _root, StringComparison.OrdinalIgnoreCase))
        {
            current = Sandbox.Resolve(_root, current);
            if (Directory.Exists(current))
                break;
            var relative = Sandbox.Relative(_root, current);
            if (IsSafeRelative(relative) && !_captured.Contains(relative) &&
                missing.All(entry => !entry.Relative.Equals(relative, StringComparison.OrdinalIgnoreCase)))
                missing.Add(new SnapshotEntry { IsDirectory = true, Relative = relative });
            current = Path.GetDirectoryName(current) ?? _root;
        }
        missing.Reverse();
        return missing;
    }

    private IEnumerable<string> EnumerateGroupsNewestFirst()
    {
        return Directory.EnumerateDirectories(_store)
            .Where(path => (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
            .OrderByDescending(Path.GetFileName, StringComparer.Ordinal);
    }

    private bool IsInsideRoot(string path)
    {
        var relative = Path.GetRelativePath(_root, path);
        return relative == "." ||
               (!Path.IsPathRooted(relative) && relative != ".." &&
                !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal));
    }

    private string ResolveManifestPath(string relative)
    {
        var destination = Sandbox.Resolve(_root, relative);
        var destinationRelative = Sandbox.Relative(_root, destination);
        if (!destinationRelative.Equals(relative.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("snapshot destination changed during validation");
        return destination;
    }

    private void SaveManifest()
    {
        if (_group == null)
            throw new InvalidOperationException("snapshot group is not active");
        string directory = Path.Combine(_store, _group);
        EnsureInside(_store, directory);
        Directory.CreateDirectory(directory);
        EnsureStorePath(directory);
        string manifestPath = Path.Combine(directory, "manifest.json");
        long previousLength = File.Exists(manifestPath) ? new FileInfo(manifestPath).Length : 0;
        var manifestBytes = System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(_entries, JsonOptions));
        AtomicFile.WriteAllBytes(manifestPath, DataProtection.Protect(manifestBytes, "snapshot-manifest"));
        _storeSize += new FileInfo(manifestPath).Length - previousLength;
        StoreSizes[_store] = _storeSize;
    }

    private string GetSnapshotFilePath(string group, string relative)
    {
        if (!IsSafeRelative(relative) || string.IsNullOrWhiteSpace(group) || Path.GetFileName(group) != group)
            throw new InvalidDataException("invalid snapshot path");
        string groupRoot = Path.GetFullPath(Path.Combine(_store, group));
        string target = Path.GetFullPath(Path.Combine(groupRoot, "files", relative.Replace('/', Path.DirectorySeparatorChar)));
        EnsureInside(groupRoot, target);
        EnsureStorePath(Path.GetDirectoryName(target)!);
        return target;
    }

    private static void EnsureStorePath(string path)
    {
        string full = Path.GetFullPath(path);
        EnsureInside(StoreRoot, full);
        string current = StoreRoot;
        foreach (var segment in Path.GetRelativePath(StoreRoot, full).Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if (!File.Exists(current) && !Directory.Exists(current))
                continue;
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("snapshot path contains a reparse point");
        }
    }

    private static bool IsSafeRelative(string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative))
            return false;
        var normalized = relative.Replace('\\', '/');
        return normalized.Split('/').All(part => part.Length > 0 && part != "." && part != "..") &&
               !normalized.Contains(':');
    }

    private static void EnsureInside(string root, string target)
    {
        var relative = Path.GetRelativePath(root, target);
        if (relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) || Path.IsPathRooted(relative))
            throw new InvalidDataException("snapshot path is outside its store");
    }

    private static void MigrateLegacyStore(string store)
    {
        if (!Directory.Exists(store))
            return;
        EnsureStorePath(store);

        string marker = Path.Combine(store, ".dpapi-v1");
        if (File.Exists(marker))
            return;

        bool complete = true;
        foreach (var group in Directory.EnumerateDirectories(store))
        {
            try
            {
                if ((File.GetAttributes(group) & FileAttributes.ReparsePoint) != 0)
                    continue;
                string manifest = Path.Combine(group, "manifest.json");
                if (File.Exists(manifest))
                    complete &= MigrateStoredFile(manifest, "snapshot-manifest", 2_000_000);

                string files = Path.Combine(group, "files");
                if (!Directory.Exists(files))
                    continue;
                foreach (var file in EnumerateFilesWithoutReparse(files))
                    complete &= MigrateStoredFile(file, "snapshot-file", MaxStoreBytes);
            }
            catch (Exception ex)
            {
                complete = false;
                System.Diagnostics.Trace.TraceWarning("Snapshot encryption migration failed: {0}", ex.Message);
            }
        }

        if (complete)
        {
            EnsureStorePath(store);
            AtomicFile.WriteAllBytes(marker, Encoding.ASCII.GetBytes("1"));
        }
    }

    private static bool MigrateStoredFile(string path, string purpose, long maxBytes)
    {
        try
        {
            EnsureStorePath(path);
            byte[] clear;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.Length > maxBytes + 65536 || stream.Length > int.MaxValue)
                    throw new InvalidDataException("legacy snapshot item exceeds the migration limit");

                byte[] header = new byte[ProtectionHeader.Length];
                int headerLength = stream.Read(header, 0, header.Length);
                if (headerLength == header.Length && header.AsSpan().SequenceEqual(ProtectionHeader))
                    return true;

                stream.Position = 0;
                clear = new byte[checked((int)stream.Length)];
                stream.ReadExactly(clear);
            }
            try
            {
                AtomicFile.WriteAllBytes(path, DataProtection.Protect(clear, purpose));
                return true;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(clear);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning("Snapshot item migration failed for {0}: {1}", path, ex.Message);
            return false;
        }
    }

    private static long CalculateDirectorySize(string root)
    {
        if (!Directory.Exists(root))
            return 0;
        long total = 0;
        foreach (var file in EnumerateFilesWithoutReparse(root))
        {
            try
            {
                total += new FileInfo(file).Length;
            }
            catch (FileNotFoundException)
            {
            }
        }
        return total;
    }

    private static IEnumerable<string> EnumerateFilesWithoutReparse(string root)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
            {
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    continue;
                if ((attributes & FileAttributes.Directory) != 0)
                    pending.Push(entry);
                else
                    yield return entry;
            }
        }
    }

    private static void WriteSnapshot(string path, byte[] bytes)
    {
        AtomicFile.WriteAllBytes(path, DataProtection.Protect(bytes, "snapshot-file"));
    }

    private static string HashFile(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private void Prune()
    {
        if (!Directory.Exists(_store))
            return;
        var groups = EnumerateGroupsNewestFirst().ToList();
        var currentGroup = _group == null ? null : Path.Combine(_store, _group);
        var cutoff = DateTime.UtcNow - Retention;
        var removable = groups.Where(path => GetGroupTimestamp(path) < cutoff &&
                !string.Equals(path, currentGroup, StringComparison.OrdinalIgnoreCase))
            .Concat(groups.Skip(MaxGroups).Where(path =>
                !string.Equals(path, currentGroup, StringComparison.OrdinalIgnoreCase)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var group in removable)
        {
            long size = CalculateDirectorySize(group);
            Directory.Delete(group, true);
            _storeSize = Math.Max(0, _storeSize - size);
        }

        if (_storeSize <= MaxStoreBytes)
            return;
        foreach (var group in groups.Except(removable, StringComparer.OrdinalIgnoreCase).Reverse())
        {
            if (string.Equals(group, currentGroup, StringComparison.OrdinalIgnoreCase))
                continue;
            long size = CalculateDirectorySize(group);
            Directory.Delete(group, true);
            _storeSize = Math.Max(0, _storeSize - size);
            if (_storeSize <= MaxStoreBytes)
                break;
        }
    }


    private static DateTime GetGroupTimestamp(string group)
    {
        string manifest = Path.Combine(group, "manifest.json");
        return File.Exists(manifest) ? File.GetLastWriteTimeUtc(manifest) : Directory.GetLastWriteTimeUtc(group);
    }


}

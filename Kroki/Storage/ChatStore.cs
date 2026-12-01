using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Security.Cryptography;
using Kroki.Core;

namespace Kroki.Storage;

public sealed class ChatTurn
{
    public DateTime Date { get; set; } = DateTime.UtcNow;
    public string Prompt { get; set; } = "";
    public bool HasImage { get; set; }
    public VisualPlan? Plan { get; set; }
}

public sealed class ChatSession
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public string Title { get; set; } = "";
    public string Workshop { get; set; } = "";
    public string Lang { get; set; } = "ru";
    public List<ChatTurn> Turns { get; set; } = new();

    [JsonIgnore]
    public string Name
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Title))
                return Title;
            var first = Turns.FirstOrDefault(turn => !string.IsNullOrWhiteSpace(turn.Prompt));
            return first == null ? "" : FirstLine(first.Prompt);
        }
    }

    private static string FirstLine(string value)
    {
        string text = value.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return text.Length <= 90 ? text : text[..90];
    }
}

public static class ChatStore
{
    private sealed class JournalEntry
    {
        public ChatSession? Chat { get; set; }
        public string? DeletedId { get; set; }
        public bool ClearAll { get; set; }
        public bool IsDelta { get; set; }
        public int TurnStart { get; set; }
        public List<ChatTurn> Turns { get; set; } = new();
    }

    private const int MaxChats = 60;
    private const int MaxTurns = 40;
    private const long MaxFileBytes = 24L * 1024 * 1024;
    private const long MaxJournalBytes = 4L * 1024 * 1024;
    private static readonly string FilePath = Path.Combine(SettingsStore.Directory, "chats.json");
    private static readonly string JournalPath = Path.Combine(SettingsStore.Directory, "chats.log");
    private static readonly string LegacyPath = Path.Combine(SettingsStore.Directory, "history.json");
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = false };
    private static readonly object Sync = new();
    private static List<ChatSession>? _cache;

    public static List<ChatSession> Load()
    {
        lock (Sync)
        {
            try
            {
                if (_cache != null)
                    return CloneChats(_cache);
                ProtectLegacyBackup();
                MigrateLegacy();
                _cache = LoadCombinedCore();
                return CloneChats(_cache);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceError("Chats load failed: {0}", ex);
                return new List<ChatSession>();
            }
        }
    }

    public static bool Save(ChatSession chat)
    {
        lock (Sync)
        {
            try
            {
                chat.UpdatedAt = DateTime.UtcNow;
                NormalizeChat(chat);
                var cache = EnsureCache();
                AppendJournal(CreateSaveEntry(chat, cache));
                UpsertCache(cache, chat);
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceError("Chats save failed: {0}", ex);
                return false;
            }
        }
    }

    public static bool Delete(string id)
    {
        lock (Sync)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(id))
                    return false;
                var cache = EnsureCache();
                AppendJournal(new JournalEntry { DeletedId = id });
                cache.RemoveAll(item => item.Id == id);
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceError("Chats delete failed: {0}", ex);
                return false;
            }
        }
    }

    public static bool Clear()
    {
        lock (Sync)
        {
            try
            {
                AppendJournal(new JournalEntry { ClearAll = true });
                EnsureCache().Clear();
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceError("Chats clear failed: {0}", ex);
                return false;
            }
        }
    }

    private static List<ChatSession> LoadCombinedCore()
    {
        var chats = LoadCore();
        ApplyJournal(chats);
        chats = chats
            .OrderByDescending(chat => chat.UpdatedAt)
            .Take(MaxChats)
            .ToList();
        return chats;
    }

    private static List<ChatSession> EnsureCache()
    {
        if (_cache == null)
        {
            ProtectLegacyBackup();
            MigrateLegacy();
            _cache = LoadCombinedCore();
        }
        return _cache;
    }

    private static List<ChatSession> CloneChats(IEnumerable<ChatSession> chats)
    {
        return chats.Select(CloneChat).ToList();
    }

    private static void UpsertCache(List<ChatSession> cache, ChatSession chat)
    {
        var copy = CloneChat(chat);
        cache.RemoveAll(item => item.Id == copy.Id);
        cache.Insert(0, copy);
        if (cache.Count > MaxChats)
            cache.RemoveRange(MaxChats, cache.Count - MaxChats);
    }

    private static JournalEntry CreateSaveEntry(ChatSession chat, List<ChatSession> cache)
    {
        var previous = cache.FirstOrDefault(item => item.Id == chat.Id);
        if (previous == null)
            return new JournalEntry { Chat = CloneChat(chat) };

        int common = 0;
        int shared = Math.Min(previous.Turns.Count, chat.Turns.Count);
        while (common < shared)
        {
            byte[] oldTurn = JsonSerializer.SerializeToUtf8Bytes(previous.Turns[common], Options);
            byte[] newTurn = JsonSerializer.SerializeToUtf8Bytes(chat.Turns[common], Options);
            if (!oldTurn.AsSpan().SequenceEqual(newTurn))
                break;
            common++;
        }

        var metadata = new ChatSession
        {
            Id = chat.Id,
            CreatedAt = chat.CreatedAt,
            UpdatedAt = chat.UpdatedAt,
            Title = chat.Title,
            Workshop = chat.Workshop,
            Lang = chat.Lang,
            Turns = new List<ChatTurn>()
        };
        return new JournalEntry
        {
            Chat = metadata,
            IsDelta = true,
            TurnStart = common,
            Turns = chat.Turns.Skip(common).Select(turn => JsonSerializer.Deserialize<ChatTurn>(
                JsonSerializer.SerializeToUtf8Bytes(turn, Options), Options)!).ToList()
        };
    }

    private static ChatSession CloneChat(ChatSession chat)
    {
        return JsonSerializer.Deserialize<ChatSession>(JsonSerializer.SerializeToUtf8Bytes(chat, Options), Options)
            ?? throw new InvalidDataException("chat could not be copied for storage");
    }

    private static void AppendJournal(JournalEntry entry)
    {
        string json = JsonSerializer.Serialize(entry, Options);
        byte[] clear = new UTF8Encoding(false).GetBytes(json);
        if (clear.LongLength > MaxFileBytes)
            throw new InvalidDataException("the latest chat exceeds the storage limit");
        byte[] protectedRecord = DataProtection.Protect(clear, "chat-journal");
        if (protectedRecord.LongLength > MaxFileBytes)
            throw new InvalidDataException("the encrypted chat exceeds the storage limit");
        Directory.CreateDirectory(SettingsStore.Directory);
        using (var stream = new FileStream(JournalPath, FileMode.Append, FileAccess.Write, FileShare.Read,
                   65536, FileOptions.WriteThrough))
        {
            Span<byte> length = stackalloc byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(length, protectedRecord.Length);
            stream.Write(length);
            stream.Write(protectedRecord);
            stream.Flush(true);
        }

        if (new FileInfo(JournalPath).Length > MaxJournalBytes)
        {
            var chats = LoadCore();
            ApplyJournal(chats);
            SaveCoreAdaptive(chats.OrderByDescending(item => item.UpdatedAt).Take(MaxChats).ToList());
            ClearJournal();
        }
    }

    private static void ApplyJournal(List<ChatSession> chats)
    {
        if (!File.Exists(JournalPath))
            return;

        long validLength = 0;
        long invalidStart = -1;
        using (var stream = new FileStream(JournalPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
        {
            Span<byte> lengthBytes = stackalloc byte[4];
            while (stream.Position < stream.Length)
            {
                long recordStart = stream.Position;
                try
                {
                    stream.ReadExactly(lengthBytes);
                }
                catch (EndOfStreamException)
                {
                    invalidStart = recordStart;
                    break;
                }

                int length = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(lengthBytes);
                if (length <= 0 || length > MaxFileBytes || stream.Length - stream.Position < length)
                {
                    invalidStart = recordStart;
                    break;
                }

                byte[] protectedRecord = new byte[length];
                stream.ReadExactly(protectedRecord);
                try
                {
                    byte[] clear = DataProtection.Unprotect(protectedRecord, "chat-journal");
                    string json = new UTF8Encoding(false, true).GetString(clear);
                    var entry = JsonSerializer.Deserialize<JournalEntry>(json, Options);
                    if (entry == null || (!entry.ClearAll && string.IsNullOrWhiteSpace(entry.DeletedId) &&
                        (entry.Chat == null || string.IsNullOrWhiteSpace(entry.Chat.Id))))
                        throw new InvalidDataException("chat journal record is invalid");
                    if (entry.ClearAll)
                    {
                        chats.Clear();
                    }
                    else if (!string.IsNullOrWhiteSpace(entry.DeletedId))
                    {
                        chats.RemoveAll(item => item.Id == entry.DeletedId);
                    }
                    else if (entry.IsDelta)
                    {
                        var metadata = entry.Chat!;
                        NormalizeChat(metadata);
                        var existing = chats.FirstOrDefault(item => item.Id == metadata.Id);
                        if (existing == null)
                        {
                            existing = metadata;
                            chats.Insert(0, existing);
                        }
                        else
                        {
                            existing.CreatedAt = metadata.CreatedAt;
                            existing.UpdatedAt = metadata.UpdatedAt;
                            existing.Title = metadata.Title;
                            existing.Workshop = metadata.Workshop;
                            existing.Lang = metadata.Lang;
                        }
                        existing.Turns ??= new List<ChatTurn>();
                        int turnStart = Math.Clamp(entry.TurnStart, 0, existing.Turns.Count);
                        if (turnStart < existing.Turns.Count)
                            existing.Turns.RemoveRange(turnStart, existing.Turns.Count - turnStart);
                        existing.Turns.AddRange(entry.Turns ?? new List<ChatTurn>());
                        if (existing.Turns.Count > MaxTurns)
                            existing.Turns = existing.Turns.Skip(existing.Turns.Count - MaxTurns).ToList();
                        chats.RemoveAll(item => item.Id == existing.Id);
                        chats.Insert(0, existing);
                    }
                    else
                    {
                        NormalizeChat(entry.Chat!);
                        chats.RemoveAll(item => item.Id == entry.Chat!.Id);
                        chats.Insert(0, entry.Chat!);
                    }
                    validLength = stream.Position;
                }
                catch (Exception ex) when (ex is CryptographicException or JsonException or DecoderFallbackException or InvalidDataException)
                {
                    System.Diagnostics.Trace.TraceWarning("Chat journal record ignored: {0}", ex.Message);
                    invalidStart = recordStart;
                    break;
                }
            }
        }

        if (invalidStart < 0)
            return;

        string quarantine = JournalPath + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff");
        string temporary = JournalPath + ".repair-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var source = new FileStream(JournalPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            using (var tail = new FileStream(quarantine, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.WriteThrough))
            {
                source.Position = invalidStart;
                source.CopyTo(tail);
                tail.Flush(true);
            }

            using (var source = new FileStream(JournalPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            using (var valid = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.WriteThrough))
            {
                byte[] buffer = new byte[65536];
                long remaining = validLength;
                while (remaining > 0)
                {
                    int read = source.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                    if (read == 0)
                        throw new EndOfStreamException("chat journal changed during repair");
                    valid.Write(buffer, 0, read);
                    remaining -= read;
                }
                valid.Flush(true);
            }

            File.Move(temporary, JournalPath, true);
            System.Diagnostics.Trace.TraceWarning("Corrupt chat journal tail preserved at {0}; valid records retained.", quarantine);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
            catch (IOException)
            {
            }
            System.Diagnostics.Trace.TraceError("Chat journal repair failed: {0}", ex.Message);
        }
    }

    private static void ClearJournal()
    {
        try
        {
            if (File.Exists(JournalPath))
                File.Delete(JournalPath);
        }
        catch (IOException ex)
        {
            System.Diagnostics.Trace.TraceWarning("Chat journal cleanup failed: {0}", ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            System.Diagnostics.Trace.TraceWarning("Chat journal cleanup failed: {0}", ex.Message);
        }
    }

    private static List<ChatSession> LoadCore()
    {
        string json;
        bool storageProtected = false;
        try
        {
            byte[] stored;
            bool oversized;
            using (var stream = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                oversized = stream.Length > MaxFileBytes + 65536;
                if (oversized)
                {
                    stored = Array.Empty<byte>();
                }
                else
                {
                    stored = new byte[checked((int)stream.Length)];
                    stream.ReadExactly(stored);
                }
            }
            if (oversized)
            {
                Quarantine("oversized");
                return new List<ChatSession>();
            }
            storageProtected = DataProtection.IsProtected(stored);
            var clear = DataProtection.Unprotect(stored, "chats");
            if (clear.LongLength > MaxFileBytes)
            {
                Quarantine("oversized");
                return new List<ChatSession>();
            }
            json = new UTF8Encoding(false, true).GetString(clear);
        }
        catch (FileNotFoundException)
        {
            return new List<ChatSession>();
        }
        catch (DirectoryNotFoundException)
        {
            return new List<ChatSession>();
        }
        catch (JsonException ex)
        {
            System.Diagnostics.Trace.TraceError("Chats JSON is corrupted: {0}", ex);
            Quarantine("corrupt");
            return new List<ChatSession>();
        }
        catch (DecoderFallbackException ex)
        {
            System.Diagnostics.Trace.TraceError("Chats encoding is corrupted: {0}", ex);
            Quarantine("encoding");
            return new List<ChatSession>();
        }
        catch (Exception ex) when (ex is CryptographicException or System.ComponentModel.Win32Exception)
        {
            System.Diagnostics.Trace.TraceError("Chats data protection failed: {0}", ex);
            Quarantine("protection");
            return new List<ChatSession>();
        }

        List<ChatSession> source;
        try
        {
            source = JsonSerializer.Deserialize<List<ChatSession>>(json, Options) ?? new List<ChatSession>();
        }
        catch (JsonException ex)
        {
            System.Diagnostics.Trace.TraceError("Chats JSON is corrupted: {0}", ex);
            Quarantine("corrupt");
            return new List<ChatSession>();
        }

        var fresh = source
            .Where(chat => chat != null && chat.UpdatedAt != default)
            .OrderByDescending(chat => chat.UpdatedAt)
            .Take(MaxChats)
            .ToList();

        bool needsSave = !storageProtected || fresh.Count != source.Count;
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var chat in fresh)
        {
            if (string.IsNullOrWhiteSpace(chat.Id) || chat.Id.Length > 64 || !seenIds.Add(chat.Id))
            {
                chat.Id = Guid.NewGuid().ToString("N");
                seenIds.Add(chat.Id);
                needsSave = true;
            }

            int before = ChatSize(chat);
            NormalizeChat(chat);
            needsSave |= ChatSize(chat) != before;
        }

        if (needsSave)
            SaveCore(fresh);

        return fresh;
    }

    private static void NormalizeChat(ChatSession chat)
    {
        chat.Title = Limit(chat.Title, 200);
        chat.Workshop = Limit(chat.Workshop, 2048);
        chat.Lang = chat.Lang == "en" ? "en" : "ru";
        if (chat.CreatedAt == default)
            chat.CreatedAt = DateTime.UtcNow;
        if (chat.UpdatedAt == default)
            chat.UpdatedAt = chat.CreatedAt;
        chat.Turns ??= new List<ChatTurn>();
        if (chat.Turns.Count > MaxTurns)
            chat.Turns = chat.Turns.Skip(chat.Turns.Count - MaxTurns).ToList();
        foreach (var turn in chat.Turns)
        {
            if (turn == null)
                continue;
            turn.Prompt = Limit(turn.Prompt, 12000);
            if (turn.Date == default)
                turn.Date = chat.UpdatedAt;
            if (turn.Plan?.Source is { Length: > 8000 })
                turn.Plan.Source = turn.Plan.Source[..8000];
        }
        chat.Turns.RemoveAll(turn => turn == null);
    }

    private static int ChatSize(ChatSession chat)
    {
        return (chat.Title?.Length ?? 0) + (chat.Workshop?.Length ?? 0) +
               (chat.Turns?.Sum(turn => (turn.Prompt?.Length ?? 0) + (turn.Plan?.Source?.Length ?? 0)) ?? 0);
    }

    private static void SaveCoreAdaptive(List<ChatSession> chats)
    {
        string json = JsonSerializer.Serialize(chats, Options);
        if (Encoding.UTF8.GetByteCount(json) <= MaxFileBytes)
        {
            Write(json);
            return;
        }

        var sources = chats.SelectMany(chat => chat.Turns)
            .Where(turn => turn.Plan != null && !string.IsNullOrEmpty(turn.Plan.Source))
            .ToList();
        for (int i = 1; i < sources.Count; i++)
            sources[i].Plan!.Source = "";

        json = JsonSerializer.Serialize(chats, Options);
        if (Encoding.UTF8.GetByteCount(json) <= MaxFileBytes)
        {
            Write(json);
            return;
        }

        int low = 1;
        int high = chats.Count - 1;
        string bestJson = JsonSerializer.Serialize(chats.Take(1).ToList(), Options);
        if (Encoding.UTF8.GetByteCount(bestJson) > MaxFileBytes)
            throw new InvalidDataException("the latest chat exceeds the storage limit");

        while (low <= high)
        {
            int middle = low + (high - low) / 2;
            var candidate = chats.Take(middle).ToList();
            string candidateJson = JsonSerializer.Serialize(candidate, Options);
            if (Encoding.UTF8.GetByteCount(candidateJson) <= MaxFileBytes)
            {
                bestJson = candidateJson;
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        Write(bestJson);
    }

    private static void SaveCore(List<ChatSession> chats)
    {
        string json = JsonSerializer.Serialize(chats, Options);
        if (Encoding.UTF8.GetByteCount(json) > MaxFileBytes)
            throw new InvalidDataException("chats exceed the storage limit");
        Write(json);
    }

    private static void Write(string json)
    {
        Directory.CreateDirectory(SettingsStore.Directory);
        AtomicFile.WriteAllBytes(FilePath, DataProtection.Protect(new UTF8Encoding(false).GetBytes(json), "chats"));
    }

    private static void Quarantine(string reason)
    {
        string backup = FilePath + "." + reason + "-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff");
        var info = new FileInfo(FilePath);
        if (info.Length > MaxFileBytes + 65536 || info.Length > int.MaxValue)
        {
            File.Move(FilePath, backup, false);
            return;
        }

        byte[] stored = File.ReadAllBytes(FilePath);
        byte[] protectedBackup = DataProtection.IsProtected(stored)
            ? stored
            : DataProtection.Protect(stored, "chats-quarantine");
        AtomicFile.WriteAllBytes(backup, protectedBackup);
        if (!ReferenceEquals(stored, protectedBackup))
            CryptographicOperations.ZeroMemory(stored);
        File.Delete(FilePath);
    }

    private static void ProtectLegacyBackup()
    {
        string backup = LegacyPath + ".migrated";
        if (!File.Exists(backup))
            return;
        try
        {
            byte[] stored;
            using (var stream = new FileStream(backup, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.Length > MaxFileBytes || stream.Length > int.MaxValue)
                    return;
                stored = new byte[checked((int)stream.Length)];
                stream.ReadExactly(stored);
            }
            if (DataProtection.IsProtected(stored))
                return;
            try
            {
                AtomicFile.WriteAllBytes(backup, DataProtection.Protect(stored, "legacy-history"));
            }
            finally
            {
                CryptographicOperations.ZeroMemory(stored);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning("Legacy history backup protection failed: {0}", ex.Message);
        }
    }

    private static void MigrateLegacy()
    {
        if (File.Exists(FilePath) || !File.Exists(LegacyPath))
            return;
        try
        {
            using var stream = new FileStream(LegacyPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length > MaxFileBytes)
                return;
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true), true);
            var entries = JsonSerializer.Deserialize<List<LegacyEntry>>(reader.ReadToEnd(), Options);
            if (entries == null || entries.Count == 0)
            {
                File.Delete(LegacyPath);
                return;
            }

            var chats = entries
                .Where(entry => entry != null)
                .OrderBy(entry => entry.Date)
                .Select(entry => new ChatSession
                {
                    CreatedAt = entry.Date == default ? DateTime.UtcNow : entry.Date,
                    UpdatedAt = entry.Date == default ? DateTime.UtcNow : entry.Date,
                    Title = Limit(entry.Title, 200),
                    Workshop = Limit(entry.Workshop, 2048),
                    Lang = entry.Lang == "en" ? "en" : "ru",
                    Turns =
                    {
                        new ChatTurn
                        {
                            Date = entry.Date == default ? DateTime.UtcNow : entry.Date,
                            Prompt = Limit(entry.Prompt, 12000),
                            Plan = entry.Plan
                        }
                    }
                })
                .ToList();
            SaveCore(chats);
            File.Delete(LegacyPath);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError("Legacy history migration failed: {0}", ex);
        }
    }

    private static string Limit(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value))
            return "";
        return value.Length <= maxLength ? value : value[..maxLength];
    }

    private sealed class LegacyEntry
    {
        public string Id { get; set; } = "";
        public DateTime Date { get; set; }
        public string Prompt { get; set; } = "";
        public string Title { get; set; } = "";
        public string Workshop { get; set; } = "";
        public string Lang { get; set; } = "ru";
        public VisualPlan? Plan { get; set; }
    }
}

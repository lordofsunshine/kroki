using System.IO;
using System.Text.Json;

namespace Kroki.Storage;

public sealed class AppSettings
{
    public string Provider { get; set; } = "gemini";
    public string BaseUrl { get; set; } = "https://generativelanguage.googleapis.com/v1beta/openai/";
    public string Model { get; set; } = "gemini-3.5-flash";
    public int SchemaVersion { get; set; }
    public string Lang { get; set; } = "en";
    public bool Sound { get; set; } = true;
    public bool AutoAccept { get; set; }
    public double FeedSpeed { get; set; } = 1;
    public bool Xray { get; set; }
    public Dictionary<string, int> Uses { get; set; } = new();
    public bool ToolsSupported { get; set; } = true;
    public bool Onboarded { get; set; }
    public bool TourDone { get; set; }
    public bool MinimalUi { get; set; }
    public string UpdateDismissed { get; set; } = "";
    public string LastWorkshop { get; set; } = "";
    public double BudgetRub { get; set; } = 300;
    public double SpentRub { get; set; }
    public string SpendDate { get; set; } = "";
    public double WindowWidth { get; set; }
    public double WindowHeight { get; set; }
}

public static class SettingsStore
{
    private static readonly string Dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kroki");
    private static readonly string LegacyDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Kroki");
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private static readonly object Sync = new();
    private static bool _loadBlocked;
    private static bool _migrationChecked;

    public static string Directory => Dir;
    public static string FilePath => Path.Combine(Dir, "settings.json");

    public static AppSettings Load()
    {
        lock (Sync)
        {
            EnsureLocalStorage();
            _loadBlocked = false;
            string json;
            try
            {
                using var stream = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (stream.Length > 1_000_000)
                    throw new JsonException("settings file exceeds the size limit");
                using var reader = new StreamReader(stream, new System.Text.UTF8Encoding(false, true), true);
                json = reader.ReadToEnd();
            }
            catch (FileNotFoundException)
            {
                return new AppSettings();
            }
            catch (DirectoryNotFoundException)
            {
                return new AppSettings();
            }
            catch (JsonException ex)
            {
                System.Diagnostics.Trace.TraceError("Settings JSON is corrupted: {0}", ex);
                PreserveCorruptedSettings();
                return Normalize(new AppSettings());
            }
            catch (Exception ex)
            {
                _loadBlocked = true;
                System.Diagnostics.Trace.TraceError("Settings load failed; saving defaults is disabled until settings are explicitly reconfigured: {0}", ex);
                return Normalize(new AppSettings());
            }

            try
            {
                var settings = JsonSerializer.Deserialize<AppSettings>(json, Options);
                return settings == null
                    ? throw new JsonException("settings file contains no object")
                    : Normalize(settings);
            }
            catch (JsonException ex)
            {
                System.Diagnostics.Trace.TraceError("Settings JSON is corrupted: {0}", ex);
                PreserveCorruptedSettings();
                return Normalize(new AppSettings());
            }
        }
    }

    private static void EnsureLocalStorage()
    {
        if (_migrationChecked)
            return;
        _migrationChecked = true;
        try
        {
            System.IO.Directory.CreateDirectory(Dir);
            if (!System.IO.Directory.Exists(LegacyDir) ||
                string.Equals(Path.GetFullPath(LegacyDir), Path.GetFullPath(Dir), StringComparison.OrdinalIgnoreCase))
                return;

            foreach (string source in System.IO.Directory.EnumerateFiles(LegacyDir, "*", SearchOption.TopDirectoryOnly))
            {
                string name = Path.GetFileName(source);
                bool relevant = name.Equals("settings.json", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("chats.json", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("chats.log", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("history.json", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("kroki.log", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("settings.json.", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("chats.json.", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("chats.log.", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("history.json.", StringComparison.OrdinalIgnoreCase);
                if (!relevant)
                    continue;
                string destination = Path.Combine(Dir, name);
                if (File.Exists(destination))
                    continue;
                try
                {
                    var info = new FileInfo(source);
                    if (info.Length > 32L * 1024 * 1024)
                        continue;
                    File.Copy(source, destination, false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    System.Diagnostics.Trace.TraceWarning("Local storage migration skipped {0}: {1}", name, ex.Message);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning("Local application storage migration failed: {0}", ex.Message);
        }
    }

    private static void PreserveCorruptedSettings()
    {
        try
        {
            File.Move(FilePath, FilePath + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff"), false);
        }
        catch (Exception ex)
        {
            _loadBlocked = true;
            System.Diagnostics.Trace.TraceError("Could not preserve corrupted settings: {0}", ex);
        }
    }

    private static AppSettings Normalize(AppSettings settings)
    {
        settings.Provider = Limit(settings.Provider, 64).ToLowerInvariant();
        if (settings.Provider.Length == 0)
            settings.Provider = "gemini";
        settings.BaseUrl = Limit(settings.BaseUrl, 2048);
        settings.Model = Limit(settings.Model, 256);
        if (settings.SchemaVersion < 2 && settings.Provider == "gemini" &&
            settings.Model.Equals("gemini-3.5-flash-lite", StringComparison.OrdinalIgnoreCase))
            settings.Model = "gemini-3.5-flash";
        if (settings.SchemaVersion < 2)
            settings.SchemaVersion = 2;
        settings.Lang = settings.Lang is "ru" or "en" ? settings.Lang : "en";
        settings.FeedSpeed = double.IsFinite(settings.FeedSpeed) ? Math.Clamp(settings.FeedSpeed, 0.5, 2.0) : 1.0;
        settings.Uses ??= new Dictionary<string, int>();
        settings.Uses = settings.Uses
            .Where(pair => !string.IsNullOrWhiteSpace(pair.Key))
            .Select(pair => new KeyValuePair<string, int>(Limit(pair.Key, 96), Math.Clamp(pair.Value, 0, 1_000_000)))
            .Where(pair => pair.Key.Length > 0)
            .GroupBy(pair => pair.Key, StringComparer.Ordinal)
            .Take(256)
            .ToDictionary(group => group.Key, group => group.Last().Value, StringComparer.Ordinal);
        settings.BudgetRub = double.IsFinite(settings.BudgetRub) ? Math.Clamp(settings.BudgetRub, 0, 1_000_000_000) : 300;
        settings.SpentRub = double.IsFinite(settings.SpentRub) ? Math.Clamp(settings.SpentRub, 0, 1_000_000_000) : 0;
        settings.SpendDate = Limit(settings.SpendDate, 10);
        settings.LastWorkshop = Limit(settings.LastWorkshop, 4096);
        settings.UpdateDismissed = Limit(settings.UpdateDismissed, 32);
        settings.WindowWidth = double.IsFinite(settings.WindowWidth) ? Math.Clamp(settings.WindowWidth, 0, 10000) : 0;
        settings.WindowHeight = double.IsFinite(settings.WindowHeight) ? Math.Clamp(settings.WindowHeight, 0, 10000) : 0;
        return settings;
    }

    private static string Limit(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value))
            return "";
        return value.Length <= maxLength ? value : value[..maxLength];
    }

    public static bool Save(AppSettings settings)
    {
        lock (Sync)
        {
            if (_loadBlocked)
            {
                System.Diagnostics.Trace.TraceWarning("Settings save skipped because the previous settings file could not be read.");
                return false;
            }

            try
            {
                Normalize(settings);
                System.IO.Directory.CreateDirectory(Dir);
                AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(settings, Options));
                _loadBlocked = false;
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceError("Settings save failed: {0}", ex);
                return false;
            }
        }
    }
}

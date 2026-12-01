using System.IO;
using System.Windows;
using System.Windows.Threading;
using Kroki.Core;
using Kroki.Agent;
using Kroki.Ai;
using Kroki.Storage;
using Kroki.Ui;

namespace Kroki;

public partial class App : Application
{
    private static readonly object LogSync = new();
    private static readonly object SettingsSync = new();
    public static AppSettings Settings { get; private set; } = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Settings = SettingsStore.Load();
        bool firstRun = !Settings.Onboarded;
        if (firstRun)
            Settings.Lang = SystemLang();
        L.Lang = Settings.Lang;
        Tone.Enabled = Settings.Sound;

        DispatcherUnhandledException += (_, args) =>
        {
            Log(args.Exception);
            args.Handled = true;
            MessageBox.Show(
                L.T("Произошла непредвиденная ошибка. Подробности записаны в журнал. Приложение продолжит работу, если его состояние не повреждено.",
                    "An unexpected error occurred. Details were logged. The application will remain open if its state is still valid."),
                "KROKI",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log(args.Exception);
            args.SetObserved();
        };

        bool demo = e.Args.Contains("--demo");
        bool hasKey = SecureStore.HasKey(Settings.Provider, Settings.BaseUrl);
        bool keyRequired = ProviderPreset.Get(Settings.Provider).NeedsKey;
        if (!Settings.Onboarded || (keyRequired && !hasKey))
        {
            var setup = new SetupWindow(Settings);
            bool? result = setup.ShowDialog();
            if (result != true)
            {
                Shutdown();
                return;
            }
        }

        var window = new MainWindow
        {
            Demo = demo,
            LegendOnLoad = e.Args.Contains("--legend"),
            ForceTour = firstRun || e.Args.Contains("--tour")
        };
        MainWindow = window;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        window.Show();
        Exit += (_, _) => Notify.Stop();
        Notify.Start();
        if (e.Args.Contains("--vision"))
        {
            window.Dispatcher.BeginInvoke(new Action(() =>
            {
                window.OpenVision();
            }), DispatcherPriority.ApplicationIdle);
        }
    }

    private static string SystemLang()
    {
        string code = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        return code is "ru" or "be" or "uk" or "kk" or "ky" or "uz" or "tg" or "hy" or "az" ? "ru" : "en";
    }

    public static void SaveSettings()
    {
        SettingsStore.Save(CopySettings());
    }

    public static void EnsureSpendDate()
    {
        lock (SettingsSync)
            ResetSpendDateLocked();
    }

    public static (double Budget, double Spent) GetSpendSnapshot()
    {
        lock (SettingsSync)
        {
            ResetSpendDateLocked();
            return (Settings.BudgetRub, Settings.SpentRub);
        }
    }

    public static void AddSpend(double amount)
    {
        if (!double.IsFinite(amount) || amount <= 0)
            return;
        lock (SettingsSync)
        {
            ResetSpendDateLocked();
            Settings.SpentRub = Math.Clamp(Settings.SpentRub + amount, 0, 1_000_000_000);
        }
    }

    public static void SetBudget(double amount)
    {
        lock (SettingsSync)
            Settings.BudgetRub = double.IsFinite(amount) ? Math.Clamp(amount, 0, 1_000_000_000) : 300;
        SaveSettings();
    }

    private static void ResetSpendDateLocked()
    {
        var today = DateTime.Now.ToString("yyyy-MM-dd");
        if (Settings.SpendDate == today)
            return;
        Settings.SpendDate = today;
        Settings.SpentRub = 0;
    }

    public static void RecordUse(string key)
    {
        lock (SettingsSync)
        {
            Settings.Uses ??= new Dictionary<string, int>();
            Settings.Uses.TryGetValue(key, out int count);
            Settings.Uses[key] = count + 1;
        }

        SaveSettings();
    }

    private static AppSettings CopySettings()
    {
        lock (SettingsSync)
        {
            return new AppSettings
            {
                Provider = Settings.Provider,
                BaseUrl = Settings.BaseUrl,
                Model = Settings.Model,
                Lang = Settings.Lang,
                Sound = Settings.Sound,
                AutoAccept = Settings.AutoAccept,
                FeedSpeed = Settings.FeedSpeed,
                Xray = Settings.Xray,
                Uses = Settings.Uses?.ToDictionary(pair => pair.Key, pair => pair.Value) ?? new Dictionary<string, int>(),
                ToolsSupported = Settings.ToolsSupported,
                Onboarded = Settings.Onboarded,
                TourDone = Settings.TourDone,
                MinimalUi = Settings.MinimalUi,
                UpdateDismissed = Settings.UpdateDismissed,
                LastWorkshop = Settings.LastWorkshop,
                BudgetRub = Settings.BudgetRub,
                SpentRub = Settings.SpentRub,
                SpendDate = Settings.SpendDate,
                WindowWidth = Settings.WindowWidth,
                WindowHeight = Settings.WindowHeight
            };
        }
    }

    public static void Log(Exception ex)
    {
        lock (LogSync)
        {
            try
            {
                Directory.CreateDirectory(SettingsStore.Directory);
                string path = Path.Combine(SettingsStore.Directory, "kroki.log");
                if (File.Exists(path) && new FileInfo(path).Length > 5L * 1024 * 1024)
                    File.Move(path, path + ".1", true);
                File.AppendAllText(path,
                    DateTime.UtcNow.ToString("u") + Environment.NewLine + ex + Environment.NewLine,
                    new System.Text.UTF8Encoding(false));
            }
            catch (Exception logException)
            {
                System.Diagnostics.Trace.TraceError("Could not write KROKI log: {0}", logException);
            }
        }
    }
}

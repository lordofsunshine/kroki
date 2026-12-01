using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Microsoft.Win32;
using Kroki.Agent;
using Kroki.Ai;
using Kroki.Core;
using Kroki.Render;
using Kroki.Storage;
using Kroki.Ui;
using Path = System.Windows.Shapes.Path;

namespace Kroki;

public partial class MainWindow : Window
{
    private static readonly Brush Lime = new SolidColorBrush(Color.FromRgb(0xC9, 0xF5, 0x3B));
    private static readonly Brush Coral = new SolidColorBrush(Color.FromRgb(0xFF, 0x5C, 0x38));
    private static readonly Brush Ink = new SolidColorBrush(Color.FromRgb(0x24, 0x22, 0x1F));
    private static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(0x7C, 0x77, 0x6F));
    private static readonly Brush PaperCard = new SolidColorBrush(Color.FromRgb(0xFB, 0xF7, 0xF1));
    private static readonly Brush SoftLine = new SolidColorBrush(Color.FromRgb(0xE6, 0xDD, 0xD1));

    private readonly AppSettings _settings;
    private readonly OpenAiClient _client = new();
    private readonly Dictionary<ActionEvent, FeedPanel> _panels = new();
    private readonly List<FeedPanel> _panelOrder = new();
    private readonly List<ActionEvent> _events = new();
    private readonly List<ChatMessage> _conversation = new();

    private CancellationTokenSource? _cts;
    private bool _busy;
    private bool _clientConfigured;
    private string? _workshop;
    private bool _askMode = true;
    private VisualPlan? _answer;

    private TaskCompletionSource<bool>? _permissionTcs;
    private TaskCompletionSource<string>? _choiceTcs;
    private DispatcherTimer? _holdTimer;
    private bool _holding;
    private bool _holdMouseActive;
    private long _holdStartedAt;
    private double _holdProgress;
    private double _holdDuration = 1.2;
    private int _holdsRequired = 1;
    private int _holdsDone;

    private const int WmHotkey = 0x0312;
    private const uint ModAlt = 1;
    private const uint ModControl = 2;
    private HwndSource? _hotkeySource;

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    public bool Demo { get; set; }

    public bool LegendOnLoad { get; set; }

    public bool ForceTour { get; set; }

    public MainWindow()
    {
        InitializeComponent();
        _settings = App.Settings;
        Closed += (_, _) => _client.Dispose();
        L.Lang = string.IsNullOrWhiteSpace(_settings.Lang) ? "ru" : _settings.Lang;
        Tone.Enabled = _settings.Sound;
        _askMode = string.IsNullOrWhiteSpace(_settings.LastWorkshop);

        _settings.Uses ??= new Dictionary<string, int>();
        ResetDailySpend();
        ApplyClient();
        BuildDrawer();
        SetModeVisuals();
        BuildTracker();
        UpdateTexts();
        UpdateParams();
        Hint.Attach(Root, HintBubble, HintGlyph, HintText, LabelCanvas);
        ApplyUiLevel();

        Input.KeyDown += OnInputKeyDown;
        Input.PreviewKeyDown += OnInputPreviewKeyDown;
        Drawer.RenderTransform = new TranslateTransform(0, 20);
        SizeChanged += (_, _) => ApplyResponsiveLayout();

        foreach (var bar in new[] { Bar1, Bar2, Bar3 })
        {
            bar.RenderTransformOrigin = new Point(0.5, 1);
            bar.RenderTransform = new ScaleTransform(1, 1);
        }

        _holdTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(28) };
        _holdTimer.Tick += (_, _) => OnHoldTick();

        if (!string.IsNullOrWhiteSpace(_settings.LastWorkshop) && Directory.Exists(_settings.LastWorkshop))
        {
            try
            {
                string workspace = Sandbox.Root(_settings.LastWorkshop);
                if (IsAllowedWorkspace(workspace))
                    SetWorkshop(workspace, false);
                else
                    ClearWorkshopSelection();
            }
            catch (Exception ex)
            {
                App.Log(ex);
                ClearWorkshopSelection();
            }
        }
        else
        {
            ClearWorkshopSelection();
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var helper = new WindowInteropHelper(this);
        _hotkeySource = HwndSource.FromHwnd(helper.Handle);
        _hotkeySource?.AddHook(HotkeyHook);
        if (!RegisterHotKey(helper.Handle, 1, ModControl | ModAlt, 0x4B))
            App.Log(new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
    }

    private IntPtr HotkeyHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && wParam.ToInt32() == 1)
        {
            ShowFromHotkey();
            handled = true;
        }
        return IntPtr.Zero;
    }

    private void ShowFromHotkey()
    {
        if (!IsVisible)
            Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Input.Focus();
        Input.CaretIndex = Input.Text.Length;
    }

    private void ResetDailySpend() => App.EnsureSpendDate();

    private bool ApplyClient()
    {
        var preset = ProviderPreset.Get(_settings.Provider);
        var key = SecureStore.LoadKey(_settings.Provider, _settings.BaseUrl) ?? "";
        try
        {
            if (string.IsNullOrWhiteSpace(_settings.BaseUrl) || string.IsNullOrWhiteSpace(_settings.Model))
                throw new ArgumentException("The provider endpoint and model must be configured.");
            if (preset.NeedsKey && string.IsNullOrWhiteSpace(key))
                throw new ArgumentException("The selected provider requires an API key.");
            _client.Apply(_settings.Provider, _settings.BaseUrl, _settings.Model, key);
            _clientConfigured = true;
        }
        catch (ArgumentException ex)
        {
            App.Log(ex);
            _client.Apply("custom", "", "", "");
            _clientConfigured = false;
        }

        return _clientConfigured;
    }

    private void UpdateTexts()
    {
        WorkshopName.Text = _workshop == null
            ? "—"
            : new DirectoryInfo(_workshop).Name;
        LegendTitle.Text = L.Word("legend");
        LegendDemoText.Text = L.Word("demo");
        LegendShortcut.Text = L.T("F2 — подписи", "F2 — labels");
        LangText.Text = L.Ru ? "RU" : "EN";
        ApplyChromeLabels();
        UpdateSoundIcons();
        BuildSpeedChevrons();
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        var area = SystemParameters.WorkArea;
        double width = _settings.WindowWidth > 900 ? Math.Min(_settings.WindowWidth, 1240) : 1200;
        double height = _settings.WindowHeight > 620 ? _settings.WindowHeight : 880;
        Width = Math.Min(width, area.Width - 20);
        Height = Math.Min(height, area.Height - 20);
        Left = area.Left + (area.Width - Width) / 2;
        Top = area.Top + (area.Height - Height) / 2;
        Input.Focus();
        ApplyResponsiveLayout();
        ApplyChromeLabels();
        Dispatcher.BeginInvoke(new Action(() =>
        {
            ApplyChromeLabels();
            if (ForceTour || !_settings.TourDone)
                StartTour();
        }), DispatcherPriority.Background);
        if (!_clientConfigured)
        {
            AddStatusPanel(ActionKind.Error, L.T("настройка провайдера", "provider setup"),
                L.T("проверьте Base URL и модель в настройках", "check the Base URL and model in settings"),
                ActionStatus.Failed);
        }
        if (LegendOnLoad)
            Dispatcher.BeginInvoke(new Action(ShowLegend));
        if (Demo)
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    PlayDemo();
                }
                catch (Exception ex)
                {
                    App.Log(ex);
                }
            }), System.Windows.Threading.DispatcherPriority.Background);
        Dispatcher.BeginInvoke(new Action(() => _ = CheckForUpdatesAsync()), DispatcherPriority.ApplicationIdle);
    }

    private void ApplyResponsiveLayout()
    {
        double width = ActualWidth;
        bool compact = width > 0 && width < 1060;
        bool narrow = width > 0 && width < 720;
        bool tight = width > 0 && width < 500;
        bool hideRightPanel = compact || (_settings.MinimalUi && !_tourActive);
        RightColumn.Width = new GridLength(hideRightPanel ? 0 : 358);
        RightPanel.Visibility = hideRightPanel ? Visibility.Collapsed : Visibility.Visible;
        PaperStage.Margin = new Thickness(0, 10, hideRightPanel ? 10 : 0, 6);

        RailColumn.Width = new GridLength(narrow ? 70 : compact ? 80 : 92);
        RailHost.Width = narrow ? 54 : compact ? 58 : 62;
        RailHost.Margin = compact ? new Thickness(7, 8, 6, 8) : new Thickness(22, 10, 8, 10);
        RailHost.CornerRadius = new CornerRadius(narrow ? 20 : 26);
        LogoTitle.Visibility = compact || (_settings.MinimalUi && !_tourActive)
            ? Visibility.Collapsed
            : Visibility.Visible;
        LogoImage.Visibility = Visibility.Visible;
        ModePill.Width = tight ? 132 : narrow ? 148 : compact ? 168 : 250;
        ModePill.Height = compact ? 44 : 52;
        ModePill.HorizontalAlignment = HorizontalAlignment.Center;
        ModePill.Margin = new Thickness(0);
        AskBtn.Width = tight ? 64 : narrow ? 72 : compact ? 84 : 122;
        AgentBtn.Width = AskBtn.Width;
        AskBtn.Height = compact ? 44 : 52;
        AgentBtn.Height = AskBtn.Height;
        LegendBtn.Visibility = tight ? Visibility.Collapsed : Visibility.Visible;

        HeaderRow.Margin = narrow ? new Thickness(12, 0, 10, 0) : new Thickness(26, 0, 20, 0);
        ComposerRow.Margin = narrow ? new Thickness(10, 6, 10, 12) : new Thickness(22, 6, 22, 18);
        FeedHost.Margin = compact ? new Thickness(10, 12, 10, 16) : new Thickness(24, 18, 24, 24);
        EmptyState.Margin = new Thickness(0);
        EmptyArt.Width = narrow ? 152 : 208;
        EmptyArt.Height = narrow ? 297 : 407;

        double inner = Math.Max(286, width - (narrow ? 24 : 40));
        PermissionOverlay.Width = Math.Min(520, inner);
        ChoiceOverlay.Width = Math.Min(760, inner);
        HistoryOverlay.Width = Math.Min(620, inner);
        HistoryOverlay.MaxHeight = Math.Max(300, ActualHeight - 56);
        LegendOverlay.Width = Math.Min(690, inner);
        XrayOverlay.Margin = compact ? new Thickness(10, 44, 10, 12) : new Thickness(70, 54, 70, 54);
        Drawer.Margin = compact ? new Thickness(0, 0, 10, narrow ? 88 : 96) : new Thickness(0, 0, 26, 102);
        Drawer.Width = Math.Min(96, inner);

        DrawerBtn.Width = narrow ? 54 : compact ? 62 : 76;
        DrawerBtn.Height = narrow ? 58 : compact ? 62 : 70;
        LastXrayBtn.Width = narrow ? 54 : compact ? 58 : 70;
        LastXrayBtn.Height = DrawerBtn.Height;
        SendBtn.Width = narrow ? 46 : compact ? 48 : 60;
        SendBtn.Height = narrow ? 46 : compact ? 48 : 58;
        ClipMark.Visibility = tight ? Visibility.Collapsed : Visibility.Visible;
        AttachmentBadge.Margin = narrow ? new Thickness(18, 0, 0, 0) : new Thickness(58, 0, 0, 0);
        Input.Margin = tight
            ? new Thickness(18, 0, 58, 0)
            : narrow
                ? new Thickness(62, 0, 62, 0)
                : compact ? new Thickness(102, 0, 66, 0) : new Thickness(102, 0, 86, 0);
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (WindowState == WindowState.Normal)
        {
            _settings.WindowWidth = Width;
            _settings.WindowHeight = Height;
        }
        SettingsStore.Save(_settings);
        try
        {
            if (_hotkeySource != null)
            {
                _hotkeySource.RemoveHook(HotkeyHook);
                UnregisterHotKey(new WindowInteropHelper(this).Handle, 1);
            }
            _cts?.Cancel();
        }
        catch (Exception ex)
        {
            App.Log(ex);
        }
    }

}

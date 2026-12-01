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

public partial class MainWindow
{
    private void OnDrawer(object sender, RoutedEventArgs e)
    {
        Used("drawer");
        if (Drawer.Visibility == Visibility.Visible)
        {
            Drawer.Visibility = Visibility.Collapsed;
            return;
        }

        foreach (Window window in Application.Current.Windows)
        {
            if (window is SetupWindow)
                return;
        }

        BuildDrawer();
        Drawer.Visibility = Visibility.Visible;
        Drawer.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
        if (Drawer.RenderTransform is TranslateTransform transform)
        {
            transform.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(20, 0, TimeSpan.FromMilliseconds(200))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });
        }
    }

    private void BuildDrawer()
    {
        DrawerHost.Children.Clear();
        if (ActualWidth > 0 && ActualWidth < 1000)
            DrawerHost.Children.Add(DrawerBox());

        DrawerHost.Children.Add(DrawerRow("folder", string.IsNullOrWhiteSpace(_workshop) ? "folder-open" : "check",
            L.T("Мастерская", "Workshop"), string.IsNullOrWhiteSpace(_workshop) ? "" : new DirectoryInfo(_workshop).Name,
            () => OnAttachWorkshop(this, new RoutedEventArgs())));
        DrawerHost.Children.Add(DrawerRow("camera", "scan", L.T("Контекст", "Context"),
            L.T("экран · изображение · OCR", "screen · image · OCR"), () => OnVision(this, new RoutedEventArgs())));
        DrawerHost.Children.Add(DrawerRow("cap", "play", L.T("Обучение", "Tour"), "", StartTour));
        DrawerHost.Children.Add(DrawerRow("globe", "languages", L.T("Язык", "Language"), L.Ru ? "RU" : "EN", ToggleLang));
        DrawerHost.Children.Add(DrawerRow(_settings.Sound ? "volume-2" : "volume-x", null, L.T("Звук", "Sound"),
            _settings.Sound ? L.T("вкл", "on") : L.T("выкл", "off"), ToggleSound));
        DrawerHost.Children.Add(DrawerRow(_settings.AutoAccept ? "shield-check" : "shield", null,
            L.T("Авто-принятие", "Auto-accept"), _settings.AutoAccept ? L.T("вкл", "on") : L.T("выкл", "off"),
            ToggleAutoAccept));
        DrawerHost.Children.Add(DrawerRow("chevrons", "gauge", L.T("Скорость", "Speed"),
            _settings.FeedSpeed.ToString("0.##") + "×", CycleSpeed));
        var spend = App.GetSpendSnapshot();
        DrawerHost.Children.Add(DrawerRow("coin", "wallet", L.T("Бюджет", "Budget"),
            spend.Budget.ToString("0") + " ₽", CycleBudget));
        DrawerHost.Children.Add(DrawerRow("spark", "key", L.T("Провайдер", "Provider"),
            ProviderPreset.Get(_settings.Provider).Name, OpenSetup));
        DrawerHost.Children.Add(DrawerRow("layers", "cpu", L.T("Модель", "Model"), _settings.Model, OpenSetup));
        DrawerHost.Children.Add(DrawerRow("clock", "history", L.T("История", "History"), "", ShowHistory));
        DrawerHost.Children.Add(DrawerRow(_settings.Xray ? "eye" : "eye-off", null, "X-Ray",
            _settings.Xray ? L.T("вкл", "on") : L.T("выкл", "off"), ToggleXrayDefault));
        DrawerHost.Children.Add(DrawerRow("key", _settings.ToolsSupported ? "check" : "lock", L.T("Ключ", "Key"),
            _settings.ToolsSupported ? "" : L.T("только чат", "chat only"), OpenSetup));
        DrawerHost.Children.Add(DrawerRow("lock", "rotate-ccw", L.T("Откат", "Rollback"), "Ctrl+Z", Rollback));
    }

    private Button DrawerRow(string glyph, string? state, string label, string value, Action action)
    {
        var button = new Button
        {
            Style = (Style)FindResource("GhostBtn"),
            Height = 42,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(0),
            Margin = new Thickness(0, 1, 0, 1)
        };
        var icons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        icons.Children.Add(DrawerIcon(glyph, 21, new SolidColorBrush(Color.FromRgb(0xC9, 0xF5, 0x3B)), 1.8));
        if (!string.IsNullOrWhiteSpace(state))
            icons.Children.Add(DrawerIcon(state, 16, new SolidColorBrush(Color.FromRgb(0x8B, 0x88, 0x83)), 1.7));

        button.Content = icons;
        button.ToolTip = string.IsNullOrWhiteSpace(value) ? label : label + " · " + value;
        AutomationProperties.SetName(button, label);
        AutomationProperties.SetHelpText(button, string.IsNullOrWhiteSpace(value) ? label : value);
        button.Click += (_, _) => action();
        return button;
    }

    private static Path DrawerIcon(string glyph, double size, Brush stroke, double thickness)
    {
        return new Path
        {
            Data = Geometry.Parse(Glyphs.PathData(glyph)),
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            Stroke = stroke,
            StrokeThickness = thickness,
            Fill = Brushes.Transparent,
            Margin = new Thickness(4, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        };
    }

    private void CycleBudget()
    {
        var spend = App.GetSpendSnapshot();
        double next = spend.Budget switch
        {
            <= 0 => 100,
            <= 100 => 300,
            <= 300 => 1000,
            _ => 0
        };
        App.SetBudget(next);
        UpdateParams();
        BuildDrawer();
    }

    private void ToggleSound()
    {
        _settings.Sound = !_settings.Sound;
        Tone.Enabled = _settings.Sound;
        UpdateSoundIcons();
        App.SaveSettings();
        BuildDrawer();
    }

    private void ToggleAutoAccept()
    {
        _settings.AutoAccept = !_settings.AutoAccept;
        App.SaveSettings();
        BuildDrawer();
    }

    private void CycleSpeed()
    {
        _settings.FeedSpeed = _settings.FeedSpeed switch
        {
            < 0.9 => 1,
            < 1.2 => 1.5,
            _ => 0.75
        };
        App.SaveSettings();
        BuildDrawer();
    }

    private void ToggleXrayDefault()
    {
        _settings.Xray = !_settings.Xray;
        foreach (var panel in _panelOrder)
            panel.SetXrayEnabled(_settings.Xray);
        App.SaveSettings();
        BuildDrawer();
    }

    private void ToggleLang()
    {
        L.Lang = L.Ru ? "en" : "ru";
        _settings.Lang = L.Lang;
        App.SaveSettings();
        UpdateTexts();
        BuildDrawer();
    }

    private void OnSound(object sender, RoutedEventArgs e)
    {
        Used("sound");
        ToggleSound();
    }

    private void OnHistory(object sender, RoutedEventArgs e)
    {
        Used("history");
        ShowHistory();
    }

    private void OpenSetup()
    {
        HideAllOverlays(false);
        foreach (Window window in Application.Current.Windows)
        {
            if (window is SetupWindow)
                return;
        }
        var setup = new SetupWindow(_settings) { Owner = this };
        bool? result = setup.ShowDialog();
        if (result == true)
        {
            L.Lang = _settings.Lang;
            Tone.Enabled = _settings.Sound;
            ApplyClient();
            UpdateParams();
            UpdateTexts();
            BuildDrawer();
            BuildTracker();
            ApplyUiLevel();
        }
    }

    private async void Rollback()
    {
        Used("rollback");
        if (_busy)
        {
            FlashCoral();
            return;
        }
        if (string.IsNullOrWhiteSpace(_workshop))
        {
            FlashCoral();
            return;
        }
        string workspace = _workshop;
        SetBusy(true);
        try
        {
            var result = await Task.Run(() =>
            {
                var snapshots = new Snapshots(workspace);
                int restored = snapshots.RollbackLast(out var details);
                return (restored, details);
            });
            bool partial = result.details.Contains("partially", StringComparison.OrdinalIgnoreCase) ||
                           result.details.Contains("conflicts", StringComparison.OrdinalIgnoreCase);
            AddStatusPanel(ActionKind.FsPatch, L.T("откат", "rollback"),
                result.restored > 0
                    ? result.restored + L.T(" файлов восстановлено", " files restored") + (partial ? L.T(" · есть ошибки", " · some errors") : "")
                    : partial ? L.T("конфликт; снимок сохранён", "conflict; snapshot retained")
                    : L.T("нечего откатывать", "nothing to roll back"),
                result.restored > 0 && !partial ? ActionStatus.Done : ActionStatus.Failed,
                result.details);
        }
        catch (Exception ex)
        {
            App.Log(ex);
            AddStatusPanel(ActionKind.Error, L.T("ошибка отката", "rollback error"), L.HumanError(ex), ActionStatus.Failed);
        }
        finally
        {
            SetBusy(false);
        }
    }
}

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
    private void HideAllOverlays(bool cancel)
    {
        PermissionOverlay.Visibility = Visibility.Collapsed;
        ChoiceOverlay.Visibility = Visibility.Collapsed;
        XrayOverlay.Visibility = Visibility.Collapsed;
        HistoryOverlay.Visibility = Visibility.Collapsed;
        Drawer.Visibility = Visibility.Collapsed;
        LegendOverlay.Visibility = Visibility.Collapsed;
        OverlayDim.Visibility = Visibility.Collapsed;
        Hint.Hide();
        _holding = false;
        _holdTimer?.Stop();

        if (cancel)
        {
            var permission = _permissionTcs;
            _permissionTcs = null;
            permission?.TrySetResult(false);
            var choice = _choiceTcs;
            _choiceTcs = null;
            choice?.TrySetResult("");
        }
    }

    private void OnDimClick(object sender, MouseButtonEventArgs e)
    {
        if (PermissionOverlay.Visibility == Visibility.Visible)
        {
            ResolvePermission(false);
            return;
        }
        if (ChoiceOverlay.Visibility == Visibility.Visible)
        {
            ResolveChoice("");
            return;
        }
        HideAllOverlays(false);
    }

    private void OnXrayClose(object sender, RoutedEventArgs e)
    {
        HideAllOverlays(false);
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F1)
        {
            ShowLegend();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape)
        {
            if (PermissionOverlay.Visibility == Visibility.Visible)
            {
                ResolvePermission(false);
                e.Handled = true;
                return;
            }
            if (ChoiceOverlay.Visibility == Visibility.Visible)
            {
                ResolveChoice("");
                e.Handled = true;
                return;
            }
            if (XrayOverlay.Visibility == Visibility.Visible || HistoryOverlay.Visibility == Visibility.Visible ||
                Drawer.Visibility == Visibility.Visible)
            {
                HideAllOverlays(false);
                e.Handled = true;
                return;
            }
            if (_busy)
            {
                StopRun();
                e.Handled = true;
            }
            return;
        }

        if (e.Key == Key.Z && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            Rollback();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.K && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            Input.Focus();
            e.Handled = true;
        }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        StateCheck.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        BusyBars.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        StateRing.Stroke = busy ? Lime : new SolidColorBrush(Color.FromRgb(0x3A, 0x37, 0x3B));
        StateCheck.Stroke = busy ? Lime : Lime;

        var bars = new[] { Bar1, Bar2, Bar3 };
        for (int i = 0; i < bars.Length; i++)
        {
            var bar = bars[i];
            if (bar.RenderTransform is not ScaleTransform)
                bar.RenderTransform = new ScaleTransform(1, 1);
            if (busy)
            {
                var animation = new DoubleAnimation(0.35, 1.25, TimeSpan.FromMilliseconds(420 + i * 90))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    BeginTime = TimeSpan.FromMilliseconds(i * 90)
                };
                bar.RenderTransform.BeginAnimation(ScaleTransform.ScaleYProperty, animation);
            }
            else
            {
                bar.RenderTransform.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            }
        }
    }

    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximize(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized)
        {
            WindowState = WindowState.Normal;
            Stage.CornerRadius = new CornerRadius(22);
        }
        else
        {
            WindowState = WindowState.Maximized;
            Stage.CornerRadius = new CornerRadius(0);
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private void OnDragArea(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed)
            return;
        if (WindowState == WindowState.Maximized)
            return;
        if (e.OriginalSource is DependencyObject source &&
            (FindAncestor<ButtonBase>(source) != null || FindAncestor<TextBoxBase>(source) != null ||
             FindAncestor<ScrollViewer>(source) != null))
            return;
        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void ApplyUiLevel()
    {
        Hint.HintsEnabled = true;
        ActionHost.Visibility = Visibility.Visible;
        UpdateChromeTextVisibility();
        ApplyResponsiveLayout();
    }

    private void Used(string key)
    {
        App.RecordUse(key);
    }

    private UIElement DrawerBox()
    {
        var wrap = new WrapPanel { Margin = new Thickness(6, 2, 6, 8) };
        wrap.Children.Add(BoxButton("budget", FuelIcon(32), () => OnFuel(this, new RoutedEventArgs())));
        wrap.Children.Add(BoxButton("sound", SpeakerIcon(32), () => OnSound(this, new RoutedEventArgs())));
        wrap.Children.Add(BoxButton("speed", ChevronIcon(32), () => OnSpeedCycle(this, new RoutedEventArgs())));
        wrap.Children.Add(BoxButton("lang", LangIcon(32), () => OnLang(this, new RoutedEventArgs())));
        return wrap;
    }

    private Button BoxButton(string key, UIElement icon, Action action)
    {
        var button = new Button
        {
            Style = (Style)FindResource("GhostBtn"),
            Width = 64,
            Height = 48,
            Margin = new Thickness(0, 0, 4, 0),
            Content = icon
        };
        Hint.SetKey(button, key);
        AutomationProperties.SetName(button, L.Word(key));
        button.Click += (_, _) => action();
        return button;
    }

    private UIElement FuelIcon(double size)
    {
        var spend = App.GetSpendSnapshot();
        double ratio = spend.Budget <= 0 ? 1 : Math.Clamp(1 - spend.Spent / spend.Budget, 0, 1);
        var grid = new Grid { Width = size, Height = size };
        grid.Children.Add(new Ellipse
        {
            Width = size,
            Height = size,
            Stroke = new SolidColorBrush(Color.FromRgb(0x4A, 0x46, 0x4A)),
            StrokeThickness = 2.5
        });
        grid.Children.Add(new Path
        {
            Data = ArcGeometry(ratio, size / 2, size / 2, size / 2 - 1.5),
            Stroke = Lime,
            StrokeThickness = 2.5,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        });
        grid.Children.Add(new Path
        {
            Data = Geometry.Parse(Glyphs.PathData("coin")),
            Width = 12,
            Height = 12,
            Stretch = Stretch.Uniform,
            Stroke = new SolidColorBrush(Color.FromRgb(0xED, 0xE9, 0xE3)),
            StrokeThickness = 1.4,
            Fill = Brushes.Transparent
        });
        return grid;
    }

    private UIElement SpeakerIcon(double size)
    {
        var grid = new Grid { Width = size, Height = size };
        grid.Children.Add(new Path
        {
            Data = Geometry.Parse(Glyphs.PathData("speaker")),
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            Stroke = new SolidColorBrush(_settings.Sound ? Color.FromRgb(0xD6, 0xD2, 0xCC) : Color.FromRgb(0x7A, 0x76, 0x72)),
            StrokeThickness = 1.7,
            Fill = Brushes.Transparent,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        });
        if (!_settings.Sound)
            grid.Children.Add(new Path
            {
                Data = Geometry.Parse("M15,7 L24,17 M24,7 L15,17"),
                Width = size,
                Height = size,
                Stretch = Stretch.Uniform,
                Stroke = Coral,
                StrokeThickness = 2,
                Fill = Brushes.Transparent,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            });
        return grid;
    }

    private UIElement ChevronIcon(double size)
    {
        int tier = _settings.FeedSpeed > 1.2 ? 3 : _settings.FeedSpeed < 0.9 ? 1 : 2;
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < 3; i++)
            row.Children.Add(new Path
            {
                Data = Geometry.Parse("M2,3 L7,9 L2,15"),
                Width = size / 5,
                Height = size / 2,
                Stretch = Stretch.Uniform,
                Stroke = i < tier ? Lime : new SolidColorBrush(Color.FromRgb(0x4C, 0x48, 0x4C)),
                StrokeThickness = 2,
                Fill = Brushes.Transparent,
                Margin = new Thickness(0, 0, 2, 0),
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round
            });
        return row;
    }

    private UIElement LangIcon(double size)
    {
        return new TextBlock
        {
            Text = L.Ru ? "RU" : "EN",
            Width = size,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(0xF1, 0xEE, 0xEA)),
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
    }

    private void ShowLegend()
    {
        LegendHost.Children.Clear();
        foreach (ActionKind kind in Enum.GetValues<ActionKind>())
            LegendHost.Children.Add(LegendCell(L.Glyph(kind), L.KindLabel(kind, L.Lang)));
        foreach (var (glyph, key) in new[]
                 {
                     ("folder", "workshop"), ("clock", "history"), ("sliders", "drawer"),
                     ("camera", "vision"), ("cap", "tour"),
                     ("speaker", "sound"), ("eye", "xray"), ("plane", "send"),
                     ("coin", "budget"), ("chevrons", "speed"), ("globe", "lang"),
                     ("undo", "rollback"), ("play", "demo"), ("question", "legend")
                 })
            LegendHost.Children.Add(LegendCell(glyph, L.Word(key)));
        Motion.Dim(OverlayDim);
        Motion.Show(LegendOverlay);
        Used("legend");
    }

    private Border LegendCell(string glyph, string label)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new Path
        {
            Data = Geometry.Parse(Glyphs.PathData(glyph)),
            Width = 22,
            Height = 22,
            Stretch = Stretch.Uniform,
            Stroke = Ink,
            StrokeThickness = 1.8,
            Fill = Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Center,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        });
        row.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12.5,
            Foreground = new SolidColorBrush(Color.FromRgb(0x3A, 0x36, 0x31)),
            Margin = new Thickness(9, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        var border = new Border
        {
            Width = 155,
            Padding = new Thickness(10, 9, 8, 9),
            Margin = new Thickness(0, 0, 8, 8),
            CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(Color.FromRgb(0xF1, 0xEA, 0xDF)),
            Child = row,
            ToolTip = label
        };
        AutomationProperties.SetName(border, label);
        return border;
    }

    private void OnLegend(object sender, RoutedEventArgs e) => ShowLegend();

    private void OnLegendClose(object sender, RoutedEventArgs e) => HideAllOverlays(false);

    private void OnDemo(object sender, RoutedEventArgs e)
    {
        HideAllOverlays(false);
        Used("demo");
        PlayDemo();
    }

    private void OnFuel(object sender, RoutedEventArgs e)
    {
        Used("budget");
        var spend = App.GetSpendSnapshot();
        double limit = spend.Budget;
        double spent = spend.Spent;
        double left = limit <= 0 ? -1 : Math.Max(0, limit - spent);
        var detail = new List<string>
        {
            L.T("Потрачено сегодня: ", "Spent today: ") + "≈ " + spent.ToString("0.##") + " ₽",
            L.T("Дневной лимит: ", "Daily limit: ") + (limit <= 0 ? L.T("без лимита", "no limit") : limit.ToString("0") + " ₽"),
            L.T("Осталось: ", "Remaining: ") + (left < 0 ? "∞" : "≈ " + left.ToString("0.##") + " ₽"),
            L.T("Запросов в сессии: ", "Requests this session: ") + StepsText(),
            L.T("Модель: ", "Model: ") + ProviderPreset.Get(_settings.Provider).Name + " · " + _settings.Model
        };
        ShowXray(L.T("Расходы", "Spending"), string.Join("\n", detail));
    }

    private string StepsText() => _answer == null ? "0" : Math.Max(1, _events.Count(e => e.Kind == ActionKind.Request)).ToString();

    private string Money()
    {
        var spend = App.GetSpendSnapshot();
        return "≈ " + spend.Spent.ToString("0.#") + " / " +
               (spend.Budget <= 0 ? "∞" : spend.Budget.ToString("0")) + " ₽";
    }

    private void UpdateFuel()
    {
        var spend = App.GetSpendSnapshot();
        double total = spend.Budget;
        double spent = spend.Spent;
        double ratio = total <= 0 ? 0 : Math.Clamp(spent / total, 0, 1);
        BudgetValue.Text = Money();
        double width = BudgetCard.ActualWidth > 40 ? BudgetCard.ActualWidth - 28 : 280;
        BudgetFill.Width = Math.Max(0, width * ratio);
        BudgetFill.Background = ratio > 0.9 ? Coral : (Brush)FindResource("LimeGradient");
        AutomationProperties.SetName(BudgetCard, L.T("Бюджет ", "Budget ") + Money());
        AutomationProperties.SetHelpText(BudgetCard, L.T("нажмите, чтобы увидеть расходы", "click to see spending"));
    }

    private static Geometry ArcGeometry(double ratio, double cx, double cy, double radius)
    {
        if (ratio <= 0.002)
            return Geometry.Empty;
        if (ratio >= 0.998)
            return new EllipseGeometry(new Point(cx, cy), radius, radius);
        double angle = 360 * ratio;
        double rad = angle * Math.PI / 180;
        var start = new Point(cx, cy - radius);
        var end = new Point(cx + radius * Math.Sin(rad), cy - radius * Math.Cos(rad));
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(start, false, false);
            context.ArcTo(end, new Size(radius, radius), 0, angle > 180, SweepDirection.Clockwise, true, false);
        }
        geometry.Freeze();
        return geometry;
    }

    private void UpdateSoundIcons()
    {
        BoxSpeaker.Data = Geometry.Parse(Glyphs.PathData(_settings.Sound ? "volume-2" : "volume-x"));
        BoxSpeaker.Stroke = new SolidColorBrush(_settings.Sound
            ? Color.FromRgb(0xED, 0xE9, 0xE3)
            : Color.FromRgb(0x8B, 0x88, 0x83));
        AutomationProperties.SetName(SoundBtn, _settings.Sound ? L.T("Звук включён", "Sound on") : L.T("Звук выключен", "Sound off"));
    }

    private void BuildSpeedChevrons()
    {
        if (SpeedHost == null)
            return;
        int tier = _settings.FeedSpeed > 1.2 ? 3 : _settings.FeedSpeed < 0.9 ? 1 : 2;
        SpeedHost.Children.Clear();
        for (int i = 0; i < 3; i++)
        {
            SpeedHost.Children.Add(new Path
            {
                Data = Geometry.Parse("M2,3 L7,9 L2,15"),
                Width = 7,
                Height = 17,
                Stretch = Stretch.Uniform,
                Stroke = i < tier ? Lime : new SolidColorBrush(Color.FromRgb(0x4C, 0x48, 0x4C)),
                StrokeThickness = 2,
                Fill = Brushes.Transparent,
                Margin = new Thickness(0, 0, 1, 0),
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round
            });
        }
        AutomationProperties.SetName(SpeedBtn, L.T("Скорость ленты ", "Feed speed ") + tier);
        AutomationProperties.SetHelpText(SpeedBtn, L.T("нажмите, чтобы сменить", "click to change"));
    }

    private void OnSpeedCycle(object sender, RoutedEventArgs e)
    {
        Used("speed");
        CycleSpeed();
        BuildSpeedChevrons();
    }

    private void OnLang(object sender, RoutedEventArgs e)
    {
        Used("lang");
        ToggleLang();
    }

    private void Window_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F2)
        {
            Hint.Hide();
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Space || !_holding)
            return;
        _holding = false;
        _holdTimer?.Stop();
        _holdProgress = 0;
        UpdateRing(0);
        e.Handled = true;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F2)
        {
            if (!e.IsRepeat)
                Hint.ShowLabels();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Space && PermissionOverlay.Visibility == Visibility.Visible)
        {
            if (!_holding)
            {
                _holding = true;
                _holdTimer?.Start();
            }
            e.Handled = true;
        }
    }

    private void ShowStateError()
    {
        if (_busy)
            return;
        StateCheck.Visibility = Visibility.Collapsed;
        StateCross.Visibility = Visibility.Visible;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (_busy)
                return;
            StateCross.Visibility = Visibility.Collapsed;
            StateCheck.Visibility = Visibility.Visible;
        };
        timer.Start();
    }

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current != null)
        {
            if (current is T match)
                return match;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }
}

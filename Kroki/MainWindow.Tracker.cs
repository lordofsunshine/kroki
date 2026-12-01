using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Kroki.Core;
using Kroki.Render;
using Kroki.Ui;
using Path = System.Windows.Shapes.Path;

namespace Kroki;

public partial class MainWindow
{
    private readonly Dictionary<ActionEvent, (Border Tile, Path Icon, Border Badge, Path BadgeIcon)> _trackerByEvent = new();
    private readonly Dictionary<ActionEvent, Border> _trackerLinks = new();
    private readonly List<ActionEvent> _trackerOrder = new();

    private static readonly Brush TrackerIdle = new SolidColorBrush(Color.FromRgb(0x2C, 0x2A, 0x2E));
    private static readonly Brush TrackerLine = new SolidColorBrush(Color.FromRgb(0x4C, 0x48, 0x4F));
    private static readonly Brush TrackerIcon = new SolidColorBrush(Color.FromRgb(0x94, 0x8F, 0x97));

    private void BuildTracker()
    {
        TrackerHost.Children.Clear();
        TrackerFrame.Visibility = Visibility.Collapsed;
        _trackerByEvent.Clear();
        _trackerLinks.Clear();
        _trackerOrder.Clear();
    }

    private void EnsureTrackerTile(ActionEvent ev)
    {
        if (_trackerByEvent.ContainsKey(ev))
            return;
        if (_trackerOrder.Count >= 12)
        {
            var oldest = _trackerOrder[0];
            _trackerOrder.RemoveAt(0);
            if (_trackerByEvent.Remove(oldest, out var old))
                TrackerHost.Children.Remove(old.Tile);
            if (_trackerLinks.Remove(oldest, out var oldLink))
                TrackerHost.Children.Remove(oldLink);
        }

        Border? link = null;
        if (_trackerOrder.Count > 0)
        {
            link = new Border
            {
                Width = 24,
                Height = 2,
                CornerRadius = new CornerRadius(1),
                Background = TrackerLine,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            };
            TrackerHost.Children.Add(link);
            _trackerLinks[ev] = link;
        }

        var tile = new Border
        {
            Width = 30,
            Height = 30,
            CornerRadius = new CornerRadius(15),
            Background = TrackerIdle,
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x45, 0x41, 0x48)),
            BorderThickness = new Thickness(1),
            ToolTip = L.KindLabel(ev.Kind, L.Lang),
            Cursor = Cursors.Hand
        };
        AutomationProperties.SetName(tile, L.KindLabel(ev.Kind, L.Lang));

        var icon = new Path
        {
            Data = Geometry.Parse(Glyphs.PathData(L.Glyph(ev.Kind))),
            Width = 16,
            Height = 16,
            Stretch = Stretch.Uniform,
            Stroke = TrackerIcon,
            StrokeThickness = 1.8,
            Fill = Brushes.Transparent,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        var badge = new Border
        {
            Width = 12,
            Height = 12,
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Color.FromRgb(0xC9, 0xF5, 0x3B)),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, -2, -2),
            Visibility = Visibility.Collapsed
        };
        var badgeIcon = new Path
        {
            Data = Geometry.Parse(Glyphs.PathData("check")),
            Stretch = Stretch.Uniform,
            Margin = new Thickness(3),
            Stroke = new SolidColorBrush(Color.FromRgb(0x2F, 0x3A, 0x15)),
            StrokeThickness = 2.4,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        };
        badge.Child = badgeIcon;
        var grid = new Grid();
        grid.Children.Add(icon);
        grid.Children.Add(badge);
        tile.Child = grid;

        var holdTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(520) };
        bool holdTriggered = false;
        holdTimer.Tick += (_, _) =>
        {
            holdTimer.Stop();
            holdTriggered = true;
            if (_settings.Xray)
                ShowXray(ev);
        };
        tile.PreviewMouseLeftButtonDown += (_, _) =>
        {
            holdTriggered = false;
            if (_settings.Xray)
                holdTimer.Start();
        };
        tile.PreviewMouseLeftButtonUp += (_, _) =>
        {
            holdTimer.Stop();
            if (!holdTriggered && ev.Status is ActionStatus.Failed or ActionStatus.Denied)
                ShowXray(ev);
        };
        tile.MouseLeave += (_, _) => holdTimer.Stop();
        tile.Unloaded += (_, _) => holdTimer.Stop();

        TrackerHost.Children.Add(tile);
        TrackerFrame.Visibility = Visibility.Visible;
        _trackerByEvent[ev] = (tile, icon, badge, badgeIcon);
        _trackerOrder.Add(ev);
        Motion.In(tile, 6, 200);
        if (link != null)
            Motion.In(link, 0, 200);
        UpdateTrackerTile(ev);
    }

    private void UpdateTrackerFor(ActionEvent ev)
    {
        if (ev.Kind == ActionKind.Request)
            return;
        EnsureTrackerTile(ev);
        UpdateTrackerTile(ev);
    }

    private void UpdateTrackerTile(ActionEvent ev)
    {
        if (!_trackerByEvent.TryGetValue(ev, out var item))
            return;

        bool failed = ev.Status is ActionStatus.Failed or ActionStatus.Denied;
        bool done = ev.Status == ActionStatus.Done;
        bool active = ev.Status is ActionStatus.Pending or ActionStatus.Running;
        item.Tile.Background = failed
            ? new SolidColorBrush(Color.FromRgb(0x5B, 0x2D, 0x2D))
            : done
                ? new SolidColorBrush(Color.FromRgb(0xC9, 0xF5, 0x3B))
                : active
                    ? new SolidColorBrush(Color.FromRgb(0x3D, 0x41, 0x27))
                    : TrackerIdle;
        item.Tile.BorderBrush = done
            ? new SolidColorBrush(Color.FromRgb(0xC9, 0xF5, 0x3B))
            : active
                ? new SolidColorBrush(Color.FromRgb(0x9A, 0xBF, 0x2C))
                : new SolidColorBrush(Color.FromRgb(0x45, 0x41, 0x48));
        item.Tile.Opacity = ev.Status == ActionStatus.Pending ? 0.7 : 1;
        item.Icon.Stroke = failed
            ? new SolidColorBrush(Color.FromRgb(0xFF, 0x9B, 0x85))
            : done
                ? new SolidColorBrush(Color.FromRgb(0x2F, 0x3A, 0x15))
                : active
                    ? new SolidColorBrush(Color.FromRgb(0xD8, 0xF2, 0x92))
                    : TrackerIcon;
        item.Badge.Visibility = failed ? Visibility.Visible : Visibility.Collapsed;
        item.Badge.Background = Coral;
        item.BadgeIcon.Data = Geometry.Parse(Glyphs.PathData("x"));
        item.BadgeIcon.Stroke = Brushes.White;
        if (_trackerLinks.TryGetValue(ev, out var link))
            link.Background = done || failed ? new SolidColorBrush(Color.FromRgb(0x8F, 0xAE, 0x3E)) : TrackerLine;
        item.Tile.ToolTip = string.IsNullOrWhiteSpace(ev.Target)
            ? L.KindLabel(ev.Kind, L.Lang)
            : L.KindLabel(ev.Kind, L.Lang) + " · " + ev.Target;
        AutomationProperties.SetName(item.Tile, item.Tile.ToolTip as string ?? L.KindLabel(ev.Kind, L.Lang));
        AutomationProperties.SetHelpText(item.Tile, _settings.Xray
            ? L.T("удерживайте для подробностей", "hold for details")
            : L.T("ошибка: нажмите для подробностей", "failure: click for details"));
    }

    private void ScrollFeed()
    {
        Dispatcher.BeginInvoke(new Action(() => FeedScroll.ScrollToEnd()), DispatcherPriority.Background);
    }
}

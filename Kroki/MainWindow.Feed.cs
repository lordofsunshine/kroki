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
    private void ResetFeed()
    {
        ClearFeed();
        _conversation.Clear();
        _chat = null;
        if (_workshop == null)
            _askMode = true;
        SetModeVisuals();
    }

    private void ClearFeed()
    {
        ChatHost.Children.Clear();
        RequestHost.Children.Clear();
        AnswerHost.Children.Clear();
        ActionHost.Children.Clear();
        ActionGroup.Visibility = Visibility.Collapsed;
        _panels.Clear();
        _panelOrder.Clear();
        _events.Clear();
        _answer = null;
        _pendingIcons = null;
        _pendingPrompt = "";
        _pendingVisualAttachment = null;
        AttachmentThumb.Source = null;
        AttachmentBadge.Visibility = Visibility.Collapsed;
        EmptyState.Visibility = Visibility.Visible;
        BuildTracker();
    }

    private void BeginTurn(string prompt)
    {
        ArchiveTurn();
        EmptyState.Visibility = Visibility.Collapsed;
        ActionHost.Children.Clear();
        AnswerHost.Children.Clear();
        RequestHost.Children.Clear();
        _panels.Clear();
        _panelOrder.Clear();
        _events.Clear();
        _answer = null;
        ActionGroup.Visibility = Visibility.Collapsed;
        BuildTracker();
        AddRequestCard(prompt);
    }

    private WrapPanel? _pendingIcons;
    private string _pendingPrompt = "";

    private void AddRequestCard(string prompt)
    {
        var card = BuildRequestCard(prompt, null);
        RequestHost.Children.Add(card);
        Motion.In(card, 10, 230);
        ScrollFeed();
    }

    private Border BuildRequestCard(string prompt, VisualPlan? plan)
    {
        var card = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0xE9, 0xE8, 0xDE)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xD8, 0xD6, 0xC9)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(20),
            Padding = new Thickness(13, 11, 15, 11),
            Margin = new Thickness(0, 0, 0, 10),
            ToolTip = prompt
        };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var mark = new Border
        {
            Width = 38,
            Height = 38,
            CornerRadius = new CornerRadius(19),
            Background = new SolidColorBrush(Color.FromRgb(0xC9, 0xF5, 0x3B)),
            Child = new Path
            {
                Data = Geometry.Parse(Glyphs.PathData("send")),
                Stretch = Stretch.Uniform,
                Margin = new Thickness(10),
                Stroke = new SolidColorBrush(Color.FromRgb(0x2F, 0x3A, 0x15)),
                StrokeThickness = 2,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round
            }
        };
        grid.Children.Add(mark);

        var iconTray = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0xF4, 0xF1, 0xE8)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xDE, 0xDA, 0xCE)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(8, 5, 2, 5),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0)
        };
        var icons = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (plan == null)
        {
            icons.Children.Add(IconTile("circle-help"));
            _pendingIcons = icons;
            _pendingPrompt = prompt;
        }
        else
        {
            foreach (var icon in PickRequestIcons(plan))
                icons.Children.Add(IconTile(icon));
            AutomationProperties.SetName(icons, prompt);
        }
        iconTray.Child = icons;
        Grid.SetColumn(iconTray, 1);
        grid.Children.Add(iconTray);

        var arrow = new Path
        {
            Data = Geometry.Parse(Glyphs.PathData("arrow-right")),
            Width = 18,
            Height = 18,
            Stretch = Stretch.Uniform,
            Stroke = new SolidColorBrush(Color.FromRgb(0x8C, 0x87, 0x80)),
            StrokeThickness = 1.8,
            VerticalAlignment = VerticalAlignment.Center,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        };
        Grid.SetColumn(arrow, 2);
        grid.Children.Add(arrow);

        card.Child = grid;
        card.ToolTip = string.IsNullOrWhiteSpace(prompt) ? L.T("Визуальный запрос", "Visual request") : prompt;
        return card;
    }

    private void ApplyRequestIcons(VisualPlan plan)
    {
        if (_pendingIcons == null)
            return;
        _pendingIcons.Children.Clear();
        foreach (var icon in PickRequestIcons(plan))
            _pendingIcons.Children.Add(IconTile(icon));
        AutomationProperties.SetName(_pendingIcons, _pendingPrompt);
    }

    private static List<string> PickRequestIcons(VisualPlan plan)
    {
        var icons = (plan.Icons ?? new List<string>())
            .Select(Glyphs.Resolve)
            .Where(icon => icon != null)
            .Cast<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(4)
            .ToList();
        return icons;
    }

    private Border IconTile(string glyph)
    {
        var tile = new Border
        {
            Width = 33,
            Height = 33,
            CornerRadius = new CornerRadius(10),
            Margin = new Thickness(0, 0, 7, 0),
            Background = new SolidColorBrush(Color.FromRgb(0xE2, 0xEB, 0xC4)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xD1, 0xDC, 0xB2)),
            BorderThickness = new Thickness(1)
        };
        tile.Child = new Path
        {
            Data = Geometry.Parse(Glyphs.PathData(glyph)),
            Width = 18,
            Height = 18,
            Stretch = Stretch.Uniform,
            Stroke = new SolidColorBrush(Color.FromRgb(0x3A, 0x3C, 0x21)),
            StrokeThickness = 1.85,
            Fill = Brushes.Transparent,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        };
        return tile;
    }

    private static bool IsAggregatable(ActionKind kind)
    {
        return kind is ActionKind.FsList or ActionKind.FsRead or ActionKind.WebFetch or ActionKind.WebSearch;
    }

    private void OnAgentEvent(ActionEvent ev)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => OnAgentEvent(ev)));
            return;
        }

        UpdateTrackerFor(ev);

        if (ev.Kind == ActionKind.Request)
            return;

        _events.Add(ev);
        if (_events.Count > 300)
            _events.RemoveRange(0, _events.Count - 300);
        EmptyState.Visibility = Visibility.Collapsed;

        if (_panels.TryGetValue(ev, out var panel))
        {
            panel.Update(ev);
        }
        else
        {
            var last = _panelOrder.Count > 0 ? _panelOrder[^1] : null;
            if (last != null && last.Kind == ev.Kind && IsAggregatable(ev.Kind))
            {
                panel = last;
                panel.AddRepeat();
                _panels[ev] = panel;
            }
            else
            {
                panel = new FeedPanel(ev);
                panel.SetXrayEnabled(_settings.Xray);
                panel.XrayRequested += ShowXray;
                _panels[ev] = panel;
                _panelOrder.Add(panel);
                ActionHost.Children.Add(panel);
                ActionGroup.Visibility = Visibility.Visible;
                Motion.In(panel, 8, 220);
                TrimFeed();
            }
        }

        ScrollFeed();
    }

    private void TrimFeed()
    {
        const int maxPanels = 80;
        while (_panelOrder.Count > maxPanels)
        {
            var oldest = _panelOrder[0];
            _panelOrder.RemoveAt(0);
            ActionHost.Children.Remove(oldest);
            var removedEvents = _panels.Where(pair => ReferenceEquals(pair.Value, oldest))
                .Select(pair => pair.Key)
                .ToHashSet();
            foreach (var ev in removedEvents)
                _panels.Remove(ev);
            if (removedEvents.Count > 0)
                _events.RemoveAll(removedEvents.Contains);
        }
        if (_panelOrder.Count == 0)
            ActionGroup.Visibility = Visibility.Collapsed;
    }

    private void AddStatusPanel(ActionKind kind, string label, string info, ActionStatus status, string detail = "")
    {
        OnAgentEvent(new ActionEvent
        {
            Kind = kind,
            Label = label,
            Info = info,
            Detail = detail,
            Status = status,
            Lang = L.Lang
        });
        if (status == ActionStatus.Failed)
            ShowStateError();
    }

    private void ShowXray(ActionEvent ev)
    {
        var title = string.IsNullOrWhiteSpace(ev.Target) ? ev.Label : ev.Label + " · " + ev.Target;
        var text = string.IsNullOrWhiteSpace(ev.Detail)
            ? (string.IsNullOrWhiteSpace(ev.Info) ? "—" : ev.Info)
            : ev.Detail;
        ShowXray(title, text);
    }

    private void ShowXray(string title, string text)
    {
        XrayTitle.Text = title;
        XrayText.Text = string.IsNullOrWhiteSpace(text) ? "—" : text;
        Motion.Dim(OverlayDim);
        Motion.Show(XrayOverlay);
    }

    private void OnLastXray(object sender, RoutedEventArgs e)
    {
        Used("xray");
        for (int i = _events.Count - 1; i >= 0; i--)
        {
            if (!string.IsNullOrWhiteSpace(_events[i].Detail))
            {
                ShowXray(_events[i]);
                return;
            }
        }
        ShowXray("KROKI", L.T("пока нечего показать", "nothing to show yet"));
    }
}

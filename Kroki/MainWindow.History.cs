using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Kroki.Render;
using Kroki.Storage;
using Kroki.Ui;
using PathShape = System.Windows.Shapes.Path;

namespace Kroki;

public partial class MainWindow
{
    private List<ChatSession> _chats = new();
    private bool _historyProjectOnly;
    private int _historyLoadVersion;

    private async void ShowHistory()
    {
        AutomationProperties.SetName(HistoryNewButton, L.T("Новый чат", "New chat"));
        AutomationProperties.SetName(HistoryProjectFilter, L.T("Фильтр текущего проекта", "Filter current project"));
        AutomationProperties.SetName(HistoryClearButton, L.T("Удалить все чаты", "Delete all chats"));
        AutomationProperties.SetName(HistorySearchBox, L.T("Поиск по чатам", "Search chats"));
        HistoryNewButton.ToolTip = L.T("Новый чат", "New chat");
        HistoryProjectFilter.ToolTip = L.T("Только текущий проект", "Current project only");
        HistoryClearButton.ToolTip = L.T("Удалить все чаты", "Delete all chats");
        HistorySearchBox.ToolTip = L.T("Поиск по чатам и запросам", "Search chats and prompts");
        _historyProjectOnly = false;
        HistorySearchBox.Text = "";
        UpdateHistoryFilterVisual();
        HistoryHost.Children.Clear();
        HistoryHost.Children.Add(HistoryPlaceholder("clock"));
        Motion.Dim(OverlayDim);
        Motion.Show(HistoryOverlay);
        HistorySearchBox.Focus();
        int version = ++_historyLoadVersion;
        var chats = await Task.Run(ChatStore.Load);
        if (version != _historyLoadVersion || HistoryOverlay.Visibility != Visibility.Visible)
            return;
        _chats = chats;
        RenderHistory();
    }

    private void OnHistorySearchChanged(object sender, TextChangedEventArgs e)
    {
        RenderHistory();
    }

    private void OnHistoryProjectFilter(object sender, RoutedEventArgs e)
    {
        _historyProjectOnly = !_historyProjectOnly;
        UpdateHistoryFilterVisual();
        RenderHistory();
    }

    private void OnNewChat(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;
        StartNewChat();
        HideAllOverlays(false);
    }

    private async void OnHistoryClear(object sender, RoutedEventArgs e)
    {
        if (_busy || _chats.Count == 0)
            return;
        var answer = MessageBox.Show(
            L.T("Удалить все чаты? Это действие нельзя отменить.", "Delete all chats? This cannot be undone."),
            L.T("Удалить все чаты", "Delete all chats"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes)
            return;

        HistoryClearButton.IsEnabled = false;
        bool cleared = await Task.Run(ChatStore.Clear);
        HistoryClearButton.IsEnabled = true;
        if (!cleared)
        {
            App.Log(new IOException("Chats could not be cleared."));
            return;
        }

        _chats.Clear();
        if (_chat != null)
        {
            _chat = null;
            _conversation.Clear();
            Input.Clear();
            ClearFeed();
        }
        RenderHistory();
    }

    private void RenderHistory()
    {
        HistoryHost.Children.Clear();
        string query = HistorySearchBox.Text.Trim();
        IEnumerable<ChatSession> chats = _chats;

        if (_historyProjectOnly)
        {
            var current = NormalizePath(_workshop);
            chats = current.Length == 0
                ? Enumerable.Empty<ChatSession>()
                : chats.Where(chat => string.Equals(NormalizePath(chat.Workshop), current, StringComparison.OrdinalIgnoreCase));
        }

        if (query.Length > 0)
        {
            chats = chats.Where(chat =>
                (chat.Title ?? "").Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                (chat.Workshop ?? "").Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                chat.Turns.Any(turn => (turn.Prompt ?? "").Contains(query, StringComparison.CurrentCultureIgnoreCase)));
        }

        var visible = chats.OrderByDescending(chat => chat.UpdatedAt).ToList();
        if (visible.Count == 0)
        {
            HistoryHost.Children.Add(HistoryPlaceholder("search"));
            return;
        }

        foreach (var chat in visible)
            HistoryHost.Children.Add(BuildChatRow(chat));
    }

    private Border HistoryPlaceholder(string glyph)
    {
        var tile = new Border
        {
            Width = 46,
            Height = 46,
            CornerRadius = new CornerRadius(15),
            Background = new SolidColorBrush(Color.FromRgb(0xF2, 0xEC, 0xE3)),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 22, 0, 12),
            ToolTip = L.T("ничего не найдено", "no matches")
        };
        tile.Child = new PathShape
        {
            Data = Geometry.Parse(Glyphs.PathData(glyph)),
            Width = 20,
            Height = 20,
            Stretch = Stretch.Uniform,
            Stroke = Muted,
            StrokeThickness = 1.7,
            Fill = Brushes.Transparent,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        };
        AutomationProperties.SetName(tile, L.T("ничего не найдено", "no matches"));
        return tile;
    }

    private UIElement BuildChatRow(ChatSession chat)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        string summary = string.Join(" · ", new[]
        {
            chat.Name,
            Meta(chat),
            string.IsNullOrWhiteSpace(chat.Workshop) ? "" : Path.GetFileName(chat.Workshop)
        }.Where(value => !string.IsNullOrWhiteSpace(value)));

        var open = new Button
        {
            Style = (Style)FindResource("PaperChip"),
            Height = 62,
            Margin = new Thickness(0, 0, 7, 0),
            Padding = new Thickness(8),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            ToolTip = summary
        };
        AutomationProperties.SetName(open, string.IsNullOrWhiteSpace(chat.Name)
            ? L.T("Открыть чат", "Open chat")
            : chat.Name);
        AutomationProperties.SetHelpText(open, L.T("открыть чат", "open chat"));

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var tile = HistoryTile(PrimaryGlyph(chat), 44, new SolidColorBrush(Color.FromRgb(0xE6, 0xEF, 0xCB)),
            Ink, 20);
        tile.Margin = new Thickness(0);
        row.Children.Add(tile);

        var text = new StackPanel
        {
            Margin = new Thickness(11, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        text.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(chat.Name) ? L.T("новый чат", "new chat") : chat.Name,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Ink,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        text.Children.Add(new TextBlock
        {
            Text = Meta(chat),
            FontSize = 10.5,
            Foreground = Muted,
            Margin = new Thickness(0, 3, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        Grid.SetColumn(text, 1);
        row.Children.Add(text);

        open.Content = row;
        open.Click += (_, _) => OpenChat(chat);
        Grid.SetColumn(open, 0);
        grid.Children.Add(open);

        var repeat = HistoryIconButton("M4,7 H14 A6,6 0 1 1 8,13 M4,3 V7 H8",
            L.T("Повторить последний запрос", "Repeat the last prompt"), Ink);
        repeat.Height = 62;
        repeat.Width = 46;
        repeat.Margin = new Thickness(0, 0, 7, 0);
        repeat.Click += (_, _) => RepeatChat(chat);
        Grid.SetColumn(repeat, 1);
        grid.Children.Add(repeat);

        var delete = HistoryIconButton("M3,5 H17 M7,5 V3 H13 V5 M5,5 L6,19 H14 L15,5 M8,8 V16 M12,8 V16",
            L.T("Удалить чат", "Delete chat"), Coral);
        delete.Height = 62;
        delete.Width = 46;
        delete.Click += (_, _) => DeleteChat(chat);
        Grid.SetColumn(delete, 2);
        grid.Children.Add(delete);

        Motion.In(grid, 10, 220);
        return grid;
    }

    private string Meta(ChatSession chat)
    {
        int count = chat.Turns.Count;
        string when = chat.UpdatedAt.ToLocalTime().ToString("dd.MM HH:mm");
        string messages = count switch
        {
            1 => L.T("1 сообщение", "1 message"),
            _ when count % 10 is 2 or 3 or 4 && count % 100 is not 12 and not 13 and not 14 =>
                count + L.T(" сообщения", " messages"),
            _ => count + L.T(" сообщений", " messages")
        };
        return messages + " · " + when;
    }

    private static string PrimaryGlyph(ChatSession chat)
    {
        var plan = chat.Turns.LastOrDefault(turn => turn.Plan != null)?.Plan;
        var icon = plan?.Icons
            .Select(Glyphs.Resolve)
            .FirstOrDefault(value => value != null);
        if (!string.IsNullOrWhiteSpace(icon))
            return icon;
        return plan != null ? "image" : "message-square";
    }

    private Border HistoryTile(string glyph, double size, Brush background, Brush stroke, double icon)
    {
        var tile = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size * 0.32),
            Background = background,
            Margin = new Thickness(0, 0, 5, 0)
        };
        tile.Child = new PathShape
        {
            Data = Geometry.Parse(Glyphs.PathData(glyph)),
            Width = icon,
            Height = icon,
            Stretch = Stretch.Uniform,
            Stroke = stroke,
            StrokeThickness = 1.8,
            Fill = Brushes.Transparent,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        };
        return tile;
    }

    private Button HistoryIconButton(string geometry, string hint, Brush stroke)
    {
        var button = new Button
        {
            Style = (Style)FindResource("PaperChip"),
            Width = 38,
            Height = 38,
            Padding = new Thickness(11),
            ToolTip = hint
        };
        AutomationProperties.SetName(button, hint);
        button.Content = new PathShape
        {
            Data = Geometry.Parse(geometry),
            Stretch = Stretch.Uniform,
            Stroke = stroke,
            StrokeThickness = 1.6,
            Fill = Brushes.Transparent,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        };
        return button;
    }

    private void RepeatChat(ChatSession chat)
    {
        var last = chat.Turns.LastOrDefault();
        if (last == null || string.IsNullOrWhiteSpace(last.Prompt))
            return;
        Input.Text = last.Prompt;
        Input.CaretIndex = Input.Text.Length;
        HideAllOverlays(false);
        Input.Focus();
    }

    private async void DeleteChat(ChatSession chat)
    {
        if (_busy)
            return;
        if (!await Task.Run(() => ChatStore.Delete(chat.Id)))
        {
            App.Log(new IOException("Chat could not be deleted."));
            return;
        }
        _chats.RemoveAll(item => item.Id == chat.Id);
        if (_chat != null && _chat.Id == chat.Id)
        {
            _chat = null;
            _conversation.Clear();
            Input.Clear();
            ClearFeed();
        }
        RenderHistory();
    }

    private void UpdateHistoryFilterVisual()
    {
        HistoryProjectFilter.Background = _historyProjectOnly
            ? new SolidColorBrush(Color.FromRgb(0xE4, 0xF0, 0xB9))
            : new SolidColorBrush(Color.FromRgb(0xF6, 0xF1, 0xE9));
    }

    private static string NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "";
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch
        {
            return "";
        }
    }
}

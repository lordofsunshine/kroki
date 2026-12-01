using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Kroki.Core;
using Kroki.Render;
using Path = System.Windows.Shapes.Path;

namespace Kroki.Ui;

public sealed class FeedPanel : Border
{
    private static readonly Brush Lime = new SolidColorBrush(Color.FromRgb(0xC9, 0xF5, 0x3B));
    private static readonly Brush Coral = new SolidColorBrush(Color.FromRgb(0xFF, 0x5C, 0x38));
    private static readonly Brush Ink = new SolidColorBrush(Color.FromRgb(0x24, 0x22, 0x1F));
    private static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(0x8C, 0x87, 0x80));

    private ActionEvent _model;
    private readonly Grid _row;
    private readonly TextBlock _count;
    private readonly Border _tile;
    private readonly Path _tileIcon;
    private readonly Grid _indicator;
    private readonly StackPanel _counts;
    private readonly DispatcherTimer _holdTimer;
    private bool _xrayEnabled = true;
    private int _repeat;

    public event Action<ActionEvent>? XrayRequested;

    public ActionKind Kind => _model.Kind;

    public FeedPanel(ActionEvent model)
    {
        _model = model;
        CornerRadius = new CornerRadius(16);
        Margin = new Thickness(0, 0, 8, 8);
        BorderThickness = new Thickness(1);
        BorderBrush = new SolidColorBrush(Color.FromRgb(0xE7, 0xDE, 0xD2));
        Background = new LinearGradientBrush(Color.FromRgb(0xFF, 0xFD, 0xF9), Color.FromRgb(0xF9, 0xF4, 0xEC), 90);
        Padding = new Thickness(10, 8, 12, 8);
        SnapsToDevicePixels = true;
        MaxWidth = 330;
        HorizontalAlignment = HorizontalAlignment.Left;

        _row = new Grid();
        _row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        _row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _count = new TextBlock
        {
            Width = 24,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = Muted,
            TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };
        Grid.SetColumn(_count, 0);
        _row.Children.Add(_count);

        _tile = new Border
        {
            Width = 42,
            Height = 40,
            CornerRadius = new CornerRadius(13),
            Background = new SolidColorBrush(Color.FromRgb(0xE8, 0xE0, 0xD9))
        };
        _tileIcon = new Path
        {
            Stretch = Stretch.Uniform,
            Stroke = Ink,
            StrokeThickness = 2,
            Fill = Brushes.Transparent,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Margin = new Thickness(11)
        };
        _tile.Child = _tileIcon;
        Grid.SetColumn(_tile, 1);
        _row.Children.Add(_tile);

        _counts = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0)
        };
        Grid.SetColumn(_counts, 3);
        _row.Children.Add(_counts);

        _indicator = new Grid { Width = 28, Height = 28, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        Grid.SetColumn(_indicator, 4);
        _row.Children.Add(_indicator);

        Child = _row;

        _holdTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(520) };
        _holdTimer.Tick += (_, _) =>
        {
            _holdTimer.Stop();
            if (_xrayEnabled)
                XrayRequested?.Invoke(_model);
        };
        PreviewMouseLeftButtonDown += (_, _) =>
        {
            if (_xrayEnabled)
                _holdTimer.Start();
        };
        PreviewMouseLeftButtonUp += (_, _) => _holdTimer.Stop();
        MouseLeave += (_, _) => _holdTimer.Stop();
        MouseLeftButtonUp += (_, _) =>
        {
            if (_model.Status is ActionStatus.Failed or ActionStatus.Denied)
                XrayRequested?.Invoke(_model);
        };

        Update(model);
    }

    public void SetXrayEnabled(bool enabled)
    {
        _xrayEnabled = enabled;
        if (!enabled)
            _holdTimer.Stop();
        AutomationProperties.SetHelpText(this, enabled
            ? L.T("удерживайте для подробностей", "hold for details")
            : L.T("подробности доступны через X-Ray", "details are available through X-Ray"));
    }

    public void AddRepeat()
    {
        _repeat++;
        Update(_model);
    }

    public void Update(ActionEvent model)
    {
        _model = model;

        bool failed = model.Status is ActionStatus.Failed or ActionStatus.Denied;
        int operations = _repeat + 1;

        _count.Text = operations > 1 ? operations + "×" : "";
        _count.Foreground = Ink;

        _tileIcon.Data = Geometry.Parse(Glyphs.PathData(L.Glyph(model.Kind)));
        _tileIcon.Stroke = failed ? Coral : Ink;
        _tile.Background = failed
            ? new SolidColorBrush(Color.FromRgb(0xF7, 0xE2, 0xDC))
            : model.Status == ActionStatus.Done
                ? new SolidColorBrush(Color.FromRgb(0xE6, 0xEF, 0xCB))
                : new SolidColorBrush(Color.FromRgb(0xE8, 0xE0, 0xD9));

        _counts.Children.Clear();
        if (model.Added > 0)
            _counts.Children.Add(Chip("+" + model.Added, Lime, Ink));
        if (model.Removed > 0)
            _counts.Children.Add(Chip("−" + model.Removed, new SolidColorBrush(Color.FromRgb(0xF3, 0xDB, 0xD4)), Coral));

        if (failed)
        {
            string code = CodeOf(model);
            if (code.Length > 0)
                _counts.Children.Add(Chip(code, new SolidColorBrush(Color.FromRgb(0xF6, 0xE2, 0xDC)), Coral));
        }

        BuildIndicator(model);
        ToolTip = string.Join(" · ", new[]
        {
            L.KindLabel(model.Kind, L.Lang),
            model.Label,
            model.Info
        }.Where(value => !string.IsNullOrWhiteSpace(value)));
        Opacity = model.Status == ActionStatus.Pending ? 0.92 : 1.0;
        AutomationProperties.SetName(this, operations + " × " + L.KindLabel(model.Kind, L.Lang) + ". " + model.Label + ". " + model.Info);
        AutomationProperties.SetHelpText(this, failed
            ? L.T("нажмите, чтобы узнать причину", "click for the reason")
            : L.T("удерживайте, чтобы увидеть детали", "hold to see details"));
    }

    private static string CodeOf(ActionEvent model)
    {
        if (model.ReturnCode is int code)
            return code.ToString();
        var parts = model.Info.Split('·');
        var last = parts.Length > 1 ? parts[^1].Trim() : "";
        return last.Length == 3 && last.All(char.IsDigit) ? last : "";
    }

    private static Border Chip(string text, Brush background, Brush foreground)
    {
        return new Border
        {
            Background = background,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(5, 2, 5, 2),
            Margin = new Thickness(0, 0, 3, 0),
            Child = new TextBlock { Text = text, FontSize = 11, Foreground = foreground, FontWeight = FontWeights.SemiBold }
        };
    }

    private void BuildIndicator(ActionEvent model)
    {
        _indicator.Children.Clear();
        switch (model.Status)
        {
            case ActionStatus.Done:
            {
                var circle = new Border
                {
                    Width = 26,
                    Height = 26,
                    CornerRadius = new CornerRadius(13),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(0xB9, 0xE8, 0x2C)),
                    BorderThickness = new Thickness(1.5)
                };
                circle.Child = new Path
                {
                    Data = Geometry.Parse("M4.5,12.5 L10,18 L19.5,7"),
                    Stroke = new SolidColorBrush(Color.FromRgb(0x2F, 0x3A, 0x15)),
                    StrokeThickness = 2,
                    Stretch = Stretch.Uniform,
                    Margin = new Thickness(7),
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    StrokeLineJoin = PenLineJoin.Round
                };
                _indicator.Children.Add(circle);
                break;
            }
            case ActionStatus.Running:
            {
                var dot = new Border
                {
                    Width = 15,
                    Height = 15,
                    CornerRadius = new CornerRadius(8),
                    Background = Lime,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                var pulse = new DoubleAnimation(0.35, 1, TimeSpan.FromMilliseconds(420))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever
                };
                dot.BeginAnimation(OpacityProperty, pulse);
                _indicator.Children.Add(dot);
                break;
            }
            case ActionStatus.Failed:
            case ActionStatus.Denied:
            {
                var circle = new Border
                {
                    Width = 26,
                    Height = 26,
                    CornerRadius = new CornerRadius(13),
                    BorderBrush = Coral,
                    BorderThickness = new Thickness(1.6)
                };
                circle.Child = new Path
                {
                    Data = Geometry.Parse("M6.5,6.5 L17.5,17.5 M17.5,6.5 L6.5,17.5"),
                    Stroke = Coral,
                    StrokeThickness = 2,
                    Stretch = Stretch.Uniform,
                    Margin = new Thickness(7),
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round
                };
                _indicator.Children.Add(circle);
                break;
            }
            default:
            {
                var dot = new Border
                {
                    Width = 11,
                    Height = 11,
                    CornerRadius = new CornerRadius(6),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(0xB7, 0xAD, 0xA2)),
                    BorderThickness = new Thickness(1.6),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                _indicator.Children.Add(dot);
                break;
            }
        }
    }
}

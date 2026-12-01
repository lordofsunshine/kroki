using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Kroki.Ui;

public static class Hint
{
    private sealed record Entry(WeakReference<FrameworkElement> Target, string Key);

    private static readonly List<Entry> Items = new();
    private static readonly ConditionalWeakTable<FrameworkElement, object> Hooked = new();
    private static readonly DispatcherTimer Hover = new() { Interval = TimeSpan.FromMilliseconds(600) };

    private static FrameworkElement? _root;
    private static Border? _bubble;
    private static Path? _bubbleGlyph;
    private static TextBlock? _bubbleText;
    private static Canvas? _labels;
    private static FrameworkElement? _hoverTarget;

    public static bool HintsEnabled { get; set; } = true;

    public static readonly DependencyProperty KeyProperty = DependencyProperty.RegisterAttached(
        "Key", typeof(string), typeof(Hint), new PropertyMetadata(null, OnKeyChanged));

    public static void SetKey(DependencyObject element, string? value) => element.SetValue(KeyProperty, value);

    public static string? GetKey(DependencyObject element) => (string?)element.GetValue(KeyProperty);

    static Hint()
    {
        Hover.Tick += (_, _) =>
        {
            Hover.Stop();
            if (_hoverTarget != null && _hoverTarget.IsMouseOver)
                ShowAt(_hoverTarget);
        };
    }

    public static void Attach(FrameworkElement root, Border bubble, Path glyph, TextBlock text, Canvas labels)
    {
        _root = root;
        _bubble = bubble;
        _bubbleGlyph = glyph;
        _bubbleText = text;
        _labels = labels;
    }

    public static void Hide()
    {
        Hover.Stop();
        _hoverTarget = null;
        if (_bubble != null)
            _bubble.Visibility = Visibility.Collapsed;
        ClearLabels();
    }

    private static void ClearLabels()
    {
        if (_labels == null)
            return;
        for (int i = _labels.Children.Count - 1; i >= 0; i--)
        {
            if (!ReferenceEquals(_labels.Children[i], _bubble))
                _labels.Children.RemoveAt(i);
        }
        _labels.Visibility = Visibility.Collapsed;
    }

    public static void ShowLabels()
    {
        if (_labels == null || _root == null)
            return;
        ClearLabels();
        foreach (var entry in Items.ToArray())
        {
            if (!entry.Target.TryGetTarget(out var element) || !element.IsVisible || element.ActualWidth <= 0)
                continue;
            Point origin;
            try
            {
                origin = element.TranslatePoint(new Point(0, 0), _root);
            }
            catch (InvalidOperationException)
            {
                continue;
            }

            var chip = Chip(entry.Key);
            _labels.Children.Add(chip);
            chip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var size = chip.DesiredSize;
            double x = element.ActualWidth < 60
                ? origin.X + element.ActualWidth + 6
                : origin.X + element.ActualWidth / 2 - size.Width / 2;
            double y = origin.Y + element.ActualHeight / 2 - size.Height / 2;
            x = Math.Clamp(x, 6, Math.Max(6, _root.ActualWidth - size.Width - 6));
            y = Math.Clamp(y, 6, Math.Max(6, _root.ActualHeight - size.Height - 6));
            Canvas.SetLeft(chip, x);
            Canvas.SetTop(chip, y);
        }
        _labels.Visibility = Visibility.Visible;
    }

    private static Border Chip(string key)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new Path
        {
            Data = Geometry.Parse(Render.Glyphs.PathData(L.HintGlyph(key))),
            Width = 13,
            Height = 13,
            Stretch = Stretch.Uniform,
            Stroke = new SolidColorBrush(Color.FromRgb(0x24, 0x22, 0x1F)),
            StrokeThickness = 1.7,
            Fill = Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Center,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        });
        row.Children.Add(new TextBlock
        {
            Text = L.Word(key),
            FontSize = 11.5,
            Foreground = new SolidColorBrush(Color.FromRgb(0x24, 0x22, 0x1F)),
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        return new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0xF9, 0xF3, 0xEB)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xDE, 0xD4, 0xC6)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(8, 3, 9, 3),
            Child = row,
            Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 12,
                ShadowDepth = 3,
                Opacity = 0.28
            }
        };
    }

    private static void OnKeyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element || e.NewValue is not string key || string.IsNullOrWhiteSpace(key))
            return;
        Items.RemoveAll(x => !x.Target.TryGetTarget(out var alive) || ReferenceEquals(alive, element));
        Items.Add(new Entry(new WeakReference<FrameworkElement>(element), key));
        Hook(element, key);
    }

    private static void Hook(FrameworkElement element, string key)
    {
        if (Hooked.TryGetValue(element, out _))
            return;
        Hooked.Add(element, new object());
        element.MouseEnter += (_, _) =>
        {
            _hoverTarget = element;
            Hover.Stop();
            Hover.Start();
        };
        element.MouseLeave += (_, _) =>
        {
            if (!ReferenceEquals(_hoverTarget, element))
                return;
            Hover.Stop();
            _hoverTarget = null;
            if (_bubble != null)
                _bubble.Visibility = Visibility.Collapsed;
        };
        element.PreviewMouseDown += (_, _) => Hide();
        element.LostKeyboardFocus += (_, _) =>
        {
            if (_bubble != null)
                _bubble.Visibility = Visibility.Collapsed;
        };
        element.IsVisibleChanged += (_, _) =>
        {
            if (_bubble != null)
                _bubble.Visibility = Visibility.Collapsed;
        };
    }

    private static void ShowAt(FrameworkElement element)
    {
        if (!HintsEnabled || _root == null || _bubble == null || _bubbleGlyph == null || _bubbleText == null)
            return;
        if (!element.IsVisible || element.ActualWidth <= 0)
            return;
        string? key = GetKey(element);
        if (string.IsNullOrWhiteSpace(key))
            return;

        _bubbleGlyph.Data = Geometry.Parse(Render.Glyphs.PathData(L.HintGlyph(key)));
        _bubbleText.Text = L.Word(key);
        _bubble.Visibility = Visibility.Visible;
        _bubble.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = _bubble.DesiredSize;

        Point origin;
        try
        {
            origin = element.TranslatePoint(new Point(0, 0), _root);
        }
        catch (InvalidOperationException)
        {
            return;
        }

        bool rail = origin.X < 110;
        double x = rail ? origin.X + element.ActualWidth + 10 : origin.X + element.ActualWidth / 2 - size.Width / 2;
        double y = rail
            ? origin.Y + element.ActualHeight / 2 - size.Height / 2
            : origin.Y - size.Height - 8;
        if (!rail && y < 8)
            y = origin.Y + element.ActualHeight + 8;
        x = Math.Clamp(x, 8, Math.Max(8, _root.ActualWidth - size.Width - 8));
        y = Math.Clamp(y, 8, Math.Max(8, _root.ActualHeight - size.Height - 8));
        Canvas.SetLeft(_bubble, x);
        Canvas.SetTop(_bubble, y);
    }
}

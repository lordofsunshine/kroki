using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Kroki.Ui;

public static class Motion
{
    private static readonly Duration Fast = TimeSpan.FromMilliseconds(190);
    private static readonly Duration Normal = TimeSpan.FromMilliseconds(240);

    public static void In(FrameworkElement element, double offset = 14, double milliseconds = 260)
    {
        element.Opacity = 0;
        var transform = new TranslateTransform(0, offset);
        element.RenderTransform = transform;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        element.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(milliseconds)) { EasingFunction = ease });
        transform.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(offset, 0, TimeSpan.FromMilliseconds(milliseconds)) { EasingFunction = ease });
    }

    public static void Show(FrameworkElement element, double from = 0.96)
    {
        element.Visibility = Visibility.Visible;
        element.Opacity = 0;
        element.RenderTransformOrigin = new Point(0.5, 0.5);
        var transform = new ScaleTransform(from, from);
        element.RenderTransform = transform;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        element.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(0, 1, Fast) { EasingFunction = ease });
        transform.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(from, 1, Normal) { EasingFunction = ease });
        transform.BeginAnimation(ScaleTransform.ScaleYProperty,
            new DoubleAnimation(from, 1, Normal) { EasingFunction = ease });
    }

    public static void Dim(FrameworkElement element)
    {
        element.Visibility = Visibility.Visible;
        element.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(0, 1, Fast) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
    }
}

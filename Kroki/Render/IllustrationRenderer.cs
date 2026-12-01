using System.Windows;
using System.Windows.Media;
using Kroki.Core;

namespace Kroki.Render;

internal static class IllustrationRenderer
{
    public static void DrawBackground(DrawingContext context, Rect area, string setting)
    {
        var background = setting switch
        {
            "outdoor" => Frozen(0xEA, 0xEE, 0xDD),
            "indoor" => Frozen(0xF3, 0xE9, 0xD9),
            _ => SceneStyle.Paper
        };
        context.DrawRoundedRectangle(background, null, area, 20, 20);
    }

    public static void DrawObject(DrawingContext context, VisualNode node, Rect rect, double opacity)
    {
        if (opacity <= 0.01 || rect.Width < 4 || rect.Height < 4)
            return;
        if (node.Shapes is not { Count: > 0 })
            return;

        context.PushOpacity(Math.Clamp(opacity, 0, 1));
        VectorDrawingRenderer.DrawFitted(context, node.Shapes, rect);
        context.Pop();
    }

    private static SolidColorBrush Frozen(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }
}

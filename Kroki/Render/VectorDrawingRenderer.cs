using System.Windows;
using System.Windows.Media;
using Kroki.Core;

namespace Kroki.Render;

internal static class VectorDrawingRenderer
{
    public static void Draw(DrawingContext context, IEnumerable<VisualShape>? shapes, Rect bounds)
    {
        if (shapes == null || bounds.Width <= 0 || bounds.Height <= 0)
            return;
        DrawMapped(context, shapes.ToList(), bounds,
            new Matrix(bounds.Width / 1000.0, 0, 0, bounds.Height / 1000.0, bounds.X, bounds.Y));
    }

    public static void DrawFitted(DrawingContext context, IEnumerable<VisualShape>? shapes, Rect bounds)
    {
        if (shapes == null || bounds.Width <= 0 || bounds.Height <= 0)
            return;
        var list = shapes.ToList();
        var content = ShapeMeasure.Bounds(list);
        if (content == null)
        {
            Draw(context, list, bounds);
            return;
        }

        var source = content.Value;
        double scale = Math.Min(bounds.Width / source.Width, bounds.Height / source.Height);
        DrawMapped(context, list, bounds, new Matrix(scale, 0, 0, scale,
            bounds.X + (bounds.Width - source.Width * scale) / 2 - source.X * scale,
            bounds.Y + (bounds.Height - source.Height * scale) / 2 - source.Y * scale));
    }

    private static void DrawMapped(DrawingContext context, IReadOnlyList<VisualShape> shapes, Rect bounds, Matrix matrix)
    {
        context.PushClip(new RectangleGeometry(bounds));
        context.PushTransform(new MatrixTransform(matrix));
        foreach (var shape in shapes.Select((shape, index) => (shape, index))
                     .OrderBy(item => item.shape.Layer)
                     .ThenBy(item => item.index))
            DrawShape(context, shape.shape, 0);
        context.Pop();
        context.Pop();
    }

    private static void DrawShape(DrawingContext context, VisualShape shape, int depth)
    {
        if (shape == null || depth > 4)
            return;

        double opacity = Math.Clamp(shape.Opacity ?? 1, 0, 1);
        if (opacity <= 0.01)
            return;

        bool pushedOpacity = opacity < 0.999;
        if (pushedOpacity)
            context.PushOpacity(opacity);

        double rotation = shape.Rotation ?? 0;
        double translateX = shape.TranslateX ?? 0;
        double translateY = shape.TranslateY ?? 0;
        double scaleX = shape.ScaleX ?? 1;
        double scaleY = shape.ScaleY ?? 1;
        bool pushedTransform = Math.Abs(rotation) > 0.01 || Math.Abs(translateX) > 0.01 ||
            Math.Abs(translateY) > 0.01 || Math.Abs(scaleX - 1) > 0.001 || Math.Abs(scaleY - 1) > 0.001;
        if (pushedTransform)
        {
            var transform = new TransformGroup();
            transform.Children.Add(new ScaleTransform(scaleX, scaleY, 500, 500));
            if (Math.Abs(rotation) > 0.01)
                transform.Children.Add(new RotateTransform(rotation, 500, 500));
            if (Math.Abs(translateX) > 0.01 || Math.Abs(translateY) > 0.01)
                transform.Children.Add(new TranslateTransform(translateX, translateY));
            transform.Freeze();
            context.PushTransform(transform);
        }

        bool pushedClip = false;
        var clip = CreateGeometry(shape.Clip, true);
        if (clip != null)
        {
            context.PushClip(clip);
            pushedClip = true;
        }

        if (shape.Kind == "group")
        {
            foreach (var child in shape.Children.Select((child, index) => (child, index))
                         .OrderBy(item => item.child.Layer)
                         .ThenBy(item => item.index))
                DrawShape(context, child.child, depth + 1);
        }
        else
        {
            var fill = GetFillBrush(shape);
            var stroke = GetPen(shape.Stroke, shape.StrokeWidth ?? 3);
            switch (shape.Kind)
            {
                case "ellipse":
                {
                    var rect = ShapeRect(shape);
                    if (rect.Width > 0 && rect.Height > 0)
                        context.DrawEllipse(fill, stroke, new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2),
                            rect.Width / 2, rect.Height / 2);
                    break;
                }
                case "rect":
                {
                    var rect = ShapeRect(shape);
                    if (rect.Width > 0 && rect.Height > 0)
                    {
                        double radius = Math.Clamp(shape.Radius ?? 0, 0, Math.Min(rect.Width, rect.Height) / 2);
                        context.DrawRoundedRectangle(fill, stroke, rect, radius, radius);
                    }
                    break;
                }
                case "polygon":
                case "line":
                    DrawPolyline(context, shape.Points, fill, stroke, shape.Kind == "polygon");
                    break;
                case "path":
                    DrawPath(context, shape.Commands, fill, stroke);
                    break;
            }
        }

        if (pushedClip)
            context.Pop();
        if (pushedTransform)
            context.Pop();
        if (pushedOpacity)
            context.Pop();
    }

    private static Rect ShapeRect(VisualShape shape)
    {
        double x = shape.X ?? 0;
        double y = shape.Y ?? 0;
        double width = shape.Width ?? 0;
        double height = shape.Height ?? 0;
        return new Rect(x, y, Math.Max(0, width), Math.Max(0, height));
    }

    private static void DrawPolyline(DrawingContext context, IReadOnlyList<VisualPoint> points,
        Brush? fill, Pen? pen, bool closed)
    {
        if (points.Count < (closed ? 3 : 2))
            return;

        var geometry = new StreamGeometry();
        using (var builder = geometry.Open())
        {
            builder.BeginFigure(new Point(points[0].X, points[0].Y), fill != null && closed, closed);
            for (int i = 1; i < points.Count; i++)
                builder.LineTo(new Point(points[i].X, points[i].Y), true, false);
        }
        if (geometry.CanFreeze)
            geometry.Freeze();
        context.DrawGeometry(fill, pen, geometry);
    }

    private static void DrawPath(DrawingContext context, IReadOnlyList<VisualPathCommand> commands,
        Brush? fill, Pen? pen)
    {
        var geometry = CreateGeometry(commands, fill != null);
        if (geometry != null)
            context.DrawGeometry(fill, pen, geometry);
    }

    private static StreamGeometry? CreateGeometry(IReadOnlyList<VisualPathCommand>? commands, bool filled)
    {
        if (commands == null || commands.Count < 2)
            return null;

        var geometry = new StreamGeometry { FillRule = FillRule.EvenOdd };
        bool figureOpen = false;
        using (var builder = geometry.Open())
        {
            foreach (var command in commands)
            {
                switch (command.Op)
                {
                    case "M":
                        builder.BeginFigure(new Point(command.X!.Value, command.Y!.Value), filled, false);
                        figureOpen = true;
                        break;
                    case "L" when figureOpen:
                        builder.LineTo(new Point(command.X!.Value, command.Y!.Value), true, false);
                        break;
                    case "C" when figureOpen:
                        builder.BezierTo(
                            new Point(command.X1!.Value, command.Y1!.Value),
                            new Point(command.X2!.Value, command.Y2!.Value),
                            new Point(command.X!.Value, command.Y!.Value), true, false);
                        break;
                    case "Q" when figureOpen:
                        builder.QuadraticBezierTo(
                            new Point(command.X1!.Value, command.Y1!.Value),
                            new Point(command.X!.Value, command.Y!.Value), true, false);
                        break;
                    case "Z" when figureOpen:
                        builder.Close();
                        figureOpen = false;
                        break;
                }
            }
        }
        if (geometry.CanFreeze)
            geometry.Freeze();
        return geometry;
    }

    private static Brush? GetFillBrush(VisualShape shape)
    {
        if (shape.Gradient is not { } gradient ||
            !TryGetColor(gradient.Start, out var start) || !TryGetColor(gradient.End, out var end))
            return GetBrush(shape.Fill);

        var brush = new LinearGradientBrush(start, end,
            new Point(gradient.X1, gradient.Y1), new Point(gradient.X2, gradient.Y2))
        {
            MappingMode = BrushMappingMode.Absolute
        };
        brush.Freeze();
        return brush;
    }

    private static Brush? GetBrush(string? value)
    {
        if (!TryGetColor(value, out var color))
            return null;
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Pen? GetPen(string? value, double width)
    {
        var brush = GetBrush(value);
        if (brush == null)
            return null;
        var pen = new Pen(brush, Math.Clamp(width, 0.5, 32))
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        pen.Freeze();
        return pen;
    }

    private static bool TryGetColor(string? value, out Color color)
    {
        color = Colors.Transparent;
        if (string.IsNullOrWhiteSpace(value) || value.Equals("none", StringComparison.OrdinalIgnoreCase))
            return false;
        var text = value.Trim();
        if (text.Length is not (7 or 9) || text[0] != '#')
            return false;
        try
        {
            if (text.Length == 7)
            {
                color = Color.FromRgb(
                    Convert.ToByte(text.Substring(1, 2), 16),
                    Convert.ToByte(text.Substring(3, 2), 16),
                    Convert.ToByte(text.Substring(5, 2), 16));
            }
            else
            {
                color = Color.FromArgb(
                    Convert.ToByte(text.Substring(1, 2), 16),
                    Convert.ToByte(text.Substring(3, 2), 16),
                    Convert.ToByte(text.Substring(5, 2), 16),
                    Convert.ToByte(text.Substring(7, 2), 16));
            }
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}

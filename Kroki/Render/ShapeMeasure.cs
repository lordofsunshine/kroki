using System.Windows;
using System.Windows.Media;
using Kroki.Core;

namespace Kroki.Render;

internal static class ShapeMeasure
{
    public static Rect? Bounds(IEnumerable<VisualShape>? shapes)
    {
        Rect? total = null;
        if (shapes == null)
            return null;
        foreach (var shape in shapes)
            Union(ref total, Measure(shape, Matrix.Identity, 0));
        return total != null && total.Value.Width >= 1 && total.Value.Height >= 1 ? total : null;
    }

    private static Rect? Measure(VisualShape? shape, Matrix parent, int depth)
    {
        if (shape == null || depth > 4)
            return null;

        var matrix = Local(shape);
        matrix.Append(parent);

        if (shape.Kind == "group")
        {
            Rect? children = null;
            foreach (var child in shape.Children)
                Union(ref children, Measure(child, matrix, depth + 1));
            return children;
        }

        double stroke = Math.Max(0.5, shape.StrokeWidth ?? 3) / 2;
        Rect? bounds = null;
        switch (shape.Kind)
        {
            case "ellipse":
            case "rect":
            {
                var rect = new Rect(shape.X ?? 0, shape.Y ?? 0,
                    Math.Max(0, shape.Width ?? 0), Math.Max(0, shape.Height ?? 0));
                if (rect.Width <= 0 || rect.Height <= 0)
                    return null;
                rect.Inflate(stroke, stroke);
                Add(ref bounds, Transform(matrix, rect));
                break;
            }
            case "polygon":
            case "line":
                foreach (var point in shape.Points)
                    Add(ref bounds, matrix.Transform(new Point(point.X, point.Y)));
                if (bounds != null)
                {
                    var grown = bounds.Value;
                    grown.Inflate(stroke, stroke);
                    bounds = grown;
                }
                break;
            case "path":
                foreach (var command in shape.Commands)
                {
                    Add(ref bounds, Transform(matrix, command.X, command.Y));
                    Add(ref bounds, Transform(matrix, command.X1, command.Y1));
                    Add(ref bounds, Transform(matrix, command.X2, command.Y2));
                }
                if (bounds != null)
                {
                    var grown = bounds.Value;
                    grown.Inflate(stroke, stroke);
                    bounds = grown;
                }
                break;
        }
        return bounds;
    }

    private static Matrix Local(VisualShape shape)
    {
        var matrix = Matrix.Identity;
        double scaleX = Math.Clamp(shape.ScaleX ?? 1, 0.05, 20);
        double scaleY = Math.Clamp(shape.ScaleY ?? 1, 0.05, 20);
        double rotation = shape.Rotation ?? 0;
        double translateX = shape.TranslateX ?? 0;
        double translateY = shape.TranslateY ?? 0;
        if (Math.Abs(scaleX - 1) > 0.001 || Math.Abs(scaleY - 1) > 0.001)
            matrix.ScaleAt(scaleX, scaleY, 500, 500);
        if (Math.Abs(rotation) > 0.01)
            matrix.RotateAt(rotation, 500, 500);
        if (Math.Abs(translateX) > 0.01 || Math.Abs(translateY) > 0.01)
            matrix.Translate(translateX, translateY);
        return matrix;
    }

    private static Point? Transform(Matrix matrix, double? x, double? y)
    {
        return x.HasValue && y.HasValue ? matrix.Transform(new Point(x.Value, y.Value)) : null;
    }

    private static Rect Transform(Matrix matrix, Rect rect)
    {
        var bounds = Rect.Empty;
        bounds.Union(matrix.Transform(rect.TopLeft));
        bounds.Union(matrix.Transform(rect.TopRight));
        bounds.Union(matrix.Transform(rect.BottomLeft));
        bounds.Union(matrix.Transform(rect.BottomRight));
        return bounds;
    }

    private static void Add(ref Rect? bounds, Point? point)
    {
        if (point == null)
            return;
        Add(ref bounds, new Rect(point.Value, point.Value));
    }

    private static void Add(ref Rect? bounds, Rect rect)
    {
        if (rect.IsEmpty)
            return;
        if (bounds == null)
            bounds = rect;
        else
        {
            var grown = bounds.Value;
            grown.Union(rect);
            bounds = grown;
        }
    }

    private static void Union(ref Rect? total, Rect? value)
    {
        if (value == null)
            return;
        if (total == null)
            total = value;
        else
        {
            var grown = total.Value;
            grown.Union(value.Value);
            total = grown;
        }
    }
}

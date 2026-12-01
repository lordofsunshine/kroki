using System.Windows;
using Kroki.Core;

namespace Kroki.Render;

internal static class IllustrationLayout
{
    public static List<(VisualNode Node, Rect Bounds)> Place(IReadOnlyList<VisualNode> nodes, Rect area)
    {
        var placed = new List<(VisualNode Node, Rect Bounds)>(nodes.Count);
        var subjects = nodes.Where(node => node != null && node.Shapes is { Count: > 0 }).ToList();
        if (subjects.Count == 0 || area.Width < 20 || area.Height < 20)
            return placed;

        int columns = subjects.Count <= 3 ? subjects.Count : subjects.Count <= 6 ? 3 : 4;
        int rows = (subjects.Count + columns - 1) / columns;
        double rowHeight = area.Height / rows;
        double side = Math.Min(20, area.Width * 0.04);
        double gap = Math.Max(10, area.Width * 0.035);

        for (int row = 0; row < rows; row++)
        {
            int start = row * columns;
            int count = Math.Min(columns, subjects.Count - start);
            var aspects = new double[count];
            var widths = new double[count];
            var heights = new double[count];

            for (int i = 0; i < count; i++)
            {
                var node = subjects[start + i];
                aspects[i] = Aspect(node);
                heights[i] = Math.Min(rowHeight * 0.92, rowHeight * 0.86 * Scale(node));
                widths[i] = heights[i] * aspects[i];
            }

            double available = Math.Max(40, area.Width - side * 2 - gap * (count - 1));
            double total = 0;
            for (int i = 0; i < count; i++)
                total += widths[i];
            if (total > available && total > 0)
            {
                double factor = available / total;
                for (int i = 0; i < count; i++)
                {
                    widths[i] *= factor;
                    heights[i] *= factor;
                }
                total = available;
            }

            double baseline = area.Y + rowHeight * (row + 1) - Math.Max(6, rowHeight * 0.08);
            double x = area.X + (area.Width - total - gap * (count - 1)) / 2;
            for (int i = 0; i < count; i++)
            {
                var bounds = new Rect(
                    Math.Max(area.X + 2, x),
                    Math.Max(area.Y + 2, baseline - heights[i]),
                    Math.Max(12, widths[i]),
                    Math.Max(12, heights[i]));
                placed.Add((subjects[start + i], bounds));
                x += widths[i] + gap;
            }
        }

        return placed;
    }

    private static double Aspect(VisualNode node)
    {
        var bounds = ShapeMeasure.Bounds(node.Shapes);
        if (bounds == null || bounds.Value.Height < 1)
            return 1;
        return Math.Clamp(bounds.Value.Width / bounds.Value.Height, 0.36, 2.6);
    }

    private static double Scale(VisualNode node)
    {
        double scale = node.Scale ?? 1;
        if (!double.IsFinite(scale))
            return 1;
        return Math.Clamp(Math.Sqrt(Math.Clamp(scale, 0.55, 1.45)), 0.8, 1.2);
    }
}

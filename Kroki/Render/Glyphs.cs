using System.Windows;
using System.Windows.Media;

namespace Kroki.Render;

public static class Glyphs
{
    private static readonly Dictionary<string, Geometry> Cache = new(StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["doc"] = "file-text",
        ["cross"] = "x",
        ["plane"] = "send",
        ["speaker"] = "volume-2",
        ["chevrons"] = "chevrons-right",
        ["frame"] = "maximize",
        ["question"] = "circle-help",
        ["cap"] = "graduation-cap",
        ["coin"] = "coins",
        ["fuel"] = "fuel",
        ["gear"] = "settings",
        ["gear3"] = "settings",
        ["spark"] = "sparkles",
        ["spark2"] = "sparkles",
        ["bolt"] = "zap",
        ["person"] = "user",
        ["chart"] = "chart-column",
        ["arrow"] = "arrow-right",
        ["chat"] = "message-square",
        ["layers"] = "layers",
        ["copy"] = "copy",
        ["open"] = "external-link",
        ["key2"] = "key",
        ["help"] = "circle-help",
        ["speed"] = "chevrons-right",
        ["play2"] = "play",
        ["undo"] = "undo-2",
        ["code"] = "code",
        ["terminal"] = "terminal",
        ["sliders"] = "sliders-horizontal",
        ["folder"] = "folder",
        ["file"] = "file",
        ["check"] = "check",
        ["search"] = "search",
        ["globe"] = "globe",
        ["clock"] = "clock",
        ["play"] = "play",
        ["camera"] = "camera",
        ["eye"] = "eye",
        ["scan"] = "scan",
        ["film"] = "film",
        ["image"] = "image",
        ["minus"] = "minus",
        ["pen"] = "pencil",
        ["write"] = "pencil",
        ["cup"] = "coffee",
        ["mug"] = "coffee",
        ["tea"] = "coffee",
        ["drink"] = "coffee",
        ["book-open"] = "book",
        ["light"] = "lightbulb",
        ["idea"] = "lightbulb",
        ["money"] = "coins",
        ["cash"] = "coins",
        ["speedometer"] = "gauge",
        ["mail-open"] = "mail",
        ["chat-bubble"] = "message-square"
    };

    public static bool Has(string id) => Resolve(id) != null;

    public static string PathData(string id)
    {
        var name = Resolve(id) ?? "circle-help";
        return Lucide.PathData(name);
    }

    public static string ResolveOrDefault(string? id, string fallback = "circle-help")
    {
        return Resolve(id) ?? Resolve(fallback) ?? "circle-help";
    }

    public static IReadOnlyCollection<string> Ids => Lucide.Ids;

    public static string? Resolve(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return null;
        var key = id.Trim();
        if (Lucide.Has(key))
            return key;
        return Aliases.TryGetValue(key, out var alias) ? alias : null;
    }

    public static void Draw(DrawingContext dc, string glyph, Rect rect, Brush stroke, double thickness, Brush? fill = null)
    {
        if (string.IsNullOrWhiteSpace(glyph))
            glyph = "circle-help";

        if (glyph.Equals("dot", StringComparison.OrdinalIgnoreCase))
        {
            var brush = fill ?? stroke;
            dc.DrawEllipse(brush, null, new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2), rect.Width * 0.16, rect.Width * 0.16);
            return;
        }

        var name = Resolve(glyph) ?? "circle-help";
        if (!Cache.TryGetValue(name, out var geometry))
        {
            geometry = Geometry.Parse(Lucide.PathData(name));
            Cache[name] = geometry;
        }

        if (geometry.IsEmpty())
            return;

        double scale = Math.Min(rect.Width, rect.Height) / 24.0;
        double offsetX = rect.X + (rect.Width - 24 * scale) / 2;
        double offsetY = rect.Y + (rect.Height - 24 * scale) / 2;
        dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, offsetX, offsetY));
        var pen = new Pen(stroke, thickness / scale)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        dc.DrawGeometry(null, pen, geometry);
        dc.Pop();
    }
}

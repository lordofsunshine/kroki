using System.Windows;
using System.Windows.Media;
using Kroki.Core;

namespace Kroki.Render;

internal enum NodeRole
{
    Object,
    Action,
    Decision,
    Result,
    Error
}

internal static class SceneStyle
{
    public static readonly Brush Ink = Frozen(0x24, 0x22, 0x1F);
    public static readonly Brush Muted = Frozen(0x8C, 0x87, 0x80);
    public static readonly Brush Lime = Frozen(0xC9, 0xF5, 0x3B);
    public static readonly Brush LimeSoft = Frozen(0xF0, 0xF7, 0xD6);
    public static readonly Brush Coral = Frozen(0xFF, 0x5C, 0x38);
    public static readonly Brush CoralSoft = Frozen(0xF9, 0xE2, 0xDA);
    public static readonly Brush TileFill = Frozen(0xEF, 0xE8, 0xDF);
    public static readonly Brush TileEdge = Frozen(0xE2, 0xD9, 0xCE);
    public static readonly Brush Line = Frozen(0xC9, 0xC0, 0xB5);
    public static readonly Brush Paper = Frozen(0xFB, 0xF7, 0xF1);
    public static readonly Brush Dot = Frozen(0xE9, 0xE0, 0xD3);
    public static readonly Brush Bracket = Frozen(0xDC, 0xD2, 0xC4);
    public static readonly Brush Shadow = new SolidColorBrush(Color.FromArgb(0x14, 0x24, 0x22, 0x1F));
    public static readonly Brush LinkSoft = new SolidColorBrush(Color.FromArgb(0x20, 0x24, 0x22, 0x1F));
    public static readonly Brush Glow = new SolidColorBrush(Color.FromArgb(0x38, 0xC9, 0xF5, 0x3B));
    public static readonly Brush Badge = new SolidColorBrush(Color.FromArgb(0xE8, 0xF2, 0xEB, 0xE1));

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    public static NodeRole RoleOf(VisualNode node, string kind)
    {
        switch ((node.Role ?? "").Trim().ToLowerInvariant())
        {
            case "action":
                return NodeRole.Action;
            case "decision":
                return NodeRole.Decision;
            case "result":
                return NodeRole.Result;
            case "error":
                return NodeRole.Error;
            case "object":
                return NodeRole.Object;
        }

        if (node.Accent && kind is "cause" or "beforeafter")
            return NodeRole.Result;
        return kind switch
        {
            "flow" or "sequence" or "cycle" or "layers" => NodeRole.Action,
            "choice" => NodeRole.Decision,
            _ => NodeRole.Object
        };
    }

    public static Point Center(Rect rect) => new(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);

    public static Point MoveToward(Point from, Point to, double distance)
    {
        double dx = to.X - from.X;
        double dy = to.Y - from.Y;
        double length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 0.01)
            return from;
        return new Point(from.X + dx / length * distance, from.Y + dy / length * distance);
    }

    public static void DrawNode(DrawingContext dc, Rect rect, VisualNode node, NodeRole role,
        bool accent, bool hovered, double opacity)
    {
        if (opacity <= 0.02 || rect.Width < 4 || rect.Height < 4)
            return;

        dc.PushOpacity(Math.Clamp(opacity, 0, 1));
        bool error = role == NodeRole.Error;

        if (accent)
            dc.DrawEllipse(Glow, null, Center(rect), rect.Width * 0.66, rect.Height * 0.74);

        switch (role)
        {
            case NodeRole.Object:
                DrawObject(dc, rect, node, accent, hovered, error);
                break;
            case NodeRole.Action:
                DrawAction(dc, rect, node, accent, hovered, error, false);
                break;
            case NodeRole.Decision:
                DrawDecision(dc, rect, node, accent, hovered, error);
                break;
            case NodeRole.Result:
                DrawAction(dc, rect, node, accent, hovered, error, true);
                break;
            default:
                DrawAction(dc, rect, node, accent, hovered, true, false);
                break;
        }

        dc.Pop();
    }

    private static void DrawObject(DrawingContext dc, Rect rect, VisualNode node, bool accent, bool hovered, bool error)
    {
        var center = Center(rect);
        double radius = Math.Min(rect.Width, rect.Height) / 2 - 1;
        dc.DrawEllipse(Shadow, null, new Point(center.X + 2, center.Y + 3), radius, radius);
        var fill = error ? CoralSoft : accent ? LimeSoft : Paper;
        var edge = error ? Coral : accent ? Lime : hovered ? Ink : TileEdge;
        double thickness = accent || error ? 2 : hovered ? 2 : 1.2;
        dc.DrawEllipse(fill, new Pen(edge, thickness), center, radius, radius);
        if (accent)
            dc.DrawEllipse(Glow, null, center, radius * 0.72, radius * 0.72);
        double icon = Math.Clamp(radius * 1.05, 12, 46);
        Glyphs.Draw(dc, node.Glyph,
            new Rect(center.X - icon / 2, center.Y - icon / 2, icon, icon), error ? Coral : Ink, 1.85);
    }

    private static void DrawAction(DrawingContext dc, Rect rect, VisualNode node, bool accent, bool hovered,
        bool error, bool result)
    {
        double radius = Math.Min(15, rect.Height * 0.34);
        dc.DrawRoundedRectangle(Shadow, null,
            new Rect(rect.X + 2, rect.Y + 3, rect.Width, rect.Height), radius, radius);
        var fill = error ? CoralSoft : accent ? LimeSoft : Paper;
        var edge = error ? Coral : accent ? Lime : hovered ? Ink : TileEdge;
        double thickness = accent || error ? 1.9 : hovered ? 1.9 : 1.1;
        dc.DrawRoundedRectangle(fill, new Pen(edge, thickness), rect, radius, radius);
        double icon = Math.Clamp(Math.Min(rect.Width, rect.Height) * 0.44, 14, 42);
        var iconRect = new Rect(rect.X + (rect.Width - icon) / 2, rect.Y + (rect.Height - icon) / 2, icon, icon);
        if (result)
            iconRect = new Rect(rect.X + rect.Width * 0.2, rect.Y + rect.Height * 0.24,
                icon * 0.86, icon * 0.86);
        Glyphs.Draw(dc, node.Glyph, iconRect, error ? Coral : Ink, 1.8);

        if (result)
        {
            double badge = Math.Clamp(Math.Min(rect.Width, rect.Height) * 0.3, 12, 19);
            var center = new Point(rect.Right - badge * 0.7, rect.Bottom - badge * 0.72);
            dc.DrawEllipse(Lime, null, center, badge, badge);
            Glyphs.Draw(dc, error ? "x" : "check",
                new Rect(center.X - badge * 0.58, center.Y - badge * 0.58, badge * 1.16, badge * 1.16),
                error ? Coral : Ink, 2.4);
        }

        if (error && !result)
        {
            double badge = 9;
            var center = new Point(rect.Right - badge * 0.8, rect.Y + badge * 0.8);
            dc.DrawEllipse(Coral, null, center, badge, badge);
            Glyphs.Draw(dc, "x",
                new Rect(center.X - badge * 0.55, center.Y - badge * 0.55, badge * 1.1, badge * 1.1),
                Paper, 2.2);
        }
    }

    private static void DrawDecision(DrawingContext dc, Rect rect, VisualNode node, bool accent, bool hovered, bool error)
    {
        var center = Center(rect);
        double halfW = Math.Max(8, rect.Width / 2 - 2);
        double halfH = Math.Max(8, rect.Height / 2 - 2);
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(center.X, center.Y - halfH), true, true);
            ctx.LineTo(new Point(center.X + halfW, center.Y), true, false);
            ctx.LineTo(new Point(center.X, center.Y + halfH), true, false);
            ctx.LineTo(new Point(center.X - halfW, center.Y), true, false);
        }
        geometry.Freeze();

        var shifted = new StreamGeometry();
        using (var ctx = shifted.Open())
        {
            ctx.BeginFigure(new Point(center.X + 2, center.Y - halfH + 3), true, true);
            ctx.LineTo(new Point(center.X + halfW + 2, center.Y + 3), true, false);
            ctx.LineTo(new Point(center.X + 2, center.Y + halfH + 3), true, false);
            ctx.LineTo(new Point(center.X - halfW + 2, center.Y + 3), true, false);
        }
        shifted.Freeze();
        dc.DrawGeometry(Shadow, null, shifted);

        if (accent)
            dc.DrawEllipse(Glow, null, center, halfW * 0.92, halfH * 0.92);
        var fill = error ? CoralSoft : accent ? Lime : hovered ? LimeSoft : TileFill;
        var edge = error ? Coral : accent ? Lime : hovered ? Ink : TileEdge;
        dc.DrawGeometry(fill, new Pen(edge, accent || error || hovered ? 2 : 1.2), geometry);

        double icon = Math.Clamp(Math.Min(halfW, halfH) * 0.95, 12, 34);
        Glyphs.Draw(dc, node.Glyph,
            new Rect(center.X - icon / 2, center.Y - icon / 2, icon, icon), error ? Coral : Ink, 1.9);
    }

    public static void DrawArrow(DrawingContext dc, Point from, Point to, Brush brush, double thickness,
        bool dashed = false, bool head = true, double headSize = 7)
    {
        double length = Math.Sqrt(Math.Pow(to.X - from.X, 2) + Math.Pow(to.Y - from.Y, 2));
        if (length < 2)
            return;

        var pen = new Pen(brush, thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        if (dashed)
            pen.DashStyle = new DashStyle(new[] { 4.0, 3.0 }, 0);
        dc.DrawLine(pen, from, to);

        if (!head)
            return;
        double angle = Math.Atan2(to.Y - from.Y, to.X - from.X);
        var p1 = new Point(to.X - headSize * Math.Cos(angle - 0.44), to.Y - headSize * Math.Sin(angle - 0.44));
        var p2 = new Point(to.X - headSize * Math.Cos(angle + 0.44), to.Y - headSize * Math.Sin(angle + 0.44));
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(to, true, true);
            ctx.LineTo(p1, true, false);
            ctx.LineTo(p2, true, false);
        }
        geometry.Freeze();
        dc.DrawGeometry(brush, null, geometry);
    }

    public static void DrawCheck(DrawingContext dc, Point center, double radius, bool error)
    {
        dc.DrawEllipse(error ? Coral : Lime, null, center, radius, radius);
        Glyphs.Draw(dc, error ? "x" : "check",
            new Rect(center.X - radius * 0.62, center.Y - radius * 0.62, radius * 1.24, radius * 1.24),
            error ? Paper : Ink, 2.4);
    }
}

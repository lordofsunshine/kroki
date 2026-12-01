using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Kroki.Core;

namespace Kroki.Render;

public sealed class SceneView : FrameworkElement
{
    private static readonly Typeface Face = new(new FontFamily("Segoe UI"),
        FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);
    private static readonly Typeface BoldFace = new(new FontFamily("Segoe UI"),
        FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    private readonly Dictionary<string, (Rect Rect, VisualNode Node)> _hits = new(StringComparer.Ordinal);
    private readonly DispatcherTimer _timer;
    private DrawingGroup? _backgroundDrawing;
    private DrawingGroup? _illustrationBackground;
    private Size _backgroundSize;
    private Size _illustrationCacheSize;
    private readonly List<IllustrationItem> _illustrationItems = new();
    private VisualScene _scene;
    private double _reveal = 1;
    private DateTime _started;
    private string? _hover;
    private string? _pinned;
    private string? _active;
    private HashSet<string> _related = new(StringComparer.Ordinal);
    private int _total;
    private Rect _area;

    public SceneView(VisualScene scene)
    {
        _scene = scene;
        SnapsToDevicePixels = true;
        Focusable = true;
        ClipToBounds = true;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16.667) };
        _timer.Tick += OnTick;
        Loaded += (_, _) => Restart();
        MouseMove += OnMouseMove;
        MouseLeave += OnMouseLeave;
        MouseLeftButtonDown += OnMouseDown;
        AutomationProperties.SetName(this, string.IsNullOrWhiteSpace(scene.Caption)
            ? scene.Kind
            : scene.Caption);
    }

    public BitmapSource Still(int width, int height)
    {
        _timer.Stop();
        _reveal = 1;
        _hover = null;
        _pinned = null;
        _active = null;
        _related.Clear();
        Width = width;
        Height = height;
        Measure(new Size(width, height));
        Arrange(new Rect(0, 0, width, height));
        UpdateLayout();
        var bitmap = new RenderTargetBitmap(width * 2, height * 2, 192, 192, PixelFormats.Pbgra32);
        bitmap.Render(this);
        bitmap.Freeze();
        return bitmap;
    }

    private void Restart()
    {
        _timer.Stop();
        _reveal = 0;
        _started = DateTime.UtcNow;
        _timer.Start();
        InvalidateVisual();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        double elapsed = (DateTime.UtcNow - _started).TotalMilliseconds;
        _reveal = Math.Clamp(elapsed / 950.0, 0, 1);
        if (_reveal >= 1)
            _timer.Stop();
        InvalidateVisual();
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        var point = e.GetPosition(this);
        string? found = null;
        foreach (var pair in _hits)
        {
            if (pair.Value.Rect.Contains(point))
            {
                found = pair.Key;
                break;
            }
        }
        if (found == _hover)
            return;
        _hover = found;
        UpdateActiveState();
        Cursor = found == null ? Cursors.Arrow : Cursors.Hand;
        InvalidateVisual();
    }

    private void OnMouseLeave(object sender, MouseEventArgs e)
    {
        if (_hover == null)
            return;
        _hover = null;
        UpdateActiveState();
        Cursor = Cursors.Arrow;
        InvalidateVisual();
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_hover == null)
        {
            _pinned = null;
            UpdateActiveState();
            InvalidateVisual();
            return;
        }
        _pinned = _pinned == _hover ? null : _hover;
        UpdateActiveState();
        Focus();
        InvalidateVisual();
    }

    private void UpdateActiveState()
    {
        _active = _pinned ?? _hover;
        _related = new HashSet<string>(StringComparer.Ordinal);
        if (_active == null)
            return;

        _related.Add(_active);
        foreach (var link in _scene.Links ?? new List<VisualLink>())
        {
            if (link.From == _active)
                _related.Add(link.To);
            if (link.To == _active)
                _related.Add(link.From);
        }
    }

    private void DrawBackground(DrawingContext dc, Rect area)
    {
        dc.DrawDrawing(GetBackground(area));
    }

    private DrawingGroup GetBackground(Rect area)
    {
        if (_backgroundDrawing != null && _backgroundSize == RenderSize)
            return _backgroundDrawing;

        var drawing = new DrawingGroup();
        using (var context = drawing.Open())
        {
            DrawDots(context, area);
            DrawFrame(context, area);
        }
        if (drawing.CanFreeze)
            drawing.Freeze();
        _backgroundDrawing = drawing;
        _backgroundSize = RenderSize;
        return drawing;
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (ActualWidth <= 10 || ActualHeight <= 10)
            return;

        _area = new Rect(10, 10, Math.Max(10, ActualWidth - 20), Math.Max(10, ActualHeight - 20));
        var nodes = _scene.Nodes ?? new List<VisualNode>();
        if (nodes.Count == 0)
            return;

        _total = nodes.Count;
        try
        {
            if (string.Equals(_scene.Kind, "illustration", StringComparison.OrdinalIgnoreCase))
                RenderIllustrationCache(dc, _area, nodes);
            else
            {
                _hits.Clear();
                DrawBackground(dc, _area);
                RenderScene(dc, _area, nodes);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError("Scene rendering failed: {0}", ex);
            try
            {
                _hits.Clear();
                RenderSequence(dc, _area, nodes);
            }
            catch (Exception fallback)
            {
                System.Diagnostics.Trace.TraceError("Scene fallback rendering failed: {0}", fallback);
            }
        }

        KindBadge(dc, _area);
        DrawHoverCard(dc, _area);
    }

    private void RenderScene(DrawingContext dc, Rect area, List<VisualNode> nodes)
    {
        string kind = (_scene.Kind ?? "flow").Trim().ToLowerInvariant();
        switch (kind)
        {
            case "illustration":
                RenderIllustrationCache(dc, area, nodes);
                break;
            case "sequence":
                RenderSequence(dc, area, nodes);
                break;
            case "graph":
                RenderGraph(dc, area, nodes);
                break;
            case "radial":
                RenderRadial(dc, area, nodes);
                break;
            case "tree":
            case "hierarchy":
                RenderTree(dc, area, nodes);
                break;
            case "beforeafter":
                RenderBeforeAfter(dc, area, nodes);
                break;
            case "anatomy":
                RenderAnatomy(dc, area, nodes);
                break;
            case "spatial":
                RenderSpatial(dc, area, nodes);
                break;
            case "compare":
                RenderCompare(dc, area, nodes);
                break;
            case "quantity":
                RenderQuantity(dc, area, nodes);
                break;
            case "timeline":
                RenderTimeline(dc, area, nodes);
                break;
            case "cycle":
                RenderCycle(dc, area, nodes);
                break;
            case "cause":
                RenderCause(dc, area, nodes);
                break;
            case "balance":
                RenderBalance(dc, area, nodes);
                break;
            case "threshold":
                RenderThreshold(dc, area, nodes);
                break;
            case "choice":
                RenderChoice(dc, area, nodes);
                break;
            case "composition":
                RenderComposition(dc, area, nodes);
                break;
            case "layers":
                RenderLayers(dc, area, nodes);
                break;
            default:
                if ((_scene.Links?.Count ?? 0) > 0)
                    RenderLayered(dc, area, nodes);
                else
                    RenderSequence(dc, area, nodes);
                break;
        }
    }

    private double Dpi => VisualTreeHelper.GetDpi(this).PixelsPerDip;

    private FormattedText Text(string? text, double size, Brush brush, double width,
        bool bold = false, TextAlignment align = TextAlignment.Left, int maxLines = 2)
    {
        var formatted = new FormattedText(text ?? "", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            bold ? BoldFace : Face, size, brush, Dpi)
        {
            MaxTextWidth = Math.Max(10, width),
            MaxLineCount = Math.Max(1, maxLines),
            Trimming = TextTrimming.CharacterEllipsis,
            TextAlignment = align
        };
        return formatted;
    }

    private double NodeOpacity(string id, int index)
    {
        double appear = _reveal >= 1 ? 1 : Math.Clamp(_reveal * (_total + 0.6) - index, 0, 1);
        double focus = _active == null || _active == id || _related.Contains(id) ? 1 : 0.22;
        return appear * focus;
    }

    private void Register(string id, Rect rect, VisualNode node)
    {
        _hits[id] = (rect, node);
    }

    private static Point EdgePoint(Rect rect, Point target)
    {
        var center = SceneStyle.Center(rect);
        double dx = target.X - center.X;
        double dy = target.Y - center.Y;
        if (Math.Abs(dx) < 0.01 && Math.Abs(dy) < 0.01)
            return center;
        double rx = Math.Max(4, rect.Width / 2 - 2);
        double ry = Math.Max(4, rect.Height / 2 - 2);
        double t = 1 / Math.Sqrt(dx * dx / (rx * rx) + dy * dy / (ry * ry));
        return new Point(center.X + dx * t, center.Y + dy * t);
    }

    private void DrawLinks(DrawingContext dc, IReadOnlyDictionary<string, Rect> rects, bool dashed = false)
    {
        if (_scene.Links == null || _scene.Links.Count == 0)
            return;
        double alpha = Math.Clamp((_reveal - 0.1) * 1.7, 0, 1);
        if (alpha <= 0.02)
            return;

        foreach (var link in _scene.Links)
        {
            if (!rects.TryGetValue(link.From, out var fromRect) || !rects.TryGetValue(link.To, out var toRect))
                continue;
            bool connected = _active != null && (_active == link.From || _active == link.To);
            double opacity = _active == null || connected ? alpha : alpha * 0.16;
            if (opacity <= 0.02)
                continue;

            dc.PushOpacity(opacity);
            var start = EdgePoint(fromRect, SceneStyle.Center(toRect));
            var end = EdgePoint(toRect, SceneStyle.Center(fromRect));
            dc.DrawLine(new Pen(SceneStyle.LinkSoft, connected ? 5.5 : 4)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            }, start, end);
            SceneStyle.DrawArrow(dc, start, end,
                connected ? SceneStyle.Ink : SceneStyle.Line,
                connected ? 2.1 : 1.5,
                dashed || link.Dashed);
            if (!link.Dashed)
                dc.DrawEllipse(SceneStyle.Lime, null, SceneStyle.MoveToward(start, end, 9), 2.4, 2.4);
            dc.Pop();
        }
    }

    private void RenderSequence(DrawingContext dc, Rect area, List<VisualNode> nodes)
    {
        int count = nodes.Count;
        int columns = count <= 3 ? count : area.Width >= 520 ? 3 : 2;
        int rows = (count + columns - 1) / columns;
        double gapX = Math.Min(30, area.Width * 0.06);
        double gapY = Math.Min(24, area.Height * 0.08);
        double cardWidth = Math.Min(196, (area.Width - gapX * (columns - 1)) / columns);
        double cardHeight = Math.Clamp(
            Math.Min(cardWidth * 0.8, (area.Height - gapY * (rows - 1)) / rows * 0.8), 52, 150);
        double totalWidth = cardWidth * columns + gapX * (columns - 1);
        double totalHeight = cardHeight * rows + gapY * (rows - 1);
        double startX = area.X + (area.Width - totalWidth) / 2;
        double startY = area.Y + (area.Height - totalHeight) / 2;
        var rects = new Dictionary<string, Rect>(StringComparer.Ordinal);
        var ordered = new List<VisualNode>();

        for (int i = 0; i < count; i++)
        {
            int row = i / columns;
            int slot = i % columns;
            int column = row % 2 == 0 ? slot : columns - slot - 1;
            var rect = new Rect(startX + column * (cardWidth + gapX),
                startY + row * (cardHeight + gapY), cardWidth, cardHeight);
            rects[nodes[i].Id] = rect;
            ordered.Add(nodes[i]);
        }

        if (_scene.Links.Count == 0)
        {
            for (int i = 0; i < ordered.Count - 1; i++)
            {
                var current = rects[ordered[i].Id];
                var next = rects[ordered[i + 1].Id];
                Point from;
                Point to;
                if (Math.Abs(current.Y - next.Y) < 1)
                {
                    bool forward = next.X > current.X;
                    from = new Point(forward ? current.Right + 1 : current.Left - 1, current.Y + current.Height / 2);
                    to = new Point(forward ? next.Left - 2 : next.Right + 2, next.Y + next.Height / 2);
                }
                else
                {
                    from = new Point(current.X + current.Width / 2, current.Bottom + 1);
                    to = new Point(next.X + next.Width / 2, next.Y - 2);
                }
                dc.DrawLine(new Pen(SceneStyle.LinkSoft, 4)
                {
                    StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round
                }, from, to);
                SceneStyle.DrawArrow(dc, from, to, SceneStyle.Line, 1.5);
                dc.DrawEllipse(SceneStyle.Lime, null, from, 2.2, 2.2);
            }
        }

        for (int i = 0; i < ordered.Count; i++)
        {
            var node = ordered[i];
            var rect = rects[node.Id];
            NodeRole role = SceneStyle.RoleOf(node, "sequence");
            SceneStyle.DrawNode(dc, rect, node, role, node.Accent, _active == node.Id, NodeOpacity(node.Id, i));
            Register(node.Id, rect, node);
            DrawStepBadge(dc, rect, i + 1, NodeOpacity(node.Id, i));
        }
        DrawLinks(dc, rects);
    }

    private static void DrawStepBadge(DrawingContext dc, Rect rect, int number, double opacity)
    {
        if (opacity <= 0.03)
            return;
        dc.PushOpacity(opacity);
        var center = new Point(rect.X + 11, rect.Y + 11);
        dc.DrawEllipse(SceneStyle.Paper, new Pen(SceneStyle.TileEdge, 1), center, 8.5, 8.5);
        var text = new FormattedText(number.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight, Face, 9.5, SceneStyle.Muted, 1.0)
        {
            TextAlignment = TextAlignment.Center
        };
        dc.DrawText(text, new Point(center.X - text.Width / 2, center.Y - text.Height / 2));
        dc.Pop();
    }

    private void RenderLayered(DrawingContext dc, Rect area, List<VisualNode> nodes)
    {
        var byId = nodes.ToDictionary(node => node.Id, StringComparer.Ordinal);
        var outgoing = nodes.ToDictionary(node => node.Id, _ => new List<string>(), StringComparer.Ordinal);
        var indegree = nodes.ToDictionary(node => node.Id, _ => 0, StringComparer.Ordinal);
        var depth = nodes.ToDictionary(node => node.Id, _ => 0, StringComparer.Ordinal);

        foreach (var link in _scene.Links ?? new List<VisualLink>())
        {
            if (!byId.ContainsKey(link.From) || !byId.ContainsKey(link.To))
                continue;
            outgoing[link.From].Add(link.To);
            indegree[link.To]++;
        }

        var queue = new Queue<string>(nodes.Where(node => indegree[node.Id] == 0).Select(node => node.Id));
        int processed = 0;
        while (queue.Count > 0)
        {
            string current = queue.Dequeue();
            processed++;
            foreach (var target in outgoing[current])
            {
                depth[target] = Math.Max(depth[target], depth[current] + 1);
                indegree[target]--;
                if (indegree[target] == 0)
                    queue.Enqueue(target);
            }
        }

        if (processed != nodes.Count)
        {
            foreach (var node in nodes)
                depth[node.Id] = 0;
        }

        var groups = nodes.GroupBy(node => depth[node.Id]).OrderBy(group => group.Key)
            .Select(group => group.ToList()).ToList();
        if (groups.Count > 3 || groups.Count == 0)
        {
            RenderGraph(dc, area, nodes);
            return;
        }

        int maxRows = groups.Max(group => group.Count);
        double cardWidth = Math.Min(150, (area.Width - 40 * (groups.Count - 1)) / groups.Count - 6);
        double cardHeight = Math.Clamp(area.Height / maxRows - 10, 38, 72);
        double columnGap = groups.Count > 1 ? Math.Max(24, area.Width * 0.07) : 0;
        double totalWidth = groups.Count * cardWidth + Math.Max(0, groups.Count - 1) * columnGap;
        double startX = area.X + (area.Width - totalWidth) / 2;
        var rects = new Dictionary<string, Rect>(StringComparer.Ordinal);

        for (int column = 0; column < groups.Count; column++)
        {
            var group = groups[column];
            double blockHeight = group.Count * cardHeight + Math.Max(0, group.Count - 1) * 12;
            double startY = area.Y + (area.Height - blockHeight) / 2;
            for (int row = 0; row < group.Count; row++)
            {
                rects[group[row].Id] = new Rect(startX + column * (cardWidth + columnGap),
                    startY + row * (cardHeight + 12), cardWidth, cardHeight);
            }
        }

        DrawLinks(dc, rects);
        for (int i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            var role = SceneStyle.RoleOf(node, _scene.Kind ?? "flow");
            SceneStyle.DrawNode(dc, rects[node.Id], node, role, node.Accent, _active == node.Id, NodeOpacity(node.Id, i));
            Register(node.Id, rects[node.Id], node);
        }
    }

    private void RenderGraph(DrawingContext dc, Rect area, List<VisualNode> nodes)
    {
        var center = SceneStyle.Center(area);
        double size = Math.Clamp(Math.Min(area.Width, area.Height) / (nodes.Count + 1.4), 30, 66);
        double radiusX = area.Width / 2 - size * 0.62 - 4;
        double radiusY = area.Height / 2 - size * 0.62 - 4;
        var rects = new Dictionary<string, Rect>(StringComparer.Ordinal);

        if (nodes.Count == 1)
        {
            rects[nodes[0].Id] = CenterRect(center, size * 1.5);
        }
        else
        {
            for (int i = 0; i < nodes.Count; i++)
            {
                double angle = -Math.PI / 2 + i * Math.PI * 2 / nodes.Count;
                var point = new Point(center.X + Math.Cos(angle) * radiusX, center.Y + Math.Sin(angle) * radiusY);
                rects[nodes[i].Id] = CenterRect(point, size);
            }
        }

        DrawLinks(dc, rects);
        for (int i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            var role = SceneStyle.RoleOf(node, _scene.Kind ?? "flow");
            SceneStyle.DrawNode(dc, rects[node.Id], node, role, node.Accent, _active == node.Id, NodeOpacity(node.Id, i));
            Register(node.Id, rects[node.Id], node);
        }
    }

    private void RenderRadial(DrawingContext dc, Rect area, List<VisualNode> nodes)
    {
        var center = SceneStyle.Center(area);
        var subject = nodes[0];
        double main = Math.Clamp(Math.Min(area.Width, area.Height) * 0.32, 56, 108);
        double radiusX = area.Width / 2 - main * 0.4 - 18;
        double radiusY = area.Height / 2 - main * 0.4 - 14;
        var rects = new Dictionary<string, Rect>(StringComparer.Ordinal);
        rects[subject.Id] = CenterRect(center, main);

        double detail = Math.Clamp(Math.Min(area.Width, area.Height) * 0.2, 34, 58);
        var dashPen = new Pen(SceneStyle.Line, 1.2) { DashStyle = DashStyles.Dash };
        var points = new List<Point>();
        int others = nodes.Count - 1;

        for (int i = 0; i < others; i++)
        {
            double angle = -Math.PI / 2 + i * Math.PI * 2 / Math.Max(1, others);
            var point = new Point(center.X + Math.Cos(angle) * radiusX, center.Y + Math.Sin(angle) * radiusY);
            points.Add(point);
            rects[nodes[i + 1].Id] = CenterRect(point, detail);
        }

        for (int i = 0; i < points.Count; i++)
        {
            bool hasLink = (_scene.Links ?? new List<VisualLink>()).Any(link =>
                (link.From == subject.Id && link.To == nodes[i + 1].Id) ||
                (link.To == subject.Id && link.From == nodes[i + 1].Id));
            if (!hasLink)
            {
                dc.DrawLine(dashPen, SceneStyle.MoveToward(center, points[i], main * 0.52),
                    SceneStyle.MoveToward(points[i], center, detail * 0.55));
                dc.DrawEllipse(SceneStyle.Lime, null, SceneStyle.MoveToward(center, points[i], main * 0.54), 2.2, 2.2);
            }
        }

        DrawLinks(dc, rects);
        SceneStyle.DrawNode(dc, rects[subject.Id], subject, NodeRole.Object, true,
            _active == subject.Id, NodeOpacity(subject.Id, 0));
        Register(subject.Id, rects[subject.Id], subject);
        for (int i = 0; i < others; i++)
        {
            var node = nodes[i + 1];
            SceneStyle.DrawNode(dc, rects[node.Id], node, SceneStyle.RoleOf(node, "radial"), node.Accent,
                _active == node.Id, NodeOpacity(node.Id, i + 1));
            Register(node.Id, rects[node.Id], node);
        }
    }

    private void RenderTree(DrawingContext dc, Rect area, List<VisualNode> nodes)
    {
        var links = _scene.Links ?? new List<VisualLink>();
        var depth = nodes.ToDictionary(node => node.Id, _ => 0, StringComparer.Ordinal);
        var children = nodes.ToDictionary(node => node.Id, _ => new List<string>(), StringComparer.Ordinal);

        if (links.Count > 0)
        {
            var indegree = nodes.ToDictionary(node => node.Id, _ => 0, StringComparer.Ordinal);
            foreach (var link in links)
            {
                if (!depth.ContainsKey(link.From) || !depth.ContainsKey(link.To) || link.From == link.To)
                    continue;
                children[link.From].Add(link.To);
                indegree[link.To]++;
            }

            var roots = nodes.Where(node => indegree[node.Id] == 0).Select(node => node.Id).ToList();
            if (roots.Count == 0)
                roots.Add(nodes[0].Id);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var queue = new Queue<(string Id, int Level)>();
            foreach (var root in roots)
                queue.Enqueue((root, 0));
            while (queue.Count > 0)
            {
                var (current, level) = queue.Dequeue();
                if (!seen.Add(current))
                    continue;
                depth[current] = level;
                foreach (var child in children[current])
                    queue.Enqueue((child, level + 1));
            }
        }
        else
        {
            depth[nodes[0].Id] = 0;
            for (int i = 1; i < nodes.Count; i++)
            {
                depth[nodes[i].Id] = 1;
                children[nodes[0].Id].Add(nodes[i].Id);
            }
        }

        var groups = nodes.GroupBy(node => depth[node.Id]).OrderBy(group => group.Key)
            .Select(group => group.ToList()).ToList();
        int levels = Math.Max(1, groups.Count);
        double rowHeight = area.Height / levels;
        double size = Math.Clamp(Math.Min(area.Width / (groups.Max(g => g.Count) + 1.2), rowHeight * 0.62), 30, 58);
        var rects = new Dictionary<string, Rect>(StringComparer.Ordinal);

        for (int level = 0; level < groups.Count; level++)
        {
            var group = groups[level];
            double width = group.Count * size + (group.Count - 1) * Math.Min(30, area.Width * 0.05);
            double startX = area.X + (area.Width - width) / 2;
            double y = area.Y + rowHeight * level + (rowHeight - size) / 2;
            for (int i = 0; i < group.Count; i++)
            {
                double x = group.Count == 1
                    ? area.X + (area.Width - size) / 2
                    : startX + i * (size + Math.Min(30, area.Width * 0.05));
                rects[group[i].Id] = new Rect(x, y, size, size);
            }
        }

        if (links.Count == 0 && nodes.Count > 1)
            DrawTreeBranches(dc, rects, nodes[0], children[nodes[0].Id]);

        foreach (var link in links)
        {
            if (!rects.TryGetValue(link.From, out var parent) || !rects.TryGetValue(link.To, out var child))
                continue;
            bool connected = _active != null && (_active == link.From || _active == link.To);
            double opacity = _active == null || connected ? Math.Clamp(_reveal * 1.5, 0, 1) : 0.14;
            dc.PushOpacity(opacity);
            var start = new Point(parent.X + parent.Width / 2, parent.Bottom);
            var end = new Point(child.X + child.Width / 2, child.Y);
            double midY = (start.Y + end.Y) / 2;
            var pen = new Pen(connected ? SceneStyle.Ink : SceneStyle.Line, connected ? 2 : 1.4) { DashStyle = link.Dashed ? DashStyles.Dash : null };
            dc.DrawLine(pen, start, new Point(start.X, midY));
            dc.DrawLine(pen, new Point(start.X, midY), new Point(end.X, midY));
            SceneStyle.DrawArrow(dc, new Point(end.X, midY), end, connected ? SceneStyle.Ink : SceneStyle.Line,
                connected ? 2 : 1.4, link.Dashed);
            dc.DrawEllipse(SceneStyle.Lime, null, new Point(start.X, start.Y + 5), 2, 2);
            dc.Pop();
        }

        for (int i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            var role = SceneStyle.RoleOf(node, _scene.Kind ?? "flow");
            SceneStyle.DrawNode(dc, rects[node.Id], node, role, node.Accent, _active == node.Id, NodeOpacity(node.Id, i));
            Register(node.Id, rects[node.Id], node);
        }
    }

    private void DrawTreeBranches(DrawingContext dc, IReadOnlyDictionary<string, Rect> rects, VisualNode root,
        IReadOnlyList<string> children)
    {
        if (!rects.TryGetValue(root.Id, out var parent))
            return;
        double alpha = Math.Clamp(_reveal * 1.5, 0, 1);
        dc.PushOpacity(alpha);
        var start = new Point(parent.X + parent.Width / 2, parent.Bottom);
        foreach (var id in children)
        {
            if (!rects.TryGetValue(id, out var child))
                continue;
            var end = new Point(child.X + child.Width / 2, child.Y);
            double midY = (start.Y + end.Y) / 2;
            var pen = new Pen(SceneStyle.Line, 1.4);
            dc.DrawLine(pen, start, new Point(start.X, midY));
            dc.DrawLine(pen, new Point(start.X, midY), new Point(end.X, midY));
            dc.DrawLine(pen, new Point(end.X, midY), end);
            dc.DrawEllipse(SceneStyle.Lime, null, new Point(end.X, end.Y - 5), 2, 2);
        }
        dc.Pop();
    }

    private void RenderBeforeAfter(DrawingContext dc, Rect area, List<VisualNode> nodes)
    {
        if (nodes.Count == 1)
        {
            var single = new Rect(area.X + area.Width / 2 - 44, area.Y + area.Height / 2 - 44, 88, 88);
            SceneStyle.DrawNode(dc, single, nodes[0], NodeRole.Object, true, _active == nodes[0].Id, 1);
            Register(nodes[0].Id, single, nodes[0]);
            return;
        }

        double gap = Math.Min(58, area.Width * 0.12);
        double panelWidth = (area.Width - gap) / 2;
        var left = new Rect(area.X, area.Y + 4, panelWidth, area.Height - 8);
        var right = new Rect(area.X + panelWidth + gap, area.Y + 4, panelWidth, area.Height - 8);
        dc.DrawRoundedRectangle(SceneStyle.TileFill, new Pen(SceneStyle.TileEdge, 1), left, 16, 16);
        dc.DrawRoundedRectangle(SceneStyle.LimeSoft, new Pen(SceneStyle.Lime, 1.8), right, 16, 16);

        double size = Math.Min(panelWidth * 0.62, area.Height * 0.58);
        var before = CenterRect(SceneStyle.Center(left), size);
        var after = CenterRect(new Point(SceneStyle.Center(right).X, SceneStyle.Center(right).Y), size);
        SceneStyle.DrawNode(dc, before, nodes[0], NodeRole.Object, false, _active == nodes[0].Id,
            NodeOpacity(nodes[0].Id, 0));
        Register(nodes[0].Id, before, nodes[0]);

        var others = nodes.Skip(1).Take(3).ToList();
        for (int i = 0; i < others.Count; i++)
        {
            var node = others[i];
            double nodeY = SceneStyle.Center(right).Y + (i - (others.Count - 1) / 2.0) * area.Height * 0.27;
            var rect = others.Count == 1
                ? after
                : CenterRect(new Point(after.X + after.Width / 2, nodeY), Math.Min(size, area.Height * 0.29));
            SceneStyle.DrawNode(dc, rect, node, i == others.Count - 1 ? NodeRole.Result : NodeRole.Object,
                true, _active == node.Id, NodeOpacity(node.Id, i + 1));
            Register(node.Id, rect, node);
        }

        var start = new Point(left.Right + 4, SceneStyle.Center(left).Y);
        var end = new Point(right.X - 8, SceneStyle.Center(right).Y);
        SceneStyle.DrawArrow(dc, start, end, SceneStyle.Ink, 2.4, false, true, 9);
        SceneStyle.DrawCheck(dc, new Point((start.X + end.X) / 2, start.Y), 11, false);
    }

    private void RenderAnatomy(DrawingContext dc, Rect area, List<VisualNode> nodes)
    {
        var frame = new Rect(area.X + 2, area.Y + 2, area.Width - 4, area.Height - 4);
        dc.DrawRoundedRectangle(SceneStyle.Shadow, null,
            new Rect(frame.X + 2, frame.Y + 3, frame.Width, frame.Height), 20, 20);
        dc.DrawRoundedRectangle(SceneStyle.Paper, new Pen(SceneStyle.Ink, 1.5), frame, 20, 20);

        var subject = nodes[0];
        var parts = nodes.Skip(1).Take(5).ToList();
        double leftWidth = parts.Count == 0 ? frame.Width : frame.Width * 0.38;
        double main = Math.Clamp(Math.Min(leftWidth * 0.72, frame.Height * 0.58), 46, 108);
        var mainRect = CenterRect(new Point(frame.X + leftWidth / 2, frame.Y + frame.Height / 2), main);
        SceneStyle.DrawNode(dc, mainRect, subject, NodeRole.Object, true, _active == subject.Id,
            NodeOpacity(subject.Id, 0));
        Register(subject.Id, mainRect, subject);

        if (parts.Count == 0)
            return;

        int columns = parts.Count <= 2 ? 1 : 2;
        int rows = (parts.Count + columns - 1) / columns;
        double cellGap = 12;
        double cellWidth = (frame.Right - mainRect.Right - 26 - cellGap * (columns - 1)) / columns;
        double cellHeight = Math.Min(58, (frame.Height - 30 - cellGap * (rows - 1)) / rows);
        double startX = mainRect.Right + 18;
        double startY = frame.Y + (frame.Height - (rows * cellHeight + (rows - 1) * cellGap)) / 2;

        var dashPen = new Pen(SceneStyle.Line, 1.1) { DashStyle = DashStyles.Dash };
        for (int i = 0; i < parts.Count; i++)
        {
            int column = i % columns;
            int row = i / columns;
            var rect = new Rect(startX + column * (cellWidth + cellGap), startY + row * (cellHeight + cellGap),
                cellWidth, cellHeight);
            var node = parts[i];
            var target = SceneStyle.Center(rect);
            dc.DrawLine(dashPen, SceneStyle.MoveToward(SceneStyle.Center(mainRect), target, main * 0.52),
                SceneStyle.MoveToward(target, SceneStyle.Center(mainRect), Math.Min(rect.Width, rect.Height) * 0.5));
            dc.DrawEllipse(SceneStyle.Lime, null, SceneStyle.MoveToward(target, SceneStyle.Center(mainRect),
                Math.Min(rect.Width, rect.Height) * 0.55), 2, 2);
            SceneStyle.DrawNode(dc, rect, node, SceneStyle.RoleOf(node, "anatomy"), node.Accent, _active == node.Id,
                NodeOpacity(node.Id, i + 1));
            Register(node.Id, rect, node);
        }
    }

    private void RenderSpatial(DrawingContext dc, Rect area, List<VisualNode> nodes)
    {
        double horizon = area.Y + area.Height * 0.58;
        dc.DrawLine(new Pen(SceneStyle.Line, 1.2) { DashStyle = DashStyles.Dash },
            new Point(area.X + 6, horizon), new Point(area.Right - 6, horizon));
        for (int zone = 1; zone <= 2; zone++)
        {
            double x = area.X + area.Width * zone / 3;
            dc.DrawLine(new Pen(SceneStyle.Dot, 1.4) { DashStyle = DashStyles.Dot },
                new Point(x, area.Y + 10), new Point(x, area.Bottom - 8));
        }

        int columns = Math.Min(3, nodes.Count);
        int rows = (nodes.Count + columns - 1) / columns;
        double size = Math.Clamp(Math.Min(area.Width / (columns + 1.4), area.Height / (rows + 1.2)), 30, 62);
        var rects = new Dictionary<string, Rect>(StringComparer.Ordinal);

        for (int i = 0; i < nodes.Count; i++)
        {
            int column = i % columns;
            int row = i / columns;
            double x = area.X + area.Width * (column + 0.5) / columns;
            double y = rows == 1
                ? (i % 2 == 0 ? horizon - size * 0.9 : horizon + size * 0.9)
                : area.Y + area.Height * (row + 0.5) / rows;
            rects[nodes[i].Id] = CenterRect(new Point(x, Math.Clamp(y, area.Y + size / 2 + 6, area.Bottom - size / 2 - 6)), size);
        }

        DrawLinks(dc, rects);
        for (int i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            var rect = rects[node.Id];
            var pin = new Point(rect.X + rect.Width / 2, rect.Bottom + 4);
            dc.DrawEllipse(SceneStyle.Lime, new Pen(SceneStyle.Paper, 1.2), pin, 3.2, 3.2);
            SceneStyle.DrawNode(dc, rect, node, SceneStyle.RoleOf(node, "spatial"), node.Accent, _active == node.Id,
                NodeOpacity(node.Id, i));
            Register(node.Id, rect, node);
        }
    }

    private void RenderIllustrationCache(DrawingContext dc, Rect area, List<VisualNode> nodes)
    {
        var placed = IllustrationLayout.Place(nodes, area);
        if (_illustrationCacheSize != RenderSize || _illustrationBackground == null || _illustrationItems.Count != placed.Count)
            BuildIllustrationCache(area, placed);

        if (_illustrationBackground != null)
            dc.DrawDrawing(_illustrationBackground);

        _hits.Clear();
        foreach (var item in _illustrationItems)
        {
            double opacity = NodeOpacity(item.Node.Id, item.Index);
            if (opacity > 0.01)
            {
                dc.PushOpacity(opacity);
                dc.DrawDrawing(item.Drawing);
                dc.Pop();
            }
            Register(item.Node.Id, item.Bounds, item.Node);
            DrawActiveRing(dc, item.Bounds, _active == item.Node.Id);
        }
    }

    private void BuildIllustrationCache(Rect area, List<(VisualNode Node, Rect Bounds)> placed)
    {
        _illustrationItems.Clear();
        var background = new DrawingGroup();
        using (var context = background.Open())
        {
            IllustrationRenderer.DrawBackground(context, area, _scene.Setting ?? "neutral");
            VectorDrawingRenderer.Draw(context, _scene.Artwork, area);
        }
        if (background.CanFreeze)
            background.Freeze();
        _illustrationBackground = background;

        for (int i = 0; i < placed.Count; i++)
        {
            var (node, bounds) = placed[i];
            var drawing = new DrawingGroup();
            using (var context = drawing.Open())
                IllustrationRenderer.DrawObject(context, node, bounds, 1);
            if (drawing.CanFreeze)
                drawing.Freeze();
            _illustrationItems.Add(new IllustrationItem(node, bounds, drawing, i));
        }
        _illustrationCacheSize = RenderSize;
    }

    private sealed record IllustrationItem(VisualNode Node, Rect Bounds, DrawingGroup Drawing, int Index);

    private void DrawActiveRing(DrawingContext dc, Rect rect, bool active)
    {
        if (!active)
            return;
        var ring = rect;
        ring.Inflate(5, 5);
        dc.DrawRoundedRectangle(null, new Pen(SceneStyle.Lime, 1.6)
        {
            DashStyle = new DashStyle(new[] { 4.0, 3.0 }, 0)
        }, ring, 14, 14);
    }

    private void RenderCompare(DrawingContext dc, Rect area, List<VisualNode> nodes)
    {
        int count = Math.Min(3, nodes.Count);
        double gap = 16;
        double width = (area.Width - gap * (count - 1)) / count;
        for (int i = 0; i < count; i++)
        {
            var node = nodes[i];
            var panel = new Rect(area.X + i * (width + gap), area.Y + 6, width, area.Height - 12);
            dc.DrawRoundedRectangle(node.Accent ? SceneStyle.LimeSoft : SceneStyle.Paper,
                new Pen(node.Accent ? SceneStyle.Lime : SceneStyle.TileEdge, node.Accent ? 1.8 : 1), panel, 16, 16);
            double size = Math.Clamp(Math.Min(width * 0.58, panel.Height * 0.6), 34, 104);
            var rect = CenterRect(SceneStyle.Center(panel), size);
            SceneStyle.DrawNode(dc, rect, node, SceneStyle.RoleOf(node, "compare"), node.Accent,
                _active == node.Id, NodeOpacity(node.Id, i));
            Register(node.Id, rect, node);
        }

        if (count == 2)
            dc.DrawLine(new Pen(SceneStyle.Line, 1.4) { DashStyle = DashStyles.Dash },
                new Point(area.X + width + gap / 2, area.Y + 18),
                new Point(area.X + width + gap / 2, area.Bottom - 18));
    }

    private void RenderQuantity(DrawingContext dc, Rect area, List<VisualNode> nodes)
    {
        double max = nodes.Max(Number);
        double rowHeight = Math.Min(48, (area.Height - 8) / nodes.Count);
        double iconSize = Math.Min(28, rowHeight * 0.66);
        double barMax = area.Width - iconSize - 44;
        double y = area.Y + (area.Height - rowHeight * nodes.Count) / 2;

        for (int i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            var tile = CenterRect(new Point(area.X + iconSize / 2 + 2, y + rowHeight / 2), iconSize + 6);
            SceneStyle.DrawNode(dc, tile, node, NodeRole.Object, node.Accent, _active == node.Id,
                NodeOpacity(node.Id, i));
            Register(node.Id, new Rect(tile.X, y, area.Width, rowHeight), node);

            double width = Math.Max(12, barMax * (Number(node) / max));
            var bar = new Rect(area.X + iconSize + 14, y + rowHeight * 0.3, width, rowHeight * 0.4);
            dc.DrawRoundedRectangle(node.Accent ? SceneStyle.Lime : SceneStyle.TileFill,
                new Pen(node.Accent ? SceneStyle.Lime : SceneStyle.TileEdge, 1), bar, 7, 7);
            if (node.Accent)
                dc.DrawEllipse(SceneStyle.Glow, null, new Point(bar.Right - 4, bar.Y + bar.Height / 2), 8, 8);
            y += rowHeight;
        }
    }

    private void RenderTimeline(DrawingContext dc, Rect area, List<VisualNode> nodes)
    {
        double y = area.Y + area.Height / 2;
        double startX = area.X + 22;
        double endX = area.Right - 22;
        dc.DrawLine(new Pen(SceneStyle.Line, 1.8), new Point(startX, y), new Point(endX, y));
        double step = nodes.Count > 1 ? (endX - startX) / (nodes.Count - 1) : 0;
        double size = Math.Clamp(Math.Min(area.Height * 0.42, 68), 30, 60);

        for (int i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            double x = startX + step * i;
            bool above = i % 2 == 0;
            var rect = CenterRect(new Point(x, above ? y - size * 0.9 - 12 : y + size * 0.9 + 12), size);
            dc.DrawLine(new Pen(SceneStyle.Line, 1.2) { DashStyle = DashStyles.Dash },
                new Point(x, above ? rect.Bottom : rect.Y), new Point(x, y));
            dc.DrawEllipse(node.Accent ? SceneStyle.Lime : SceneStyle.Paper,
                new Pen(node.Accent ? SceneStyle.Lime : SceneStyle.Ink, 1.8), new Point(x, y), 6, 6);
            SceneStyle.DrawNode(dc, rect, node, SceneStyle.RoleOf(node, "timeline"), node.Accent, _active == node.Id,
                NodeOpacity(node.Id, i));
            Register(node.Id, rect, node);
            DrawStepBadge(dc, rect, i + 1, NodeOpacity(node.Id, i));
        }
    }

    private void RenderCycle(DrawingContext dc, Rect area, List<VisualNode> nodes)
    {
        var center = SceneStyle.Center(area);
        double size = Math.Clamp(Math.Min(area.Width, area.Height) / (nodes.Count + 1.6), 30, 58);
        double radiusX = area.Width / 2 - size * 0.65 - 4;
        double radiusY = area.Height / 2 - size * 0.65 - 4;
        var rects = new Dictionary<string, Rect>(StringComparer.Ordinal);
        var points = new List<Point>();

        for (int i = 0; i < nodes.Count; i++)
        {
            double angle = -Math.PI / 2 + i * Math.PI * 2 / Math.Max(1, nodes.Count);
            var point = new Point(center.X + Math.Cos(angle) * radiusX, center.Y + Math.Sin(angle) * radiusY);
            points.Add(point);
            rects[nodes[i].Id] = CenterRect(point, size);
        }

        if (nodes.Count > 1)
        {
            for (int i = 0; i < nodes.Count; i++)
            {
                var from = points[i];
                var to = points[(i + 1) % nodes.Count];
                bool connected = _active != null && (_active == nodes[i].Id || _active == nodes[(i + 1) % nodes.Count].Id);
                double opacity = _active == null || connected ? Math.Clamp(_reveal * 1.6, 0, 1) : 0.16;
                dc.PushOpacity(opacity);
                SceneStyle.DrawArrow(dc, SceneStyle.MoveToward(from, to, size * 0.6),
                    SceneStyle.MoveToward(to, from, size * 0.62),
                    connected ? SceneStyle.Ink : SceneStyle.Line, connected ? 2 : 1.5);
                dc.DrawEllipse(SceneStyle.Lime, null, SceneStyle.MoveToward(from, to, size * 0.7), 2.2, 2.2);
                dc.Pop();
            }
        }

        DrawLinks(dc, rects);
        for (int i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            SceneStyle.DrawNode(dc, rects[node.Id], node, SceneStyle.RoleOf(node, "cycle"), node.Accent,
                _active == node.Id, NodeOpacity(node.Id, i));
            Register(node.Id, rects[node.Id], node);
        }
    }

    private void RenderCause(DrawingContext dc, Rect area, List<VisualNode> nodes)
    {
        if (nodes.Count < 2)
        {
            RenderSequence(dc, area, nodes);
            return;
        }

        double size = Math.Clamp(Math.Min(area.Width * 0.2, area.Height * 0.42), 40, 82);
        double y = area.Y + area.Height * 0.42;
        var cause = CenterRect(new Point(area.X + area.Width * 0.18, y), size);
        var effect = CenterRect(new Point(area.X + area.Width * 0.82, y), size);
        SceneStyle.DrawNode(dc, cause, nodes[0], NodeRole.Object, nodes[0].Accent,
            _active == nodes[0].Id, NodeOpacity(nodes[0].Id, 0));
        SceneStyle.DrawNode(dc, effect, nodes[1], NodeRole.Result, true,
            _active == nodes[1].Id, NodeOpacity(nodes[1].Id, 1));
        Register(nodes[0].Id, cause, nodes[0]);
        Register(nodes[1].Id, effect, nodes[1]);

        var start = new Point(cause.Right + 6, y);
        var end = new Point(effect.X - 10, y);
        SceneStyle.DrawArrow(dc, start, end, SceneStyle.Ink, 2.2, false, true, 8);
        dc.DrawEllipse(SceneStyle.Lime, null, new Point((start.X + end.X) / 2, y), 3, 3);

        if (nodes.Count > 2)
        {
            var third = nodes[2];
            var rect = CenterRect(new Point(area.X + area.Width * 0.5, area.Y + area.Height * 0.86), size * 0.8);
            SceneStyle.DrawNode(dc, rect, third, SceneStyle.RoleOf(third, "cause"), third.Accent,
                _active == third.Id, NodeOpacity(third.Id, 2));
            Register(third.Id, rect, third);
            SceneStyle.DrawArrow(dc, new Point(effect.X + effect.Width / 2, effect.Bottom + 2),
                new Point(rect.Right, rect.Y + rect.Height * 0.3), SceneStyle.Line, 1.5, true);
        }
    }

    private void RenderBalance(DrawingContext dc, Rect area, List<VisualNode> nodes)
    {
        double pivotX = area.X + area.Width / 2;
        double beamY = area.Y + area.Height * 0.34;
        double beamWidth = area.Width * 0.66;
        var leftNode = nodes[0];
        var rightNode = nodes.Count > 1 ? nodes[1] : nodes[0];

        dc.DrawLine(new Pen(SceneStyle.Line, 1.6), new Point(pivotX, beamY), new Point(pivotX - 26, beamY + 76));
        dc.DrawLine(new Pen(SceneStyle.Line, 1.6), new Point(pivotX, beamY), new Point(pivotX + 26, beamY + 76));
        dc.DrawLine(new Pen(SceneStyle.Line, 1.6), new Point(pivotX - 30, beamY + 76), new Point(pivotX + 30, beamY + 76));

        double tilt = leftNode.Accent ? -8 : rightNode.Accent ? 8 : 0;
        var left = new Point(pivotX - beamWidth / 2, beamY + tilt);
        var right = new Point(pivotX + beamWidth / 2, beamY - tilt);
        dc.DrawLine(new Pen(SceneStyle.Ink, 2.6)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        }, left, right);
        dc.DrawEllipse(SceneStyle.Paper, new Pen(SceneStyle.Ink, 1.8), new Point(pivotX, beamY), 6, 6);

        double size = Math.Clamp(Math.Min(area.Width * 0.2, 72), 34, 66);
        var leftRect = CenterRect(new Point(left.X, left.Y + 26 + size / 2), size);
        var rightRect = CenterRect(new Point(right.X, right.Y + 26 + size / 2), size);
        dc.DrawLine(new Pen(SceneStyle.Line, 1.2), left, new Point(left.X, leftRect.Y));
        dc.DrawLine(new Pen(SceneStyle.Line, 1.2), right, new Point(right.X, rightRect.Y));
        SceneStyle.DrawNode(dc, leftRect, leftNode, SceneStyle.RoleOf(leftNode, "balance"), leftNode.Accent,
            _active == leftNode.Id, NodeOpacity(leftNode.Id, 0));
        SceneStyle.DrawNode(dc, rightRect, rightNode, SceneStyle.RoleOf(rightNode, "balance"), rightNode.Accent,
            _active == rightNode.Id, NodeOpacity(rightNode.Id, 1));
        Register(leftNode.Id, leftRect, leftNode);
        Register(rightNode.Id, rightRect, rightNode);
    }

    private void RenderThreshold(DrawingContext dc, Rect area, List<VisualNode> nodes)
    {
        var accent = nodes.FirstOrDefault(node => node.Accent) ?? nodes[^1];
        double trackY = area.Y + area.Height * 0.68;
        double startX = area.X + 10;
        double endX = area.Right - 10;
        double position = 0.7;
        double numeric = Number(accent);
        if (numeric > 0.05 && numeric <= 100)
            position = Math.Clamp(numeric / 100.0, 0.08, 0.94);

        var track = new Rect(startX, trackY - 7, endX - startX, 14);
        dc.DrawRoundedRectangle(SceneStyle.TileFill, new Pen(SceneStyle.TileEdge, 1), track, 7, 7);
        var fill = new Rect(startX, trackY - 7, (endX - startX) * position, 14);
        dc.DrawRoundedRectangle(SceneStyle.Lime, null, fill, 7, 7);
        double marker = startX + (endX - startX) * position;
        dc.DrawLine(new Pen(SceneStyle.Ink, 2), new Point(marker, trackY - 24), new Point(marker, trackY + 24));
        dc.DrawEllipse(SceneStyle.Paper, new Pen(SceneStyle.Ink, 2), new Point(marker, trackY), 5.5, 5.5);
        dc.DrawEllipse(SceneStyle.Lime, null, new Point(marker, trackY), 2.4, 2.4);

        int count = nodes.Count;
        double size = Math.Clamp(Math.Min(area.Width / (count + 1.4), area.Height * 0.3), 28, 56);
        double totalWidth = count * size + (count - 1) * 14;
        double start = area.X + (area.Width - totalWidth) / 2;
        for (int i = 0; i < count; i++)
        {
            var node = nodes[i];
            var rect = new Rect(start + i * (size + 14), area.Y + 12, size, size);
            SceneStyle.DrawNode(dc, rect, node, ReferenceEquals(node, accent) ? NodeRole.Decision : NodeRole.Object,
                ReferenceEquals(node, accent), _active == node.Id, NodeOpacity(node.Id, i));
            if (ReferenceEquals(node, accent))
            {
                dc.DrawLine(new Pen(SceneStyle.Line, 1.2) { DashStyle = DashStyles.Dash },
                    new Point(rect.X + rect.Width / 2, rect.Bottom), new Point(marker, trackY - 10));
            }
            Register(node.Id, rect, node);
        }
    }

    private void RenderChoice(DrawingContext dc, Rect area, List<VisualNode> nodes)
    {
        int count = Math.Min(3, nodes.Count);
        double gap = 14;
        double width = (area.Width - gap * (count - 1)) / count;
        for (int i = 0; i < count; i++)
        {
            var node = nodes[i];
            var panel = new Rect(area.X + i * (width + gap), area.Y + 8, width, area.Height - 16);
            dc.DrawRoundedRectangle(node.Accent ? SceneStyle.LimeSoft : SceneStyle.Paper,
                new Pen(node.Accent ? SceneStyle.Lime : SceneStyle.TileEdge, node.Accent ? 2 : 1), panel, 16, 16);
            double size = Math.Clamp(Math.Min(width * 0.54, panel.Height * 0.6), 34, 92);
            var rect = CenterRect(SceneStyle.Center(panel), size);
            SceneStyle.DrawNode(dc, rect, node, NodeRole.Decision, node.Accent,
                _active == node.Id, NodeOpacity(node.Id, i));
            Register(node.Id, rect, node);
        }
    }

    private void RenderComposition(DrawingContext dc, Rect area, List<VisualNode> nodes)
    {
        double radius = Math.Max(20, Math.Min(area.Height, area.Width) / 2 - 14);
        var center = SceneStyle.Center(area);
        double total = Math.Max(0.01, nodes.Sum(Number));
        double angle = -Math.PI / 2;
        Brush[] fills =
        {
            SceneStyle.Lime, new SolidColorBrush(Color.FromRgb(0x8C, 0xA6, 0x5B)),
            new SolidColorBrush(Color.FromRgb(0xD8, 0xD2, 0xC6)),
            new SolidColorBrush(Color.FromRgb(0xB5, 0xAD, 0xA3)),
            new SolidColorBrush(Color.FromRgb(0x6E, 0x6A, 0x60)),
            new SolidColorBrush(Color.FromRgb(0xE6, 0xDE, 0xD3)),
            new SolidColorBrush(Color.FromRgb(0x9C, 0x94, 0x8A))
        };

        dc.DrawEllipse(SceneStyle.Shadow, null, new Point(center.X + 2, center.Y + 3), radius, radius);
        for (int i = 0; i < nodes.Count; i++)
        {
            double sweep = 2 * Math.PI * (Number(nodes[i]) / total);
            if (i == nodes.Count - 1)
                sweep = Math.PI * 2 - (angle + Math.PI / 2);
            if (sweep <= 0.001)
                continue;
            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                ctx.BeginFigure(center, true, true);
                ctx.ArcTo(new Point(center.X + radius * Math.Cos(angle), center.Y + radius * Math.Sin(angle)),
                    new Size(radius, radius), 0, sweep > Math.PI, SweepDirection.Clockwise, true, false);
                ctx.ArcTo(new Point(center.X + radius * Math.Cos(angle + sweep), center.Y + radius * Math.Sin(angle + sweep)),
                    new Size(radius, radius), 0, sweep > Math.PI, SweepDirection.Clockwise, true, false);
            }
            geometry.Freeze();
            dc.DrawGeometry(nodes[i].Accent ? SceneStyle.Lime : fills[i % fills.Length],
                new Pen(SceneStyle.Paper, 1.6), geometry);
            angle += sweep;
        }

        dc.DrawEllipse(SceneStyle.Paper, new Pen(SceneStyle.TileEdge, 1), center, radius * 0.52, radius * 0.52);
        dc.DrawEllipse(SceneStyle.Lime, null, center, 3, 3);

        angle = -Math.PI / 2;
        for (int i = 0; i < nodes.Count; i++)
        {
            double sweep = 2 * Math.PI * (Number(nodes[i]) / total);
            if (i == nodes.Count - 1)
                sweep = Math.PI * 2 - (angle + Math.PI / 2);
            double mid = angle + sweep / 2;
            var point = new Point(center.X + Math.Cos(mid) * radius * 0.76, center.Y + Math.Sin(mid) * radius * 0.76);
            double size = Math.Clamp(radius * 0.22, 12, 26);
            var rect = CenterRect(point, size);
            Glyphs.Draw(dc, nodes[i].Glyph, rect, SceneStyle.Ink, 1.8);
            Register(nodes[i].Id, CenterRect(point, Math.Max(24, size * 1.6)), nodes[i]);
            angle += sweep;
        }
    }

    private void RenderLayers(DrawingContext dc, Rect area, List<VisualNode> nodes)
    {
        int count = Math.Min(4, nodes.Count);
        double width = Math.Min(area.Width - 54, 310);
        double height = Math.Clamp((area.Height - 26) / count - 8, 32, 54);
        double baseX = area.X + 22;
        double baseY = area.Y + area.Height - height - 10;
        dc.DrawLine(new Pen(SceneStyle.Line, 1.2) { DashStyle = DashStyles.Dash },
            new Point(baseX - 10, area.Y + 12), new Point(baseX - 10, baseY + height));

        for (int i = 0; i < count; i++)
        {
            var node = nodes[i];
            double offset = (count - 1 - i) * 12;
            double y = baseY - i * (height + 5);
            var rect = new Rect(baseX + offset, y, width - offset, height);
            SceneStyle.DrawNode(dc, rect, node, SceneStyle.RoleOf(node, "layers"), i == count - 1 || node.Accent,
                _active == node.Id, NodeOpacity(node.Id, i));
            Register(node.Id, rect, node);
            if (i == count - 1)
                SceneStyle.DrawCheck(dc, new Point(rect.Right - 13, rect.Y + 13), 8, false);
        }
    }

    private static Rect CenterRect(Point center, double size)
    {
        return CenterRect(center, size, size);
    }

    private static Rect CenterRect(Point center, double width, double height)
    {
        return new Rect(center.X - width / 2, center.Y - height / 2, width, height);
    }

    private static double Number(VisualNode node)
    {
        var raw = (node.Value ?? "").Replace("%", "").Replace(",", ".").Trim();
        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            return Math.Max(0.05, value);
        return 1;
    }

    private void DrawHoverCard(DrawingContext dc, Rect area)
    {
        if (_active == null || !_hits.TryGetValue(_active, out var hit))
            return;
        var node = hit.Node;
        bool hasLabel = !string.IsNullOrWhiteSpace(node.Label);
        bool hasValue = !string.IsNullOrWhiteSpace(node.Value);
        if (!hasLabel && !hasValue)
            return;

        double width = Math.Min(322, area.Width - 16);
        double textWidth = width - 58;
        var label = hasLabel ? Text(node.Label, 13, SceneStyle.Ink, textWidth, true, TextAlignment.Left, 2) : null;
        var value = hasValue ? Text(node.Value, 11.8, SceneStyle.Muted, textWidth, false, TextAlignment.Left, 4) : null;
        double height = 14 + (label?.Height ?? 0) + (value != null ? value.Height + 3 : 0) + 14;
        double x = Math.Clamp(hit.Rect.X + hit.Rect.Width / 2 - width / 2, area.X + 6, area.Right - width - 6);
        double y = hit.Rect.Y - height - 10;
        if (y < area.Y + 6)
            y = Math.Min(hit.Rect.Bottom + 10, area.Bottom - height - 6);
        if (y < area.Y + 6)
            y = area.Y + 6;

        var card = new Rect(x, y, width, height);
        dc.DrawRoundedRectangle(SceneStyle.Shadow, null, new Rect(x + 2, y + 3, width, height), 12, 12);
        dc.DrawRoundedRectangle(SceneStyle.Paper, new Pen(_pinned == _active ? SceneStyle.Lime : SceneStyle.TileEdge, 1.5),
            card, 12, 12);
        var chip = CenterRect(new Point(x + 27, y + height / 2), 28);
        dc.DrawRoundedRectangle(SceneStyle.LimeSoft, new Pen(SceneStyle.TileEdge, 1), chip, 9, 9);
        Glyphs.Draw(dc, node.Glyph, new Rect(chip.X + 6, chip.Y + 6, 16, 16), SceneStyle.Ink, 1.7);

        double textY = y + 14;
        if (label != null)
        {
            dc.DrawText(label, new Point(x + 50, textY));
            textY += label.Height + 1;
        }
        if (value != null)
            dc.DrawText(value, new Point(x + 50, textY));
    }

    private void DrawDots(DrawingContext dc, Rect area)
    {
        const double step = 26;
        for (double y = area.Y + 10; y < area.Bottom; y += step)
        {
            for (double x = area.X + 10; x < area.Right; x += step)
                dc.DrawEllipse(SceneStyle.Dot, null, new Point(x, y), 1.05, 1.05);
        }
    }

    private static void DrawFrame(DrawingContext dc, Rect area)
    {
        double length = 15;
        var pen = new Pen(SceneStyle.Bracket, 1.5)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        dc.DrawLine(pen, new Point(area.X, area.Y + length), new Point(area.X, area.Y));
        dc.DrawLine(pen, new Point(area.X, area.Y), new Point(area.X + length, area.Y));
        dc.DrawLine(pen, new Point(area.Right - length, area.Y), new Point(area.Right, area.Y));
        dc.DrawLine(pen, new Point(area.Right, area.Y), new Point(area.Right, area.Y + length));
        dc.DrawLine(pen, new Point(area.X, area.Bottom - length), new Point(area.X, area.Bottom));
        dc.DrawLine(pen, new Point(area.X, area.Bottom), new Point(area.X + length, area.Bottom));
        dc.DrawLine(pen, new Point(area.Right - length, area.Bottom), new Point(area.Right, area.Bottom));
        dc.DrawLine(pen, new Point(area.Right, area.Bottom - length), new Point(area.Right, area.Bottom));
    }

    private void KindBadge(DrawingContext dc, Rect area)
    {
        if (string.Equals(_scene.Kind, "illustration", StringComparison.OrdinalIgnoreCase))
            return;
        string glyph = (_scene.Kind ?? "flow").Trim().ToLowerInvariant() switch
        {
            "illustration" => "image",
            "compare" => "scale",
            "beforeafter" => "move-right",
            "quantity" => "chart-column",
            "timeline" => "history",
            "hierarchy" or "tree" => "git-branch",
            "graph" => "network",
            "radial" => "target",
            "cycle" => "refresh-cw",
            "cause" => "zap",
            "balance" => "scale",
            "threshold" => "gauge",
            "choice" => "workflow",
            "composition" => "chart-pie",
            "layers" => "layers",
            "anatomy" => "puzzle",
            "spatial" => "map-pin",
            "sequence" => "list-checks",
            _ => "workflow"
        };
        if (!Glyphs.Has(glyph))
            return;
        var rect = new Rect(area.Right - 26, area.Y + 2, 24, 24);
        foreach (var hit in _hits.Values)
        {
            if (hit.Rect.IntersectsWith(rect))
                return;
        }
        dc.DrawRoundedRectangle(SceneStyle.Badge, new Pen(SceneStyle.TileEdge, 1), rect, 8, 8);
        Glyphs.Draw(dc, glyph, new Rect(rect.X + 6, rect.Y + 6, 12, 12), SceneStyle.Muted, 1.5);
    }
}

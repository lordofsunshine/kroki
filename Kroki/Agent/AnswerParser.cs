using System.Text.Json;
using Kroki.Core;

namespace Kroki.Agent;

public static class AnswerParser
{
    public static VisualPlan? TryParse(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
            return null;
        var text = content.Trim();
        int fence = text.IndexOf("```", StringComparison.Ordinal);
        if (fence >= 0)
        {
            int start = text.IndexOf('\n', fence);
            int end = start >= 0 ? text.IndexOf("```", start, StringComparison.Ordinal) : -1;
            if (start >= 0 && end > start)
                text = text.Substring(start + 1, end - start - 1).Trim();
        }

        int first = text.IndexOf('{');
        int last = text.LastIndexOf('}');
        if (first < 0 || last <= first)
            return null;
        var json = text.Substring(first, last - first + 1);

        try
        {
            var plan = JsonSerializer.Deserialize<VisualPlan>(json, AgentProtocol.JsonOptions);
            if (plan?.Scenes == null || plan.Scenes.Count == 0)
                return null;
            plan.Source = content.Length > 60000 ? content[..60000] : content;
            return plan;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string CleanContent(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "";
        var value = text;
        if (value.Contains("\"scenes\"", StringComparison.OrdinalIgnoreCase) &&
            value.Contains("\"nodes\"", StringComparison.OrdinalIgnoreCase))
            return "";

        foreach (var key in new[]
                 {
                     "title", "lang", "scenes", "kind", "caption", "nodes", "links",
                     "id", "label", "value", "glyph", "accent", "from", "to", "icons",
                     "setting", "type", "pose", "x", "y", "scale", "artwork",
                     "shapes", "commands", "clip", "clipPath", "path", "op", "points", "children", "width", "height", "radius",
                     "fill", "stroke", "strokeWidth", "opacity", "rotation", "translateX", "translateY",
                     "scaleX", "scaleY", "layer", "gradient", "start", "end", "relation", "x1", "y1", "x2", "y2"
                 })
        {
            value = value.Replace("\"" + key + "\"", " ", StringComparison.OrdinalIgnoreCase);
        }
        foreach (var mark in new[] { "{", "}", "[", "]", "\"", "`", "#", "*", ">", "|" })
            value = value.Replace(mark, " ");
        value = string.Join(" ", value.Split(new[] { ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries));
        return value.Trim();
    }

    public static VisualPlan Fallback(string title, string text, string lang)
    {
        bool ru = lang != "en";
        var plain = CleanContent(text);
        var parts = plain
            .Split(new[] { '.', '!', '?', '\n', ';', ',' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim())
            .Where(s => s.Length > 1 && s.Any(char.IsLetter))
            .Where(s => !s.Contains("json", StringComparison.OrdinalIgnoreCase))
            .Take(4)
            .ToList();

        if (parts.Count == 0)
            parts.Add(string.IsNullOrWhiteSpace(title) ? (ru ? "ответ" : "answer") : title);

        var nodes = new List<VisualNode>();
        string[] glyphs = { "search", "code", "file-text", "settings", "check", "sparkles" };
        for (int i = 0; i < parts.Count; i++)
        {
            var label = parts[i].Length > 80 ? parts[i][..80] : parts[i];
            nodes.Add(new VisualNode
            {
                Id = "n" + (i + 1),
                Label = label,
                Glyph = glyphs[i % glyphs.Length],
                Accent = i == parts.Count - 1
            });
        }

        var scene = new VisualScene
        {
            Kind = parts.Count == 2 ? "cause" : "flow",
            Caption = ru ? "ход решения" : "reasoning",
            Nodes = nodes
        };
        for (int i = 0; i < nodes.Count - 1; i++)
            scene.Links.Add(new VisualLink { From = nodes[i].Id, To = nodes[i + 1].Id });

        var plan = new VisualPlan
        {
            Title = VisualValidator.Clean(string.IsNullOrWhiteSpace(title) ? (ru ? "ответ" : "answer") : title, 4),
            Lang = lang,
            Scenes = new List<VisualScene> { scene },
            Source = text ?? ""
        };
        var issues = VisualValidator.Sanitize(plan);
        if (issues.Count > 0)
            System.Diagnostics.Trace.TraceWarning("Fallback visual answer normalized: {0}", string.Join(",", issues));
        return plan;
    }
}

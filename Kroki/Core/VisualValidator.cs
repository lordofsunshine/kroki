using System.Globalization;
using System.Text.RegularExpressions;

namespace Kroki.Core;

public static class VisualValidator
{
    private static readonly Regex PathTokenRegex = new(
        @"[A-Za-z]|[-+]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][-+]?\d+)?",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(100));
    private static readonly HashSet<string> GenericGlyphs = new(StringComparer.OrdinalIgnoreCase)
    {
        "sparkles", "circle", "circle-help", "dot", "asterisk"
    };

    private static readonly (string Stem, string Glyph)[] GlyphHints =
    {
        ("кош", "cat"), ("кот", "cat"), ("cat", "cat"),
        ("собак", "dog"), ("пёс", "dog"), ("пес", "dog"), ("dog", "dog"),
        ("птиц", "bird"), ("вороб", "bird"), ("синиц", "bird"), ("bird", "bird"),
        ("рыб", "fish"), ("fish", "fish"),
        ("дерев", "tree-pine"), ("tree", "tree-pine"),
        ("цвет", "leaf"), ("растен", "leaf"), ("plant", "leaf"),
        ("дом", "home"), ("house", "home"),
        ("книг", "book"), ("book", "book"),
        ("ноут", "laptop"), ("laptop", "laptop"),
        ("компьют", "monitor"), ("computer", "monitor"), ("монитор", "monitor"),
        ("телефон", "smartphone"), ("phone", "smartphone"),
        ("машин", "car"), ("автомоб", "car"), ("car", "car"),
        ("стол", "table"), ("table", "table"),
        ("здан", "building"), ("building", "building"),
        ("реб", "user-round"), ("человек", "user-round"), ("люд", "users"), ("people", "users"),
        ("person", "user-round"), ("user", "user-round")
    };

    private static readonly Regex StructuredRequestPattern = new(
        @"(?<![\p{L}\p{N}_])(?:схем[\p{L}]*|блок[ -]схем[\p{L}]*|диаграмм[\p{L}]*|график[\p{L}]*|архитектурн[\p{L}]*\s+(?:схем[\p{L}]*|диаграмм[\p{L}]*)|архитектур[ауы]\s+(?:приложения|проекта|системы)|карт[ауы]\s+(?:связей|мыслей|ума)|числов[\p{L}]*\s+(?:данных|значений)|flowchart|diagram|chart|graph|mind[ -]?map|timeline|roadmap|infographic|plot|numeric data visualization|architecture diagram)(?![\p{L}\p{N}_])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex HumanMentionPattern = new(
        @"(?<![\p{L}\p{N}_])(?:человек(?:а|у|ом|е|и)?|люди|людей|людьми|мужчин(?:а|ы|у|ой|е)?|женщин(?:а|ы|у|ой|е)?|парень|парня|девушк[аиу]|мальчик[аиу]?|девочк[аиу]?|реб[её]н(?:ок|ка|ку|ком|ке|ки|ков|ками)|дети|детей|детьми|врач(?:а|у|ом|и|ей)?|доктор(?:а|у|ом|ы)?|пациент(?:а|у|ом|ы)?|учител(?:ь|я|ю|ем|и|ей)|ученик(?:а|у|ом|и|ов)?|студент(?:а|у|ом|ы|ов)?|программист(?:а|у|ом|ы|ов)?|пользователь(?:а|ю|ем|и|ей)?|медсестр(?:а|у|ой|ы|е)?|родител(?:ь|и|ей|ям|ями)?|сестр(?:а|ы|у|ой|е|ами|[её]р)?|брат(?:а|у|ом|ья|ьев)?|взросл(?:ый|ая|ые|ого|ому|ым)|персонаж(?:а|у|ем|и|ей)?|персон[аы]|личност[ьиь]|семь(?:я|и|ю|ёй|ей|е)|мам[аыуе]|пап[аыуе]|отец|мать|сын|доч(?:ь|ери|ерью)|дедушк[аиу]|бабушк[аиу]|спортсмен(?:а|у|ом|ы)?|водител(?:ь|я|ю|ем|и|ей)|пешеход(?:а|у|ом|ы)?|работник(?:а|у|ом|и|ов|ами)?|сотрудник(?:а|у|ом|и|ов|ами)?|коллег(?:а|и|у|ой|ам|ами)|друг(?:а|у|ом|ья|ей|ьям)?|подруг(?:а|и|у|ой|ам|ами)|пассажир(?:а|у|ом|ы|ов)?|клиент(?:а|у|ом|ы|ов)?|участник(?:а|у|ом|и|ов)?|полицейск(?:ий|ого|ому|им|ие|их)|пожарн(?:ый|ого|ому|ым|ые|ых)|повар(?:а|у|ом|ы|ов)?|строител(?:ь|я|ю|ем|и|ей)|инженер(?:а|у|ом|ы|ов)?|турист(?:а|у|ом|ы|ов)?|архитектор(?:а|у|ом|ы|ов)?|художник(?:а|у|ом|и|ов)?|музыкант(?:а|у|ом|ы|ов)?|фотограф(?:а|у|ом|ы|ов)?|фермер(?:а|у|ом|ы|ов)?|механик(?:а|у|ом|и|ов)?|уч[её]н(?:ый|ого|ому|ым|ые|ых)|пилот(?:а|у|ом|ы|ов)?|солдат(?:а|у|ом|ы)?|family|person|people|human|humans|man|men|woman|women|boy|boys|girl|girls|child|children|adult|adults|doctor|doctors|patient|patients|teacher|teachers|student|students|programmer|programmers|nurse|nurses|user(?!\s+(?:interface|experience|account|profile|settings|manual))|users|character(?!\s+(?:encoding|set|code|class))|characters|worker|workers|athlete|athletes|driver|drivers|pedestrian|pedestrians|mother|father|parent|parents|son|sons|daughter|daughters|brother|brothers|sister|sisters|sibling|siblings|friend|friends|colleague|colleagues|passenger|passengers|customer|customers|participant|participants|police officer|police officers|firefighter|firefighters|cook|cooks|builder|builders|engineer|engineers|tourist|tourists|architect|architects|artist|artists|musician|musicians|photographer|photographers|farmer|farmers|mechanic|mechanics|scientist|scientists|pilot|pilots|soldier|soldiers)(?![\p{L}\p{N}_])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex ExplicitPeopleCountPattern = new(
        @"(?<![\p{L}\p{N}_])(?<count>\d{1,2}|один|одна|одно|двое|две|два|двух|двоих|двумя|трое|три|тр[её]х|троих|тремя|четверо|четыре|четыр[её]х|четверых|четырьмя|пятеро|пять|пяти|пятерых|пятью|шесть|шести|шестерых|шестью|семь|семи|семерых|семью|восемь|восьми|восьмерых|восемью|девять|десять|one|two|three|four|five|six|seven|eight|nine|ten)(?:\s+)(?:человек(?:а|ов)?|людей|людьми|мужчин(?:а|ы)?|женщин(?:а|ы)?|дет(?:ей|и)|реб[её]н(?:ка|ков)|мальчик(?:а|и|ов)?|девоч(?:ка|ки|ек)|взросл(?:ых|ые)|врач(?:а|ей)?|доктор(?:а|ов)?|пациент(?:а|ов)?|учител(?:я|ей)?|сестр(?:ы|у|а|ой|е|[её]р)|брат(?:а|у|ом|ья|ьев)|ученик(?:а|и|ов)?|студент(?:а|ы|ов)?|пользователь(?:а|и|ей)?|работник(?:а|и|ов)?|сотрудник(?:а|и|ов)?|друг(?:а|ей|ья)?|подруг(?:и|ей)?|коллег(?:а|и)?|спортсмен(?:а|ов)?|полицейск(?:их|ие)|пожарн(?:ых|ые)|повар(?:а|ов)?|инженер(?:а|ы|ов)?|строител(?:я|ей)?|турист(?:а|ы|ов)?|people|persons|men|women|children|kids|boys|girls|siblings|brothers|sisters|adults|doctors|patients|teachers|students|users|workers|friends|colleagues|athletes|passengers|police officers|firefighters|cooks|engineers|builders|tourists)(?![\p{L}\p{N}_])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static readonly string[] Kinds =
    {
        "illustration", "compare", "beforeafter", "flow", "sequence", "cause", "quantity",
        "hierarchy", "tree", "graph", "radial", "cycle", "balance", "threshold", "choice",
        "composition", "timeline", "layers", "anatomy", "spatial"
    };

    public static bool IsKind(string kind) => Array.IndexOf(Kinds, kind) >= 0;

    public static List<string> Sanitize(VisualPlan plan)
    {
        var issues = new List<string>();
        plan.Scenes ??= new List<VisualScene>();
        plan.Lang = string.IsNullOrWhiteSpace(plan.Lang) ? L.Lang : plan.Lang.Trim().ToLowerInvariant();
        if (plan.Lang != "ru" && plan.Lang != "en")
            plan.Lang = L.Lang;
        plan.Title = Clean(plan.Title, 60);
        plan.Icons ??= new List<string>();
        var validIcons = new List<string>();
        foreach (var icon in plan.Icons)
        {
            if (!Render.Lucide.Has(icon ?? "") || GenericGlyphs.Contains(icon ?? ""))
            {
                issues.Add("icon:" + (icon ?? ""));
                continue;
            }
            if (!validIcons.Contains(icon, StringComparer.OrdinalIgnoreCase))
                validIcons.Add(icon!);
            if (validIcons.Count == 4)
                break;
        }
        plan.Icons = validIcons;

        var sourceScenes = plan.Scenes.Where(scene => scene != null).ToList();
        if (sourceScenes.Count > 4)
            issues.Add("scene-limit");
        plan.Scenes = sourceScenes.Take(4).ToList();
        if (plan.Scenes.Count == 0)
        {
            issues.Add("empty");
            plan.Scenes.Add(new VisualScene
            {
                Kind = "flow",
                Caption = Clean(plan.Title, 2),
                Nodes = { new VisualNode { Id = "n1", Label = Clean(plan.Title, 2), Glyph = "circle-help", Accent = true } }
            });
        }

        foreach (var scene in plan.Scenes)
        {
            scene.Kind = (scene.Kind ?? "flow").Trim().ToLowerInvariant();
            if (!IsKind(scene.Kind))
            {
                issues.Add("kind:" + scene.Kind);
                scene.Kind = "flow";
            }

            scene.Setting = (scene.Setting ?? "neutral").Trim().ToLowerInvariant();
            if (scene.Setting is not ("neutral" or "indoor" or "outdoor"))
                scene.Setting = "neutral";
            scene.Nodes ??= new List<VisualNode>();
            scene.Links ??= new List<VisualLink>();
            int shapeBudget = 0;
            int commandBudget = 0;
            scene.Artwork = SanitizeShapes(scene.Artwork, ref shapeBudget, ref commandBudget, issues);
            var sourceNodes = scene.Nodes.Where(node => node != null).ToList();
            int nodeLimit = scene.Kind == "illustration" ? 12 : 7;
            if (sourceNodes.Count > nodeLimit)
                issues.Add("node-limit:" + scene.Kind);
            scene.Nodes = sourceNodes.Take(nodeLimit).ToList();
            if (scene.Nodes.Count == 0)
                scene.Nodes.Add(new VisualNode { Id = "n1", Label = scene.Caption });

            var ids = new HashSet<string>(StringComparer.Ordinal);
            var sceneGlyphs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var firstIdMap = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < scene.Nodes.Count; i++)
            {
                var node = scene.Nodes[i];
                string originalId = string.IsNullOrWhiteSpace(node.Id) ? "n" + (i + 1) : node.Id.Trim();
                string baseId = originalId.Length > 64 ? originalId[..64] : originalId;
                string uniqueId = baseId;
                int suffix = 2;
                if (!ids.Add(uniqueId))
                {
                    issues.Add("duplicate-node-id");
                    do
                    {
                        string suffixText = "_" + suffix++;
                        int keepLength = Math.Max(1, 64 - suffixText.Length);
                        uniqueId = baseId[..Math.Min(baseId.Length, keepLength)] + suffixText;
                    }
                    while (!ids.Add(uniqueId));
                }
                firstIdMap.TryAdd(originalId, uniqueId);
                node.Id = uniqueId;
                node.Label = Clean(node.Label, 5);
                node.Value = Clean(node.Value, 9);
                node.Role = CleanRole(node.Role);
                node.Type = CleanType(node.Type);
                node.Pose = CleanPose(node.Pose);
                node.Scale = CleanScale(node.Scale);
                node.Shapes = SanitizeShapes(node.Shapes, ref shapeBudget, ref commandBudget, issues);
                if (!Render.Lucide.Has(node.Glyph ?? "") || GenericGlyphs.Contains(node.Glyph ?? ""))
                {
                    issues.Add("glyph:" + (node.Glyph ?? ""));
                    node.Glyph = GuessGlyph(node.Label);
                    if (node.Glyph == "circle-help")
                        issues.Add("glyph-unresolved");
                    else if (!sceneGlyphs.Add(node.Glyph))
                        issues.Add("glyph-repeat:" + scene.Kind);
                }
                else
                {
                    node.Glyph = (node.Glyph ?? "").Trim();
                    if (!sceneGlyphs.Add(node.Glyph))
                        issues.Add("glyph-repeat:" + scene.Kind);
                }
            }

            int capacity = scene.Kind switch
            {
                "illustration" => 12,
                "radial" => 7,
                "cause" => 3,
                "balance" => 2,
                "choice" => 3,
                "layers" => 4,
                "composition" => 7,
                "anatomy" => 6,
                _ => 7
            };
            if (scene.Nodes.Count > capacity)
            {
                issues.Add("capacity:" + scene.Kind);
                scene.Kind = "flow";
            }

            var validLinks = new List<VisualLink>();
            var seenLinks = new HashSet<string>(StringComparer.Ordinal);
            if (scene.Links.Count > 24)
                issues.Add("link-limit");
            foreach (var link in scene.Links)
            {
                if (link == null || !firstIdMap.TryGetValue((link.From ?? "").Trim(), out var from) ||
                    !firstIdMap.TryGetValue((link.To ?? "").Trim(), out var to) || from == to)
                {
                    issues.Add("link");
                    continue;
                }

                string key = from + "\0" + to;
                if (!seenLinks.Add(key))
                    continue;
                validLinks.Add(new VisualLink
                {
                    From = from,
                    To = to,
                    Label = Clean(link.Label, 6),
                    Relation = Clean(link.Relation, 3),
                    Dashed = link.Dashed
                });
                if (validLinks.Count == 24)
                    break;
            }
            scene.Links = validLinks;

            var accents = scene.Nodes.Where(node => node.Accent).ToList();
            if (accents.Count == 0)
                scene.Nodes[^1].Accent = true;
            else if (accents.Count > 1)
            {
                issues.Add("accent");
                foreach (var node in accents.Skip(1))
                    node.Accent = false;
            }

            scene.Caption = Clean(scene.Caption, 6);
        }

        return issues;
    }

    public static List<string> ExtractRequestIcons(string request)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(request))
            return result;
        foreach (var hint in GlyphHints)
        {
            if (request.Contains(hint.Stem, StringComparison.OrdinalIgnoreCase) &&
                Render.Lucide.Has(hint.Glyph) && !GenericGlyphs.Contains(hint.Glyph) &&
                !result.Contains(hint.Glyph, StringComparer.OrdinalIgnoreCase))
            {
                result.Add(hint.Glyph);
                if (result.Count == 4)
                    break;
            }
        }
        return result;
    }

    private static List<VisualShape> SanitizeShapes(
        List<VisualShape>? shapes,
        ref int shapeBudget,
        ref int commandBudget,
        List<string> issues)
    {
        var result = new List<VisualShape>();
        if (shapes == null)
            return result;
        foreach (var shape in shapes.Take(80))
        {
            var clean = SanitizeShape(shape, 0, ref shapeBudget, ref commandBudget, issues);
            if (clean != null)
                result.Add(clean);
        }
        if (shapes.Count > 80 || shapeBudget >= 360 || commandBudget >= 3500)
            AddIssue(issues, "vector-limit");
        return result;
    }

    private static VisualShape? SanitizeShape(
        VisualShape? shape,
        int depth,
        ref int shapeBudget,
        ref int commandBudget,
        List<string> issues)
    {
        if (shape == null || depth > 4 || shapeBudget >= 360 || commandBudget >= 3500)
        {
            AddIssue(issues, "vector-limit");
            return null;
        }

        shapeBudget++;
        shape.Commands ??= new List<VisualPathCommand>();
        shape.Points ??= new List<VisualPoint>();
        shape.Children ??= new List<VisualShape>();
        shape.Clip ??= new List<VisualPathCommand>();
        shape.PathData ??= "";
        shape.ClipPathData ??= "";
        shape.Kind = (shape.Kind ?? "").Trim().ToLowerInvariant();
        if (shape.Kind is not ("path" or "ellipse" or "rect" or "polygon" or "line" or "group"))
        {
            AddIssue(issues, "vector-kind");
            return null;
        }

        shape.Fill = CleanColor(shape.Fill);
        shape.Stroke = CleanColor(shape.Stroke);
        shape.Layer = Math.Clamp(shape.Layer, -100, 100);
        if (shape.Gradient != null)
        {
            shape.Gradient.Start = CleanColor(shape.Gradient.Start);
            shape.Gradient.End = CleanColor(shape.Gradient.End);
            shape.Gradient.X1 = Math.Clamp(double.IsFinite(shape.Gradient.X1) ? shape.Gradient.X1 : 0, 0, 1000);
            shape.Gradient.Y1 = Math.Clamp(double.IsFinite(shape.Gradient.Y1) ? shape.Gradient.Y1 : 0, 0, 1000);
            shape.Gradient.X2 = Math.Clamp(double.IsFinite(shape.Gradient.X2) ? shape.Gradient.X2 : 1000, 0, 1000);
            shape.Gradient.Y2 = Math.Clamp(double.IsFinite(shape.Gradient.Y2) ? shape.Gradient.Y2 : 1000, 0, 1000);
            if (string.IsNullOrEmpty(shape.Gradient.Start) || string.IsNullOrEmpty(shape.Gradient.End))
                shape.Gradient = null;
        }
        shape.StrokeWidth = Math.Clamp(double.IsFinite(shape.StrokeWidth ?? 3) ? shape.StrokeWidth ?? 3 : 3, 0.5, 32);
        shape.Opacity = Math.Clamp(double.IsFinite(shape.Opacity ?? 1) ? shape.Opacity ?? 1 : 1, 0, 1);
        shape.Rotation = Math.Clamp(double.IsFinite(shape.Rotation ?? 0) ? shape.Rotation ?? 0 : 0, -360, 360);
        shape.TranslateX = Math.Clamp(double.IsFinite(shape.TranslateX ?? 0) ? shape.TranslateX ?? 0 : 0, -1000, 1000);
        shape.TranslateY = Math.Clamp(double.IsFinite(shape.TranslateY ?? 0) ? shape.TranslateY ?? 0 : 0, -1000, 1000);
        shape.ScaleX = Math.Clamp(double.IsFinite(shape.ScaleX ?? 1) ? shape.ScaleX ?? 1 : 1, 0.05, 20);
        shape.ScaleY = Math.Clamp(double.IsFinite(shape.ScaleY ?? 1) ? shape.ScaleY ?? 1 : 1, 0.05, 20);
        shape.X = ShapeCoordinate(shape.X);
        shape.Y = ShapeCoordinate(shape.Y);
        shape.Width = ShapeSize(shape.Width);
        shape.Height = ShapeSize(shape.Height);
        shape.Radius = ShapeSize(shape.Radius);

        if (depth == 0 && shape.Kind is "rect" or "ellipse" && shape.Fill == "#24221F" &&
            (shape.Width ?? 0) * (shape.Height ?? 0) >= 220000)
            shape.Fill = "#E2D9CE";

        shape.Clip = !string.IsNullOrWhiteSpace(shape.ClipPathData)
            ? ParsePathData(shape.ClipPathData, ref commandBudget, issues)
            : SanitizeCommands(shape.Clip, ref commandBudget, issues);
        shape.ClipPathData = "";

        if (shape.Kind == "group")
        {
            shape.Commands.Clear();
            shape.PathData = "";
            shape.Points.Clear();
            shape.Children = SanitizeShapesNested(shape.Children, depth + 1, ref shapeBudget, ref commandBudget, issues);
            return shape.Children.Count == 0 ? null : shape;
        }

        shape.Children.Clear();
        if (shape.Kind is "ellipse" or "rect")
        {
            shape.Commands.Clear();
            shape.PathData = "";
            shape.Points.Clear();
            return shape.Width > 0 && shape.Height > 0 ? shape : null;
        }

        if (shape.Kind is "polygon" or "line")
        {
            shape.Commands.Clear();
            shape.PathData = "";
            shape.Points = (shape.Points ?? new List<VisualPoint>())
                .Where(point => point != null)
                .Take(128)
                .Select(point => new VisualPoint
                {
                    X = Math.Clamp(double.IsFinite(point.X) ? point.X : 0, 0, 1000),
                    Y = Math.Clamp(double.IsFinite(point.Y) ? point.Y : 0, 0, 1000)
                })
                .ToList();
            return shape.Points.Count >= (shape.Kind == "polygon" ? 3 : 2) ? shape : null;
        }

        shape.Points.Clear();
        shape.Commands = !string.IsNullOrWhiteSpace(shape.PathData)
            ? ParsePathData(shape.PathData, ref commandBudget, issues)
            : SanitizeCommands(shape.Commands, ref commandBudget, issues);
        shape.PathData = "";
        return shape.Commands.Count >= 2 ? shape : null;
    }


    private static List<VisualPathCommand> ParsePathData(
        string pathData,
        ref int commandBudget,
        List<string> issues)
    {
        var result = new List<VisualPathCommand>();
        if (string.IsNullOrWhiteSpace(pathData))
            return result;
        if (pathData.Length > 12000)
        {
            AddIssue(issues, "vector-path-size");
            return result;
        }

        try
        {
            var tokens = new List<string>();
            int position = 0;
            foreach (Match match in PathTokenRegex.Matches(pathData))
            {
                for (int i = position; i < match.Index; i++)
                {
                    if (!char.IsWhiteSpace(pathData[i]) && pathData[i] != ',')
                    {
                        AddIssue(issues, "vector-path-token");
                        return result;
                    }
                }
                tokens.Add(match.Value);
                if (tokens.Count > 840)
                {
                    AddIssue(issues, "vector-path-limit");
                    return result;
                }
                position = match.Index + match.Length;
            }
            for (int i = position; i < pathData.Length; i++)
            {
                if (!char.IsWhiteSpace(pathData[i]) && pathData[i] != ',')
                {
                    AddIssue(issues, "vector-path-token");
                    return result;
                }
            }

            bool figureOpen = false;
            for (int i = 0; i < tokens.Count;)
            {
                string op = tokens[i++];
                if (op.Length != 1 || !char.IsUpper(op[0]) || op[0] is not ('M' or 'L' or 'C' or 'Q' or 'Z'))
                {
                    AddIssue(issues, "vector-path-command");
                    return new List<VisualPathCommand>();
                }

                int count = op[0] switch
                {
                    'M' or 'L' => 2,
                    'Q' => 4,
                    'C' => 6,
                    'Z' => 0,
                    _ => 0
                };
                if (tokens.Count - i < count)
                {
                    AddIssue(issues, "vector-path-arity");
                    return new List<VisualPathCommand>();
                }

                var values = new double[count];
                for (int valueIndex = 0; valueIndex < count; valueIndex++)
                {
                    if (tokens[i + valueIndex].Length == 1 && char.IsLetter(tokens[i + valueIndex][0]) ||
                        !double.TryParse(tokens[i + valueIndex], NumberStyles.Float, CultureInfo.InvariantCulture, out values[valueIndex]) ||
                        !double.IsFinite(values[valueIndex]))
                    {
                        AddIssue(issues, "vector-path-number");
                        return new List<VisualPathCommand>();
                    }
                    values[valueIndex] = Math.Clamp(values[valueIndex], 0, 1000);
                }
                i += count;

                if (op[0] == 'M')
                {
                    figureOpen = true;
                }
                else if (op[0] == 'Z')
                {
                    if (!figureOpen)
                    {
                        AddIssue(issues, "vector-path-sequence");
                        return new List<VisualPathCommand>();
                    }
                    figureOpen = false;
                }
                else if (!figureOpen)
                {
                    AddIssue(issues, "vector-path-sequence");
                    return new List<VisualPathCommand>();
                }

                var command = new VisualPathCommand { Op = op };
                if (count >= 2)
                {
                    if (op[0] == 'C')
                    {
                        command.X1 = values[0];
                        command.Y1 = values[1];
                        command.X2 = values[2];
                        command.Y2 = values[3];
                        command.X = values[4];
                        command.Y = values[5];
                    }
                    else if (op[0] == 'Q')
                    {
                        command.X1 = values[0];
                        command.Y1 = values[1];
                        command.X = values[2];
                        command.Y = values[3];
                    }
                    else
                    {
                        command.X = values[0];
                        command.Y = values[1];
                    }
                }
                result.Add(command);
                if (result.Count > 120)
                {
                    AddIssue(issues, "vector-path-limit");
                    return new List<VisualPathCommand>();
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
            AddIssue(issues, "vector-path-timeout");
            return new List<VisualPathCommand>();
        }

        if (result.Count < 2)
            return new List<VisualPathCommand>();
        return SanitizeCommands(result, ref commandBudget, issues);
    }

    private static List<VisualPathCommand> SanitizeCommands(
        List<VisualPathCommand>? commands,
        ref int commandBudget,
        List<string> issues)
    {
        var sanitized = (commands ?? new List<VisualPathCommand>())
            .Take(120)
            .Select(SanitizePathCommand)
            .Where(command => command != null)
            .Cast<VisualPathCommand>()
            .ToList();
        int available = Math.Max(0, 3500 - commandBudget);
        if (sanitized.Count > available)
        {
            sanitized = sanitized.Take(available).ToList();
            AddIssue(issues, "vector-limit");
        }
        commandBudget += sanitized.Count;
        bool figureOpen = false;
        var result = new List<VisualPathCommand>();
        foreach (var command in sanitized)
        {
            if (command.Op == "M")
            {
                figureOpen = true;
                result.Add(command);
            }
            else if (command.Op == "Z")
            {
                if (figureOpen)
                    result.Add(command);
                figureOpen = false;
            }
            else if (figureOpen)
            {
                result.Add(command);
            }
        }
        return result;
    }

    private static List<VisualShape> SanitizeShapesNested(
        List<VisualShape>? shapes,
        int depth,
        ref int shapeBudget,
        ref int commandBudget,
        List<string> issues)
    {
        var result = new List<VisualShape>();
        if (shapes == null)
            return result;
        foreach (var shape in shapes.Take(80))
        {
            var clean = SanitizeShape(shape, depth, ref shapeBudget, ref commandBudget, issues);
            if (clean != null)
                result.Add(clean);
            if (shapeBudget >= 360 || commandBudget >= 3500)
                break;
        }
        return result;
    }

    private static VisualPathCommand? SanitizePathCommand(VisualPathCommand? command)
    {
        if (command == null)
            return null;
        command.Op = (command.Op ?? "").Trim().ToUpperInvariant();
        if (command.Op is not ("M" or "L" or "C" or "Q" or "Z"))
            return null;
        command.X = ShapeCoordinate(command.X);
        command.Y = ShapeCoordinate(command.Y);
        command.X1 = ShapeCoordinate(command.X1);
        command.Y1 = ShapeCoordinate(command.Y1);
        command.X2 = ShapeCoordinate(command.X2);
        command.Y2 = ShapeCoordinate(command.Y2);
        bool Point(double? x, double? y) => x.HasValue && y.HasValue;
        return command.Op switch
        {
            "Z" => command,
            "M" or "L" when Point(command.X, command.Y) => command,
            "Q" when Point(command.X1, command.Y1) && Point(command.X, command.Y) => command,
            "C" when Point(command.X1, command.Y1) && Point(command.X2, command.Y2) && Point(command.X, command.Y) => command,
            _ => null
        };
    }

    private static double? ShapeCoordinate(double? value)
    {
        return value.HasValue && double.IsFinite(value.Value)
            ? Math.Clamp(value.Value, 0, 1000)
            : null;
    }

    private static double? ShapeSize(double? value)
    {
        return value.HasValue && double.IsFinite(value.Value)
            ? Math.Clamp(value.Value, 0, 1000)
            : 0;
    }

    private static string CleanColor(string? value)
    {
        return ShapePalette.Normalize(value);
    }

    private static void AddIssue(List<string> issues, string value)
    {
        if (!issues.Contains(value, StringComparer.Ordinal))
            issues.Add(value);
    }

    public static List<string> ApplyRequestRules(VisualPlan plan, string request)
    {
        var issues = new List<string>();
        plan.Scenes = (plan.Scenes ?? new List<VisualScene>()).Where(scene => scene != null).ToList();
        bool structured = StructuredRequestPattern.IsMatch(request ?? "");
        bool mentionsHuman = HumanMentionPattern.IsMatch(request ?? "");

        if (plan.Scenes.Count == 0)
        {
            plan.Scenes.Add(new VisualScene
            {
                Kind = "illustration",
                Setting = InferSetting(request),
                Caption = Clean(plan.Title, 6)
            });
        }

        if (!structured)
        {
            var selectedScene = plan.Scenes
                .OrderByDescending(scene => mentionsHuman && scene.Nodes?.Any(node =>
                    node.Type == "character" || IsCharacterGlyph(node.Glyph) || IsHumanNodeLabel(node.Label)) == true ? 1 : 0)
                .ThenByDescending(scene => scene.Nodes?.Count ?? 0)
                .First();
            plan.Scenes = new List<VisualScene> { selectedScene };
            selectedScene.Kind = "illustration";
            selectedScene.Setting = InferSetting(request);
        }

        if (!mentionsHuman)
            return issues;

        if (structured && !string.Equals(plan.Scenes[0].Kind, "illustration", StringComparison.OrdinalIgnoreCase))
        {
            while (plan.Scenes.Count >= 4)
                plan.Scenes.RemoveAt(plan.Scenes.Count - 1);
            plan.Scenes.Insert(0, new VisualScene
            {
                Kind = "illustration",
                Setting = InferSetting(request),
                Caption = Clean(plan.Title, 6)
            });
        }

        var sceneWithPeople = plan.Scenes[0];
        sceneWithPeople.Kind = "illustration";
        sceneWithPeople.Setting = InferSetting(request);
        sceneWithPeople.Nodes = (sceneWithPeople.Nodes ?? new List<VisualNode>()).Where(node => node != null).ToList();
        sceneWithPeople.Links ??= new List<VisualLink>();
        foreach (var node in sceneWithPeople.Nodes)
        {
            if (node == null)
                continue;
            if (string.Equals(node.Type, "character", StringComparison.OrdinalIgnoreCase) || IsCharacterGlyph(node.Glyph) || IsHumanNodeLabel(node.Label))
            {
                node.Type = "character";
                if (string.IsNullOrWhiteSpace(node.Glyph) || !Kroki.Render.Lucide.Has(node.Glyph))
                    node.Glyph = "user-round";
                string detectedPose = InferPose(request);
                if (string.IsNullOrWhiteSpace(node.Pose) || node.Pose == "standing")
                    node.Pose = detectedPose;
                if (detectedPose == "examining" && IsPatientNodeLabel(node.Label))
                    node.Pose = "sitting";
                if (detectedPose == "examining" && IsDoctorNodeLabel(node.Label))
                    node.Pose = "examining";
            }
        }

        int desired = RequestedPeopleCount(request);
        int minimum = desired > 0 ? desired : 1;
        minimum = Math.Clamp(minimum, 1, 8);
        var people = sceneWithPeople.Nodes.Where(node => node.Type == "character").ToList();

        while (sceneWithPeople.Nodes.Count > 12)
        {
            var removable = sceneWithPeople.Nodes.LastOrDefault(node => node.Type != "character" && !node.Accent)
                ?? sceneWithPeople.Nodes.LastOrDefault(node => node.Type != "character")
                ?? sceneWithPeople.Nodes.LastOrDefault();
            if (removable == null)
                break;
            sceneWithPeople.Nodes.Remove(removable);
            people.Remove(removable);
        }

        if (desired > 0 && people.Count > desired)
        {
            foreach (var extra in people.Skip(desired))
                sceneWithPeople.Nodes.Remove(extra);
            people = people.Take(desired).ToList();
        }

        if (people.Count < minimum)
            issues.Add("character-count-missing");

        if (InferPose(request) == "examining" && HasDoctorAndPatient(request))
        {
            var doctor = people.FirstOrDefault(node => IsDoctorNodeLabel(node.Label));
            var patient = people.FirstOrDefault(node => IsPatientNodeLabel(node.Label));
            if (doctor == null)
                doctor = people.FirstOrDefault(node => !ReferenceEquals(node, patient)) ?? people.FirstOrDefault();
            if (patient == null || ReferenceEquals(patient, doctor))
                patient = people.FirstOrDefault(node => !ReferenceEquals(node, doctor));
            if (doctor != null)
            {
                doctor.Label = plan.Lang == "en" ? "Doctor" : "Врач";
                doctor.Pose = "examining";
            }
            if (patient != null)
            {
                patient.Label = plan.Lang == "en" ? "Patient" : "Пациент";
                patient.Pose = "sitting";
            }
        }

        if (people.Count > 5)
        {
            foreach (var person in people)
                person.Scale = Math.Min(person.Scale ?? 1, 0.55);
        }
        else if (people.Count > 3)
        {
            double groupScale = people.Count == 4 ? 0.78 : 0.72;
            foreach (var person in people)
                person.Scale = Math.Min(person.Scale ?? 1, groupScale);
        }

        if (desired > 0 && people.Count < desired)
            issues.Add("character-count-limit");
        return issues;
    }

    public static bool IsExplicitStructuredRequest(string? request)
    {
        return StructuredRequestPattern.IsMatch(request ?? "");
    }

    private static string InferSetting(string? request)
    {
        string text = request ?? "";
        if (Regex.IsMatch(text, @"(?<![\p{L}])(?:улиц[аыеу]|улице|парк|лес|поле|сад|пляж|природ[аеу]|двор|горы|лесу|street|park|forest|field|garden|beach|outdoors?)(?![\p{L}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return "outdoor";
        if (Regex.IsMatch(text, @"(?<![\p{L}])(?:комнат[аеу]|офис[еа]?|дом[аеу]|квартир[аеу]|кабинет[аеу]?|больниц[аеу]|школ[аеу]|мастерск[аяой]|компьютер[ае]?|ноутбук[ае]?|рабочем столе|room|office|home|apartment|clinic|hospital|school|workshop|computer|laptop|desk|indoors?)(?![\p{L}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return "indoor";
        return "neutral";
    }

    private static string InferPose(string? request)
    {
        string text = request ?? "";
        if (Regex.IsMatch(text, @"(?<![\p{L}])(?:работает(?: за)?|работают(?: за)?|пишет(?: за| код| текст| программу)?|пишут(?: за| код| текст| программу)?|печатает|печатают|программирует|программируют|coding|typing|working|works at|works)(?![\p{L}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return "working";
        if (Regex.IsMatch(text, @"(?<![\p{L}])(?:сидит|сидят|сидя|sitting|sits)(?![\p{L}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return "sitting";
        if (Regex.IsMatch(text, @"(?<![\p{L}])(?:читает|читают|reading|reads)(?![\p{L}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return "reading";
        if (Regex.IsMatch(text, @"(?<![\p{L}])(?:ид[её]т|идут|гуляет|гуляют|шагает|walking|walks|walking)(?![\p{L}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return "walking";
        if (Regex.IsMatch(text, @"(?<![\p{L}])(?:бежит|бегут|бегает|running|runs)(?![\p{L}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return "running";
        if (Regex.IsMatch(text, @"(?<![\p{L}])(?:разговаривает|беседует|обсуждают|говорит|talking|talks|discussing)(?![\p{L}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return "talking";
        if (Regex.IsMatch(text, @"(?<![\p{L}])(?:осматривает|лечит|проверяет пациента|examines|treats|checks the patient)(?![\p{L}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return "examining";
        if (Regex.IsMatch(text, @"(?<![\p{L}])(?:держит|нес[её]т|holding|holds|carrying|carries)(?![\p{L}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return "holding";
        return "standing";
    }

    private static int RequestedPeopleCount(string? request)
    {
        string text = request ?? "";
        var countMatches = ExplicitPeopleCountPattern.Matches(text).Cast<Match>().ToList();
        var roles = new[]
        {
            @"человек(?:а|у|ом|е)?|люди|людей|людьми", @"реб[её]н(?:ок|ка|ку|ком|ке)|дети|детей|детьми",
            @"мужчин(?:а|ы|у|ой|е|ами)?", @"женщин(?:а|ы|у|ой|е|ами)?", @"мальчик(?:а|и|у|ом|ов)?",
            @"девочк(?:а|и|у|ой|ек)?", @"взросл(?:ый|ая|ые|ого|ому|ым|ых)",
            @"врач(?:а|у|ом|и|ей)?|доктор(?:а|у|ом|ы)?|пациент(?:а|у|ом|ы)?",
            @"учител(?:ь|я|ю|ем|и|ей)|ученик(?:а|у|ом|и|ов)?|студент(?:а|у|ом|ы|ов)?",
            @"медсестр(?:а|у|ой|ы|е)?|работник(?:а|у|ом|и|ов)?|сотрудник(?:а|у|ом|и|ов)?",
            @"друг(?:а|у|ом|ья|ей)?|подруг(?:а|и|у|ой)?|коллег(?:а|и|у|ой|ам|ами)",
            @"мам[аыуе]|пап[аыуе]|отец|мать|сын|доч(?:ь|ери|ерью)|сестр(?:а|ы|у|ой|е|ами|[её]р)|брат(?:а|у|ом|ья|ьев)",
            @"бабушк[аиу]|дедушк[аиу]|родител(?:ь|и|ей|ям|ями)?",
            @"спортсмен(?:а|у|ом|ы)?|водител(?:ь|я|ю|ем|и|ей)|пешеход(?:а|у|ом|ы)?",
            @"полицейск(?:ий|ого|ому|им|ие|их)|пожарн(?:ый|ого|ому|ым|ые|ых)|повар(?:а|у|ом|ы|ов)?",
            @"строител(?:ь|я|ю|ем|и|ей)|инженер(?:а|у|ом|ы|ов)?|турист(?:а|у|ом|ы|ов)?",
            @"архитектор(?:а|у|ом|ы|ов)?|художник(?:а|у|ом|и|ов)?|музыкант(?:а|у|ом|ы|ов)?|фотограф(?:а|у|ом|ы|ов)?",
            @"фермер(?:а|у|ом|ы|ов)?|механик(?:а|у|ом|и|ов)?|уч[её]н(?:ый|ого|ому|ым|ые|ых)|пилот(?:а|у|ом|ы|ов)?|солдат(?:а|у|ом|ы)?",
            @"family|person|people|persons|human|humans|man|men|woman|women|boy|boys|girl|girls|child|children|adult|adults",
            @"doctor|doctors|patient|patients|teacher|teachers|student|students|programmer|programmers|nurse|nurses|user|users|character|characters",
            @"worker|workers|athlete|athletes|driver|drivers|pedestrian|pedestrians|mother|father|parent|parents|son|daughter|sister|sisters|brother|brothers|sibling|siblings",
            @"friend|friends|colleague|colleagues|passenger|passengers|customer|customers|participant|participants",
            @"police officer|police officers|firefighter|firefighters|cook|cooks|builder|builders|engineer|engineers|tourist|tourists",
            @"architect|architects|artist|artists|musician|musicians|photographer|photographers|farmer|farmers|mechanic|mechanics|scientist|scientists|pilot|pilots|soldier|soldiers"
        };

        int explicitCount = 0;
        foreach (var match in countMatches)
            explicitCount += ParseCountWord(match.Groups["count"].Value);

        int uncountedRoles = 0;
        foreach (string rolePattern in roles)
        {
            foreach (Match roleMatch in Regex.Matches(text,
                @"(?<![\p{L}])(?:" + rolePattern + @")(?![\p{L}])",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            {
                bool includedInCount = countMatches.Any(countMatch =>
                    roleMatch.Index >= countMatch.Index && roleMatch.Index + roleMatch.Length <= countMatch.Index + countMatch.Length);
                if (!includedInCount)
                    uncountedRoles++;
            }
        }

        if (explicitCount > 0)
            return Math.Clamp(explicitCount + uncountedRoles, 1, 8);
        if (uncountedRoles >= 2)
            return Math.Min(8, uncountedRoles);

        if (Regex.IsMatch(text,
            @"(?<![\p{L}])(?:люди|людей|людьми|родители|взрослые|дети|детей|врачи|пациенты|учителя|ученики|студенты|работники|сотрудники|спортсмены|people|persons|men|women|children|adults|doctors|patients|teachers|students|workers|colleagues|friends|siblings)(?![\p{L}])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return 2;

        var familyCount = Regex.Match(text,
            @"(?<![\p{L}\p{N}_])(?:семь(?:я|и|ю|ёй|ей|е)|family)\s+(?:из|of)\s+(?<count>\d{1,2}|двое|две|два|двух|двоих|тр[её]х|троих|четыр[её]х|четверых|пяти|пятерых|шести|шестерых|семи|семерых|восьми|восьмерых|two|three|four|five|six|seven|eight)(?![\p{L}\p{N}_])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (familyCount.Success)
        {
            int value = ParseCountWord(familyCount.Groups["count"].Value);
            if (value > 1)
                return Math.Clamp(value, 1, 8);
        }

        if (Regex.IsMatch(text, @"(?<![\p{L}])(?:семь(?:я|и|ю|ёй|ей|е)|family)(?![\p{L}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return 3;
        return 1;
    }

    private static int ParseCountWord(string value)
    {
        value = value.ToLowerInvariant();
        if (int.TryParse(value, out int numeric))
            return Math.Clamp(numeric, 1, 8);
        return value switch
        {
            "один" or "одна" or "одно" or "one" => 1,
            "двое" or "две" or "два" or "two" or "двух" or "двоих" or "двумя" => 2,
            "трое" or "три" or "three" => 3,
            "четверо" or "четыре" or "four" => 4,
            "пятеро" or "пять" or "five" => 5,
            "шесть" or "six" => 6,
            "семь" or "seven" => 7,
            "восемь" or "eight" => 8,
            "девять" or "десять" or "nine" or "ten" => 8,
            "трёх" or "трех" or "троих" or "тремя" => 3,
            "четырёх" or "четырех" or "четверых" or "четырьмя" => 4,
            "пяти" or "пятерых" or "пятью" => 5,
            "шести" or "шестерых" or "шестью" => 6,
            "семи" or "семерых" or "семью" => 7,
            "восьми" or "восьмерых" or "восемью" => 8,
            _ => 1
        };
    }

    private static string UniqueNodeId(IEnumerable<VisualNode> nodes, string baseId)
    {
        var ids = nodes.Select(node => node.Id).ToHashSet(StringComparer.Ordinal);
        string candidate = baseId;
        int suffix = 2;
        while (ids.Contains(candidate))
            candidate = baseId + "_" + suffix++;
        return candidate;
    }

    private static bool IsCharacterGlyph(string? glyph)
    {
        return glyph is not null && new[] { "user", "user-round", "users", "person-standing" }
            .Contains(glyph, StringComparer.OrdinalIgnoreCase);
    }

    private static bool IsHumanNodeLabel(string? label)
    {
        return HumanMentionPattern.IsMatch(label ?? "");
    }

    private static bool IsDoctorNodeLabel(string? label)
    {
        return Regex.IsMatch(label ?? "", @"(?<![\p{L}])(?:врач(?:а|у|ом|и|ей)?|доктор(?:а|у|ом|ы)?|doctor|doctors)(?![\p{L}])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private static bool IsPatientNodeLabel(string? label)
    {
        return Regex.IsMatch(label ?? "", @"(?<![\p{L}])(?:пациент(?:а|у|ом|ы|е|ей)?|patient|patients)(?![\p{L}])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private static bool HasDoctorAndPatient(string? request)
    {
        return Regex.IsMatch(request ?? "", @"(?<![\p{L}])(?:врач(?:а|у|ом|и|ей)?|доктор(?:а|у|ом|ы)?|doctor|doctors)(?![\p{L}])",
                   RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) &&
               Regex.IsMatch(request ?? "", @"(?<![\p{L}])(?:пациент(?:а|у|ом|ы|е|ей)?|patient|patients)(?![\p{L}])",
                   RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private static string GuessGlyph(string? label)
    {
        string text = (label ?? "").Trim().ToLowerInvariant();
        if (text.Length == 0)
            return "circle-help";
        foreach (var hint in GlyphHints)
        {
            if (text.Contains(hint.Stem, StringComparison.Ordinal) && Render.Lucide.Has(hint.Glyph))
                return hint.Glyph;
        }
        return "circle-help";
    }

    private static string CleanType(string? type)
    {
        return (type ?? "").Trim().ToLowerInvariant() == "character" ? "character" : "object";
    }

    private static string CleanPose(string? pose)
    {
        string value = (pose ?? "").Trim().ToLowerInvariant();
        return value is "standing" or "sitting" or "walking" or "running" or "working" or "reading" or "talking" or "examining" or "holding"
            ? value
            : "standing";
    }

    private static double? CleanScale(double? value)
    {
        if (!value.HasValue || !double.IsFinite(value.Value))
            return 1;
        return Math.Clamp(value.Value, 0.55, 1.45);
    }

    private static string CleanRole(string? role)
    {
        return (role ?? "").Trim().ToLowerInvariant() switch
        {
            "object" => "object",
            "action" => "action",
            "decision" => "decision",
            "result" => "result",
            "error" => "error",
            _ => ""
        };
    }

    public static string Clean(string? text, int maxWords)
    {
        if (string.IsNullOrWhiteSpace(text) || maxWords <= 0)
            return "";

        string value = text.Trim();
        bool codeLike = value.IndexOfAny(new[] { '{', '}', '[', ']', '(', ')', ';', '<', '>', '=', '`', '\"' }) >= 0;
        if (codeLike)
        {
            value = new string(value.Where(character => !char.IsControl(character) || character is '\n' or '\r' or '\t').ToArray());
            return value.Length <= 480 ? value : value[..477] + "…";
        }

        var normalized = string.Join(" ", value.Split(new[] { ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries));
        if (normalized.Length == 0)
            return "";
        var words = normalized.Split(' ');
        normalized = words.Length <= maxWords ? normalized : string.Join(" ", words.Take(maxWords));
        return normalized.Length <= 180 ? normalized : normalized[..177] + "…";
    }
}

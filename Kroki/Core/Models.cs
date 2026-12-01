using System.Text.Json.Serialization;

namespace Kroki.Core;

public enum ActionKind
{
    Request,
    Plan,
    FsList,
    FsSearch,
    FsRead,
    FsWrite,
    FsPatch,
    ShellRun,
    TestRun,
    WebSearch,
    WebFetch,
    AskUser,
    Finish,
    Error,
    FsDelete,
    FsMove
}

public enum ActionStatus
{
    Pending,
    Running,
    Done,
    Failed,
    Denied,
    Cancelled
}

public sealed class ActionEvent
{
    public ActionKind Kind { get; init; }
    public string Target { get; set; } = "";
    public ActionStatus Status { get; set; }
    public int Added { get; set; }
    public int Removed { get; set; }
    public string Label { get; set; } = "";
    public string Info { get; set; } = "";
    public string Detail { get; set; } = "";
    public string Lang { get; set; } = "ru";
    public DateTime StartedAt { get; init; } = DateTime.UtcNow;
    public int? ReturnCode { get; set; }
}

public sealed class VisualPlan
{
    public string Title { get; set; } = "";
    public string Lang { get; set; } = "ru";
    public string Source { get; set; } = "";
    public List<string> Icons { get; set; } = new();
    public List<VisualScene> Scenes { get; set; } = new();
}

public sealed class VisualScene
{
    public string Kind { get; set; } = "illustration";
    public string Caption { get; set; } = "";
    public string Setting { get; set; } = "neutral";
    public List<VisualNode> Nodes { get; set; } = new();
    public List<VisualLink> Links { get; set; } = new();
    public List<VisualShape> Artwork { get; set; } = new();
}

public sealed class VisualNode
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public string Value { get; set; } = "";
    public string Glyph { get; set; } = "";
    public string Role { get; set; } = "";
    public string Type { get; set; } = "object";
    public string Pose { get; set; } = "standing";
    public double? Scale { get; set; }
    public List<VisualShape> Shapes { get; set; } = new();
    public bool Accent { get; set; }
}

public sealed class VisualShape
{
    public string Kind { get; set; } = "path";
    [JsonPropertyName("path")]
    public string PathData { get; set; } = "";
    [JsonPropertyName("clipPath")]
    public string ClipPathData { get; set; } = "";
    public List<VisualPathCommand> Commands { get; set; } = new();
    public List<VisualPoint> Points { get; set; } = new();
    public List<VisualShape> Children { get; set; } = new();
    public List<VisualPathCommand> Clip { get; set; } = new();
    public VisualGradient? Gradient { get; set; }
    public int Layer { get; set; }
    public double? X { get; set; }
    public double? Y { get; set; }
    public double? Width { get; set; }
    public double? Height { get; set; }
    public double? Radius { get; set; }
    public double? StrokeWidth { get; set; }
    public double? Opacity { get; set; }
    public double? Rotation { get; set; }
    public double? TranslateX { get; set; }
    public double? TranslateY { get; set; }
    public double? ScaleX { get; set; }
    public double? ScaleY { get; set; }
    public string Fill { get; set; } = "";
    public string Stroke { get; set; } = "";
}

public sealed class VisualGradient
{
    public string Start { get; set; } = "";
    public string End { get; set; } = "";
    public double X1 { get; set; }
    public double Y1 { get; set; }
    public double X2 { get; set; } = 1000;
    public double Y2 { get; set; } = 1000;
}

public sealed class VisualPathCommand
{
    public string Op { get; set; } = "";
    public double? X { get; set; }
    public double? Y { get; set; }
    public double? X1 { get; set; }
    public double? Y1 { get; set; }
    public double? X2 { get; set; }
    public double? Y2 { get; set; }
}

public sealed class VisualPoint
{
    public double X { get; set; }
    public double Y { get; set; }
}

public sealed class VisualLink
{
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public string Label { get; set; } = "";
    public string Relation { get; set; } = "";
    public bool Dashed { get; set; }
}

public sealed class PermissionRequest
{
    public ActionKind Kind { get; init; }
    public string Title { get; init; } = "";
    public string Detail { get; init; } = "";
    public string Command { get; init; } = "";
    public bool Destructive { get; init; }
}

public sealed class AskOption
{
    public string Label { get; init; } = "";
    public string Value { get; init; } = "";
    public string Glyph { get; init; } = "check";
}

public sealed class AskRequest
{
    public string Question { get; init; } = "";
    public List<AskOption> Options { get; init; } = new();
}

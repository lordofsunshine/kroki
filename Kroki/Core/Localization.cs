using Kroki.Ai;
using Kroki.Core;

namespace Kroki;

public static class L
{
    public static string Lang { get; set; } = "ru";

    public static bool Ru => Lang != "en";

    public static string T(string ru, string en) => Ru ? ru : en;

    public static string Detect(string text)
    {
        int cyrillic = 0;
        int latin = 0;
        foreach (var character in text)
        {
            if (!char.IsLetter(character))
                continue;
            if (character is >= '\u0400' and <= '\u052F')
                cyrillic++;
            else if (character is >= 'A' and <= 'Z' or >= 'a' and <= 'z')
                latin++;
        }
        return cyrillic >= 3 && cyrillic >= latin * 0.6 ? "ru" : "en";
    }

    public static string KindLabel(ActionKind kind, string lang)
    {
        bool ru = lang != "en";
        return kind switch
        {
            ActionKind.Request => ru ? "запрос" : "request",
            ActionKind.Plan => ru ? "план" : "plan",
            ActionKind.FsList => ru ? "список" : "list",
            ActionKind.FsSearch => ru ? "поиск файлов" : "file search",
            ActionKind.FsRead => ru ? "чтение" : "read",
            ActionKind.FsWrite => ru ? "создание" : "create",
            ActionKind.FsPatch => ru ? "правка" : "patch",
            ActionKind.FsDelete => ru ? "удаление" : "delete",
            ActionKind.FsMove => ru ? "перемещение" : "move",
            ActionKind.ShellRun => ru ? "команда" : "command",
            ActionKind.TestRun => ru ? "тесты" : "tests",
            ActionKind.WebSearch => ru ? "поиск" : "search",
            ActionKind.WebFetch => ru ? "страница" : "page",
            ActionKind.AskUser => ru ? "выбор" : "choice",
            ActionKind.Finish => ru ? "готово" : "done",
            ActionKind.Error => ru ? "ошибка" : "error",
            _ => ru ? "шаг" : "step"
        };
    }

    public static string Glyph(ActionKind kind)
    {
        return kind switch
        {
            ActionKind.FsList => "folder-open",
            ActionKind.FsSearch => "search",
            ActionKind.FsRead => "file-text",
            ActionKind.FsWrite => "file-plus",
            ActionKind.FsPatch => "file-code",
            ActionKind.FsDelete => "trash-2",
            ActionKind.FsMove => "move-right",
            ActionKind.ShellRun => "square-terminal",
            ActionKind.TestRun => "flask-conical",
            ActionKind.WebSearch => "search",
            ActionKind.WebFetch => "globe",
            ActionKind.AskUser => "message-square",
            ActionKind.Finish => "circle-check",
            ActionKind.Error => "triangle-alert",
            ActionKind.Request => "send",
            ActionKind.Plan => "list-checks",
            _ => "circle-help"
        };
    }

    public static string GlyphByName(string name)
    {
        var resolved = Render.Glyphs.Resolve(name);
        return resolved ?? "circle-help";
    }

    public static string Word(string key)
    {
        bool ru = Ru;
        return key switch
        {
            "ask" => ru ? "спросить" : "ask",
            "agent" => ru ? "работа" : "work",
            "workshop" => ru ? "папка" : "folder",
            "history" => ru ? "история" : "history",
            "drawer" => ru ? "ящик" : "drawer",
            "xray" => ru ? "детали" : "details",
            "sound" => ru ? "звук" : "sound",
            "send" => ru ? "послать" : "send",
            "input" => ru ? "запрос" : "request",
            "minimize" => ru ? "свернуть" : "minimize",
            "maximize" => ru ? "развернуть" : "maximize",
            "close" => ru ? "закрыть" : "close",
            "budget" => ru ? "бюджет" : "budget",
            "speed" => ru ? "скорость" : "speed",
            "lang" => ru ? "язык" : "language",
            "legend" => ru ? "легенда" : "legend",
            "rollback" => ru ? "откат" : "rollback",
            "demo" => ru ? "показ" : "demo",
            "level" => ru ? "подробность" : "detail",
            "state" => ru ? "состояние" : "state",
            "vision" => ru ? "визуальный контекст" : "visual context",
            "tour" => ru ? "обучение" : "tour",
            "capture" => ru ? "захват" : "capture",
            "ocr" => ru ? "текст" : "text",
            "critic" => ru ? "критик" : "critic",
            "clip" => ru ? "видео" : "clip",
            "copy" => ru ? "копировать" : "copy",
            "open" => ru ? "открыть" : "open",
            "labels" => ru ? "подписи" : "labels",
            _ => ru ? "шаг" : "step"
        };
    }

    public static string HintGlyph(string key)
    {
        return key switch
        {
            "ask" => "chat",
            "agent" => "layers",
            "workshop" => "folder",
            "history" => "clock",
            "drawer" => "sliders",
            "xray" => "eye",
            "sound" => "speaker",
            "send" => "plane",
            "input" => "doc",
            "minimize" => "minus",
            "maximize" => "frame",
            "close" => "cross",
            "budget" => "coin",
            "speed" => "chevrons",
            "lang" => "globe",
            "legend" => "question",
            "rollback" => "undo",
            "demo" => "play",
            "level" => "chart",
            "state" => "check",
            "vision" => "camera",
            "tour" => "cap",
            "capture" => "camera",
            "ocr" => "scan",
            "critic" => "eye",
            "clip" => "film",
            "copy" => "copy",
            "open" => "open",
            "labels" => "doc",
            _ => "spark"
        };
    }

    public static string ErrorReason(int status, string providerMessage)
    {
        string low = providerMessage.ToLowerInvariant();
        if (status == 401 || status == 403)
            return T("Ключ не принят", "Key rejected");
        if (status == 404)
            return T("Модель или адрес не найдены", "Model or address not found");
        if (status == 429)
            return T("Слишком частые запросы", "Too many requests");
        if (status == 402 || low.Contains("quota") || low.Contains("billing") || low.Contains("credit"))
            return T("Закончился лимит", "Quota exhausted");
        if (status == 408 || low.Contains("timeout"))
            return T("Провайдер не ответил", "Provider did not respond");
        if (status == 413 || low.Contains("too large") || low.Contains("context"))
            return T("Слишком большой запрос", "Request too large");
        if (status == 0)
            return T("Нет сети", "No connection");
        if (status >= 500)
            return T("Провайдер недоступен", "Provider unavailable");
        return T("Запрос отклонён", "Request rejected");
    }

    public static string HumanError(Exception ex)
    {
        if (ex is AiException ai)
            return ErrorReason(ai.Status, ai.ProviderMessage) + " · " + ai.Status;
        if (ex is OperationCanceledException)
            return T("Остановлено", "Stopped");
        return T("Что-то пошло не так", "Something went wrong");
    }
}

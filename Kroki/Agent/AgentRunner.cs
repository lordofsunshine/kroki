using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using Kroki.Ai;
using Kroki.Core;
using Kroki.Storage;
using Kroki.Vision;

namespace Kroki.Agent;

public sealed class BudgetExceededException : Exception
{
    public BudgetExceededException() : base("budget")
    {
    }
}

public sealed partial class AgentRunner
{
    private readonly OpenAiClient _client;
    private readonly AppSettings _settings;
    private Snapshots? _snapshots;
    private string _workspace = "";
    private DateTime _lastSpendSavedUtc = DateTime.MinValue;
    private const int ReservedCompletionTokens = 8192;
    private const int MaxSteps = 500;

    public string Lang { get; private set; } = "ru";
    public Action<ActionEvent>? Emit { get; set; }
    public Func<PermissionRequest, CancellationToken, Task<bool>>? Permission { get; set; }
    public Func<AskRequest, CancellationToken, Task<string>>? Ask { get; set; }
    public List<ChatMessage> Memory { get; set; } = new();
    public double SessionCost { get; private set; }
    public int Steps { get; private set; }

    public AgentRunner(OpenAiClient client, AppSettings settings)
    {
        _client = client;
        _settings = settings;
    }

    public async Task<VisualPlan> RunAsync(string prompt, string? workspace, CancellationToken ct, VisualAttachment? attachment = null)
    {
        Lang = L.Detect(prompt);
        _groupStarted = false;
        _snapshots = null;
        ResetDaily();
        var messages = new List<ChatMessage>();
        bool tools = !string.IsNullOrWhiteSpace(workspace) && _settings.ToolsSupported;
        if (tools)
        {
            _workspace = Sandbox.Root(workspace!);
            _snapshots = new Snapshots(_workspace);
            messages.Add(ChatMessage.System(AgentProtocol.AgentSystemPrompt(Lang)));
            messages.AddRange(Memory);
            var listing = await Task.Run(() => InitialListing(ct), ct);
            string visualSummary = "";
            var initialMessage = AgentProtocol.WrapUser(prompt) + "\n\nWorkspace: " + _workspace + "\n" +
                AgentProtocol.WrapUntrusted("workspace_listing", listing);
            if (!string.IsNullOrWhiteSpace(visualSummary))
                initialMessage += "\n\n" + AgentProtocol.WrapUntrusted("visual_attachment_summary", visualSummary);
            if (attachment != null && !string.IsNullOrWhiteSpace(attachment.ExtractedText))
                initialMessage += "\n\n" + AgentProtocol.WrapUntrusted("image_ocr", attachment.ExtractedText);
            messages.Add(attachment == null
                ? ChatMessage.User(initialMessage)
                : ChatMessage.UserWithImage(initialMessage, attachment.ToDataUrl(), attachment.FileName, attachment.Width, attachment.Height));
        }
        else
        {
            messages.Add(ChatMessage.System(AgentProtocol.AnswerSystemPrompt(Lang)));
            messages.AddRange(Memory);
            messages.Add(CreateUserMessage(AgentProtocol.WrapUser(prompt), attachment));
        }

        try
        {
            VisualPlan plan;
            try
            {
                plan = tools
                    ? await RunLoopAsync(messages, prompt, ct)
                    : await ChatAnswerAsync(messages, prompt, ct);
            }
            catch (BudgetExceededException)
            {
                string title = Lang == "ru" ? "Достигнут лимит" : "Budget limit reached";
                string caption = Lang == "ru" ? "Часть работы может быть не завершена" : "Some work may be incomplete";
                plan = AnswerParser.Fallback(title, caption, Lang);
                VisualValidator.ApplyRequestRules(plan, prompt);
                VisualValidator.Sanitize(plan);
                var budgetEvent = Start(ActionKind.Error, title, "", caption);
                Next(budgetEvent, ActionStatus.Failed, title, caption);
                messages.Add(ChatMessage.Assistant(caption));
            }
            if (plan.Icons.Count == 0)
                plan.Icons = VisualValidator.ExtractRequestIcons(prompt);
            plan.Source = prompt.Length > 8000 ? prompt[..8000] : prompt;
            messages.Add(ChatMessage.Assistant(SerializeAnswer(plan)));
            return plan;
        }
        finally
        {
            try
            {
                Remember(messages);
            }
            finally
            {
                PersistSpend(true);
            }
        }
    }

    private static string SerializeAnswer(VisualPlan plan)
    {
        var json = JsonSerializer.Serialize(new VisualPlan
        {
            Title = plan.Title,
            Lang = plan.Lang,
            Icons = plan.Icons,
            Scenes = plan.Scenes
        }, AgentProtocol.JsonOptions);
        return json.Length <= 20000 ? json : "Visual answer: " + plan.Title;
    }

    private void Remember(List<ChatMessage> messages)
    {
        var kept = new List<ChatMessage>();
        foreach (var message in messages.Skip(1))
        {
            if (string.IsNullOrWhiteSpace(message.ImageDataUrl))
            {
                kept.Add(message);
                continue;
            }

            kept.Add(new ChatMessage
            {
                Role = message.Role,
                Content = (message.Content ?? "") + "\n[Visual attachment was sent in the previous turn: " +
                          (message.ImageName ?? "image") + ". Reattach it to inspect the image again.]",
                ToolCalls = message.ToolCalls,
                ToolCallId = message.ToolCallId,
                Name = message.Name
            });
        }

        Memory.Clear();
        Memory.AddRange(ValidTurns(kept));
        CompactMemory();
    }

    private static List<ChatMessage> ValidTurns(List<ChatMessage> messages)
    {
        var answeredCalls = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < messages.Count; i++)
        {
            var message = messages[i];
            if (message.Role != "assistant" || message.ToolCalls == null || message.ToolCalls.Count == 0)
                continue;

            var expected = message.ToolCalls
                .Select(call => call.Id)
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .ToHashSet(StringComparer.Ordinal);
            var answered = new HashSet<string>(StringComparer.Ordinal);
            for (int j = i + 1; j < messages.Count && messages[j].Role == "tool"; j++)
            {
                if (!string.IsNullOrWhiteSpace(messages[j].ToolCallId))
                    answered.Add(messages[j].ToolCallId!);
            }

            if (expected.Count > 0 && expected.IsSubsetOf(answered))
            {
                answeredCalls.UnionWith(expected);
            }
            else
            {
                message.ToolCalls = null;
            }
        }

        for (int i = messages.Count - 1; i >= 0; i--)
        {
            var message = messages[i];
            if (message.Role == "tool" &&
                (string.IsNullOrWhiteSpace(message.ToolCallId) || !answeredCalls.Contains(message.ToolCallId!)))
                messages.RemoveAt(i);
        }

        messages.RemoveAll(message => message.Role == "assistant" &&
            string.IsNullOrWhiteSpace(message.Content) &&
            (message.ToolCalls == null || message.ToolCalls.Count == 0));
        return messages;
    }

    private static ChatMessage CreateUserMessage(string content, VisualAttachment? attachment)
    {
        if (attachment == null)
            return ChatMessage.User(content);

        if (!string.IsNullOrWhiteSpace(attachment.ExtractedText))
            content += "\n\n" + AgentProtocol.WrapUntrusted("image_ocr", attachment.ExtractedText);

        return ChatMessage.UserWithImage(content, attachment.ToDataUrl(), attachment.FileName, attachment.Width, attachment.Height);
    }

    private void CompactMemory()
    {
        int Size(IEnumerable<ChatMessage> messages) => messages.Sum(message =>
            (message.Content?.Length ?? 0) +
            (message.ImageDataUrl?.Length ?? 0) +
            (message.ToolCalls?.Sum(call => call.Arguments.Length + call.Name.Length + 20) ?? 0));

        if (Size(Memory) <= AgentProtocol.CompactChars)
            return;

        int lastUserIndex = Memory.FindLastIndex(message => message.Role == "user");
        if (lastUserIndex < 0)
            return;

        var previous = Memory.Take(lastUserIndex)
            .Where(message => message.Role is "user" or "assistant")
            .Where(message => message.ToolCalls is not { Count: > 0 } && !string.IsNullOrWhiteSpace(message.Content))
            .TakeLast(8);
        var summary = new StringBuilder();
        foreach (var message in previous)
        {
            string content = message.Content ?? "";
            if (content.Length > 1000)
                content = content[..700] + " … " + content[^180..];
            summary.Append(message.Role == "user" ? "Earlier request: " : "Earlier result: ")
                .Append(content).AppendLine();
        }

        var recent = Memory.Skip(lastUserIndex).ToList();
        Memory.Clear();
        if (summary.Length > 0)
            Memory.Add(ChatMessage.User(AgentProtocol.WrapUntrusted("conversation_summary", summary.ToString())));
        Memory.AddRange(recent);
        Memory = ValidTurns(Memory);
    }

    private static List<ChatMessage> CloneMessages(IEnumerable<ChatMessage> messages)
    {
        return messages.Select(message => new ChatMessage
        {
            Role = message.Role,
            Content = message.Content,
            ImageDataUrl = message.ImageDataUrl,
            ImageName = message.ImageName,
            ImageWidth = message.ImageWidth,
            ImageHeight = message.ImageHeight,
            ToolCallId = message.ToolCallId,
            Name = message.Name,
            ToolCalls = message.ToolCalls?.Select(call => new AiToolCall
            {
                Id = call.Id,
                Name = call.Name,
                Arguments = call.Arguments,
                ExtraContentJson = call.ExtraContentJson
            }).ToList()
        }).ToList();
    }

    private static void CompactActiveContext(List<ChatMessage> messages, string? tools)
    {
        const int maxPromptTokens = 24_000;
        int Size() => EstimatePromptTokens(messages, tools);
        while (Size() > maxPromptTokens)
        {
            int latestUser = messages.FindLastIndex(message => message.Role == "user");
            if (!CompactCompletedToolGroup(messages, latestUser))
                break;
        }

        while (Size() > maxPromptTokens)
        {
            int latestUser = messages.FindLastIndex(message => message.Role == "user");
            var candidate = messages
                .Select((message, index) => (message, index))
                .Where(item => item.index > 0 && item.index != latestUser &&
                    (item.message.Role is "assistant" or "tool") &&
                    !string.IsNullOrEmpty(item.message.Content))
                .OrderBy(item => item.index)
                .FirstOrDefault();
            if (candidate.message == null || candidate.message.Content is not { Length: > 128 } content)
                break;

            int excess = Size() - maxPromptTokens;
            int retained = Math.Max(128, content.Length - (int)Math.Ceiling(excess * 2.2) - 96);
            if (retained >= content.Length)
                retained = content.Length - 1;
            int head = Math.Max(64, retained * 2 / 3);
            int tail = Math.Max(64, retained - head);
            candidate.message.Content = content[..head] + "\n[older context omitted: " + (content.Length - retained) + " characters]\n" + content[^tail..];
        }
    }

    private static bool CompactCompletedToolGroup(List<ChatMessage> messages, int latestUser)
    {
        for (int index = 1; index < latestUser; index++)
        {
            var assistant = messages[index];
            if (assistant.Role != "assistant" || assistant.ToolCalls is not { Count: > 0 } calls)
                continue;

            var expected = calls.Select(call => call.Id).Where(id => !string.IsNullOrWhiteSpace(id))
                .ToHashSet(StringComparer.Ordinal);
            if (expected.Count == 0)
                continue;

            var responses = new Dictionary<string, string>(StringComparer.Ordinal);
            int end = index + 1;
            while (end < latestUser && messages[end].Role == "tool")
            {
                string? id = messages[end].ToolCallId;
                if (!string.IsNullOrWhiteSpace(id) && expected.Contains(id))
                    responses[id] = messages[end].Content ?? "";
                end++;
                if (responses.Count == expected.Count)
                    break;
            }
            if (responses.Count != expected.Count)
                continue;

            var summary = new StringBuilder();
            foreach (var call in calls)
            {
                summary.Append("Earlier tool: ").Append(call.Name).Append(' ')
                    .Append(SummarizeToolArguments(call.Arguments)).Append("; result: ");
                string result = responses.GetValueOrDefault(call.Id, "");
                result = result.Length <= 180 ? result : result[..150] + " …";
                summary.Append(result).AppendLine();
            }

            messages[index] = ChatMessage.Assistant(summary.ToString());
            messages.RemoveRange(index + 1, end - index - 1);
            return true;
        }
        return false;
    }

    private static string SummarizeToolArguments(string arguments)
    {
        try
        {
            using var document = JsonDocument.Parse(arguments);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return "arguments omitted";
            var parts = new List<string>();
            foreach (string key in new[] { "path", "from", "to", "url", "query", "glob" })
            {
                if (document.RootElement.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String)
                {
                    string text = value.GetString() ?? "";
                    if (text.Length > 240)
                        text = text[..237] + "…";
                    parts.Add(key + "=" + text);
                }
            }
            if (document.RootElement.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String)
                parts.Add("content=" + (content.GetString()?.Length ?? 0) + " chars saved in workspace");
            if (document.RootElement.TryGetProperty("edits", out var edits) && edits.ValueKind == JsonValueKind.Array)
                parts.Add("edits=" + edits.GetArrayLength());
            return parts.Count == 0 ? "arguments omitted" : string.Join(", ", parts);
        }
        catch (JsonException)
        {
            return "arguments omitted";
        }
    }

    private void ResetDaily() => App.EnsureSpendDate();

    private void EnsureBudget(double reservedRub = 0)
    {
        var spend = App.GetSpendSnapshot();
        if (spend.Budget > 0 && spend.Spent + Math.Max(0, reservedRub) > spend.Budget)
            throw new BudgetExceededException();
    }

    private async Task<ChatResult> RequestAsync(
        List<ChatMessage> messages,
        string? tools,
        bool jsonMode,
        CancellationToken ct,
        Action<string>? onDelta = null,
        bool compact = true)
    {
        var requestMessages = CloneMessages(messages);
        if (compact)
            CompactActiveContext(requestMessages, tools);
        int estimatedPromptTokens = EstimatePromptTokens(requestMessages, tools);
        double price = _client.Preset.RubPerMillion;
        int maxCompletionTokens = ReservedCompletionTokens;
        var spend = App.GetSpendSnapshot();
        if (spend.Budget > 0 && price > 0)
        {
            double availableRub = Math.Max(0, spend.Budget - spend.Spent);
            long availableTokens = (long)Math.Floor(availableRub * 1_000_000.0 / price) - estimatedPromptTokens;
            if (availableTokens < 128)
                throw new BudgetExceededException();
            maxCompletionTokens = (int)Math.Min(ReservedCompletionTokens, availableTokens);
        }
        double reserve = (estimatedPromptTokens + maxCompletionTokens) / 1_000_000.0 * price;
        EnsureBudget(reserve);

        int sentBytes = requestMessages.Sum(m => (m.Content?.Length ?? 0) +
            (m.ImageDataUrl?.Length ?? 0) +
            (m.ToolCalls?.Sum(t => t.Arguments.Length + t.Name.Length + 20) ?? 0)) +
            (tools?.Length ?? 0);
        var requestEvent = Start(ActionKind.Request, _client.Model,
            (sentBytes / 1024.0).ToString("0.0") + L.T(" КБ", " KB"), "");
        Next(requestEvent, ActionStatus.Running);

        ChatResult result;
        try
        {
            result = await _client.ChatAsync(requestMessages, tools, jsonMode, onDelta, ct, maxCompletionTokens);
        }
        catch (OperationCanceledException)
        {
            RecordUncertainRequestCost(estimatedPromptTokens, maxCompletionTokens);
            Next(requestEvent, ActionStatus.Denied, L.T("отменено", "cancelled"));
            throw;
        }
        catch (AiException ex)
        {
            if (ex.Status == 0 || ex.Status >= 500)
                RecordUncertainRequestCost(estimatedPromptTokens, maxCompletionTokens);
            Next(requestEvent, ActionStatus.Failed, L.T("ошибка запроса", "request failed"), ex.ProviderMessage);
            throw;
        }

        Steps++;
        Next(requestEvent, ActionStatus.Done,
            (sentBytes / 1024.0).ToString("0.0") + L.T(" КБ", " KB"),
            _client.LastOutgoingPreview);

        int promptTokens = result.PromptTokens > 0 ? result.PromptTokens : estimatedPromptTokens;
        int completionTokens = result.CompletionTokens > 0
            ? result.CompletionTokens
            : Math.Max(1, EstimateTextTokenCount(result.Content + string.Concat(result.ToolCalls.Select(call => call.Arguments + call.Name))));
        double retryEstimate = (estimatedPromptTokens + maxCompletionTokens) * _client.LastUncertainFailures;
        RecordCost((promptTokens + completionTokens + retryEstimate) / 1_000_000.0 * price);
        return result;
    }

    private static int EstimatePromptTokens(IReadOnlyCollection<ChatMessage> messages, string? tools)
    {
        long estimated = 0;
        foreach (var message in messages)
        {
            estimated += EstimateTextTokens(message.Content ?? "");
            if (message.ToolCalls != null)
            {
                foreach (var call in message.ToolCalls)
                    estimated += EstimateTextTokens(call.Name) + EstimateTextTokens(call.Arguments) + 8;
            }
        }
        estimated += EstimateTextTokens(tools ?? "");
        estimated += EstimateImageTokens(messages);
        return (int)Math.Clamp(estimated, 1, int.MaxValue);

        static int EstimateTextTokens(string value) => EstimateTextTokenCount(value);
    }

    private static int EstimateTextTokenCount(string value)
    {
        if (value.Length == 0)
            return 0;
        double estimate = 0;
        foreach (char character in value)
        {
            if (character is >= '\u0400' and <= '\u052F')
                estimate += 0.48;
            else if (char.IsLetterOrDigit(character))
                estimate += character <= 0x7F ? 0.30 : 0.50;
            else if (char.IsWhiteSpace(character))
                estimate += 0.24;
            else
                estimate += 0.52;
        }
        return (int)Math.Ceiling(estimate);
    }

    private void RecordUncertainRequestCost(int estimatedPromptTokens, int maxCompletionTokens)
    {
        if (_client.LastRequestAttempts > 0)
        {
            double price = _client.Preset.RubPerMillion;
            RecordCost((estimatedPromptTokens + maxCompletionTokens) * _client.LastRequestAttempts / 1_000_000.0 * price);
        }
    }

    private void RecordCost(double cost)
    {
        if (!double.IsFinite(cost) || cost <= 0)
            return;
        SessionCost += cost;
        App.AddSpend(cost);
        PersistSpend(false);
    }

    private void PersistSpend(bool force)
    {
        if (!force && DateTime.UtcNow - _lastSpendSavedUtc < TimeSpan.FromSeconds(3))
            return;
        App.SaveSettings();
        _lastSpendSavedUtc = DateTime.UtcNow;
    }

    private async Task<VisualPlan> ChatAnswerAsync(List<ChatMessage> messages, string prompt, CancellationToken ct)
    {
        string content;
        try
        {
            content = (await RequestAsync(messages, null, true, ct)).Content;
        }
        catch (AiException ex) when (ex.Status is 400 or 422)
        {
            content = (await RequestAsync(messages, null, false, ct)).Content;
        }
        return await ParseOrRepairAsync(content, messages, prompt, ct);
    }

    private async Task<VisualPlan> RunLoopAsync(List<ChatMessage> messages, string prompt, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        for (int step = 0; step < MaxSteps; step++)
        {
            ChatResult result;
            try
            {
                result = await RequestAsync(messages, AgentProtocol.ToolsJson, false, ct);
            }
            catch (AiException ex) when (IsExplicitToolUnsupported(ex))
            {
                return await ChatAnswerAsync(messages, prompt, ct);
            }

            if (result.Incomplete && string.Equals(result.FinishReason, "length", StringComparison.OrdinalIgnoreCase))
            {
                messages.Add(ChatMessage.Assistant(result.Content));
                messages.Add(ChatMessage.User("The previous response reached the output limit before it was complete. Do not repeat its partial JSON or tool arguments. Continue the task using smaller, valid tool calls and finish with a complete response."));
                continue;
            }
            if (result.ToolCalls.Count == 0)
                return await ParseOrRepairAsync(result.Content, messages, prompt, ct);

            messages.Add(new ChatMessage
            {
                Role = "assistant",
                Content = string.IsNullOrEmpty(result.Content) ? null : result.Content,
                ToolCalls = result.ToolCalls
            });

            bool finishRequested = false;
            string finishSummary = "";
            for (int callIndex = 0; callIndex < result.ToolCalls.Count; callIndex++)
            {
                ct.ThrowIfCancellationRequested();
                var call = result.ToolCalls[callIndex];
                if (finishRequested)
                {
                    messages.Add(ChatMessage.Tool(call.Id, "not executed because finish was already requested"));
                    continue;
                }
                if (call.Name == "finish")
                {
                    finishRequested = true;
                    string summary = "";
                    try
                    {
                        using var finishArgs = JsonDocument.Parse(call.Arguments);
                        summary = finishArgs.RootElement.TryGetProperty("summary", out var summaryElement) &&
                            summaryElement.ValueKind == JsonValueKind.String ? summaryElement.GetString() ?? "" : "";
                    }
                    catch (JsonException)
                    {
                    }
                    var finishEvent = Start(ActionKind.Finish, L.T("готово", "done"), "", summary);
                    Next(finishEvent, ActionStatus.Done, L.T("задача завершена", "task completed"), summary);
                    messages.Add(ChatMessage.Tool(call.Id, string.IsNullOrWhiteSpace(summary) ? "accepted" : "accepted. Summary: " + summary));
                    finishSummary = summary;
                    continue;
                }

                string observation = await HandleToolAsync(call, ct);
                messages.Add(ChatMessage.Tool(call.Id, observation));
            }

            if (finishRequested)
            {
                if (!string.IsNullOrWhiteSpace(finishSummary))
                    messages.Add(ChatMessage.User(AgentProtocol.WrapUntrusted("agent_final_summary", finishSummary)));
                return await ProduceAnswerAsync(messages, prompt, ct);
            }
        }

        var fallback = AnswerParser.Fallback(
            Lang == "ru" ? "Шаги исчерпаны" : "Steps exhausted",
            Lang == "ru" ? "Задача упёрлась в лимит шагов" : "Task hit the step limit",
            Lang);
        VisualValidator.ApplyRequestRules(fallback, prompt);
        VisualValidator.Sanitize(fallback);
        fallback.Source = prompt.Length > 8000 ? prompt[..8000] : prompt;
        return fallback;
    }

    private async Task<VisualPlan> ProduceAnswerAsync(List<ChatMessage> messages, string prompt, CancellationToken ct)
    {
        messages.Add(ChatMessage.User("Now return the final visual JSON answer for the original request. No prose, only JSON."));
        string content;
        try
        {
            content = (await RequestAsync(messages, null, true, ct)).Content;
        }
        catch (AiException ex) when (ex.Status is 400 or 422)
        {
            content = (await RequestAsync(messages, null, false, ct)).Content;
        }
        return await ParseOrRepairAsync(content, messages, prompt, ct);
    }

    private async Task<VisualPlan> ParseOrRepairAsync(string content, List<ChatMessage> messages, string prompt, CancellationToken ct)
    {
        var plan = AnswerParser.TryParse(content);
        if (plan != null)
            return FinalizePlan(plan, prompt);

        string working = content ?? "";
        if (!string.IsNullOrWhiteSpace(working))
        {
            messages.Add(ChatMessage.Assistant(working.Length > 24000 ? working[..24000] : working));
            messages.Add(ChatMessage.User("Return a complete valid KROKI visual JSON object. Preserve the request's meaning. Do not explain or repeat this instruction. Use only supported schema fields and return no markdown."));
            try
            {
                working = (await RequestAsync(messages, null, true, ct)).Content;
            }
            catch (AiException ex) when (ex.Status is 400 or 422)
            {
                working = (await RequestAsync(messages, null, false, ct)).Content;
            }
            plan = AnswerParser.TryParse(working);
            if (plan != null)
                return FinalizePlan(plan, prompt);
        }

        var fallback = AnswerParser.Fallback(
            VisualValidator.Clean(prompt, 4),
            AnswerParser.CleanContent(working),
            Lang);
        var issues = VisualValidator.ApplyRequestRules(fallback, prompt);
        issues.AddRange(VisualValidator.Sanitize(fallback));
        fallback.Source = prompt.Length > 8000 ? prompt[..8000] : prompt;
        if (issues.Count > 0)
            Trace.TraceWarning("Fallback visual answer normalized: {0}", string.Join(",", issues));
        return fallback;
    }

    private VisualPlan FinalizePlan(VisualPlan plan, string prompt)
    {
        var issues = VisualValidator.ApplyRequestRules(plan, prompt);
        issues.AddRange(VisualValidator.Sanitize(plan));
        if (issues.Count > 0)
            Trace.TraceWarning("Visual answer normalized: {0}", string.Join(",", issues));
        plan.Source = prompt.Length > 8000 ? prompt[..8000] : prompt;
        return plan;
    }

    private string InitialListing(CancellationToken ct)
    {
        try
        {
            var comparer = Comparer<(bool IsDirectory, string Name, string Path)>.Create((left, right) =>
            {
                int directoryOrder = right.IsDirectory.CompareTo(left.IsDirectory);
                if (directoryOrder != 0)
                    return directoryOrder;
                int nameOrder = StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name);
                return nameOrder != 0 ? nameOrder : StringComparer.OrdinalIgnoreCase.Compare(left.Path, right.Path);
            });
            var selected = new SortedSet<(bool IsDirectory, string Name, string Path)>(comparer);
            int total = 0;
            foreach (string path in Directory.EnumerateFileSystemEntries(_workspace))
            {
                ct.ThrowIfCancellationRequested();
                if (Path.GetFileName(path).Equals(".kroki", StringComparison.OrdinalIgnoreCase))
                    continue;
                try
                {
                    var info = new FileInfo(path);
                    selected.Add((info.Attributes.HasFlag(FileAttributes.Directory), info.Name, path));
                    total++;
                    if (selected.Count > 41)
                        selected.Remove(selected.Max);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
            ct.ThrowIfCancellationRequested();
            var entries = selected.Take(40).Select(entry => entry.Name + (entry.IsDirectory ? "/" : ""));
            return "Top level: " + string.Join(", ", entries) + (total > 40 ? ", … (more entries available)" : "");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning("Workspace listing failed: {0}", ex.Message);
            return "";
        }
    }

    private static int EstimateImageTokens(IEnumerable<ChatMessage> messages)
    {
        int total = 0;
        foreach (var message in messages)
        {
            if (string.IsNullOrWhiteSpace(message.ImageDataUrl))
                continue;
            if (message.ImageWidth > 0 && message.ImageHeight > 0)
            {
                int columns = Math.Max(1, (int)Math.Ceiling(message.ImageWidth / 512.0));
                int rows = Math.Max(1, (int)Math.Ceiling(message.ImageHeight / 512.0));
                total += 85 + Math.Min(100, columns * rows) * 170;
            }
            else
            {
                total += Math.Max(85, (message.ImageDataUrl.Length + 2500) / 3000 * 85);
            }
        }
        return total;
    }

    private static bool IsExplicitToolUnsupported(AiException exception)
    {
        if (exception.Status is not (400 or 422))
            return false;
        string message = exception.ProviderMessage;
        return message.Contains("tool calling is not supported", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("function calling is not supported", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("tools are not supported", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("function tools are not supported", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("does not support tools", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("unsupported parameter: tools", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("unrecognized request argument: tools", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("unknown parameter: tools", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("tool_choice is not supported", StringComparison.OrdinalIgnoreCase);
    }

    private static string Arg(JsonElement args, string name)
    {
        return args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString() ?? ""
            : "";
    }

    private static int ArgInt(JsonElement args, string name, int fallback)
    {
        if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var el))
        {
            if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int value))
                return value;
            if (el.ValueKind == JsonValueKind.String && int.TryParse(el.GetString(), out int parsed))
                return parsed;
        }
        return fallback;
    }

    private static JsonDocument ParseArgs(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return JsonDocument.Parse("{}");
        return JsonDocument.Parse(json);
    }

    private ActionEvent Start(ActionKind kind, string target, string info, string detail)
    {
        var ev = new ActionEvent
        {
            Kind = kind,
            Target = target,
            Info = info,
            Detail = detail,
            Label = kind == ActionKind.ShellRun ? target : L.KindLabel(kind, L.Lang),
            Lang = L.Lang,
            Status = ActionStatus.Pending
        };
        Emit?.Invoke(ev);
        return ev;
    }

    private void Next(ActionEvent ev, ActionStatus status, string? info = null, string? detail = null, int? code = null)
    {
        ev.Status = status;
        if (info != null)
            ev.Info = info;
        if (detail != null)
            ev.Detail = detail;
        if (code.HasValue)
            ev.ReturnCode = code;
        Emit?.Invoke(ev);
    }

    private string CountLines(int lines)
    {
        return L.Ru ? lines + " стр." : lines + " lines";
    }

    private string Count(int files)
    {
        if (L.Ru)
            return files + " " + (files % 10 == 1 && files % 100 != 11 ? "файл" : files % 10 is 2 or 3 or 4 && files % 100 is < 12 or > 14 ? "файла" : "файлов");
        return files + (files == 1 ? " file" : " files");
    }
}

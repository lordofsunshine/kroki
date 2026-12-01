using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Kroki.Ai;

public sealed class AiException : Exception
{
    public int Status { get; }
    public string ProviderMessage { get; }
    public TimeSpan? RetryAfter { get; }

    public AiException(int status, string providerMessage, TimeSpan? retryAfter = null) : base(providerMessage)
    {
        Status = status;
        ProviderMessage = providerMessage;
        RetryAfter = retryAfter;
    }
}

public sealed class AiToolCall
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Arguments { get; set; } = "";
    public string? ExtraContentJson { get; set; }
    [JsonIgnore]
    public StringBuilder? ArgumentBuffer { get; set; }
}

public sealed class ChatMessage
{
    public string Role { get; set; } = "user";
    public string? Content { get; set; }
    public string? ImageDataUrl { get; set; }
    public string? ImageName { get; set; }
    public int ImageWidth { get; set; }
    public int ImageHeight { get; set; }
    public List<AiToolCall>? ToolCalls { get; set; }
    public string? ToolCallId { get; set; }
    public string? Name { get; set; }

    public static ChatMessage System(string text) => new() { Role = "system", Content = text };
    public static ChatMessage User(string text) => new() { Role = "user", Content = text };
    public static ChatMessage Assistant(string text) => new() { Role = "assistant", Content = text };
    public static ChatMessage UserWithImage(string text, string dataUrl, string imageName, int width = 0, int height = 0) => new()
    {
        Role = "user",
        Content = text,
        ImageDataUrl = dataUrl,
        ImageName = imageName,
        ImageWidth = width,
        ImageHeight = height
    };
    public static ChatMessage Tool(string callId, string content) => new() { Role = "tool", ToolCallId = callId, Content = content };
}

public sealed class ChatResult
{
    public string Content { get; set; } = "";
    public List<AiToolCall> ToolCalls { get; set; } = new();
    public string FinishReason { get; set; } = "";
    public bool Incomplete { get; set; }
    public int PromptTokens { get; set; }
    public int CompletionTokens { get; set; }
}

internal sealed class MsgDto
{
    [JsonPropertyName("role")] public string Role { get; set; } = "user";
    [JsonPropertyName("content")] public object? Content { get; set; }
    [JsonPropertyName("tool_calls")] public List<ToolCallDto>? ToolCalls { get; set; }
    [JsonPropertyName("tool_call_id")] public string? ToolCallId { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
}

internal sealed class ToolCallDto
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("type")] public string Type { get; set; } = "function";
    [JsonPropertyName("function")] public FunctionDto Function { get; set; } = new();
    [JsonPropertyName("extra_content")] public JsonElement? ExtraContent { get; set; }
}

internal sealed class FunctionDto
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("arguments")] public string Arguments { get; set; } = "{}";
}

public sealed class OpenAiClient : IDisposable
{
    private readonly HttpClient _http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public ProviderPreset Preset { get; private set; } = ProviderPreset.Get("gemini");
    public string BaseUrl { get; private set; } = "";
    public string Model { get; private set; } = "";
    public string FallbackModel { get; private set; } = "";
    private string _apiKey = "";
    public string LastOutgoingPreview { get; private set; } = "";
    public int LastRequestAttempts { get; private set; }
    public int LastUncertainFailures { get; private set; }

    public void Apply(string providerId, string baseUrl, string model, string apiKey)
    {
        var normalizedBaseUrl = (baseUrl ?? "").Trim().TrimEnd('/');
        if (normalizedBaseUrl.Length > 0)
        {
            if (!Uri.TryCreate(normalizedBaseUrl, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) ||
                !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
                throw new ArgumentException("The API endpoint must be an absolute HTTP or HTTPS URL without credentials, query or fragment.", nameof(baseUrl));

            string endpointHost = uri.IdnHost.Trim('[', ']').TrimEnd('.');
            bool loopback = uri.IsLoopback ||
                            endpointHost.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                            IPAddress.TryParse(endpointHost, out var address) && IPAddress.IsLoopback(address);
            if (uri.Scheme == Uri.UriSchemeHttp && !loopback)
                throw new ArgumentException("Remote API endpoints must use HTTPS. HTTP is allowed only for a local service.", nameof(baseUrl));
        }

        Preset = ProviderPreset.Get(providerId);
        BaseUrl = normalizedBaseUrl;
        Model = (model ?? "").Trim();
        FallbackModel = Preset.FallbackModel;
        _apiKey = apiKey ?? "";
    }

    private string Endpoint(string suffix)
    {
        return BaseUrl.TrimEnd('/') + "/" + suffix;
    }

    public async Task<List<string>> GetModelsAsync(CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint("models"));
        AddHeaders(request);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        var body = await ReadLimitedTextAsync(response.Content, 2_000_000, timeout.Token);
        if (!response.IsSuccessStatusCode)
            throw new AiException((int)response.StatusCode, ExtractError(body));
        var models = new List<string>();
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in data.EnumerateArray())
                {
                    if (item.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String)
                        models.Add(id.GetString()!);
                }
            }
            else if (doc.RootElement.TryGetProperty("models", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in arr.EnumerateArray())
                {
                    if (item.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String)
                        models.Add(id.GetString()!);
                    else if (item.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String)
                        models.Add(name.GetString()!.Replace("models/", ""));
                }
            }
        }
        catch (JsonException ex)
        {
            System.Diagnostics.Trace.TraceWarning("Model list response was not valid JSON: {0}", ex.Message);
        }
        return models.Where(m => !m.Contains("embedding", StringComparison.OrdinalIgnoreCase)).Distinct().OrderBy(m => m).ToList();
    }

    public async Task<bool> ProbeToolsAsync(CancellationToken ct)
    {
        const string probeTools = "[{\"type\":\"function\",\"function\":{\"name\":\"ping\",\"description\":\"Capability probe\",\"parameters\":{\"type\":\"object\",\"properties\":{},\"required\":[]}}}]";
        try
        {
            await ChatAsync(new List<ChatMessage>
            {
                ChatMessage.System("Respond briefly. Call ping if function tools are available."),
                ChatMessage.User("Check tool support.")
            }, probeTools, false, null, ct, 128);
            return true;
        }
        catch (AiException ex) when (IsExplicitToolUnsupported(ex))
        {
            return false;
        }
    }

    private static bool Mentions(string text, string word)
    {
        return text.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static bool IsExplicitToolUnsupported(AiException exception)
    {
        if (exception.Status is not (400 or 422))
            return false;
        string message = exception.ProviderMessage;
        return Mentions(message, "tool calling is not supported") ||
               Mentions(message, "function calling is not supported") ||
               Mentions(message, "tools are not supported") ||
               Mentions(message, "function tools are not supported") ||
               Mentions(message, "does not support tools") ||
               Mentions(message, "unsupported parameter: tools") ||
               Mentions(message, "unrecognized request argument: tools") ||
               Mentions(message, "unknown parameter: tools") ||
               Mentions(message, "tool_choice is not supported");
    }

    private void AddHeaders(HttpRequestMessage request)
    {
        if (Preset.NeedsKey && !string.IsNullOrWhiteSpace(_apiKey))
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _apiKey);
        if (Preset.Id == "openrouter")
        {
            request.Headers.TryAddWithoutValidation("HTTP-Referer", "https://kroki.local");
            request.Headers.TryAddWithoutValidation("X-Title", "KROKI");
        }
        request.Headers.TryAddWithoutValidation("Accept", "text/event-stream, application/json");
    }

    public async Task<ChatResult> ChatAsync(
        IReadOnlyList<ChatMessage> messages,
        string? toolsJson,
        bool jsonMode,
        Action<string>? onDelta,
        CancellationToken ct,
        int maxCompletionTokens = 8192)
    {
        var body = BuildBody(messages, toolsJson, jsonMode, true);
        SetCompletionLimit(body, maxCompletionTokens);
        LastOutgoingPreview = BuildPreview(messages, toolsJson);
        int attempts = 0;
        int incompleteAttempts = 0;
        bool fallbackUsed = false;
        bool tokenParameterFallbackUsed = false;
        bool usageOption = true;
        LastRequestAttempts = 0;
        LastUncertainFailures = 0;
        while (true)
        {
            try
            {
                LastRequestAttempts++;
                var result = await SendStreamingAsync(body, onDelta, ct);
                if (result.Incomplete && !string.Equals(result.FinishReason, "length", StringComparison.OrdinalIgnoreCase) &&
                    incompleteAttempts < 1 && onDelta == null && !ct.IsCancellationRequested)
                {
                    incompleteAttempts++;
                    LastUncertainFailures++;
                    await Task.Delay(400, ct);
                    continue;
                }
                return result;
            }
            catch (AiException ex) when (!tokenParameterFallbackUsed && IsTokenLimitParameterError(ex) && !ct.IsCancellationRequested)
            {
                object? value = body.TryGetValue("max_tokens", out var legacyValue) ? legacyValue :
                    body.TryGetValue("max_completion_tokens", out var modernValue) ? modernValue : null;
                if (value == null)
                    throw;
                body.Remove("max_tokens");
                body.Remove("max_completion_tokens");
                body[Model.StartsWith("gpt-5", StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(Model, @"^(o[1-9](?:-|$))", RegexOptions.IgnoreCase)
                    ? "max_tokens" : "max_completion_tokens"] = value;
                tokenParameterFallbackUsed = true;
            }
            catch (AiException ex) when (usageOption && (ex.Status is 400 or 422) &&
                                         (Mentions(ex.ProviderMessage, "stream_options") || Mentions(ex.ProviderMessage, "include_usage")) &&
                                         !ct.IsCancellationRequested)
            {
                body.Remove("stream_options");
                usageOption = false;
            }
            catch (AiException ex) when (IsRetryable(ex.Status) && attempts < RetryLimit(ex.Status) && !ct.IsCancellationRequested)
            {
                attempts++;
                if (ex.Status is 0 or 408 or >= 500 or 429)
                    LastUncertainFailures++;
                double backoff = ex.Status == 429 ? 2000 * Math.Pow(2, attempts - 1) : 700 * attempts;
                var delay = ex.RetryAfter ?? TimeSpan.FromMilliseconds(backoff);
                await Task.Delay(TimeSpan.FromMilliseconds(Math.Clamp(delay.TotalMilliseconds, 250, 60000)), ct);
            }
            catch (AiException ex) when (ex.Status == 503 && !fallbackUsed &&
                                         !string.IsNullOrWhiteSpace(FallbackModel) &&
                                         body["model"] as string == Model && !ct.IsCancellationRequested)
            {
                fallbackUsed = true;
                attempts = 0;
                body["model"] = FallbackModel;
                LastUncertainFailures++;
            }
        }
    }

    public async Task<ChatResult> ChatNonStreamingAsync(
        IReadOnlyList<ChatMessage> messages,
        string? toolsJson,
        bool jsonMode,
        CancellationToken ct)
    {
        var body = BuildBody(messages, toolsJson, jsonMode, false);
        LastOutgoingPreview = BuildPreview(messages, toolsJson);
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint("chat/completions"));
        AddHeaders(request);
        request.Content = new StringContent(JsonSerializer.Serialize(body, JsonOptions), Encoding.UTF8, "application/json");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new AiException(408, "timeout");
        }
        catch (HttpRequestException ex)
        {
            throw new AiException(0, ex.Message);
        }

        using (response)
        {
            var text = await ReadLimitedTextAsync(response.Content, 2_000_000, timeout.Token);
            if (!response.IsSuccessStatusCode)
                throw new AiException((int)response.StatusCode, ExtractError(text));
            return ParseFullResponse(text);
        }
    }

    private void SetCompletionLimit(Dictionary<string, object?> body, int tokens)
    {
        int limit = Math.Clamp(tokens, 128, 8192);
        bool modernParameter = Model.StartsWith("gpt-5", StringComparison.OrdinalIgnoreCase) ||
            Regex.IsMatch(Model, @"^(o[1-9](?:-|$))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        body[modernParameter ? "max_completion_tokens" : "max_tokens"] = limit;
    }

    private static bool IsTokenLimitParameterError(AiException exception)
    {
        if (exception.Status is not (400 or 422))
            return false;
        string message = exception.ProviderMessage;
        return Mentions(message, "max_tokens") || Mentions(message, "max_completion_tokens");
    }

    private Dictionary<string, object?> BuildBody(
        IReadOnlyList<ChatMessage> messages,
        string? toolsJson,
        bool jsonMode,
        bool stream)
    {
        var dtos = messages.Select(m => new MsgDto
        {
            Role = m.Role,
            Content = string.IsNullOrWhiteSpace(m.ImageDataUrl)
                ? m.Content
                : new object[]
                {
                    new { type = "text", text = m.Content ?? "" },
                    new { type = "image_url", image_url = new { url = m.ImageDataUrl, detail = "high" } }
                },
            ToolCallId = m.ToolCallId,
            Name = m.Name,
            ToolCalls = m.ToolCalls?.Select(t => new ToolCallDto
            {
                Id = t.Id,
                Function = new FunctionDto { Name = t.Name, Arguments = string.IsNullOrWhiteSpace(t.Arguments) ? "{}" : t.Arguments },
                ExtraContent = ParseExtra(t.ExtraContentJson)
            }).ToList()
        }).ToList();

        var body = new Dictionary<string, object?>
        {
            ["model"] = Model,
            ["messages"] = dtos,
            ["stream"] = stream
        };
        if (stream)
            body["stream_options"] = new Dictionary<string, object?> { ["include_usage"] = true };
        if (!string.IsNullOrWhiteSpace(toolsJson))
        {
            try
            {
                body["tools"] = JsonSerializer.Deserialize<JsonElement>(toolsJson);
            }
            catch (JsonException ex)
            {
                throw new InvalidOperationException("The tool schema is invalid JSON.", ex);
            }
        }
        if (jsonMode)
            body["response_format"] = new Dictionary<string, object?> { ["type"] = "json_object" };
        return body;
    }

    private static JsonElement? ParseExtra(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool IsRetryable(int status)
    {
        return status is 0 or 408 or 429 or 500 or 502 or 503 or 504;
    }

    private static int RetryLimit(int status)
    {
        return status == 429 ? 4 : status == 503 ? 3 : 2;
    }

    private async Task<ChatResult> SendStreamingAsync(
        Dictionary<string, object?> body,
        Action<string>? onDelta,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint("chat/completions"));
        AddHeaders(request);
        request.Content = new StringContent(JsonSerializer.Serialize(body, JsonOptions), Encoding.UTF8, "application/json");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(120));
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new AiException(408, "timeout");
        }
        catch (HttpRequestException ex)
        {
            throw new AiException(0, ex.Message);
        }

        using (response)
        {
            timeout.CancelAfter(Timeout.InfiniteTimeSpan);
            if (!response.IsSuccessStatusCode)
            {
                using var errorTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                errorTimeout.CancelAfter(TimeSpan.FromSeconds(20));
                var errorBody = await ReadLimitedTextAsync(response.Content, 2_000_000, errorTimeout.Token);
                TimeSpan? retryAfter = response.Headers.RetryAfter?.Delta;
                if (retryAfter == null && response.Headers.RetryAfter?.Date is DateTimeOffset retryDate)
                    retryAfter = retryDate - DateTimeOffset.UtcNow;
                retryAfter ??= ParseRetryDelay(errorBody);
                throw new AiException((int)response.StatusCode, ExtractError(errorBody), retryAfter);
            }

            var result = new ChatResult();
            var calls = new List<AiToolCall>();
            var content = new StringBuilder();
            bool receivedDone = false;
            bool receivedFinishReason = false;

            try
            {
                using var streamLifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
                streamLifetime.CancelAfter(TimeSpan.FromMinutes(10));
                await using var stream = await response.Content.ReadAsStreamAsync(streamLifetime.Token);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                var boundedReader = new BoundedLineReader(reader, 2_000_000);
                while (true)
                {
                    using var idleTimeout = CancellationTokenSource.CreateLinkedTokenSource(streamLifetime.Token);
                    idleTimeout.CancelAfter(TimeSpan.FromSeconds(60));
                    string? line;
                    try
                    {
                        line = await boundedReader.ReadLineAsync(idleTimeout.Token);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        throw new AiException(408, "stream idle timeout");
                    }
                    if (line == null)
                        break;
                    line = line.Trim();
                    if (line.Length == 0 || line.StartsWith(":"))
                        continue;
                    if (!line.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                        continue;
                    var payload = line.Substring(5).Trim();
                    if (payload == "[DONE]")
                    {
                        receivedDone = true;
                        break;
                    }
                    try
                    {
                        using var doc = JsonDocument.Parse(payload);
                        var root = doc.RootElement;
                        if (root.TryGetProperty("error", out var err))
                        {
                            int code = err.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetInt32() : 400;
                            string message = err.TryGetProperty("message", out var m) ? m.GetString() ?? "error" : "error";
                            throw new AiException(code, message);
                        }

                        if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
                        {
                            result.PromptTokens = ReadInt(usage, "prompt_tokens");
                            result.CompletionTokens = ReadInt(usage, "completion_tokens");
                        }

                        if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
                            continue;
                        var choice = choices[0];
                        if (choice.TryGetProperty("finish_reason", out var fr) && fr.ValueKind == JsonValueKind.String)
                        {
                            result.FinishReason = fr.GetString() ?? "";
                            receivedFinishReason = result.FinishReason.Length > 0;
                        }

                        if (!choice.TryGetProperty("delta", out var delta) && !choice.TryGetProperty("message", out delta))
                            continue;

                        if (delta.TryGetProperty("content", out var contentEl))
                        {
                            var text = ReadContent(contentEl);
                            if (text.Length > 0)
                            {
                                if (content.Length + text.Length > 2_000_000)
                                    throw new AiException(413, "model response is too large");
                                content.Append(text);
                                onDelta?.Invoke(text);
                            }
                        }

                        if (delta.TryGetProperty("tool_calls", out var toolCalls) && toolCalls.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var tc in toolCalls.EnumerateArray())
                                AccumulateToolCall(calls, tc);
                        }
                    }
                    catch (JsonException ex)
                    {
                        System.Diagnostics.Trace.TraceWarning("Invalid streaming event was ignored: {0}", ex.Message);
                    }
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new AiException(408, "timeout");
            }
            catch (IOException ex)
            {
                throw new AiException(0, "stream disconnected before completion: " + ex.Message);
            }
            catch (HttpRequestException ex)
            {
                throw new AiException(0, "stream disconnected before completion: " + ex.Message);
            }

            if (string.Equals(result.FinishReason, "length", StringComparison.OrdinalIgnoreCase))
                result.Incomplete = true;
            else if (!receivedDone && !receivedFinishReason)
            {
                if (content.Length == 0 && calls.Count == 0)
                    throw new AiException(0, "stream ended without a completion marker");
                result.Incomplete = true;
            }

            result.Content = content.ToString();
            foreach (var call in calls)
            {
                call.Id = string.IsNullOrWhiteSpace(call.Id) ? "call_" + Guid.NewGuid().ToString("N")[..10] : call.Id;
                if (call.ArgumentBuffer != null)
                {
                    call.Arguments = call.ArgumentBuffer.ToString();
                    call.ArgumentBuffer = null;
                }
                call.Arguments = string.IsNullOrWhiteSpace(call.Arguments) ? "{}" : call.Arguments;
            }
            result.ToolCalls = calls;
            return result;
        }
    }

    private sealed class BoundedLineReader
    {
        private readonly StreamReader _reader;
        private readonly int _maxLength;
        private readonly char[] _buffer = new char[8192];
        private int _start;
        private int _end;

        public BoundedLineReader(StreamReader reader, int maxLength)
        {
            _reader = reader;
            _maxLength = maxLength;
        }

        public async Task<string?> ReadLineAsync(CancellationToken ct)
        {
            StringBuilder? line = null;
            while (true)
            {
                if (_start >= _end)
                {
                    int read = await _reader.ReadAsync(_buffer.AsMemory(), ct);
                    if (read == 0)
                    {
                        if (line == null || line.Length == 0)
                            return null;
                        return line.ToString().TrimEnd('\r');
                    }
                    _start = 0;
                    _end = read;
                }

                int newline = Array.IndexOf(_buffer, '\n', _start, _end - _start);
                int stop = newline >= 0 ? newline : _end;
                int count = stop - _start;
                if ((line?.Length ?? 0) + count > _maxLength)
                    throw new AiException(413, "stream event is too large");
                if (count > 0)
                {
                    line ??= new StringBuilder(Math.Min(_maxLength, 8192));
                    line.Append(_buffer, _start, count);
                }

                _start = newline >= 0 ? newline + 1 : _end;
                if (newline >= 0)
                    return line?.ToString().TrimEnd('\r') ?? "";
            }
        }
    }

    private static async Task<string> ReadLimitedTextAsync(HttpContent content, int maxBytes, CancellationToken ct)
    {
        if (content.Headers.ContentLength is long length && length > maxBytes)
            throw new AiException(413, "provider response is too large");

        await using var input = await content.ReadAsStreamAsync(ct);
        using var output = new MemoryStream(Math.Min(maxBytes, 65536));
        var buffer = new byte[32768];
        int total = 0;
        while (true)
        {
            int read = await input.ReadAsync(buffer.AsMemory(), ct);
            if (read == 0)
                break;
            total += read;
            if (total > maxBytes)
                throw new AiException(413, "provider response is too large");
            output.Write(buffer, 0, read);
        }

        return Encoding.UTF8.GetString(output.GetBuffer(), 0, (int)output.Length);
    }

    private static int ReadInt(JsonElement obj, string name)
    {
        return obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
    }

    private static void AccumulateToolCall(List<AiToolCall> calls, JsonElement tc)
    {
        string id = tc.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? idEl.GetString() ?? "" : "";
        int index = tc.TryGetProperty("index", out var ix) && ix.ValueKind == JsonValueKind.Number ? ix.GetInt32() : -1;
        if (index >= 32 || index < -1)
            throw new AiException(413, "too many tool calls");

        AiToolCall? target = null;
        if (!string.IsNullOrEmpty(id))
            target = calls.FirstOrDefault(c => c.Id == id);
        if (target == null && index >= 0)
        {
            while (calls.Count <= index)
                calls.Add(new AiToolCall());
            target = calls[index];
        }
        if (target == null)
        {
            if (calls.Count >= 32)
                throw new AiException(413, "too many tool calls");
            target = new AiToolCall();
            calls.Add(target);
        }
        if (!string.IsNullOrEmpty(id))
            target.Id = id;

        if (tc.TryGetProperty("function", out var fn) && fn.ValueKind == JsonValueKind.Object)
        {
            if (fn.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String)
            {
                var name = nameEl.GetString() ?? "";
                if (!string.IsNullOrEmpty(name))
                    target.Name = name;
            }
            if (fn.TryGetProperty("arguments", out var argsEl))
            {
                string fragment = argsEl.ValueKind == JsonValueKind.String
                    ? argsEl.GetString() ?? ""
                    : argsEl.ValueKind == JsonValueKind.Object ? argsEl.GetRawText() : "";
                target.ArgumentBuffer ??= new StringBuilder(target.Arguments);
                if (target.ArgumentBuffer.Length + fragment.Length > 2_000_000)
                    throw new AiException(413, "tool arguments are too large");
                target.ArgumentBuffer.Append(fragment);
            }
        }

        if (tc.TryGetProperty("extra_content", out var extra) && extra.ValueKind == JsonValueKind.Object)
            target.ExtraContentJson = extra.GetRawText();
    }

    private ChatResult ParseFullResponse(string text)
    {
        var result = new ChatResult();
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.TryGetProperty("error", out var err))
            {
                int code = err.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetInt32() : 400;
                string message = err.TryGetProperty("message", out var m) ? m.GetString() ?? "error" : "error";
                throw new AiException(code, message);
            }
            if (root.TryGetProperty("usage", out var usage))
            {
                result.PromptTokens = ReadInt(usage, "prompt_tokens");
                result.CompletionTokens = ReadInt(usage, "completion_tokens");
            }
            if (root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
            {
                var choice = choices[0];
                if (choice.TryGetProperty("finish_reason", out var fr) && fr.ValueKind == JsonValueKind.String)
                {
                    result.FinishReason = fr.GetString() ?? "";
                    result.Incomplete = string.Equals(result.FinishReason, "length", StringComparison.OrdinalIgnoreCase);
                }
                if (choice.TryGetProperty("message", out var message))
                {
                    if (message.TryGetProperty("content", out var contentEl))
                        result.Content = ReadContent(contentEl);
                    if (message.TryGetProperty("tool_calls", out var tcs) && tcs.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var tc in tcs.EnumerateArray())
                        {
                            var call = new AiToolCall
                            {
                                Id = tc.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "",
                                Name = tc.TryGetProperty("function", out var fn) && fn.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
                                Arguments = tc.TryGetProperty("function", out var fn2) && fn2.TryGetProperty("arguments", out var a) ? a.GetString() ?? "{}" : "{}",
                                ExtraContentJson = tc.TryGetProperty("extra_content", out var e) ? e.GetRawText() : null
                            };
                            result.ToolCalls.Add(call);
                        }
                    }
                }
            }
        }
        catch (JsonException ex)
        {
            throw new AiException(400, ex.Message);
        }
        return result;
    }

    private static string ReadContent(JsonElement el)
    {
        if (el.ValueKind == JsonValueKind.String)
            return el.GetString() ?? "";
        if (el.ValueKind == JsonValueKind.Array)
        {
            var sb = new StringBuilder();
            foreach (var part in el.EnumerateArray())
            {
                if (part.ValueKind == JsonValueKind.String)
                    sb.Append(part.GetString());
                else if (part.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
                    sb.Append(t.GetString());
            }
            return sb.ToString();
        }
        return "";
    }

    private static TimeSpan? ParseRetryDelay(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return null;
        foreach (var name in new[] { "retryDelay", "retry_after" })
        {
            int index = body.IndexOf(name, StringComparison.OrdinalIgnoreCase);
            if (index < 0)
                continue;
            int colon = body.IndexOf(':', index);
            if (colon < 0)
                continue;
            string value = body[(colon + 1)..Math.Min(body.Length, colon + 64)].Trim().TrimStart('"');
            int end = value.IndexOfAny(new[] { '"', ',', '}', ']' });
            if (end > 0)
                value = value[..end];
            value = value.Trim();
            bool seconds = value.EndsWith("s", StringComparison.OrdinalIgnoreCase);
            string number = seconds ? value[..^1] : value;
            if (double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) &&
                parsed > 0 && parsed < 3600)
                return TimeSpan.FromSeconds(seconds ? parsed : parsed / 1000.0);
        }
        return null;
    }

    private static string ExtractError(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0)
                root = root[0];
            if (root.TryGetProperty("error", out var err))
            {
                if (err.ValueKind == JsonValueKind.String)
                    return err.GetString() ?? body;
                if (err.TryGetProperty("message", out var message))
                    return message.GetString() ?? body;
            }
            if (root.TryGetProperty("message", out var msg) && msg.ValueKind == JsonValueKind.String)
                return msg.GetString() ?? body;
            return body;
        }
        catch (JsonException)
        {
            return body.Length > 400 ? body[..400] : body;
        }
    }

    private static string BuildPreview(IReadOnlyList<ChatMessage> messages, string? toolsJson)
    {
        var sb = new StringBuilder();
        foreach (var message in messages.TakeLast(12))
        {
            sb.Append('[').Append(message.Role).Append("] ");
            if (!string.IsNullOrEmpty(message.Content))
                sb.AppendLine(message.Content.Length > 1600 ? message.Content[..1600] + "…" : message.Content);
            if (!string.IsNullOrWhiteSpace(message.ImageDataUrl))
                sb.AppendLine("[image attached: " + (string.IsNullOrWhiteSpace(message.ImageName) ? "image" : message.ImageName) + "]");
            if (message.ToolCalls != null)
            {
                foreach (var call in message.ToolCalls)
                    sb.AppendLine("→ " + call.Name + " " + call.Arguments);
            }
            sb.AppendLine();
        }
        if (!string.IsNullOrWhiteSpace(toolsJson))
            sb.AppendLine("[tools] " + toolsJson.Length + " bytes");
        return sb.ToString();
    }

    public void Dispose()
    {
        _http.Dispose();
    }

}

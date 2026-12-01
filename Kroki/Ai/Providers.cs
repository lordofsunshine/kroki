namespace Kroki.Ai;

public sealed class ProviderPreset
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string BaseUrl { get; init; }
    public required string KeyUrl { get; init; }
    public required string DefaultModel { get; init; }
    public string FallbackModel { get; init; } = "";
    public bool NeedsKey { get; init; } = true;
    public double RubPerMillion { get; init; } = 30;

    public static readonly ProviderPreset[] All =
    {
        new()
        {
            Id = "gemini",
            Name = "Gemini",
            BaseUrl = "https://generativelanguage.googleapis.com/v1beta/openai/",
            KeyUrl = "https://aistudio.google.com/apikey",
            DefaultModel = "gemini-3.5-flash",
            FallbackModel = "gemini-3.5-flash-lite",
            RubPerMillion = 15
        },
        new()
        {
            Id = "openrouter",
            Name = "OpenRouter",
            BaseUrl = "https://openrouter.ai/api/v1",
            KeyUrl = "https://openrouter.ai/keys",
            DefaultModel = "google/gemini-3.5-flash",
            RubPerMillion = 60
        },
        new()
        {
            Id = "openai",
            Name = "OpenAI",
            BaseUrl = "https://api.openai.com/v1",
            KeyUrl = "https://platform.openai.com/api-keys",
            DefaultModel = "gpt-4o-mini",
            RubPerMillion = 45
        },
        new()
        {
            Id = "groq",
            Name = "Groq",
            BaseUrl = "https://api.groq.com/openai/v1",
            KeyUrl = "https://console.groq.com/keys",
            DefaultModel = "llama-3.3-70b-versatile",
            RubPerMillion = 20
        },
        new()
        {
            Id = "mistral",
            Name = "Mistral",
            BaseUrl = "https://api.mistral.ai/v1",
            KeyUrl = "https://console.mistral.ai/api-keys",
            DefaultModel = "mistral-small-latest",
            RubPerMillion = 25
        },
        new()
        {
            Id = "ollama",
            Name = "Ollama",
            BaseUrl = "http://localhost:11434/v1",
            KeyUrl = "https://ollama.com/download",
            DefaultModel = "qwen2.5-coder",
            NeedsKey = false,
            RubPerMillion = 0
        },
        new()
        {
            Id = "custom",
            Name = "Custom",
            BaseUrl = "",
            KeyUrl = "",
            DefaultModel = "",
            RubPerMillion = 30
        }
    };

    public static ProviderPreset Get(string id)
    {
        return All.FirstOrDefault(p => p.Id == id) ?? All[^1];
    }
}

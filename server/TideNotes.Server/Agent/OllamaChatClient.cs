using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace TideNotes.Server.Agent;

// Wire types for Ollama's native /api/chat with tools (non-streaming).

public sealed record OllamaMessage(
    [property: JsonPropertyName("role")] string Role,
    [property: JsonPropertyName("content")] string Content,
    [property: JsonPropertyName("tool_calls")] List<OllamaToolCall>? ToolCalls = null,
    [property: JsonPropertyName("tool_name")] string? ToolName = null);

public sealed record OllamaToolCall([property: JsonPropertyName("function")] OllamaFunctionCall Function);

public sealed record OllamaFunctionCall(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("arguments")] JsonElement Arguments);

public sealed record OllamaTool([property: JsonPropertyName("function")] OllamaFunction Function)
{
    [JsonPropertyName("type")] public string Type { get; } = "function";
}

public sealed record OllamaFunction(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("parameters")] JsonElement Parameters);

/// <summary>Calls a local Ollama server. No cloud API is involved: prompts and note text stay on this machine.</summary>
public sealed class OllamaChatClient
{
    private readonly HttpClient _http;
    private readonly AgentOptions _options;

    public OllamaChatClient(HttpClient http, IOptions<AgentOptions> options)
    {
        _options = options.Value;
        _http = http;
        _http.BaseAddress = new Uri(_options.BaseUrl);
    }

    public async Task<OllamaMessage> ChatAsync(IReadOnlyList<OllamaMessage> messages, IReadOnlyList<OllamaTool> tools, CancellationToken ct)
    {
        var body = new
        {
            model = _options.Model,
            messages,
            tools,
            stream = false,
            options = new { temperature = 0.2 },
        };

        using var response = await _http.PostAsJsonAsync("/api/chat", body, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Ollama returned {(int)response.StatusCode}: {text}");

        using var doc = JsonDocument.Parse(text);
        var message = doc.RootElement.GetProperty("message");
        var content = message.TryGetProperty("content", out var c) ? c.GetString() ?? "" : "";
        var calls = new List<OllamaToolCall>();
        if (message.TryGetProperty("tool_calls", out var tc) && tc.ValueKind == JsonValueKind.Array)
        {
            foreach (var call in tc.EnumerateArray())
            {
                var fn = call.GetProperty("function");
                calls.Add(new OllamaToolCall(new OllamaFunctionCall(
                    fn.GetProperty("name").GetString() ?? "",
                    fn.GetProperty("arguments").Clone())));
            }
        }
        return new OllamaMessage("assistant", content, calls.Count > 0 ? calls : null);
    }
}

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using YousefAi.Server.Features.Chat;

namespace YousefAi.Server.Services;

public sealed class AiOptions
{
    public string Provider { get; set; } = "gemini";
    public string GeminiKey { get; set; } = string.Empty;
    public string Model { get; set; } = "gemini-3.5-flash-lite";
    public string BaseUrl { get; set; } = "https://generativelanguage.googleapis.com/v1beta";
    public int TimeoutSeconds { get; set; } = 45;
    public int MaxMessages { get; set; } = 24;
    public int MaxChars { get; set; } = 12000;
}

public interface IAiProvider
{
    string Name { get; }
    Task<ChatResponse> CompleteAsync(ChatRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// Gemini over the public API. The key lives only in configuration on the server, never in the app.
/// </summary>
public sealed class GeminiAiProvider : IAiProvider
{
    private readonly HttpClient _http;
    private readonly AiOptions _options;
    private readonly ILogger<GeminiAiProvider> _logger;

    public GeminiAiProvider(HttpClient http, Microsoft.Extensions.Options.IOptions<AiOptions> options, ILogger<GeminiAiProvider> logger)
    {
        _http = http;
        _options = options.Value;
        _logger = logger;
    }

    public string Name => $"gemini:{_options.Model}";

    public async Task<ChatResponse> CompleteAsync(ChatRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_options.GeminiKey))
            throw new AiProviderException("server_not_configured", "مفتاح المزوّد مش متظبط على السيرفر");

        var contents = new JsonArray();
        foreach (var message in request.Messages.TakeLast(_options.MaxMessages))
        {
            if (string.IsNullOrWhiteSpace(message.Content)) continue;
            var role = message.Role is "assistant" or "model" ? "model" : "user";
            contents.Add(new JsonObject
            {
                ["role"] = role,
                ["parts"] = new JsonArray(new JsonObject { ["text"] = message.Content })
            });
        }

        if (request.FunctionResults is { ValueKind: JsonValueKind.Array } results && results.GetArrayLength() > 0)
        {
            var parts = new JsonArray();
            foreach (var item in results.EnumerateArray())
            {
                var name = item.TryGetProperty("name", out var n) ? n.GetString() : null;
                if (string.IsNullOrWhiteSpace(name)) continue;
                var functionResponse = item.TryGetProperty("response", out var r) ? r : default;
                parts.Add(new JsonObject
                {
                    ["functionResponse"] = new JsonObject
                    {
                        ["name"] = name,
                        ["response"] = JsonNode.Parse(functionResponse.GetRawText())
                    }
                });
            }
            if (parts.Count > 0)
                contents.Add(new JsonObject { ["role"] = "user", ["parts"] = parts });
        }

        var payload = new JsonObject
        {
            ["contents"] = contents,
            ["generationConfig"] = new JsonObject
            {
                ["temperature"] = request.Temperature ?? 0.6,
                ["maxOutputTokens"] = 2048
            }
        };

        if (!string.IsNullOrWhiteSpace(request.System))
            payload["systemInstruction"] = new JsonObject
            {
                ["parts"] = new JsonArray(new JsonObject { ["text"] = request.System })
            };

        if (request.Tools is { ValueKind: JsonValueKind.Array } tools && tools.GetArrayLength() > 0)
            payload["tools"] = new JsonArray(new JsonObject
            {
                ["functionDeclarations"] = JsonNode.Parse(tools.GetRawText())
            });

        var url = $"{_options.BaseUrl.TrimEnd('/')}/models/{_options.Model}:generateContent";
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
        };
        httpRequest.Headers.Add("x-goog-api-key", _options.GeminiKey);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(_options.TimeoutSeconds));

        var stopwatch = Stopwatch.StartNew();
        using var response = await _http.SendAsync(httpRequest, cts.Token);
        var body = await response.Content.ReadAsStringAsync(cts.Token);
        stopwatch.Stop();

        if (!response.IsSuccessStatusCode)
        {
            _logger.LogWarning("Gemini returned {Status} in {Ms}ms", (int)response.StatusCode, stopwatch.ElapsedMilliseconds);
            throw new AiProviderException("gemini_error", Truncate(body, 400));
        }

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        var result = new ChatResponse();

        if (root.TryGetProperty("candidates", out var candidates) && candidates.GetArrayLength() > 0)
        {
            var candidate = candidates[0];
            if (candidate.TryGetProperty("finishReason", out var finish)) result.FinishReason = finish.GetString();
            if (candidate.TryGetProperty("content", out var content) &&
                content.TryGetProperty("parts", out var parts))
            {
                var text = new StringBuilder();
                foreach (var part in parts.EnumerateArray())
                {
                    if (part.TryGetProperty("text", out var t)) text.Append(t.GetString());
                    if (part.TryGetProperty("functionCall", out var call))
                    {
                        var name = call.TryGetProperty("name", out var n) ? n.GetString() ?? string.Empty : string.Empty;
                        var args = call.TryGetProperty("args", out var a) ? a.Clone() : default;
                        result.FunctionCalls.Add(new ToolCallDto { Name = name, Args = args });
                    }
                }
                result.Text = text.ToString().Trim();
            }
        }

        return result;
    }

    private static string Truncate(string value, int length) =>
        value.Length <= length ? value : value[..length];
}

public sealed class AiProviderException : Exception
{
    public string Code { get; }
    public AiProviderException(string code, string message) : base(message) => Code = code;
}

/// <summary>Deterministic provider used by the test suite and by local runs with Ai:Provider=fake.</summary>
public sealed class FakeAiProvider : IAiProvider
{
    public string Name => "fake";
    public Task<ChatResponse> CompleteAsync(ChatRequest request, CancellationToken cancellationToken)
    {
        var last = request.Messages.LastOrDefault()?.Content ?? string.Empty;
        return Task.FromResult(new ChatResponse
        {
            Text = $"رد تجريبي: {last}",
            FinishReason = "STOP"
        });
    }
}

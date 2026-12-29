using System.Text.Json;
using System.Text.Json.Serialization;

namespace YousefAi.Server.Features.Chat;

// The wire contract is fixed by the app that already ships in v1.0. It must stay byte-compatible
// so the phone can switch servers by changing one URL, with no new APK.

public sealed class ChatTurnDto
{
    [JsonPropertyName("role")] public string Role { get; set; } = "user";
    [JsonPropertyName("content")] public string Content { get; set; } = string.Empty;
}

public sealed class FunctionResultDto
{
    [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
    [JsonPropertyName("response")] public JsonElement Response { get; set; }
}

public sealed class ChatRequest
{
    [JsonPropertyName("messages")] public List<ChatTurnDto> Messages { get; set; } = new();
    [JsonPropertyName("system")] public string? System { get; set; }
    [JsonPropertyName("temperature")] public double? Temperature { get; set; }
    [JsonPropertyName("tools")] public JsonElement? Tools { get; set; }
    [JsonPropertyName("functionResults")] public JsonElement? FunctionResults { get; set; }
}

public sealed class ToolCallDto
{
    [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
    [JsonPropertyName("args")] public JsonElement Args { get; set; }
}

public sealed class ChatResponse
{
    [JsonPropertyName("text")] public string Text { get; set; } = string.Empty;
    [JsonPropertyName("functionCalls")] public List<ToolCallDto> FunctionCalls { get; set; } = new();
    [JsonPropertyName("finishReason")] public string? FinishReason { get; set; }
}

public sealed class DeviceRegisterRequest
{
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("platform")] public string? Platform { get; set; }
    [JsonPropertyName("appVersion")] public string? AppVersion { get; set; }
    [JsonPropertyName("publicKey")] public string? PublicKey { get; set; }
}

public sealed class DeviceRegisterResponse
{
    [JsonPropertyName("deviceId")] public Guid DeviceId { get; set; }
    [JsonPropertyName("token")] public string Token { get; set; } = string.Empty;
    [JsonPropertyName("expiresAt")] public DateTime ExpiresAt { get; set; }
    [JsonPropertyName("chatUrl")] public string ChatUrl { get; set; } = "/api/chat";
}

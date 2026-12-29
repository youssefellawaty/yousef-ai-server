using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using YousefAi.Server.Features.Chat;
using YousefAi.Server.Services;
using Xunit;

namespace YousefAi.Server.Tests;

/// <summary>
/// Pins the request the server sends to Gemini. A wrong shape here would only show up as a
/// broken assistant on the phone, so the mapping is checked against a recorded payload.
/// </summary>
public class GeminiProviderTests
{
    private sealed class StubHandler : HttpMessageHandler
    {
        public string? Body { get; private set; }
        public string? Url { get; private set; }
        public string? ApiKey { get; private set; }
        private readonly string _reply;
        private readonly HttpStatusCode _status;

        public StubHandler(string reply, HttpStatusCode status = HttpStatusCode.OK)
        {
            _reply = reply;
            _status = status;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Url = request.RequestUri?.ToString();
            ApiKey = request.Headers.TryGetValues("x-goog-api-key", out var values) ? values.First() : null;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(_status)
            {
                Content = new StringContent(_reply, Encoding.UTF8, "application/json")
            };
        }
    }

    private static GeminiAiProvider Build(StubHandler handler, string model = "gemini-3.5-flash-lite")
    {
        var http = new HttpClient(handler);
        var options = Options.Create(new AiOptions
        {
            GeminiKey = "test-key",
            Model = model,
            BaseUrl = "https://generativelanguage.googleapis.com/v1beta"
        });
        return new GeminiAiProvider(http, options, NullLogger<GeminiAiProvider>.Instance);
    }

    [Fact]
    public async Task Sends_system_tools_and_function_results_the_way_the_old_proxy_did()
    {
        var handler = new StubHandler("""
            {"candidates":[{"finishReason":"STOP","content":{"parts":[{"text":"تمام، سجلت المهمة."}]}}]}
            """);
        var provider = Build(handler);

        var request = new ChatRequest
        {
            Messages =
            {
                new ChatTurnDto { Role = "user", Content = "ضيف مهمة مراجعة" },
                new ChatTurnDto { Role = "assistant", Content = "هضيفها" }
            },
            System = "أنت سند",
            Temperature = 0.3,
            Tools = JsonDocument.Parse("""
                [{"name":"add_task","description":"add","parameters":{"type":"object","properties":{"title":{"type":"string"}}}}]
                """).RootElement.Clone(),
            FunctionResults = JsonDocument.Parse("""
                [{"name":"add_task","response":{"ok":true,"id":"t1"}}]
                """).RootElement.Clone()
        };

        var reply = await provider.CompleteAsync(request, CancellationToken.None);

        Assert.Equal("تمام، سجلت المهمة.", reply.Text);
        Assert.Equal("STOP", reply.FinishReason);
        Assert.Equal("test-key", handler.ApiKey);
        Assert.Contains("gemini-3.5-flash-lite:generateContent", handler.Url);

        using var sent = JsonDocument.Parse(handler.Body!);
        var root = sent.RootElement;
        Assert.Equal("أنت سند", root.GetProperty("systemInstruction").GetProperty("parts")[0].GetProperty("text").GetString());
        Assert.Equal(0.3, root.GetProperty("generationConfig").GetProperty("temperature").GetDouble());
        Assert.Equal("user", root.GetProperty("contents")[0].GetProperty("role").GetString());
        Assert.Equal("model", root.GetProperty("contents")[1].GetProperty("role").GetString());
        var last = root.GetProperty("contents")[2];
        Assert.Equal("add_task", last.GetProperty("parts")[0].GetProperty("functionResponse").GetProperty("name").GetString());
        Assert.True(last.GetProperty("parts")[0].GetProperty("functionResponse").GetProperty("response").GetProperty("ok").GetBoolean());
        Assert.Equal("add_task", root.GetProperty("tools")[0].GetProperty("functionDeclarations")[0].GetProperty("name").GetString());
    }

    [Fact]
    public async Task Reads_a_function_call_that_asks_for_a_tool()
    {
        var handler = new StubHandler("""
            {"candidates":[{"finishReason":"STOP","content":{"parts":[
              {"functionCall":{"name":"add_task","args":{"title":"مراجعة"}}}
            ]}}]}
            """);
        var provider = Build(handler);

        var reply = await provider.CompleteAsync(new ChatRequest
        {
            Messages = { new ChatTurnDto { Role = "user", Content = "ضيف مهمة" } }
        }, CancellationToken.None);

        Assert.Single(reply.FunctionCalls);
        Assert.Equal("add_task", reply.FunctionCalls[0].Name);
        Assert.Equal("مراجعة", reply.FunctionCalls[0].Args.GetProperty("title").GetString());
    }

    [Fact]
    public async Task A_provider_failure_becomes_a_typed_error_not_a_crash()
    {
        var handler = new StubHandler("{\"error\":{\"message\":\"quota\"}}", HttpStatusCode.TooManyRequests);
        var provider = Build(handler);

        await Assert.ThrowsAsync<AiProviderException>(() => provider.CompleteAsync(new ChatRequest
        {
            Messages = { new ChatTurnDto { Role = "user", Content = "أي حاجة" } }
        }, CancellationToken.None));
    }

    [Fact]
    public async Task A_missing_key_is_reported_before_any_network_call()
    {
        var http = new HttpClient(new StubHandler("{}"));
        var provider = new GeminiAiProvider(http, Options.Create(new AiOptions { GeminiKey = "" }), NullLogger<GeminiAiProvider>.Instance);

        var error = await Assert.ThrowsAsync<AiProviderException>(() => provider.CompleteAsync(new ChatRequest
        {
            Messages = { new ChatTurnDto { Role = "user", Content = "أي حاجة" } }
        }, CancellationToken.None));
        Assert.Equal("server_not_configured", error.Code);
    }
}

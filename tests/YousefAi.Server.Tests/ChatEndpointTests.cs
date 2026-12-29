using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace YousefAi.Server.Tests;

public class ChatEndpointTests
{
    private static HttpContent ChatBody(string text = "إزيك يا سند") => JsonContent.Create(new
    {
        messages = new[] { new { role = "user", content = text } },
        system = "أنت سند",
        temperature = 0.5
    });

    [Fact]
    public async Task Health_reports_ok_and_the_database()
    {
        await using var factory = new TestServerFactory();
        var client = factory.CreateClient();

        var response = await client.GetAsync("/api/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("ok", json.RootElement.GetProperty("status").GetString());
        Assert.True(json.RootElement.GetProperty("database").GetBoolean());
    }

    [Fact]
    public async Task Chat_without_any_token_is_rejected()
    {
        await using var factory = new TestServerFactory();
        var client = factory.CreateClient();

        var response = await client.PostAsync("/api/chat", ChatBody());
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Chat_with_a_wrong_token_is_rejected()
    {
        await using var factory = new TestServerFactory();
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("x-app-token", "not-the-token");

        var response = await client.PostAsync("/api/chat", ChatBody());
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Chat_with_the_legacy_app_token_keeps_the_v1_contract()
    {
        await using var factory = new TestServerFactory();
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("x-app-token", TestServerFactory.LegacyToken);

        var response = await client.PostAsync("/api/chat", ChatBody("قولي حاجة"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("رد تجريبي: قولي حاجة", json.RootElement.GetProperty("text").GetString());
        Assert.Equal(JsonValueKind.Array, json.RootElement.GetProperty("functionCalls").ValueKind);
        Assert.Equal(0, json.RootElement.GetProperty("functionCalls").GetArrayLength());
        Assert.Equal("STOP", json.RootElement.GetProperty("finishReason").GetString());
    }

    [Fact]
    public async Task A_registered_device_can_chat_with_its_bearer_and_its_usage_is_counted()
    {
        await using var factory = new TestServerFactory();
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("x-app-token", TestServerFactory.LegacyToken);

        var register = await client.PostAsJsonAsync("/api/devices/register", new
        {
            name = "realme يوسف",
            platform = "android",
            appVersion = "1.1"
        });
        Assert.Equal(HttpStatusCode.OK, register.StatusCode);

        using var registered = JsonDocument.Parse(await register.Content.ReadAsStringAsync());
        var deviceId = registered.RootElement.GetProperty("deviceId").GetGuid();
        var token = registered.RootElement.GetProperty("token").GetString();
        Assert.False(string.IsNullOrWhiteSpace(token));

        var deviceClient = factory.CreateClient();
        deviceClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var chat = await deviceClient.PostAsync("/api/chat", ChatBody("إيه أخبار اليوم"));
        Assert.Equal(HttpStatusCode.OK, chat.StatusCode);

        var usage = await deviceClient.GetAsync("/api/usage/today");
        Assert.Equal(HttpStatusCode.OK, usage.StatusCode);
        using var usageJson = JsonDocument.Parse(await usage.Content.ReadAsStringAsync());
        Assert.Equal(1, usageJson.RootElement.GetProperty("requests").GetInt32());
        Assert.True(usageJson.RootElement.GetProperty("inputChars").GetInt32() > 0);

        Assert.NotEqual(Guid.Empty, deviceId);
    }

    [Fact]
    public async Task Registering_without_proof_of_the_app_is_rejected()
    {
        await using var factory = new TestServerFactory();
        var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/devices/register", new { name = "جهاز غريب" });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task The_daily_limit_stops_the_next_request()
    {
        await using var factory = new TestServerFactory { DailyLimit = 2 };
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("x-app-token", TestServerFactory.LegacyToken);

        var register = await client.PostAsJsonAsync("/api/devices/register", new { name = "جهاز", platform = "android" });
        using var registered = JsonDocument.Parse(await register.Content.ReadAsStringAsync());
        var token = registered.RootElement.GetProperty("token").GetString();

        var deviceClient = factory.CreateClient();
        deviceClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        Assert.Equal(HttpStatusCode.OK, (await deviceClient.PostAsync("/api/chat", ChatBody("١"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await deviceClient.PostAsync("/api/chat", ChatBody("٢"))).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await deviceClient.PostAsync("/api/chat", ChatBody("٣"))).StatusCode);
    }

    [Fact]
    public async Task An_empty_conversation_is_a_bad_request()
    {
        await using var factory = new TestServerFactory();
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("x-app-token", TestServerFactory.LegacyToken);

        var response = await client.PostAsJsonAsync("/api/chat", new { messages = Array.Empty<object>() });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Config_exposes_the_values_the_app_reads()
    {
        await using var factory = new TestServerFactory();
        var client = factory.CreateClient();

        var response = await client.GetAsync("/api/config");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("/api/chat", json.RootElement.GetProperty("chatUrl").GetString());
        Assert.Equal("true", json.RootElement.GetProperty("aiEnabled").GetString());
    }
}

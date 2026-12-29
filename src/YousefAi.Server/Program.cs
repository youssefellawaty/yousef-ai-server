using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using YousefAi.Server.Data;
using YousefAi.Server.Features.Chat;
using YousefAi.Server.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Configuration.AddEnvironmentVariables();

builder.Services.Configure<AiOptions>(builder.Configuration.GetSection("Ai"));
builder.Services.Configure<AuthOptions>(builder.Configuration.GetSection("Auth"));

var provider = builder.Configuration["Database:Provider"] ?? "postgres";
var connectionString = builder.Configuration.GetConnectionString("Default")
    ?? "Host=127.0.0.1;Port=5433;Database=yousefai;Username=yousef";

builder.Services.AddDbContext<AppDbContext>(options =>
{
    if (string.Equals(provider, "sqlite", StringComparison.OrdinalIgnoreCase))
        options.UseSqlite(connectionString);
    else
        options.UseNpgsql(connectionString);
});

builder.Services.AddScoped<DeviceAuthService>();
builder.Services.AddHttpClient<GeminiAiProvider>();
builder.Services.AddSingleton<FakeAiProvider>();
builder.Services.AddScoped<IAiProvider>(sp =>
{
    var options = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<AiOptions>>().Value;
    return string.Equals(options.Provider, "fake", StringComparison.OrdinalIgnoreCase)
        ? sp.GetRequiredService<FakeAiProvider>()
        : sp.GetRequiredService<GeminiAiProvider>();
});

var app = builder.Build();

// Schema on start-up. Migrations are the source of truth; this only applies them.
if (app.Configuration.GetValue("Database:AutoMigrate", true))
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    db.Database.Migrate();
}

app.UseExceptionHandler(errorApp => errorApp.Run(async context =>
{
    context.Response.StatusCode = 500;
    context.Response.ContentType = "application/json; charset=utf-8";
    await context.Response.WriteAsync("{\"error\":\"server_error\"}");
}));

app.MapGet("/api/health", async (AppDbContext db) =>
{
    var canConnect = await db.Database.CanConnectAsync();
    return Results.Json(new
    {
        status = canConnect ? "ok" : "degraded",
        database = canConnect,
        provider = db.Database.ProviderName,
        version = typeof(Program).Assembly.GetName().Version?.ToString() ?? "1.0.0",
        time = DateTime.UtcNow
    });
});

// The app can read this to switch servers without a new build.
app.MapGet("/api/config", async (AppDbContext db) =>
{
    var entries = await db.RemoteConfig.AsNoTracking().ToDictionaryAsync(x => x.Key, x => x.Value);
    return Results.Json(new
    {
        chatUrl = entries.GetValueOrDefault("chatUrl", "/api/chat"),
        aiEnabled = entries.GetValueOrDefault("aiEnabled", "true"),
        model = entries.GetValueOrDefault("model", "gemini-3.5-flash-lite"),
        minAppVersion = entries.GetValueOrDefault("minAppVersion", "0")
    });
});

app.MapPost("/api/devices/register", async (
    HttpContext http,
    AppDbContext db,
    DeviceAuthService auth,
    Microsoft.Extensions.Options.IOptions<AuthOptions> authOptions,
    DeviceRegisterRequest request) =>
{
    // Registration itself needs proof of being our app: the legacy token or an existing device.
    var caller = await auth.ResolveAsync(http.Request, http.RequestAborted);
    if (caller is null)
        return Results.Json(new { error = "unauthorized" }, statusCode: 401);

    var token = DeviceAuthService.NewToken();
    var device = new Device
    {
        Name = string.IsNullOrWhiteSpace(request.Name) ? "جهاز يوسف" : request.Name.Trim(),
        Platform = request.Platform ?? "android",
        AppVersion = request.AppVersion,
        PublicKey = request.PublicKey,
        TokenHash = DeviceAuthService.HashToken(token),
        TokenIssuedAt = DateTime.UtcNow,
        TokenExpiresAt = DateTime.UtcNow.AddDays(authOptions.Value.DeviceTokenDays)
    };
    db.Devices.Add(device);
    db.AuditLogs.Add(new AuditLog
    {
        DeviceId = device.Id,
        Action = "device.register",
        Detail = $"{device.Platform} {device.AppVersion}"
    });
    await db.SaveChangesAsync();

    return Results.Json(new DeviceRegisterResponse
    {
        DeviceId = device.Id,
        Token = token,
        ExpiresAt = device.TokenExpiresAt
    });
});

app.MapPost("/api/chat", async (
    HttpContext http,
    AppDbContext db,
    DeviceAuthService auth,
    IAiProvider ai,
    ILoggerFactory loggerFactory,
    ChatRequest request) =>
{
    var logger = loggerFactory.CreateLogger("chat");
    var stopwatch = Stopwatch.StartNew();

    var caller = await auth.ResolveAsync(http.Request, http.RequestAborted);
    if (caller is null)
        return Results.Json(new { error = "unauthorized" }, statusCode: 401);

    if (!await auth.WithinDailyLimitAsync(caller.DeviceId, http.RequestAborted))
        return Results.Json(new { error = "rate_limited" }, statusCode: 429);

    if (request.Messages.Count == 0)
        return Results.Json(new { error = "messages_required" }, statusCode: 400);

    var totalChars = request.Messages.Sum(m => m.Content?.Length ?? 0);
    if (totalChars > 12000)
        return Results.Json(new { error = "conversation_too_long" }, statusCode: 413);

    try
    {
        var response = await ai.CompleteAsync(request, http.RequestAborted);
        stopwatch.Stop();

        db.UsageEvents.Add(new UsageEvent
        {
            DeviceId = caller.DeviceId,
            Endpoint = "chat",
            Model = ai.Name,
            InputChars = totalChars,
            OutputChars = response.Text.Length,
            StatusCode = 200,
            LatencyMs = (int)stopwatch.ElapsedMilliseconds
        });
        if (caller.DeviceId is not null)
        {
            var device = await db.Devices.FirstOrDefaultAsync(d => d.Id == caller.DeviceId, http.RequestAborted);
            if (device is not null) device.LastSeenAt = DateTime.UtcNow;
        }
        await db.SaveChangesAsync(http.RequestAborted);

        return Results.Json(response);
    }
    catch (AiProviderException ex)
    {
        stopwatch.Stop();
        db.UsageEvents.Add(new UsageEvent
        {
            DeviceId = caller.DeviceId,
            Endpoint = "chat",
            Model = ai.Name,
            InputChars = totalChars,
            OutputChars = 0,
            StatusCode = 502,
            LatencyMs = (int)stopwatch.ElapsedMilliseconds
        });
        await db.SaveChangesAsync(http.RequestAborted);
        logger.LogWarning("Provider failure {Code}", ex.Code);
        return Results.Json(new { error = ex.Code, detail = ex.Message }, statusCode: 502);
    }
    catch (OperationCanceledException)
    {
        return Results.Json(new { error = "upstream_timeout" }, statusCode: 504);
    }
});

app.MapGet("/api/usage/today", async (HttpContext http, AppDbContext db, DeviceAuthService auth) =>
{
    var caller = await auth.ResolveAsync(http.Request, http.RequestAborted);
    if (caller is null) return Results.Json(new { error = "unauthorized" }, statusCode: 401);

    var since = DateTime.UtcNow.AddDays(-1);
    var events = await db.UsageEvents
        .Where(u => u.DeviceId == caller.DeviceId && u.At >= since)
        .ToListAsync();
    return Results.Json(new
    {
        requests = events.Count,
        failed = events.Count(e => e.StatusCode >= 400),
        inputChars = events.Sum(e => e.InputChars),
        outputChars = events.Sum(e => e.OutputChars),
        averageLatencyMs = events.Count == 0 ? 0 : (int)events.Average(e => e.LatencyMs)
    });
});

app.Run();

public partial class Program { }

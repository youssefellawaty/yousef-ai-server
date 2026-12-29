using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using YousefAi.Server.Data;

namespace YousefAi.Server.Tests;

/// <summary>
/// Boots the real server with SQLite instead of Postgres and the fake AI provider instead of Gemini,
/// so every endpoint is exercised through the same pipeline the phone will hit.
/// </summary>
public class TestServerFactory : WebApplicationFactory<Program>
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");

    public const string LegacyToken = "test-legacy-token";
    public int DailyLimit { get; init; } = 50;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("Database:Provider", "sqlite");
        builder.UseSetting("Database:AutoMigrate", "false");
        builder.UseSetting("Ai:Provider", "fake");
        builder.UseSetting("Auth:LegacyAppToken", LegacyToken);
        builder.UseSetting("Auth:AllowLegacyToken", "true");
        builder.UseSetting("Auth:DailyRequestLimit", DailyLimit.ToString());

        _connection.Open();

        builder.ConfigureServices(services =>
        {
            var descriptor = services.SingleOrDefault(d => d.ServiceType == typeof(DbContextOptions<AppDbContext>));
            if (descriptor is not null) services.Remove(descriptor);
            services.AddDbContext<AppDbContext>(options => options.UseSqlite(_connection));
        });
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        var host = base.CreateHost(builder);
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Database.EnsureCreated();
        return host;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) _connection.Dispose();
    }
}

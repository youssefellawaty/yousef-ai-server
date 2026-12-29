using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using YousefAi.Server.Data;

namespace YousefAi.Server.Services;

public sealed class AuthOptions
{
    /// <summary>The token the shipped v1.0 APK sends. Kept only while the twin server proves itself.</summary>
    public string LegacyAppToken { get; set; } = string.Empty;
    public int DeviceTokenDays { get; set; } = 90;
    public int DailyRequestLimit { get; set; } = 200;
    public bool AllowLegacyToken { get; set; } = true;
}

public sealed record CallerContext(Guid? DeviceId, bool IsLegacy, string Identity);

public sealed class DeviceAuthService
{
    private readonly AppDbContext _db;
    private readonly AuthOptions _options;

    public DeviceAuthService(AppDbContext db, Microsoft.Extensions.Options.IOptions<AuthOptions> options)
    {
        _db = db;
        _options = options.Value;
    }

    public static string HashToken(string token)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        return Convert.ToHexString(bytes);
    }

    public static string NewToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes).Replace("+", "-").Replace("/", "_").TrimEnd('=');
    }

    /// <summary>
    /// Accepts either a device bearer token (preferred) or the legacy shared token the current
    /// APK sends. Both resolve to a caller the rest of the pipeline can reason about.
    /// </summary>
    public async Task<CallerContext?> ResolveAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        string? bearer = null;
        var header = request.Headers.Authorization.ToString();
        if (header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            bearer = header["Bearer ".Length..].Trim();

        var legacy = request.Headers["x-app-token"].ToString();

        if (!string.IsNullOrWhiteSpace(bearer))
        {
            var hash = HashToken(bearer);
            var device = await _db.Devices.FirstOrDefaultAsync(
                d => d.TokenHash == hash && d.RevokedAt == null, cancellationToken);
            if (device is null) return null;
            if (device.TokenExpiresAt < DateTime.UtcNow) return null;
            return new CallerContext(device.Id, false, $"device:{device.Id}");
        }

        if (_options.AllowLegacyToken && !string.IsNullOrWhiteSpace(legacy) &&
            !string.IsNullOrWhiteSpace(_options.LegacyAppToken) &&
            CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(legacy), Encoding.UTF8.GetBytes(_options.LegacyAppToken)))
        {
            return new CallerContext(null, true, "legacy");
        }

        return null;
    }

    public async Task<bool> WithinDailyLimitAsync(Guid? deviceId, CancellationToken cancellationToken)
    {
        if (deviceId is null) return true;
        var since = DateTime.UtcNow.AddDays(-1);
        var count = await _db.UsageEvents
            .CountAsync(u => u.DeviceId == deviceId && u.At >= since && u.Endpoint == "chat", cancellationToken);
        return count < _options.DailyRequestLimit;
    }
}

using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Api.Services;

/// <summary>
/// Appareils connectés. Appelé à chaque requête authentifiée (OnTokenValidated) : crée la ligne du jeton à sa
/// première utilisation, met à jour « vu pour la dernière fois » (au plus toutes les 5 min) et refuse les jetons
/// révoqués. Cache mémoire par jeton pour ne pas lire la base à chaque requête (une seule instance d'API).
/// </summary>
public sealed class SessionTracker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<SessionTracker> logger)
{
    public const string ItemKey = "session-id";
    private static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan TouchEvery = TimeSpan.FromMinutes(5);

    private sealed record Entry(Guid Id, bool Revoked, DateTimeOffset LastSeen, DateTimeOffset CachedAt);
    private readonly ConcurrentDictionary<string, Entry> _cache = new();

    public static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    /// <summary>Id de la session, ou null si le jeton est révoqué (ou antérieur à un changement de mot de passe).</summary>
    public async Task<Guid?> TouchAsync(string token, Guid userId, DateTime tokenExpires, int lifetimeDays, string? userAgent)
    {
        var hash = Hash(token);
        var now = clock.GetUtcNow();
        if (_cache.TryGetValue(hash, out var hit) && now - hit.CachedAt < CacheFor && (hit.Revoked || now - hit.LastSeen < TouchEvery))
            return hit.Revoked ? null : hit.Id;

        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var session = await db.UserSessions.FirstOrDefaultAsync(s => s.TokenHash == hash);
        if (session is null)
        {
            var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);
            if (user is null) return null;
            // Date d'émission déduite de l'expiration : vaut aussi pour les jetons émis avant le suivi.
            var issued = new DateTimeOffset(tokenExpires, TimeSpan.Zero).AddDays(-lifetimeDays);
            var ua = (userAgent ?? "").Trim();
            session = new UserSession
            {
                UserId = userId, TokenHash = hash, Label = DeviceLabel.From(ua), UserAgent = ua.Length > 300 ? ua[..300] : ua,
                CreatedAt = now, LastSeenAt = now,
                RevokedAt = user.TokensValidAfter is { } after && issued < after ? now : null,
            };
            db.UserSessions.Add(session);
        }
        else if (session.RevokedAt is null && now - session.LastSeenAt >= TouchEvery) session.LastSeenAt = now;

        try { await db.SaveChangesAsync(); }
        catch (DbUpdateException e)
        {
            // Deux premières requêtes simultanées avec le même jeton : l'autre a créé la ligne, on la relit.
            logger.LogDebug(e, "Session déjà créée par une requête concurrente.");
            db.ChangeTracker.Clear();
            session = await db.UserSessions.AsNoTracking().FirstAsync(s => s.TokenHash == hash);
        }
        _cache[hash] = new Entry(session.Id, session.RevokedAt is not null, session.LastSeenAt, now);
        return session.RevokedAt is null ? session.Id : null;
    }

    /// <summary>Oublie le cache des sessions révoquées : effet immédiat.</summary>
    public void Forget(IEnumerable<Guid> sessionIds)
    {
        var ids = sessionIds.ToHashSet();
        foreach (var (k, v) in _cache) if (ids.Contains(v.Id)) _cache.TryRemove(k, out _);
    }

    public void ForgetAll() => _cache.Clear();
}

/// <summary>Résumé lisible d'un User-Agent : navigateur (ou app de bureau) et système.</summary>
public static class DeviceLabel
{
    public static string From(string ua)
    {
        if (string.IsNullOrWhiteSpace(ua)) return "Appareil inconnu";
        var os = ua.Contains("iPhone") ? "iPhone"
            : ua.Contains("iPad") ? "iPad"
            : ua.Contains("Android") ? "Android"
            : ua.Contains("Windows") ? "Windows"
            : ua.Contains("Mac OS X") || ua.Contains("Macintosh") ? "Mac"
            : ua.Contains("CrOS") ? "ChromeOS"
            : ua.Contains("Linux") ? "Linux"
            : null;
        var app = ua.Contains("Electron/") ? "App Duelyst"
            : ua.Contains("Edg/") || ua.Contains("EdgA/") || ua.Contains("EdgiOS/") ? "Edge"
            : ua.Contains("OPR/") ? "Opera"
            : ua.Contains("SamsungBrowser/") ? "Samsung Internet"
            : ua.Contains("Firefox/") || ua.Contains("FxiOS/") ? "Firefox"
            : ua.Contains("Chrome/") || ua.Contains("CriOS/") ? "Chrome"
            : ua.Contains("Safari/") ? "Safari"
            : null;
        return (app, os) switch
        {
            (null, null) => "Appareil inconnu",
            (null, _) => os!,
            (_, null) => app,
            _ => $"{app} · {os}",
        };
    }
}

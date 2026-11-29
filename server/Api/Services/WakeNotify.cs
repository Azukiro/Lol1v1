using System.Net;
using System.Text.Json;
using Api.Data;
using Microsoft.EntityFrameworkCore;
using WebPush;

namespace Api.Services;

/// <summary>
/// « Préviens-moi du retour » pendant la maintenance : la PWA abonne le navigateur (sans compte, l'API est fermée),
/// l'abonnement va dans maintenance.wake_subscriptions, un schéma à part que la copie des données (qui ne remplace
/// que public) laisse intact. Au premier démarrage hors maintenance, chaque abonné reçoit « Reliques est de retour »,
/// puis la liste est vidée. Ensuite, la PWA rattache l'abonnement au compte du joueur comme d'habitude.
/// </summary>
public static class WakeNotify
{
    public const string SubscribePath = "/api/v1/maintenance/subscribe";
    private const int MaxSubscriptions = 5000;

    public sealed record Subscription(string Endpoint, string P256dh, string Auth);

    private const string EnsureSql = """
        CREATE SCHEMA IF NOT EXISTS maintenance;
        CREATE TABLE IF NOT EXISTS maintenance.wake_subscriptions (
          endpoint text PRIMARY KEY, p256dh text NOT NULL, auth text NOT NULL, created_at timestamptz NOT NULL DEFAULT now());
        """;

    /// <summary>POST /api/v1/maintenance/subscribe, servi par le mode maintenance avant le 503 générique.</summary>
    public static IApplicationBuilder UseWakeSubscribe(this IApplicationBuilder app) =>
        app.Use(async (ctx, next) =>
        {
            if (!HttpMethods.IsPost(ctx.Request.Method) || !ctx.Request.Path.Equals(SubscribePath, StringComparison.OrdinalIgnoreCase))
            {
                await next();
                return;
            }
            Subscription? sub = null;
            try { sub = await ctx.Request.ReadFromJsonAsync<Subscription>(); } catch (JsonException) { /* corps invalide */ }
            if (sub is null || !PushEndpoints.IsAllowed(sub.Endpoint ?? "") || sub.Endpoint!.Length > 1000
                || string.IsNullOrWhiteSpace(sub.P256dh) || sub.P256dh.Length > 200 || string.IsNullOrWhiteSpace(sub.Auth) || sub.Auth.Length > 100)
            {
                ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
                await ctx.Response.WriteAsJsonAsync(new { error = "Abonnement invalide." });
                return;
            }
            try
            {
                var db = ctx.RequestServices.GetRequiredService<AppDbContext>();
                await db.Database.ExecuteSqlRawAsync(EnsureSql);
                await db.Database.ExecuteSqlRawAsync("""
                    INSERT INTO maintenance.wake_subscriptions (endpoint, p256dh, auth)
                    SELECT {0}, {1}, {2} WHERE (SELECT count(*) FROM maintenance.wake_subscriptions) < {3}
                    ON CONFLICT (endpoint) DO UPDATE SET p256dh = EXCLUDED.p256dh, auth = EXCLUDED.auth
                    """, sub.Endpoint, sub.P256dh, sub.Auth, MaxSubscriptions);
                ctx.Response.StatusCode = StatusCodes.Status204NoContent;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                ctx.RequestServices.GetRequiredService<ILogger<Program>>().LogWarning(e, "Abonnement de maintenance impossible");
                ctx.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                await ctx.Response.WriteAsJsonAsync(new { error = "Impossible d'enregistrer la notification pour le moment." });
            }
        });

    /// <summary>Au démarrage hors maintenance : prévient chaque abonné, puis vide la liste (un seul envoi).</summary>
    public static async Task SendAllAsync(IServiceProvider services, CancellationToken ct = default)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var vapid = scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<VapidOptions>>().Value;
        var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
        if (!db.Database.IsRelational() || !vapid.Enabled) return;
        try
        {
            var exists = await db.Database.SqlQueryRaw<bool>(
                "SELECT to_regclass('maintenance.wake_subscriptions') IS NOT NULL AS \"Value\"").SingleAsync(ct);
            if (!exists) return;
            // Liste lue et vidée d'un coup : un redémarrage pendant l'envoi ne renvoie rien en double.
            var subs = await db.Database.SqlQueryRaw<Subscription>(
                "DELETE FROM maintenance.wake_subscriptions RETURNING endpoint AS \"Endpoint\", p256dh AS \"P256dh\", auth AS \"Auth\"").ToListAsync(ct);
            if (subs.Count == 0) return;
            var client = new WebPushClient();
            var details = new VapidDetails(vapid.Subject, vapid.PublicKey, vapid.PrivateKey);
            var payload = JsonSerializer.Serialize(new
            {
                title = "Reliques est de retour !",
                body = "La migration est terminée : tes reliques et ton cadeau t'attendent.",
                tag = "reliques-back",
                url = "/",
            });
            var sent = 0;
            foreach (var s in subs.Where(s => PushEndpoints.IsAllowed(s.Endpoint)))
            {
                try { await client.SendNotificationAsync(new PushSubscription(s.Endpoint, s.P256dh, s.Auth), payload, details, ct); sent++; }
                catch (WebPushException e) when (e.StatusCode is HttpStatusCode.Gone or HttpStatusCode.NotFound) { /* abonnement expiré */ }
                catch (Exception e) when (e is not OperationCanceledException) { logger.LogWarning(e, "Notification de retour non envoyée"); }
            }
            logger.LogInformation("Notification de retour envoyée à {Sent}/{Total} abonnés", sent, subs.Count);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "Notifications de retour impossibles");
        }
    }
}

using System.Net;

namespace Api.Services;

/// <summary>
/// Avis d'hébergement pendant la bascule vers le VPS, deux modes :
/// - Hosting__MovedTo (ancien serveur) : n'écrit plus rien dans l'ancienne base et annonce la nouvelle adresse ;
/// - Hosting__Maintenance=true (nouveau serveur) : maintenance tant que la copie des données n'est pas faite ;
///   le script de bascule retire la variable et redéploie, la maintenance disparaît d'elle-même.
/// Dans les deux modes :
/// - /health, /updates/*, /download* : servis normalement (flux de mise à jour du launcher) ;
/// - pages HTML (vitrine, reliques, ancien chemin capsules) : page d'avis ;
/// - fichiers de l'app (js, css, images, service worker) : servis normalement, pour que la PWA installée se mette à
///   jour et affiche elle aussi l'avis (app.js réagit aux champs movedTo / maintenance du 503) ;
/// - API et SignalR : 503 { error, movedTo } ou { error, maintenance: true }.
/// Les tâches de fond qui écrivent en base (arbitrage, notifications) ne sont pas démarrées.
/// </summary>
public static class MovedHosting
{
    public const string MaintenanceMessage =
        "Duelyst est en maintenance : migration des données en cours. Retour automatique dès qu'elle est terminée.";

    public static string Message(string target) =>
        $"Duelyst a changé d'adresse : {target}. Redémarre l'app pour installer la mise à jour.";

    public static string? Target(IConfiguration config) =>
        config["Hosting:MovedTo"] is { Length: > 0 } url ? url.TrimEnd('/') : null;

    public static bool Maintenance(IConfiguration config) => config.GetValue("Hosting:Maintenance", false);

    /// <param name="reliquesUrl">Site des reliques (Hosting__ReliquesUrl) ; à défaut, target + /reliques/.</param>
    public static IApplicationBuilder UseMovedHosting(this IApplicationBuilder app, string target, string? reliquesUrl = null)
    {
        var reliques = reliquesUrl is null ? $"{target}/reliques/" : $"{reliquesUrl}/";
        return app.UseNotice(
            new { error = Message(target), movedTo = target, reliquesUrl = reliques },
            isReliques => MovedPage(target, reliques, isReliques), serveReliquesApp: false);
    }

    /// <summary>
    /// Maintenance : la PWA des reliques reste servie (installable dès maintenant, avis de maintenance par-dessus,
    /// rechargée toute seule à la fin) ; les autres pages affichent la page de maintenance.
    /// </summary>
    public static IApplicationBuilder UseMaintenance(this IApplicationBuilder app, string? reliquesUrl = null, string? pushKey = null) =>
        app.UseNotice(new
            {
                error = MaintenanceMessage, maintenance = true,
                reliquesUrl = reliquesUrl is null ? null : reliquesUrl + "/",
                pushKey = string.IsNullOrEmpty(pushKey) ? null : pushKey,
            },
            _ => MaintenancePage(), serveReliquesApp: true);

    private static IApplicationBuilder UseNotice(this IApplicationBuilder app, object apiBody, Func<bool, string> page, bool serveReliquesApp) =>
        app.Use(async (ctx, next) =>
        {
            var path = ctx.Request.Path;
            if (path.StartsWithSegments("/health") || path.StartsWithSegments("/updates") || path.StartsWithSegments("/download"))
            {
                await next();
                return;
            }
            if (path.StartsWithSegments("/api") || path.StartsWithSegments("/hubs"))
            {
                ctx.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                ctx.Response.Headers.CacheControl = "no-store";
                ctx.Response.Headers.RetryAfter = "60";
                await ctx.Response.WriteAsJsonAsync(apiBody);
                return;
            }
            var reliquesPage = path.StartsWithSegments("/reliques") || path.StartsWithSegments("/capsules");
            if (!IsPage(path) || (serveReliquesApp && reliquesPage))
            {
                await next();
                return;
            }
            var h = ctx.Response.Headers;
            h.CacheControl = "no-store";
            h.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
            h.XContentTypeOptions = "nosniff";
            ctx.Response.ContentType = "text/html; charset=utf-8";
            await ctx.Response.WriteAsync(page(reliquesPage));
        });

    /// <summary>Navigation vers une page : chemin de dossier, .html ou sans extension (les autres fichiers restent servis).</summary>
    private static bool IsPage(PathString path)
    {
        var p = path.Value ?? "/";
        return p.EndsWith('/') || p.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || !Path.HasExtension(p);
    }

    private static string MovedPage(string target, string reliquesUrl, bool reliques)
    {
        var url = reliques ? reliquesUrl : $"{target}/";
        var link = WebUtility.HtmlEncode(url);
        var shown = WebUtility.HtmlEncode(new Uri(url).Host);
        var reliquesHost = WebUtility.HtmlEncode(new Uri(reliquesUrl).Host);
        var steps = reliques
            ? "<li>Ouvre la nouvelle adresse et <b>installe la nouvelle app</b> sur ton écran d'accueil.</li>"
              + "<li><b>Supprime cette ancienne app</b> de ton écran d'accueil : elle ne fonctionnera plus.</li>"
              + "<li>Reconnecte-toi avec le même compte : ta collection, ton essence et ton rang t'y attendent.</li>"
            : "<li>Le launcher se met à jour tout seul : redémarre-le s'il affiche une erreur.</li>"
              + $"<li>Les reliques ont leur propre site : <a href=\"{WebUtility.HtmlEncode(reliquesUrl)}\">{reliquesHost}</a>. Reconnecte-toi avec le même compte.</li>";
        return Shell(reliques ? "Reliques change d'adresse" : "Duelyst change d'adresse", $"""
            <p>La nouvelle adresse :</p>
            <a class="url" href="{link}">{shown}</a>
            <a class="go" href="{link}">Aller sur la nouvelle adresse</a>
            <ol>{steps}</ol>
            """);
    }

    // Sans script (CSP) : la page se recharge seule toutes les 60 s et laisse place au site dès la fin de la maintenance.
    private static string MaintenancePage() => Shell("Maintenance en cours", """
        <p>On déménage Duelyst sur un nouveau serveur. Tes données (compte, collection, essence, rang) sont copiées à l'identique.</p>
        <p class="note">Cette page se recharge toute seule : le site revient dès que la migration est terminée.</p>
        """, refresh: true);

    private static string Shell(string title, string body, bool refresh = false) => $$"""
        <!doctype html>
        <html lang="fr"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
        {{(refresh ? "<meta http-equiv=\"refresh\" content=\"60\">" : "")}}
        <meta name="theme-color" content="#0b0e14"><title>{{title}}</title>
        <style>
          body{margin:0;min-height:100vh;display:grid;place-items:center;background:#0b0e14;color:#e8ecf3;
            font:16px/1.5 system-ui,-apple-system,"Segoe UI",sans-serif;padding:24px;box-sizing:border-box}
          main{max-width:440px;width:100%}
          .kicker{color:#d8b35a;font-size:13px;font-weight:600;letter-spacing:.08em;text-transform:uppercase}
          h1{font-size:28px;line-height:1.2;margin:8px 0 16px}
          .url{display:block;padding:14px 16px;border:1px solid #d8b35a55;border-radius:12px;background:#141a26;
            color:#f3d48a;font-size:20px;font-weight:700;word-break:break-all;text-decoration:none}
          .go{display:block;margin:16px 0 24px;padding:14px;border-radius:12px;background:#d8b35a;color:#0b0e14;
            text-align:center;font-weight:700;text-decoration:none}
          ol{padding-left:20px;color:#aab3c2;margin:0}li{margin-bottom:8px}li a{color:#f3d48a}.note{color:#aab3c2}
        </style></head>
        <body><main>
          <div class="kicker">{{(title.StartsWith("Reliques") ? "Reliques" : "Duelyst")}}</div>
          <h1>{{title}}</h1>
        {{body}}
        </main></body></html>
        """;
}

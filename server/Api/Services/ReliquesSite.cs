namespace Api.Services;

/// <summary>
/// Reliques sur son propre site (Hosting__ReliquesUrl, ex. https://reliques.azukiro.fr), servi par la même API :
/// - sur l'hôte des reliques, la PWA est à la racine (« / » sert wwwroot/reliques), l'API, SignalR et /health sont
///   partagés, et les anciens chemins /reliques/… et /capsules/… redirigent vers la racine (liens des notifications) ;
/// - sur tout autre hôte (site Duelyst), /reliques/… et /capsules/… redirigent vers le site des reliques.
/// </summary>
public static class ReliquesSite
{
    public static string? Url(IConfiguration config) =>
        config["Hosting:ReliquesUrl"] is { Length: > 0 } url ? url.TrimEnd('/') : null;

    public static IApplicationBuilder UseReliquesSite(this IApplicationBuilder app, string reliquesUrl)
    {
        var host = new Uri(reliquesUrl).Host;
        return app.Use(async (ctx, next) =>
        {
            var path = ctx.Request.Path;
            var query = ctx.Request.QueryString;
            var legacy = path.StartsWithSegments("/reliques", out var rest) || path.StartsWithSegments("/capsules", out rest);
            var tail = rest.HasValue ? rest.Value : "/";
            if (!string.Equals(ctx.Request.Host.Host, host, StringComparison.OrdinalIgnoreCase))
            {
                if (legacy) ctx.Response.Redirect($"{reliquesUrl}{tail}{query}", permanent: true);
                else await next();
                return;
            }
            if (path.StartsWithSegments("/api") || path.StartsWithSegments("/hubs") || path.StartsWithSegments("/health"))
            {
                await next();
                return;
            }
            if (legacy)
            {
                ctx.Response.Redirect($"{tail}{query}", permanent: true);
                return;
            }
            ctx.Request.Path = "/reliques" + path;
            await next();
        });
    }
}
